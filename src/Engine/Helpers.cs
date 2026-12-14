using System;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;
using ZstdSharp;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.InteropServices;

namespace FileChanger;

    public static class Helpers
    {

	// https://github.com/lgastako/jenkins/blob/master/lookup3.c (hashlittle2)
	public static ulong FileNameToHash(string f)
	{
		uint a, b, c;
		int length = f.Length;
		a = b = c = 0xDEADBEEF + ((uint)f.Length);

		int i = 0;
		while (length > 12)
		{
			a += f[i];
			a += ((uint)f[i + 1]) << 8;
			a += ((uint)f[i + 2]) << 16;
			a += ((uint)f[i + 3]) << 24;
			b += f[i + 4];
			b += ((uint)f[i + 5]) << 8;
			b += ((uint)f[i + 6]) << 16;
			b += ((uint)f[i + 7]) << 24;
			c += f[i + 8];
			c += ((uint)f[i + 9]) << 8;
			c += ((uint)f[i + 10]) << 16;
			c += ((uint)f[i + 11]) << 24;

			// mix
			a -= c; a ^= (c << 4) | (c >> 28); c += b;
			b -= a; b ^= (a << 6) | (a >> 26); a += c;
			c -= b; c ^= (b << 8) | (b >> 24); b += a;
			a -= c; a ^= (c << 16) | (c >> 16); c += b;
			b -= a; b ^= (a << 19) | (a >> 13); a += c;
			c -= b; c ^= (b << 4) | (b >> 28); b += a;

			length -= 12;
			i += 12;
		}

		switch (length)
		{
			case 12: c += ((uint)f[i + 11]) << 24; goto case 11;
			case 11: c += ((uint)f[i + 10]) << 16; goto case 10;
			case 10: c += ((uint)f[i + 9]) << 8; goto case 9;
			case 9: c += f[i + 8]; goto case 8;
			case 8: b += ((uint)f[i + 7]) << 24; goto case 7;
			case 7: b += ((uint)f[i + 6]) << 16; goto case 6;
			case 6: b += ((uint)f[i + 5]) << 8; goto case 5;
			case 5: b += f[i + 4]; goto case 4;
			case 4: a += ((uint)f[i + 3]) << 24; goto case 3;
			case 3: a += ((uint)f[i + 2]) << 16; goto case 2;
			case 2: a += ((uint)f[i + 1]) << 8; goto case 1;
			case 1: a += f[i]; break;
		}

		// final
		c ^= b; c -= (b << 14) | (b >> 18);
		a ^= c; a -= (c << 11) | (c >> 21);
		b ^= a; b -= (a << 25) | (a >> 7);
		c ^= b; c -= (b << 16) | (b >> 16);
		a ^= c; a -= (c << 4) | (c >> 28);
		b ^= a; b -= (a << 14) | (a >> 18);
		c ^= b; c -= (b << 24) | (b >> 8);

		// not c
		return (ulong)b << 32 | c;
	}

	// A Compressor owns a zstd compression context. Building one is expensive, so creating
	// a fresh one per file turned a few hundred replacements into minutes of allocation and
	// GC. Wrap() allocates its own destination array on every call, so one instance can be
	// reused for a whole run. They are per thread rather than shared behind a lock, because
	// the replacer compresses batches in parallel and a lock would serialise it again.
	[ThreadStatic] private static Dictionary<int, Compressor> threadCompressors;
	[ThreadStatic] private static Decompressor threadDecompressor;

	// MOD MANAGER: thread-pool threads live on after a run, so their cached zstd contexts (100+ MB
	// each at level 22) were never freed. Every context is now tracked, ReleaseCodecs frees them
	// all, and a generation number makes each thread build fresh ones on its next use.
	private static readonly System.Collections.Concurrent.ConcurrentBag<IDisposable> allCodecs = new();
	private static int codecGeneration;
	[ThreadStatic] private static int threadCodecGeneration;

	private static void CheckGeneration()
	{
		if (threadCodecGeneration == Volatile.Read(ref codecGeneration))
			return;
		threadCompressors = null;   // the old ones were disposed by ReleaseCodecs
		threadDecompressor = null;
		threadCodecGeneration = Volatile.Read(ref codecGeneration);
	}

	/// <summary>
	/// Compresses raw bytes using Zstandard.
	/// level -7 to 22 (22 is strongest compression)
	/// </summary>
	public static byte[] Compress(byte[] bytes, int level = 3)
	{
		CheckGeneration();
		threadCompressors ??= new Dictionary<int, Compressor>();

		if (!threadCompressors.TryGetValue(level, out Compressor compressor))
		{
			compressor = new Compressor(level);
			threadCompressors[level] = compressor;
			allCodecs.Add(compressor);
		}

		return compressor
				   .Wrap(bytes)    // returns Span<byte>
				   .ToArray();     // copy into byte[]
	}

	/// <summary>
	/// Decompresses raw bytes using Zstandard.
	/// </summary>
	public static byte[] Decompress(byte[] bytes)
	{
		CheckGeneration();
		if (threadDecompressor == null)
		{
			threadDecompressor = new Decompressor();
			allCodecs.Add(threadDecompressor);
		}

		return threadDecompressor
				   .Unwrap(bytes)    // returns Span<byte>
				   .ToArray();     // copy into byte[]
	}

	/// <summary>
	/// Frees every cached zstd context, on all threads. Only call it between runs (nothing may be
	/// compressing at the time).
	/// </summary>
	public static void ReleaseCodecs()
	{
		Interlocked.Increment(ref codecGeneration);
		while (allCodecs.TryTake(out IDisposable codec))
		{
			try { codec.Dispose(); } catch { }
		}
		threadCompressors = null;
		threadDecompressor = null;
	}

	/// <summary>
	/// Reads a null-terminated string from the current stream.
	/// </summary>
        public static string ReadCString(this BinaryReader reader)
        {
            List<byte> bytes = new();

            byte b;
            while ((b = reader.ReadByte()) != 0)
            {
                bytes.Add(b);
            }

            return Encoding.ASCII.GetString(CollectionsMarshal.AsSpan(bytes));
        }

	public static long ReadVarInt(this BinaryReader reader)
	{
		byte firstChar = reader.ReadByte();

		// unsure about 0xD0 to 0xFF
		if (firstChar < 0xC0)
			return firstChar;

		if (firstChar > 0xCF)
		{
			//Console.WriteLine($"first byte of varint was 0x{firstChar:X2}");
		}

		bool negative = firstChar < 0xC8;
		int byteCount = (firstChar & 0x07) + 1;

		ulong value = 0;

		for (int i = 0; i < byteCount; i++)
		{
			value = (value << 8) | reader.ReadByte();
		}

		// might have overflow issues?
		if (negative)
			return -(long)value;

		return (long)value;
	}

	private static readonly string[] SpecialExtensions = {".tiny.dds", ".lod.gr2", ".spt.gr2", ".mph.amx", ".h.fx", ".spt.collision"};

	/// <summary>
	/// Returns the extension of a game path, accounting for special extensions like .tiny.dds
	/// </summary>
	public static string GetFullExtension(string path)
	{
		string fileName = Path.GetFileName(path);

		foreach (string ext in SpecialExtensions)
		{
			if (fileName.EndsWith(ext, StringComparison.Ordinal))
				return ext;
		}

		return Path.GetExtension(fileName);
	}
	public static string HashToString(ulong hash)
	{
		uint primary = (uint)(hash & 0xFFFFFFFF);
		uint secondary = (uint)(hash >> 32);
		return $"{primary:X8}_{secondary:X8}";
	}

}
