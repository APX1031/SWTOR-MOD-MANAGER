using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileChanger;

// replacewem: swaps WEMs by id, whether they are embedded in a .bnk or streamed as a loose .wem.
//
// Embedded WEMs: every bank's DIDX is indexed to find which banks hold the id. Each affected bank is
// rebuilt (see BnkFile for why other WEMs never move), HIRC sound objects in any bank that point at
// the replaced media are updated, and the rebuilt banks are handed to ReplaceFiles via hashChangeList.
//
// Streamed WEMs live at /resources/bnk2/streamed/<id>.wem. Many also have a prefetch copy of their
// first few hundred KB embedded in a bank under the same id; that copy is replaced with the start of
// the new file so the beginning of the sound matches the rest.
public partial class FileReplacer
{
	private const string GENERATED_DIR = "generated";
	private const string STREAMED_WEM_PATH = "/resources/bnk2/streamed/{0}.wem";

	private class BankLocation
	{
		public string archivePath;
		public FileEntry entry;
		public BankIndex index;

		public string Describe() => $"bank {index.bankId} ({Helpers.HashToString(entry.hash)} in {Path.GetFileName(archivePath)})";
	}

	private class WemIndex
	{
		public List<BankLocation> banks = new();
		public Dictionary<uint, List<BankLocation>> banksByWem = new();
		public Dictionary<uint, (string archivePath, FileEntry entry)> streamed = new();
	}

	private static bool IsBankArchive(string archivePath)
	{
		return Path.GetFileName(archivePath).Contains("_bnk_", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// "123456789" or "123456789.wem" -> 123456789. Used both for the target id and for a
	/// replacement that names another game WEM instead of a file.
	/// </summary>
	public static bool TryParseWemId(string token, out uint id)
	{
		id = 0;
		if (string.IsNullOrWhiteSpace(token))
			return false;
		string trimmed = token.Trim();
		if (trimmed.EndsWith(".wem", StringComparison.OrdinalIgnoreCase))
			trimmed = trimmed[..^4];
		return trimmed.All(char.IsAsciiDigit) && uint.TryParse(trimmed, out id);
	}

	public static ulong StreamedWemHash(uint id)
	{
		return Helpers.FileNameToHash(string.Format(STREAMED_WEM_PATH, id));
	}

	/// <summary>
	/// Rebuilds the sound banks / streamed files for every replacewem line and queues them in
	/// hashChangeList for ReplaceFiles. Returns the hashes it queued.
	/// </summary>
	public HashSet<ulong> ReplaceWems(Config config, ReplaceResult result = null)
	{
		ReplaceResult tally = result ?? new ReplaceResult();
		HashSet<ulong> queued = new();

		if (config.wemChangeList.Count == 0)
			return queued;

		List<string> bankArchives = config.torFiles.Where(IsBankArchive).ToList();
		if (bankArchives.Count == 0)
		{
			logger.Error("No swtor_main_bnk_*.tor archives found, WEM replacements skipped.");
			return queued;
		}

		// ids we need to locate: the targets plus any game WEMs used as replacements
		HashSet<uint> wanted = new(config.wemChangeList.Keys);
		foreach (string source in config.wemChangeList.Values)
		{
			if (!File.Exists(source) && TryParseWemId(Path.GetFileName(source), out uint gameId))
				wanted.Add(gameId);
		}

		logger.Log($"Indexing sound banks for {config.wemChangeList.Count} WEM replacement(s)...");
		WemIndex wemIndex = BuildWemIndex(bankArchives, wanted);

		// resolve every replacement to bytes before touching anything
		Dictionary<uint, byte[]> replacements = new();
		foreach (var (targetId, source) in config.wemChangeList)
		{
			config.lineNumberByWem.TryGetValue(targetId, out int lineNumber);
			string lineSuffix = lineNumber > 0 ? " (settings.txt line " + lineNumber + ")" : "";

			if (!wemIndex.streamed.ContainsKey(targetId) && !wemIndex.banksByWem.ContainsKey(targetId))
			{
				logger.Warning($"WEM {targetId} was not found in any sound bank or streamed file{lineSuffix}");
				tally.notFoundInArchives++;
				if (lineNumber > 0)
					tally.erroredLines.Add(lineNumber);
				continue;
			}

			byte[] data = ResolveWemSource(source, wemIndex, lineSuffix);
			if (data == null)
			{
				tally.missingReplacementFiles++;
				if (lineNumber > 0)
					tally.erroredLines.Add(lineNumber);
				continue;
			}
			replacements[targetId] = data;
		}

		if (replacements.Count == 0)
			return queued;

		Directory.CreateDirectory(GENERATED_DIR);

		// streamed files are replaced whole
		Dictionary<BankLocation, Dictionary<uint, byte[]>> bankEdits = new();
		foreach (var (targetId, data) in replacements)
		{
			bool isStreamed = wemIndex.streamed.TryGetValue(targetId, out var streamedFile);
			if (isStreamed)
			{
				WarnOnFormatMismatch(targetId, ReadEntry(streamedFile.archivePath, streamedFile.entry), data);
				string path = Path.Combine(GENERATED_DIR, targetId + ".wem");
				File.WriteAllBytes(path, data);
				config.hashChangeList[streamedFile.entry.hash] = path;
				queued.Add(streamedFile.entry.hash);
				logger.Log($"WEM {targetId}: streamed file {string.Format(STREAMED_WEM_PATH, targetId)}");
			}

			if (!wemIndex.banksByWem.TryGetValue(targetId, out List<BankLocation> locations))
				continue;

			foreach (BankLocation location in locations)
			{
				byte[] bankData = data;
				if (isStreamed)
				{
					// prefetch chunk: the first N bytes of the streamed file
					int prefetchSize = (int)Math.Min(location.index.media[targetId].size, (uint)data.Length);
					bankData = data[..prefetchSize];
				}
				if (!bankEdits.TryGetValue(location, out var edits))
					bankEdits[location] = edits = new();
				edits[targetId] = bankData;
			}
		}

		// rebuild the banks holding the media
		Dictionary<BankLocation, BnkFile> loaded = new();
		HashSet<BankLocation> modified = new();
		List<MediaChange> changes = new();
		Dictionary<uint, (int inPlace, int appended)> bankCounts = new();

		foreach (var (location, edits) in bankEdits)
		{
			BnkFile bank = LoadBank(location, config);
			if (bank == null)
				continue;
			loaded[location] = bank;

			foreach (var (wemId, data) in edits)
			{
				if (bank.FindMedia(wemId) == null)
				{
					logger.Warning($"WEM {wemId} is not in your replacement of {location.Describe()}, skipped.");
					continue;
				}
				if (!wemIndex.streamed.ContainsKey(wemId))
					WarnOnFormatMismatch(wemId, bank.GetMedia(wemId), data);

				MediaChange change = bank.ReplaceMedia(wemId, data);
				changes.Add(change);
				modified.Add(location);

				bool inPlace = change.oldOffset == change.newOffset;
				bankCounts.TryGetValue(wemId, out var counts);
				bankCounts[wemId] = inPlace ? (counts.inPlace + 1, counts.appended) : (counts.inPlace, counts.appended + 1);
				logger.Debug($"WEM {wemId}: {location.Describe()}, {(inPlace ? "in its original slot" : "appended to the bank")}");
			}
		}

		// common sounds are copied into many banks (every location bank, for example), all get replaced
		foreach (var (wemId, (inPlace, appended)) in bankCounts)
		{
			string kind = wemIndex.streamed.ContainsKey(wemId) ? "prefetch chunk" : "copy";
			logger.Log($"WEM {wemId}: replaced {inPlace + appended} {kind}(s) in sound banks ({inPlace} in place, {appended} appended)");
		}

		// point HIRC objects (in any bank) at the moved media
		Dictionary<(uint, uint), List<MediaChange>> moved = changes
			.Where(c => c.Moved)
			.GroupBy(c => (c.bankId, c.wemId))
			.ToDictionary(g => g.Key, g => g.ToList());

		int hircPatched = 0;
		if (moved.Count > 0)
		{
			foreach (BankLocation location in wemIndex.banks.Where(b => b.index.hasHirc))
			{
				if (!loaded.TryGetValue(location, out BnkFile bank))
				{
					bank = LoadBank(location, config);
					if (bank == null)
						continue;
				}

				int patched = bank.PatchHircReferences(moved);
				if (patched == 0)
					continue;

				loaded[location] = bank;
				modified.Add(location);
				logger.Debug($"Updated {patched} sound reference(s) in {location.Describe()}");
				hircPatched += patched;
			}
		}

		foreach (BankLocation location in modified)
		{
			string path = Path.Combine(GENERATED_DIR, Helpers.HashToString(location.entry.hash) + ".bnk");
			File.WriteAllBytes(path, loaded[location].ToBytes());
			config.hashChangeList[location.entry.hash] = path;
			queued.Add(location.entry.hash);
		}

		tally.soundsApplied += replacements.Count;

		if (hircPatched > 0)
			logger.Log($"Updated {hircPatched} sound reference(s) pointing at moved WEMs.");
		logger.Log($"Prepared {replacements.Count} WEM replacement(s), {modified.Count} bank(s) rebuilt.");
		return queued;
	}

	/// <summary>Extracts a WEM by id, from its streamed file if it has one, otherwise from the first bank holding it.</summary>
	public byte[] ExtractWem(Config config, uint id)
	{
		WemIndex wemIndex = BuildWemIndex(config.torFiles.Where(IsBankArchive).ToList(), new HashSet<uint> { id });
		return ReadGameWem(id, wemIndex);
	}

	private WemIndex BuildWemIndex(List<string> bankArchives, HashSet<uint> wanted)
	{
		WemIndex wemIndex = new();
		HashSet<ulong> seenHashes = new();

		Dictionary<ulong, uint> streamedHashes = wanted.ToDictionary(StreamedWemHash, id => id);

		foreach (string archivePath in bankArchives)
		{
			// the first entry for a hash is the original; later duplicates come from earlier patching
			List<FileEntry> entries = FindMatchesInArchive(archivePath, null, out _);

			using FileStream archive = new(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

			foreach (FileEntry entry in entries)
			{
				if (!seenHashes.Add(entry.hash))
					continue;

				if (streamedHashes.TryGetValue(entry.hash, out uint streamedId))
				{
					wemIndex.streamed[streamedId] = (archivePath, entry);
					continue;
				}

				BankIndex index;
				try
				{
					if (entry.compressionType == 1)
					{
						byte[] data = ReadEntry(archive, entry);
						using MemoryStream ms = new(data);
						index = BnkFile.ReadIndex(ms, 0, data.Length);
					}
					else
					{
						index = BnkFile.ReadIndex(archive, (long)(entry.offset + entry.metaDataSize), entry.storedSize);
					}
				}
				catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException)
				{
					logger.Debug($"Could not read {Helpers.HashToString(entry.hash)} in {Path.GetFileName(archivePath)}: {exception.Message}");
					continue;
				}

				if (index == null)
					continue;

				BankLocation location = new() { archivePath = archivePath, entry = entry, index = index };
				bool relevant = index.hasHirc;

				foreach (uint id in wanted)
				{
					if (!index.media.ContainsKey(id))
						continue;
					if (!wemIndex.banksByWem.TryGetValue(id, out List<BankLocation> list))
						wemIndex.banksByWem[id] = list = new();
					list.Add(location);
					relevant = true;
				}

				if (index.version != BnkFile.SUPPORTED_VERSION && relevant)
					logger.Warning($"{location.Describe()} is bank version {index.version}, only {BnkFile.SUPPORTED_VERSION} has been tested.");

				if (relevant)
					wemIndex.banks.Add(location);
			}
		}
		return wemIndex;
	}

	private byte[] ResolveWemSource(string source, WemIndex wemIndex, string lineSuffix = "")
	{
		if (File.Exists(source))
			return File.ReadAllBytes(source);

		if (TryParseWemId(Path.GetFileName(source), out uint gameId))
		{
			byte[] data = ReadGameWem(gameId, wemIndex);
			if (data == null)
				logger.Warning($"Replacement WEM {gameId} was not found in the game{lineSuffix}");
			return data;
		}

		logger.Warning("File " + source + " could not be found" + lineSuffix);
		return null;
	}

	private byte[] ReadGameWem(uint id, WemIndex wemIndex)
	{
		// the streamed file is the full sound; a bank copy of a streamed id is only its prefetch chunk
		if (wemIndex.streamed.TryGetValue(id, out var streamedFile))
			return ReadEntry(streamedFile.archivePath, streamedFile.entry);

		if (!wemIndex.banksByWem.TryGetValue(id, out List<BankLocation> locations))
			return null;

		BankLocation location = locations[0];
		var (offset, size) = location.index.media[id];

		if (location.entry.compressionType == 1)
			return BnkFile.Parse(ReadEntry(location.archivePath, location.entry)).GetMedia(id);

		using FileStream archive = new(location.archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		archive.Position = (long)(location.entry.offset + location.entry.metaDataSize) + location.index.dataStart + offset;
		byte[] wem = new byte[size];
		archive.ReadExactly(wem);
		return wem;
	}

	/// <summary>
	/// Loads a bank to edit. If settings.txt already replaces the whole bank, the WEM changes are
	/// applied on top of that file instead of the game's copy.
	/// </summary>
	private BnkFile LoadBank(BankLocation location, Config config)
	{
		string userFile = null;
		if (config.hashChangeList.TryGetValue(location.entry.hash, out string hashFile))
			userFile = hashFile;
		foreach (var (gamePath, replacementFile) in config.changeList)
		{
			if (Helpers.FileNameToHash(gamePath) == location.entry.hash)
				userFile = replacementFile;
		}

		byte[] data;
		if (userFile != null && File.Exists(userFile))
		{
			logger.Log($"Applying WEM changes on top of {userFile}");
			data = File.ReadAllBytes(userFile);
		}
		else
		{
			data = ReadEntry(location.archivePath, location.entry);
		}

		try
		{
			return BnkFile.Parse(data);
		}
		catch (InvalidDataException exception)
		{
			logger.Error($"Could not read {location.Describe()}: {exception.Message}");
			return null;
		}
	}

	private void WarnOnFormatMismatch(uint wemId, byte[] original, byte[] replacement)
	{
		WemInfo before = WemInfo.TryRead(original);
		WemInfo after = WemInfo.TryRead(replacement);

		if (after == null)
		{
			logger.Warning($"Replacement for WEM {wemId} is not a RIFF/WEM file, the game will likely not play it.");
			return;
		}
		if (before != null && before.formatTag != after.formatTag)
			logger.Warning($"WEM {wemId}: original is {before}, replacement is {after}. Different codecs may not play.");
	}

	private static byte[] ReadEntry(string archivePath, FileEntry entry)
	{
		using FileStream archive = new(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		return ReadEntry(archive, entry);
	}

	private static byte[] ReadEntry(FileStream archive, FileEntry entry)
	{
		archive.Position = (long)(entry.offset + entry.metaDataSize);
		byte[] data = new byte[entry.storedSize];
		archive.ReadExactly(data);
		return entry.compressionType == 1 ? Helpers.Decompress(data) : data;
	}
}
