using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileChanger;

/// <summary>
/// Absolute position of one embedded WEM inside a bank file, before and after a replacement.
/// HIRC sound objects store (bank id, wem id, absolute offset, size), so this is what gets patched.
/// </summary>
public record MediaChange(uint bankId, uint wemId, uint oldOffset, uint oldSize, uint newOffset, uint newSize)
{
	public bool Moved => oldOffset != newOffset || oldSize != newSize;
}

/// <summary>
/// DIDX of a bank read without loading the whole file, used to find which bank holds which WEM.
/// </summary>
public class BankIndex
{
	public uint version;
	public uint bankId;
	public long dataStart; // position of the DATA payload inside the bank file, -1 if there is none
	public bool hasHirc;
	public Dictionary<uint, (uint offset, uint size)> media = new(); // offset relative to DATA payload
}

/// <summary>
/// Wwise sound bank (.bnk) as used by SWTOR (bank version 62).
/// Only DIDX, DATA and HIRC are interpreted, every other section is written back byte for byte.
///
/// Replacements never move other WEMs: HIRC objects in *other* banks point at media by absolute
/// offset, so a replacement either goes into its original slot (if it fits) or is appended to the
/// end of DATA, leaving every other offset untouched.
/// </summary>
public class BnkFile
{
	public const int DATA_ALIGNMENT = 16;
	public const uint SUPPORTED_VERSION = 62;
	private const byte HIRC_SOUND = 2;

	public class Section
	{
		public string tag;
		public byte[] data;
	}

	public class MediaEntry
	{
		public uint id;
		public uint offset; // relative to DATA payload
		public uint size;
	}

	public uint version;
	public uint bankId;
	public List<Section> sections = new();
	public List<MediaEntry> media = new();

	private Section dataSection;
	private Section hircSection;

	public static bool IsBank(byte[] bytes)
	{
		return bytes.Length >= 16 && Encoding.ASCII.GetString(bytes, 0, 4) == "BKHD";
	}

	public static BnkFile Parse(byte[] bytes)
	{
		if (!IsBank(bytes))
			throw new InvalidDataException("not a Wwise bank (missing BKHD)");

		BnkFile bank = new();
		int pos = 0;
		while (pos + 8 <= bytes.Length)
		{
			string tag = Encoding.ASCII.GetString(bytes, pos, 4);
			int length = BitConverter.ToInt32(bytes, pos + 4);
			if (length < 0 || pos + 8 + length > bytes.Length)
				throw new InvalidDataException($"section {tag} at 0x{pos:X} runs past the end of the bank");

			Section section = new() { tag = tag, data = bytes.AsSpan(pos + 8, length).ToArray() };
			bank.sections.Add(section);

			switch (tag)
			{
				case "BKHD":
					bank.version = BitConverter.ToUInt32(section.data, 0);
					bank.bankId = BitConverter.ToUInt32(section.data, 4);
					break;
				case "DIDX":
					for (int i = 0; i + 12 <= length; i += 12)
					{
						bank.media.Add(new MediaEntry
						{
							id = BitConverter.ToUInt32(section.data, i),
							offset = BitConverter.ToUInt32(section.data, i + 4),
							size = BitConverter.ToUInt32(section.data, i + 8)
						});
					}
					break;
				case "DATA":
					bank.dataSection = section;
					break;
				case "HIRC":
					bank.hircSection = section;
					break;
			}
			pos += 8 + length;
		}
		return bank;
	}

	/// <summary>
	/// Reads BKHD and DIDX by seeking over the other sections, so a 200 MB bank costs a few KB.
	/// Returns null if the data is not a bank.
	/// </summary>
	public static BankIndex ReadIndex(Stream stream, long start, long length)
	{
		using BinaryReader br = new(stream, Encoding.ASCII, leaveOpen: true);
		long end = start + length;
		long pos = start;
		BankIndex index = null;
		byte[] didx = null;
		long dataStart = -1;
		bool hasHirc = false;

		while (pos + 8 <= end)
		{
			stream.Position = pos;
			string tag = Encoding.ASCII.GetString(br.ReadBytes(4));
			uint sectionLength = br.ReadUInt32();

			if (index == null)
			{
				if (tag != "BKHD")
					return null;
				index = new BankIndex { version = br.ReadUInt32(), bankId = br.ReadUInt32() };
			}
			else if (tag == "DIDX")
				didx = br.ReadBytes((int)sectionLength);
			else if (tag == "DATA")
				dataStart = pos + 8 - start;
			else if (tag == "HIRC")
				hasHirc = true;

			pos += 8 + sectionLength;
		}

		if (index == null)
			return null;

		index.dataStart = dataStart;
		index.hasHirc = hasHirc;
		if (didx != null)
		{
			for (int i = 0; i + 12 <= didx.Length; i += 12)
				index.media[BitConverter.ToUInt32(didx, i)] = (BitConverter.ToUInt32(didx, i + 4), BitConverter.ToUInt32(didx, i + 8));
		}
		return index;
	}

	/// <summary>Position of the DATA payload inside the serialised bank.</summary>
	public long DataStart
	{
		get
		{
			long pos = 0;
			foreach (Section section in sections)
			{
				if (section == dataSection)
					return pos + 8;
				pos += 8 + section.data.Length;
			}
			return -1;
		}
	}

	public MediaEntry FindMedia(uint id)
	{
		return media.Find(m => m.id == id);
	}

	public byte[] GetMedia(uint id)
	{
		MediaEntry entry = FindMedia(id);
		if (entry == null || dataSection == null)
			return null;
		return dataSection.data.AsSpan((int)entry.offset, (int)entry.size).ToArray();
	}

	/// <summary>
	/// Replaces one embedded WEM. Fits in the original slot when possible (bank size stays the same),
	/// otherwise the WEM is appended to the end of DATA.
	/// </summary>
	public MediaChange ReplaceMedia(uint id, byte[] wem)
	{
		MediaEntry entry = FindMedia(id) ?? throw new KeyNotFoundException($"WEM {id} is not in bank {bankId}");
		long dataStart = DataStart;
		uint oldOffset = entry.offset;
		uint oldSize = entry.size;

		if (wem.Length <= entry.size)
		{
			wem.CopyTo(dataSection.data, (int)entry.offset);
			Array.Clear(dataSection.data, (int)entry.offset + wem.Length, (int)entry.size - wem.Length);
		}
		else
		{
			int newOffset = dataSection.data.Length + GetPadding(dataSection.data.Length, DATA_ALIGNMENT);
			byte[] grown = new byte[newOffset + wem.Length];
			dataSection.data.CopyTo(grown, 0);
			wem.CopyTo(grown, newOffset);
			dataSection.data = grown;
			entry.offset = (uint)newOffset;
		}
		entry.size = (uint)wem.Length;

		return new MediaChange(bankId, id,
			(uint)(dataStart + oldOffset), oldSize,
			(uint)(dataStart + entry.offset), entry.size);
	}

	/// <summary>
	/// Points HIRC sound objects at the new location of replaced media. A reference is only changed when
	/// it exactly matches the old (bank, wem, offset, size), so unrelated objects are never touched.
	/// Returns the number of objects patched.
	/// </summary>
	public int PatchHircReferences(IReadOnlyDictionary<(uint bankId, uint wemId), List<MediaChange>> changes)
	{
		if (hircSection == null || version != SUPPORTED_VERSION)
			return 0;

		byte[] hirc = hircSection.data;
		uint count = BitConverter.ToUInt32(hirc, 0);
		int pos = 4;
		int patched = 0;

		for (uint i = 0; i < count && pos + 5 <= hirc.Length; i++)
		{
			byte type = hirc[pos];
			int length = BitConverter.ToInt32(hirc, pos + 1);
			int body = pos + 5; // object id, then object data

			// v62 sound: id, plugin id, stream type, source id, file (bank) id, file offset, in-memory size
			if (type == HIRC_SOUND && length >= 28)
			{
				uint sourceId = BitConverter.ToUInt32(hirc, body + 12);
				uint fileId = BitConverter.ToUInt32(hirc, body + 16);
				uint fileOffset = BitConverter.ToUInt32(hirc, body + 20);
				uint fileSize = BitConverter.ToUInt32(hirc, body + 24);

				if (changes.TryGetValue((fileId, sourceId), out List<MediaChange> candidates))
				{
					MediaChange change = candidates.Find(c => c.oldOffset == fileOffset && c.oldSize == fileSize);
					if (change != null)
					{
						BitConverter.GetBytes(change.newOffset).CopyTo(hirc, body + 20);
						BitConverter.GetBytes(change.newSize).CopyTo(hirc, body + 24);
						patched++;
					}
				}
			}
			pos = body + length;
		}
		return patched;
	}

	public byte[] ToBytes()
	{
		using MemoryStream ms = new();
		using BinaryWriter bw = new(ms);

		foreach (Section section in sections)
		{
			byte[] data = section.data;
			if (section.tag == "DIDX")
			{
				data = new byte[media.Count * 12];
				for (int i = 0; i < media.Count; i++)
				{
					BitConverter.GetBytes(media[i].id).CopyTo(data, i * 12);
					BitConverter.GetBytes(media[i].offset).CopyTo(data, i * 12 + 4);
					BitConverter.GetBytes(media[i].size).CopyTo(data, i * 12 + 8);
				}
			}
			bw.Write(Encoding.ASCII.GetBytes(section.tag));
			bw.Write(data.Length);
			bw.Write(data);
		}
		return ms.ToArray();
	}

	private static int GetPadding(int value, int multiple)
	{
		return (multiple - (value % multiple)) % multiple;
	}
}

/// <summary>Format fields from a WEM's RIFF header, used to warn about mismatched replacements.</summary>
public record WemInfo(ushort formatTag, ushort channels, uint sampleRate)
{
	public static WemInfo TryRead(byte[] wem)
	{
		if (wem == null || wem.Length < 12 || Encoding.ASCII.GetString(wem, 0, 4) != "RIFF")
			return null;

		int pos = 12;
		while (pos + 8 <= wem.Length)
		{
			string tag = Encoding.ASCII.GetString(wem, pos, 4);
			int length = BitConverter.ToInt32(wem, pos + 4);
			if (tag == "fmt " && pos + 16 <= wem.Length)
				return new WemInfo(BitConverter.ToUInt16(wem, pos + 8), BitConverter.ToUInt16(wem, pos + 10), BitConverter.ToUInt32(wem, pos + 12));
			if (length < 0)
				return null;
			pos += 8 + length + (length & 1);
		}
		return null;
	}

	public string Codec => formatTag switch
	{
		0xFFFF => "Vorbis",
		0x0002 => "ADPCM",
		0x0001 => "PCM",
		0xFFFE => "PCM",
		0x0166 => "XMA2",
		_ => $"0x{formatTag:X4}"
	};

	public override string ToString() => $"{Codec}, {channels} ch, {sampleRate} Hz";
}
