using System;
using System.Buffers.Binary;
using System.IO;

namespace FileChanger;

/// <summary>
/// MOD MANAGER: both clients skip the largest level of a .dds file over 12 MB (the exe logs "GIGANTIC TEXTURE";
/// over 48 MB it doesn't load at all). DirectX 9 does that correctly. The DirectX 12 client makes the texture
/// smaller but still reads from the start of the file, so it shows stripes. A 4096x4096 DXT5 with all its levels
/// is 21.3 MB, a DXT1 of that size 10.7 MB. The one exception found is interface pictures in DirectX 12, which
/// load whole whatever their size; nearly all of those have a single level and are left alone here.
///
/// Leaving that level out while patching gives both clients the pixels DirectX 9 has been showing, with nothing
/// left to skip. A file over 48 MB loses as many levels as it takes to fit, and then shows up at all. The mod's
/// own file is not changed.
/// </summary>
public static class TextureLimit
{
	/// <summary>Files up to this size load whole in both clients.</summary>
	public const int MaxFileSize = 12 * 1024 * 1024;

	private const int HeaderSize = 128;
	private const uint Magic = 0x20534444;   // "DDS "
	private const uint HasLevels = 0x20000;  // without this flag both clients ignore the level count and see one level

	/// <summary>
	/// FAST SWAP asks this about every mod file at every PLAY, so only a big file with another ending is opened
	/// (a texture may be called anything: what it replaces decides what the game does with it). One that another
	/// program has locked right now counts as no texture: hardly any is, and its archive then stays in the cache.
	/// </summary>
	public static bool IsTooBig(FileInfo file)
	{
		if (file.Length <= MaxFileSize) return false;
		if (file.Extension.Equals(".dds", StringComparison.OrdinalIgnoreCase)) return true;
		try
		{
			using var reader = new BinaryReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
			return reader.ReadUInt32() == Magic;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
	}

	/// <summary>
	/// The texture without the largest level(s), so it fits the limit. Returns the same array when there is
	/// nothing to do: small enough, not a .dds, a single level (never skipped: the game loads those whole up to
	/// 48 MB), or a layout this doesn't handle (cube maps, volume textures, DX10 headers, files with data missing).
	/// Bytes after the last level count towards the limit in the game but hold no picture, so they are left out.
	/// </summary>
	public static byte[] Fit(byte[] file)
	{
		if (file.Length <= MaxFileSize || Get(file, 0) != Magic)
			return file;

		uint flags = Get(file, 8), pixelFlags = Get(file, 80), fourCC = Get(file, 84), bits = Get(file, 88);
		uint height = Get(file, 12), width = Get(file, 16), levels = Get(file, 28);
		bool cubeOrVolume = (Get(file, 112) & 0x200200) != 0;
		if ((flags & HasLevels) == 0 || levels < 2 || levels > 16 || width - 1 > 65535 || height - 1 > 65535 || cubeOrVolume)
			return file;

		int blockSize = 0;   // 0 = plain pixels
		if ((pixelFlags & 4) != 0)
		{
			blockSize = fourCC switch
			{
				0x31545844 => 8,                                  // DXT1
				0x32545844 or 0x33545844 or 0x34545844 or 0x35545844 => 16,   // DXT2 - DXT5
				_ => 0,
			};
			if (blockSize == 0) return file;
		}
		else if (bits is not (8 or 16 or 24 or 32)) return file;

		long Row(int level)
		{
			long w = Math.Max(1, width >> level);
			return blockSize > 0 ? (w + 3) / 4 * blockSize : (w * bits + 7) / 8;
		}
		long Size(int level)
		{
			long h = Math.Max(1, height >> level);
			return Row(level) * (blockSize > 0 ? (h + 3) / 4 : h);
		}

		long end = HeaderSize;   // of the last level
		for (int i = 0; i < levels; i++) end += Size(i);
		if (end > file.Length) return file;

		int skip = 0;
		long start = HeaderSize;
		while (skip < levels - 1 && HeaderSize + end - start > MaxFileSize)
			start += Size(skip++);

		byte[] fitted = new byte[HeaderSize + end - start];
		Buffer.BlockCopy(file, 0, fitted, 0, HeaderSize);
		Buffer.BlockCopy(file, (int)start, fitted, HeaderSize, (int)(end - start));
		Set(fitted, 12, Math.Max(1, height >> skip));
		Set(fitted, 16, Math.Max(1, width >> skip));
		Set(fitted, 28, levels - (uint)skip);
		if ((flags & 0x80000) != 0) Set(fitted, 20, (uint)Size(skip));       // size of the largest level
		else if ((flags & 0x8) != 0) Set(fitted, 20, (uint)Row(skip));       // or of one row of it
		return fitted;
	}

	/// <summary>"2048x2048", for the log.</summary>
	public static string Dimensions(byte[] dds) => Get(dds, 16) + "x" + Get(dds, 12);

	private static uint Get(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
	private static void Set(byte[] b, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), value);
}
