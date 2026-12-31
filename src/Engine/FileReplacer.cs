using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading.Tasks;

namespace FileChanger;

public partial class FileReplacer
{
	private readonly int BUCKET_LIMIT = 996;

	// Compression level is fixed at 1, the fastest Zstandard offers. Higher levels save a
	// little archive space at a steep cost in patch time, and are no longer configurable.
	public const int DEFAULT_COMPRESSION_LEVEL = 1;

	private int compressionLevel = DEFAULT_COMPRESSION_LEVEL;
	private static readonly string[] DependentExtensions = { ".jba", ".mat", ".tex", ".tiny.dds" };
	private readonly ILogger logger;

	/// <summary>
	/// Optional progress sink. Reported from whatever thread the replace runs on,
	/// so the GUI hands in a Progress&lt;T&gt; created on the UI thread.
	/// </summary>
	public IProgress<ReplaceProgress> progress { get; set; }

	public FileReplacer(ILogger logger = null)
	{
		this.logger = logger ?? new ConsoleLogger();
	}

	private void Report(int current, int total)
	{
		progress?.Report(new ReplaceProgress { current = current, total = total });
	}

	private static string FormatSize(long bytes)
	{
		if (bytes >= 1073741824L)
			return (bytes / 1073741824.0).ToString("F2") + " GB";
		if (bytes >= 1048576L)
			return (bytes / 1048576.0).ToString("F1") + " MB";
		return (bytes / 1024.0).ToString("F0") + " KB";
	}

	private struct FileEntry
	{
		public long tableOffset; // offset of file table entry
		public ulong offset;
		public uint metaDataSize;
		public uint storedSize; // size as stored in archive
		public uint uncomprSize; // equal to stored size for uncompressed files
		public ulong hash;
		public uint metaDataChecksum;
		public ushort compressionType;
	}

	// tracks where/how to append new file table entries as ApplyReplacements runs,
	// so it can chain in a fresh table when the current one's spare capacity runs out
	// and correct the archive's real file count once appends have happened
	private class AppendState
	{
		public long appendPos;
		public long nextTableOffsetFieldPos;
		public int remainingSlots;
		public int newEntriesAppended;
		public long numOfFilesFieldPos;
		public uint originalNumOfFiles;
		public readonly HashSet<ulong> added = new(); // MOD MANAGER: names that got a new entry in this patch
	}

	private const int NewTableCapacity = 64;

	private struct NodeEntry
	{
		public uint entryLength;
		public byte[] betweenLengthName;
		public string name;

		public long entryStart;
		public ushort dataOffset;
		public long absDataOffset;
		public int dataSize;
		public int isCompressed;

		public byte[] header;
		public byte[] nodeData;

		//public int paddingLength;
		//public ulong[] glommedClasses; // may be empty
	}

	// could use a generic here
	private static long GetPadding(long value, long multiple = 8)
	{
		return (multiple - (value % multiple)) % multiple;
	}
	private static int GetPadding(int value, int multiple = 8)
	{
		return (multiple - (value % multiple)) % multiple;
	}

	HashSet<string> there;   // MOD MANAGER: the archives that the run has begun with

	public ReplaceResult Replace(Config config)
	{
		ReplaceResult result = new();
		Stopwatch stopwatch = Stopwatch.StartNew();

		logger.Log("=== Starting patch run ===");
		logger.Log("Archives to search : " + config.torFiles.Count);
		logger.Log("File replacements  : " + config.changeList.Count);
		logger.Log("Hash replacements  : " + config.hashChangeList.Count);
		logger.Log("Node replacements  : " + config.nodeChangeList.Count);
		logger.Log("WEM replacements   : " + config.wemChangeList.Count);
		logger.Log("Create backups     : " + (config.createBackup ? "yes" : "no"));
		logger.Log("Compression level  : " + DEFAULT_COMPRESSION_LEVEL);

		there = config.torFiles.Where(File.Exists).ToHashSet();
		ReplaceNodes(config, result);
		HashSet<ulong> soundBankHashes = ReplaceWems(config, result);
		ReplaceFiles(config, result);

		// rebuilt sound banks/streamed files are an implementation detail of replacewem: a
		// common sound can live in 60+ banks, so count the replacewem lines instead of them
		int soundFilesWritten = soundBankHashes.Count(result.appliedHashes.Contains);
		result.modsApplied += result.soundsApplied - soundFilesWritten;
		result.otherApplied -= soundFilesWritten;
		if (soundFilesWritten == 0)
			result.soundsApplied = 0;

		stopwatch.Stop();
		result.seconds = stopwatch.Elapsed.TotalSeconds;

		logger.Log("=== Patch run finished in " + result.seconds.ToString("F1") + "s ===");
		logger.Log("Mods applied : " + result.modsApplied
			+ (result.nodesApplied > 0 ? " (plus " + result.nodesApplied + " node(s))" : "")
			+ (result.soundsApplied > 0 ? " (including " + result.soundsApplied + " sound(s))" : ""));
		if (result.texturesFitted > 0)
			logger.Log("Textures over 12 MB : " + result.texturesFitted + ", written smaller so they fit (the game never shows one that big at full size, and DirectX 12 would draw stripes)");

		if (result.totalErrors == 0)
		{
			logger.Log("With errors  : 0");
		}
		else
		{
			logger.Warning("With errors  : " + result.totalErrors
				+ "  [" + result.notFoundInArchives + " not in archives, "
				+ result.missingReplacementFiles + " replacement file missing, "
				+ result.failed + " failed]");
		}

		return result;
	}

	private HashSet<ulong> HashBuckets()
	{
		HashSet<ulong> bucketHashes = new();
		// this was faster to do when the program starts, but it's fast anyway and saves passing the bucket list in config
		for (int i = 0; i <= BUCKET_LIMIT; i++)
		{
			ulong hash = Helpers.FileNameToHash("/resources/systemgenerated/buckets/" + i.ToString() + ".bkt");
			bucketHashes.Add(hash);
		}
		return bucketHashes;
	}

	public void ReplaceNodes(Config config, ReplaceResult result = null)
	{
		ReplaceResult tally = result ?? new ReplaceResult();

		if (config.nodeChangeList.Count == 0)
		{
			logger.Log("No node replacements listed - skipping the bucket scan.");
			return;
		}

		logger.Log("Scanning bucket files for " + config.nodeChangeList.Count + " node replacement(s)...");
		Report(0, 1);

		HashSet<ulong> bucketHashes = HashBuckets();
		List<FileEntry> buckets = new();
		string mainGlobalPath = "";

		foreach (var archivePath in config.torFiles)
		{
			if (!archivePath.Contains("main_global_1.tor"))
			{
				continue;
			}

			mainGlobalPath = archivePath;
			buckets = FindMatchesInArchive(archivePath, bucketHashes, out _);
			break;
		}

		if (buckets.Count == 0)
		{
			logger.Error("Could not find any bkt files.");
			return;
		}

		logger.Log("  Found " + buckets.Count + " bucket file(s) in " + Path.GetFileName(mainGlobalPath) + ".");
		int patchedBuckets = 0;
		int patchedNodes = 0;

		using FileStream output = new(mainGlobalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using BinaryReader br = new(output);

		foreach (FileEntry entry in buckets)
		{
			br.BaseStream.Position = (long)(entry.offset + entry.metaDataSize);
			byte[] bucket = br.ReadBytes((int)entry.storedSize);

			if (entry.compressionType == 1)
			{
				try { bucket = Helpers.Decompress(bucket); }
				catch (ZstdSharp.ZstdException ex)
				{
					throw new InvalidDataException(Path.GetFileName(mainGlobalPath) + " is broken: bucket " + Helpers.HashToString(entry.hash)
						+ " does not hold the data its file table says (" + ex.Message + "). This usually means a launcher update was applied over modded archives."
						+ " Close the launcher and run TOOLS > CHECK GAME ARCHIVES.", ex);
				}
			}

			HashSet<string> targets = new(config.nodeChangeList.Keys);
			List<NodeEntry> matches = FindNodeMatchesInBucket(bucket, targets);

			if (matches.Count == 0)
				continue;

			byte[] newBucket = ApplyNodeReplacements(bucket, matches, config.nodeChangeList, out bool modified);
			if (!modified)
				continue;

			// todo don't do this since it's tied to gui config, make an in-memory replace option instead
			string fullPath = Path.Combine("files", entry.hash.ToString() + ".txt");
			File.WriteAllBytes(fullPath, newBucket);

			// a stale duplicate table entry from an older, already-on-disk relocation (before the
			// old-slot-zeroing fix in WriteEntry existed) can make the same bucket hash show up
			// twice in `buckets` above - overwrite rather than Add so that doesn't throw here.
			config.hashChangeList[entry.hash] = fullPath;

			// this bucket needs to stay small enough to patch back into its original archive
			// slot in place - ReplaceFiles' fast default compression level tends to grow it past
			// that slot instead, which relocates it to the end of the archive and silently
			// breaks any consumer that resolves the bucket some way other than a live file-table
			// lookup (see the abl.jedi_knight.slash.node per-icon-node investigation).
			config.highCompressionHashes.Add(entry.hash);

			patchedBuckets++;
			patchedNodes += matches.Count;
			tally.nodesApplied += matches.Count;
			logger.Log("  Patched bucket " + Helpers.HashToString(entry.hash) + " (" + matches.Count + " node(s))");
		}

		logger.Log("Node pass done - " + patchedNodes + " node(s) across " + patchedBuckets + " bucket file(s).");
		Report(1, 1);
		return;
	}

	public byte[] ExtractNode(Config config, string nodePath)
	{
		// todo a lot of this method is duplicated with ReplaceNodes
		HashSet<ulong> bucketHashes = HashBuckets();
		List<FileEntry> buckets = new();
		var target = new HashSet<string> { nodePath };
		string mainGlobalPath = "";

		foreach (var archivePath in config.torFiles)
		{
			if (!archivePath.Contains("main_global_1.tor"))
			{
				continue;
			}

			mainGlobalPath = archivePath;
			buckets = FindMatchesInArchive(archivePath, bucketHashes, out _);
			break;
		}

		if (buckets.Count == 0)
		{
			logger.Error("Could not find any bkt files.");
			return null;
		}

		using FileStream output = new(mainGlobalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using BinaryReader br = new(output);

		foreach (FileEntry entry in buckets)
		{
			br.BaseStream.Position = (long)(entry.offset + entry.metaDataSize);
			byte[] bucket = br.ReadBytes((int)entry.storedSize);

			if (entry.compressionType == 1)
				bucket = Helpers.Decompress(bucket);

			List<NodeEntry> matches = FindNodeMatchesInBucket(bucket, target);

			if (matches.Count == 0)
				continue;

			NodeEntry nodeEntry = matches[0];

			/*
			 * byte[] node = new byte[nodeEntry.dataSize];
			Array.Copy(bucket, nodeEntry.dataOffset, node, 0, nodeEntry.dataSize);

			if (nodeEntry.isCompressed == 1)
				node = Helpers.Decompress(node);
			*/

			return nodeEntry.nodeData;
		}

		return null;
	}

	// assuming matches is sorted by where they appear in bucket
	private byte[] ApplyNodeReplacements(byte[] bucket, List<NodeEntry> matches, Dictionary<string, string> nodeChangeList, out bool modified)
	{
		/*
		using var ms = new MemoryStream(bucket);
		using var bw = new BinaryWriter(ms);
		*/
		modified = false;

		long accumOffset = 0;
		using MemoryStream output = new(bucket.Length);
		long pos = 0;

		foreach (NodeEntry origNode in matches)
		{
			string replacementNode = nodeChangeList[origNode.name];
			if (!File.Exists(replacementNode))
			{
				logger.Warning("File " + replacementNode + " could not be found.");
				continue;
			}

			byte[] strippedNodeData = File.ReadAllBytes(replacementNode);
			if (strippedNodeData[0] == 0)
			{
				logger.Warning("replacement node " + replacementNode + " starts with 0, this will likely cause an error");
			}

			byte[] nodeData = new byte[origNode.header.Length + strippedNodeData.Length];
			origNode.header.CopyTo(nodeData, 0);
			strippedNodeData.CopyTo(nodeData, origNode.header.Length);

			if (origNode.isCompressed == 1)
				nodeData = Helpers.Compress(nodeData, 22);

			long adjustedEntryStart = origNode.entryStart + accumOffset;

			// copy unchanged bytes since last replacement
			output.Write(bucket, (int)pos, (int)(origNode.entryStart - pos));

			int origPadding = GetPadding((int)origNode.entryLength);
			int origPaddedLength = (int)origNode.entryLength + origPadding;

			int newLength = 50 + origNode.name.Length + 2 + nodeData.Length; // header + name + 2 null terminators + data
			int padding = GetPadding(newLength);
			byte[] replacementEntry = new byte[newLength + padding];

			using var nms = new MemoryStream(replacementEntry);
			using var nbw = new BinaryWriter(nms);

			nbw.Write(newLength);
			nbw.Write(origNode.betweenLengthName[..36]);
			nbw.Write(strippedNodeData.Length);
			nbw.Write(origNode.betweenLengthName[40..]);
			nbw.Write(Encoding.ASCII.GetBytes(origNode.name));
			nbw.Write((short)0);
			nbw.Write(nodeData);

			output.Write(replacementEntry);
			pos = origNode.entryStart + origPaddedLength;
			accumOffset += (newLength + padding) - origPaddedLength;

			modified = true;
		}

		output.Write(bucket, (int)pos, bucket.Length - (int)pos);

		byte[] result = output.ToArray();

		if (accumOffset != 0)
		{
			uint oldSectionLength = BitConverter.ToUInt32(bucket, 24);
			uint newSectionLength = (uint)(oldSectionLength + accumOffset);
			BitConverter.GetBytes(newSectionLength).CopyTo(result, 24);
		}

		return result;
	}

	/*
	// previously was trying to fit node in original position, but not worth the trouble
	private byte[] CompressNodeToFit(byte[] nodeData, int targetSize)
	{
		byte[] comprNode = Helpers.Compress(nodeData, 22);

		if (comprNode.Length + 8 <= targetSize)
		{
			logger.Debug("replace node in place and add skippable frame");
			int skippableFrameLength = targetSize - comprNode.Length - 8;
			byte[] appended = new byte[targetSize];
			comprNode.CopyTo(appended, 0);
			BitConverter.GetBytes(0x184D2A50).CopyTo(appended, comprNode.Length); // skippable frame magic bytes
			BitConverter.GetBytes(skippableFrameLength).CopyTo(appended, comprNode.Length + 4);
			return appended;
		}
		
		if (comprNode.Length < targetSize)
		{
			for (int i = 21; i >= -7; i--)
			{
				byte[] trial = Helpers.Compress(nodeData, i);
				if (trial.Length == targetSize)
				{
					return trial;
				}
			}
		}
		logger.Debug("orig len: " + targetSize + ", new len: " + comprNode.Length);
		return comprNode;
	}
	*/

	// todo this function got too big, shouldn't necessarily decompress/resolve glommed
	private List<NodeEntry> FindNodeMatchesInBucket(byte[] bucket, HashSet<string> targets)
	{
		List<NodeEntry> matches = new();
		using var ms = new MemoryStream(bucket);
		using var br = new BinaryReader(ms);

		if (br.ReadUInt32() != 0x4B554250)
		{
			logger.Warning("not a valid bkt file");
			return matches;
		}

		br.BaseStream.Position += 4;
		uint dblbLength = br.ReadUInt32();
		br.BaseStream.Position += dblbLength; // skip first empty DBLB
		dblbLength = br.ReadUInt32();
		long dblbStartOffset = br.BaseStream.Position;

		if (dblbStartOffset != 28)
		{
			logger.Warning("expected dblbStartOffset of 28, instead: " + dblbStartOffset);
		}

		br.BaseStream.Position += 4; // DBLB header

		if (br.ReadUInt32() == 1)
		{
			logger.Warning("dblb version 1 not supported");
			return matches;
		}

		while (br.BaseStream.Position + 4 < dblbStartOffset + dblbLength)
		{
			long entryStart = br.BaseStream.Position;
			uint entryLength = br.ReadUInt32();
			byte[] betweenLengthName = br.ReadBytes(46); // skip to node name
			string name = br.ReadCString();
			//logger.Log(node);

			if (targets.Contains(name))
			{
				logger.Debug("found " + name);
				br.BaseStream.Position = entryStart + 16;
				ushort bitset = br.ReadUInt16();
				int isCompressed = bitset & 1;
				ushort dataOffset = br.ReadUInt16();
				br.BaseStream.Position += 16;
				ushort numGlommed = br.ReadUInt16();
				ushort glommedOffset = br.ReadUInt16();

				int paddingLength = glommedOffset - dataOffset;
				int dataSize = (int)entryLength - dataOffset;
				long absDataOffset = entryStart + dataOffset;

				br.BaseStream.Position = absDataOffset;
				byte[] nodeData = br.ReadBytes(dataSize);

				if (isCompressed == 1)
				{
					nodeData = Helpers.Decompress(nodeData);
				}

				using var nms = new MemoryStream(nodeData);
				using var nbr = new BinaryReader(nms);

				byte[] header = nbr.ReadBytes(paddingLength + numGlommed * 8);

				/*
				nbr.BaseStream.Position += paddingLength;
				ulong[] glommedClasses = new ulong[numGlommed];
				
				for (int i = 0; i < numGlommed; i++)
				{
					glommedClasses[i] = nbr.ReadUInt64();
				}
				*/

				byte[] strippedNodeData = nbr.ReadBytes((int)(nms.Length - nms.Position));

				NodeEntry node = new()
				{
					entryLength = entryLength,
					betweenLengthName = betweenLengthName,
					name = name,
					entryStart = entryStart,
					dataOffset = dataOffset,
					absDataOffset = absDataOffset,
					dataSize = dataSize,
					isCompressed = isCompressed,
					header = header,
					nodeData = strippedNodeData

					/*
					paddingLength = paddingLength,
					glommedClasses = glommedClasses,
					*/
				};

				matches.Add(node);

				targets.Remove(name);

				if (targets.Count == 0)
				{
					break;
				}
			}
			long next = entryStart + entryLength;
			next += GetPadding(next - dblbStartOffset);
			br.BaseStream.Position = next;
		}
		return matches;
	}

	// todo have an option to pass the location of a file in the archive if it's known, for faster bucket file replacement
	public void ReplaceFiles(Config config, ReplaceResult result = null)
	{
		ReplaceResult tally = result ?? new ReplaceResult();
		config.leftOut = tally.leftOut;

		// todo I don't like having 2 dictionaries and passing both to ApplyReplacements
		Dictionary<ulong, string> replacementsByHash = new();
		Dictionary<ulong, string> namesByHash = new();
		Dictionary<ulong, int> lineByHash = new();

		foreach (var (gamePath, replacementFile) in config.changeList)
		{
			ulong hash = Helpers.FileNameToHash(gamePath);
			replacementsByHash[hash] = replacementFile;
			namesByHash[hash] = gamePath;
			if (config.lineNumberByGamePath.TryGetValue(gamePath, out int lineNumber))
				lineByHash[hash] = lineNumber;
		}

		foreach (var (hash, replacementFile) in config.hashChangeList)
		{
			replacementsByHash[hash] = replacementFile;
			namesByHash[hash] = Helpers.HashToString(hash);
			if (config.lineNumberByHash.TryGetValue(hash, out int lineNumber))
				lineByHash[hash] = lineNumber;
		}

		if (replacementsByHash.Count == 0)
		{
			logger.Error("Nothing to replace!");
			return;
		}

		int archiveCount = config.torFiles.Count;
		int archiveIndex = 0;

		// Progress is tracked per-file (not per-archive) so the bar moves continuously while
		// ApplyReplacements works through a chunk, instead of jumping only once an entire
		// archive - which can hold hundreds of files and take many seconds - finishes. Reporting
		// itself is throttled to a fixed rate rather than firing on every single file: at 18000+
		// mods, one UI-thread post plus one full owner-drawn repaint per file was enough
		// marshalling/GDI+ overhead on its own to visibly flicker and measurably slow the run
		// down. Capping it at ~20/s keeps the bar visibly live without either cost.
		int totalRequested = replacementsByHash.Count;
		int completedCount = 0;
		Stopwatch reportThrottle = Stopwatch.StartNew();
		const int reportIntervalMs = 50;
		void OnFileWritten()
		{
			completedCount++;
			if (completedCount == totalRequested || reportThrottle.ElapsedMilliseconds >= reportIntervalMs)
			{
				reportThrottle.Restart();
				Report(completedCount, totalRequested);
			}
		}

		logger.Log("Searching " + archiveCount + " archive(s) for " + totalRequested + " file(s)...");
		Report(0, totalRequested);
		DeleteUnfinishedBackups();

		foreach (var archivePath in config.torFiles)
		{
			archiveIndex++;
			string archiveName = Path.GetFileName(archivePath);
			string prefix = "[" + archiveIndex + "/" + archiveCount + "] ";

			if (!File.Exists(archivePath))
			{
				// MOD MANAGER: a launcher is writing it again. Going on without it would leave its mods out, in the cache too
				if (there?.Contains(archivePath) == true) throw new ModManager.SwapManager.ArchiveChanged(archivePath);
				logger.Warning(prefix + archiveName + " does not exist - skipping.");
				continue;
			}

			logger.Log(prefix + "Scanning " + archiveName + " (" + FormatSize(new FileInfo(archivePath).Length) + ")...");

			long[] asRead = ModManager.SwapManager.Stamp(archivePath);
			Stopwatch scanTimer = Stopwatch.StartNew();
			List<FileEntry> matches = FindMatchesInArchive(archivePath, replacementsByHash.Keys, out AppendState appendState);
			scanTimer.Stop();

			if (matches.Count == 0)
			{
				logger.Log("    no matches (scanned in " + scanTimer.ElapsedMilliseconds + " ms)");
				continue;
			}

			logger.Log("    found " + matches.Count + " file(s) to replace (scanned in " + scanTimer.ElapsedMilliseconds + " ms)");

			if (config.createBackup)
			{
				Directory.CreateDirectory("backup");
				string backupPath = Path.Combine("backup", archiveName);
				bool stale = File.Exists(backupPath) && config.backupIsStale != null && config.backupIsStale(archivePath, Path.GetFullPath(backupPath));
				if (stale) logger.Log("    backup is from an older game version - replacing it with the current clean archive");
				// MOD MANAGER: such a "backup" would put the mods back for good
				if ((!File.Exists(backupPath) || stale) && config.holdsMods?.Invoke(archivePath) == true)
					logger.Warning("    no backup of " + archiveName + ": it still holds the mods of an earlier patch");
				else if (!File.Exists(backupPath) || stale)
				{
					logger.Log("    backing up " + archiveName + " (" + FormatSize(new FileInfo(archivePath).Length) + ") - this can take a while...");
					Stopwatch backupTimer = Stopwatch.StartNew();
					// MOD MANAGER: under another name until it is complete. A copy that was cut off counted as "backup already exists".
					SafeFile.Copy(archivePath, backupPath, backupPath + UNFINISHED_BACKUP, copied: () => StillAsRead(archivePath, asRead));
					backupTimer.Stop();
					logger.Log("    backup written in " + backupTimer.Elapsed.TotalSeconds.ToString("F1") + "s");
				}
				else
				{
					logger.Log("    backup already exists - keeping the original one");
				}
			}

			// MOD MANAGER: never start writing an archive the game may already be reading
			stopCheck = config.stopCheck;
			string stopReason = stopCheck?.Invoke();
			if (stopReason != null) throw new IOException(stopReason + " Stopped before " + archiveName + "; nothing was half-written.");

			// MOD MANAGER: lets swap mode keep a clean copy of the archive before its first write
			config.beforeArchiveWrite?.Invoke(archivePath);
			if (SafeFile.Writable(archivePath)) logger.Warning("    " + archiveName + " was read-only - switched off, it has to be patched");
			config.archiveHashes[archivePath] = matches.ConvertAll(m => m.hash);

			logger.Log("    writing replacements...");
			Stopwatch writeTimer = Stopwatch.StartNew();
			ApplyReplacements(archivePath, matches, replacementsByHash, namesByHash, lineByHash, tally, config.highCompressionHashes, appendState, OnFileWritten, config.modifiedArchives, asRead, canTakeBack: config.beforeArchiveWrite != null);
			// MOD MANAGER: at the end of the run a launcher can have repaired it already
			if (ModManager.SwapManager.Stamp(archivePath) is long[] left) config.writtenAs[archivePath] = new[] { left[0], left[1], asRead[0] };
			writeTimer.Stop();
			logger.Log("    wrote " + matches.Count + " file(s) in " + writeTimer.Elapsed.TotalSeconds.ToString("F1") + "s");

			foreach (var match in matches)
			{
				replacementsByHash.Remove(match.hash);
			}

			if (replacementsByHash.Count == 0)
			{
				logger.Log("All replacements done.");
				Report(totalRequested, totalRequested);
				return;
			}


			logger.Log("    " + replacementsByHash.Count + " file(s) still to find");
		}

		Report(totalRequested, totalRequested);

		foreach (var hash in replacementsByHash.Keys)
		{
			tally.notFoundInArchives++;
			string lineSuffix = lineByHash.TryGetValue(hash, out int lineNumber)
				? " (settings.txt line " + lineNumber + ")"
				: "";
			if (lineNumber > 0)
				tally.erroredLines.Add(lineNumber);
			logger.Warning("File " + namesByHash[hash] + " was not found in game archives" + lineSuffix);
		}
	}

	internal const string UNFINISHED_BACKUP = ".tmp";

	// MOD MANAGER: left behind when the mod manager was closed or the power went out during the copy
	private static void DeleteUnfinishedBackups()
	{
		try
		{
			if (!Directory.Exists("backup")) return;
			foreach (string file in Directory.GetFiles("backup", "*.tor" + UNFINISHED_BACKUP))
				try { SafeFile.Delete(file, tries: 1); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the folder can't be read: only a new backup needs it, and says so
	}

	public byte[] ExtractFile(Config config, string gamePath)
	{
		ulong hash = Helpers.FileNameToHash(gamePath);
		var target = new HashSet<ulong> { hash };

		foreach (var archivePath in config.torFiles)
		{
			List<FileEntry> matches = FindMatchesInArchive(archivePath, target, out _);

			if (matches.Count == 0)
				continue;

			FileEntry fileEntry = matches[0];

			using FileStream archive = new(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			using BinaryReader br = new(archive);

			br.BaseStream.Position = (long)(fileEntry.offset + fileEntry.metaDataSize);
			byte[] file = br.ReadBytes((int)fileEntry.storedSize);

			if (fileEntry.compressionType == 1)
				file = Helpers.Decompress(file);

			return file;
		}

		return null;  // File not found
	}

	// targets == null returns every entry
	// populates appendState with where/how new file table entries can be appended:
	// appendPos is the position after the last real file table entry, remainingSlots is how
	// much spare capacity is left in that table before a new one must be chained in, and
	// nextTableOffsetFieldPos/numOfFilesFieldPos are the header fields that need patching
	// once entries actually get appended
	/// <summary>
	/// MOD MANAGER: read-only. Which archive holds each hash (file tables only), first archive in
	/// list order wins - the same archive ReplaceFiles would write it to.
	/// </summary>
	public Dictionary<ulong, string> LocateHashes(IEnumerable<string> archives, ICollection<ulong> hashes)
	{
		Dictionary<ulong, string> found = new();
		HashSet<ulong> left = new(hashes);
		foreach (string archivePath in archives)
		{
			if (left.Count == 0)
				break;
			if (!File.Exists(archivePath))
				continue;
			foreach (FileEntry entry in FindMatchesInArchive(archivePath, left, out _))
				found.TryAdd(entry.hash, archivePath);
			left.ExceptWith(found.Keys);
		}
		return found;
	}

	private List<FileEntry> FindMatchesInArchive(string archivePath, ICollection<ulong> targets, out AppendState appendState)
	{
		List<FileEntry> matches = new();
		appendState = new AppendState();

		using FileStream archive = new(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using BinaryReader br = new(archive);

		if (br.ReadUInt32() != 0x0050594D)
		{
			logger.Warning(archivePath + " is not a valid .tor archive!");
			return matches;
		}
		//logger.Log("Reading " +  archivePath);
		if (br.ReadUInt32() != 6)
		{
			logger.Warning("Only version 6 is supported; " + archivePath + " cannot be read!");
			return matches;
		}

		br.BaseStream.Position += 4; // byte order mark
		ulong ftOffset = br.ReadUInt64();
		br.BaseStream.Position += 4; // ftCapacity (header, unused)
		long numOfFilesFieldPos = br.BaseStream.Position;
		uint numOfFiles = br.ReadUInt32();
		uint fileCount = 0;

		long currentTableStart = 0;
		uint currentTableCapacity = 0;
		int entriesScannedInTable = 0;

		while (ftOffset != 0)
		{
			currentTableStart = (long)ftOffset;
			br.BaseStream.Position = currentTableStart;
			currentTableCapacity = br.ReadUInt32();
			ftOffset = br.ReadUInt64(); // next file table, 0 if last
			br.BaseStream.Position += 20; // go to hash of first entry

			for (entriesScannedInTable = 0; entriesScannedInTable < currentTableCapacity && fileCount < numOfFiles; entriesScannedInTable++)
			{
				ulong hash = br.ReadUInt64();

				if (hash != 0)
				{
					fileCount++;
				}

				/*
				if (hash == Helpers.FileNameToHash("ft.sig"))
				{
					logger.Debug("found ft.sig, fileCount = " + fileCount + " , numOfFiles = " + numOfFiles);
				}
				*/

				if (hash != 0 && (targets == null || targets.Contains(hash)))
				{
					// found hash
					br.BaseStream.Position -= 28; // go back to start of entry
					FileEntry fileEntry = new()
					{
						tableOffset = br.BaseStream.Position,
						offset = br.ReadUInt64(),
						metaDataSize = br.ReadUInt32(),
						storedSize = br.ReadUInt32(),
						uncomprSize = br.ReadUInt32(),
						hash = br.ReadUInt64(),					// read again to make the initialiser nicer
						metaDataChecksum = br.ReadUInt32(),
						compressionType = br.ReadUInt16()
					};
					matches.Add(fileEntry);
					br.BaseStream.Position += 20; // go to hash of next entry
				}
				else
				{
					br.BaseStream.Position += 26; // skip rest of entry and go to hash of next entry
				}
			}
		}

		appendState.appendPos = br.BaseStream.Position - 20; // undo go to hash of next entry
		appendState.nextTableOffsetFieldPos = currentTableStart + 4;
		appendState.remainingSlots = Math.Max(0, (int)currentTableCapacity - entriesScannedInTable);
		appendState.numOfFilesFieldPos = numOfFilesFieldPos;
		appendState.originalNumOfFiles = numOfFiles;

		return matches;
	}

	// allocates a fresh, empty file table at the true end of the archive and chains it onto
	// the previous last table, since the current one has run out of spare capacity
	private void GrowFileTable(BinaryWriter bw, AppendState appendState)
	{
		bw.Seek(0, SeekOrigin.End);
		long newTablePos = bw.BaseStream.Position;

		bw.Write((uint)NewTableCapacity);
		bw.Write((ulong)0); // nextTableOffset; this is the new last table for now
		bw.Write(new byte[NewTableCapacity * 34]); // zeroed, empty entries

		bw.BaseStream.Position = appendState.nextTableOffsetFieldPos;
		bw.Write((ulong)newTablePos);

		appendState.appendPos = newTablePos + 12; // past the 4+8 byte table header
		appendState.nextTableOffsetFieldPos = newTablePos + 4;
		appendState.remainingSlots = NewTableCapacity;

		logger.Debug("allocated new file table at " + newTablePos.ToString("X8"));
	}

	private class PreparedFile
	{
		public byte[] data;
		public uint uncomprSize;
		public uint storedSize;
		public bool isDependent;
		public string displayName;
		public string sourceName;
		public string error;
		public ulong hash;
		public string fittedTo; // "2048x2048" when the texture was too big for the game and lost its largest level
		public bool mustLoad;     // a texture, or a model that isn't empty
		public bool leftUnpacked; // packing would have made it bigger
	}

	/// <summary>
	/// Reads and compresses one replacement. Pure CPU and touches nothing shared,
	/// so a batch of these can run in parallel.
	/// </summary>
	private PreparedFile Prepare(FileEntry fileEntry, Dictionary<ulong, string> replacementsByHash, Dictionary<ulong, string> namesByHash, HashSet<ulong> highCompressionHashes)
	{
		PreparedFile prepared = new();
		string replacementFile = replacementsByHash[fileEntry.hash];

		prepared.hash = fileEntry.hash;
		prepared.sourceName = Path.GetFileName(replacementFile);
		prepared.displayName = namesByHash.ContainsKey(fileEntry.hash)
			? namesByHash[fileEntry.hash]
			: Helpers.HashToString(fileEntry.hash);

		if (!File.Exists(replacementFile))
		{
			prepared.error = "File " + replacementFile + " could not be found.";
			return prepared;
		}

		try
		{
			// MOD MANAGER: textures the game would not show whole
			byte[] original = File.ReadAllBytes(replacementFile);
			byte[] raw = TextureLimit.Fit(original);   // the same array unless it is a texture over 12 MB
			if (raw != original)
				prepared.fittedTo = TextureLimit.Dimensions(raw);

			prepared.data = raw;
			prepared.uncomprSize = (uint)raw.Length;
			prepared.storedSize = prepared.uncomprSize;
			prepared.mustLoad = raw.AsSpan().StartsWith("DDS "u8) || raw.AsSpan().StartsWith("GAWB"u8) && !IsEmptiedModel(raw);

			// this will fail for replacehash dependents, but will anyone ever need that?
			prepared.isDependent = DependentExtensions.Contains(Helpers.GetFullExtension(prepared.displayName));

			if (fileEntry.compressionType == 1)
			{
				int level = highCompressionHashes.Contains(fileEntry.hash) ? 22 : compressionLevel;
				prepared.data = Helpers.Compress(raw, level);
				prepared.storedSize = (uint)prepared.data.Length;

				// MOD MANAGER: like the game's own files that can't be packed (see WriteEntry)
				if (prepared.mustLoad && prepared.storedSize > prepared.uncomprSize)
				{
					prepared.data = raw;
					prepared.storedSize = prepared.uncomprSize;
					prepared.leftUnpacked = true;
				}
			}
		}
		catch (Exception exception)
		{
			prepared.data = null;
			prepared.error = "Could not prepare " + replacementFile + ": " + exception.Message;
		}

		return prepared;
	}

	/// <summary>
	/// MOD MANAGER: a model that is there to show nothing: no triangles, or a single one (that is how the known ones are made).
	/// </summary>
	internal static bool IsEmptiedModel(ReadOnlySpan<byte> file)
	{
		if (file.Length < 0x60 || !file.StartsWith("GAWB"u8)) return false;
		if (BitConverter.ToInt32(file[0x14..]) == 2) return false;   // a skeleton: never has triangles, and characters need it
		int meshes = BitConverter.ToUInt16(file[0x18..]);
		ulong at = BitConverter.ToUInt64(file[0x58..]);
		if (meshes > 0 && (at > (ulong)file.Length || at + 64ul * (ulong)meshes > (ulong)file.Length)) return false;
		long indices = 0;
		for (int i = 0; i < meshes; i++) indices += BitConverter.ToUInt32(file[((int)at + 64 * i + 28)..]);
		return indices <= 3;
	}

	// Another program briefly holding the archive (antivirus scanning it, Steam, a backup or
	// file-viewer tool) is common and usually lets go within seconds, so a sharing violation is
	// retried for a while before giving up. Nothing has been written to the archive at this point.
	private Func<string> stopCheck;
	internal static Func<string, FileStream> OpenForTests = null;   // an archive on a disk that runs full

	private FileStream OpenArchiveForWrite(string archivePath)
	{
		const int ERROR_SHARING_VIOLATION = unchecked((int)0x80070020);
		const int ERROR_LOCK_VIOLATION = unchecked((int)0x80070021);
		int[] delaysMs = { 250, 500, 1000, 1500, 2000, 3000, 4000 };   // ~12 s in all

		for (int attempt = 0; ; attempt++)
		{
			try
			{
				return OpenForTests?.Invoke(archivePath) ?? new FileStream(archivePath, FileMode.Open, FileAccess.Write, FileShare.Read);
			}
			catch (IOException ex) when (ex.HResult is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION)
			{
				// the game itself holding it: waiting would only let us write under a running game
				string stopReason = stopCheck?.Invoke();
				if (stopReason != null)
					throw new IOException(stopReason + " " + Path.GetFileName(archivePath) + " was not changed.", ex);

				if (attempt < delaysMs.Length)
				{
					if (attempt == 0)
						logger.Warning("    " + Path.GetFileName(archivePath) + " is in use by another program - waiting for it to let go...");
					System.Threading.Thread.Sleep(delaysMs[attempt]);
					continue;
				}

				var holders = ModManager.FileLocks.WhoHas(archivePath);
				string who = holders.Count > 0
					? "It is held open by: " + string.Join(", ", holders) + "."
					: "The program holding it could not be identified (often antivirus, Steam verifying/updating the game, a backup/sync tool, or a .tor viewer/extractor).";
				throw new IOException(
					Path.GetFileName(archivePath) + " is in use by another program, so it cannot be patched. " + who +
					" Close that program (or add the game folder to your antivirus exclusions) and patch again. The archive was not changed.",
					ex);
			}
		}
	}

	// MOD MANAGER: a launcher can have replaced it meanwhile. Then its table of files is another one, and a copy of it can be half of it
	private static void StillAsRead(string archivePath, long[] asRead)
	{
		if (!ModManager.SwapManager.StillAs(asRead, ModManager.SwapManager.Stamp(archivePath))) throw new ModManager.SwapManager.ArchiveChanged(archivePath);
	}

	private void ApplyReplacements(string archivePath, List<FileEntry> matches, Dictionary<ulong, string> replacementsByHash, Dictionary<ulong, string> namesByHash, Dictionary<ulong, int> lineByHash, ReplaceResult tally, HashSet<ulong> highCompressionHashes, AppendState appendState, Action onFileWritten, HashSet<string> modified, long[] asRead, bool canTakeBack)
	{
		using FileStream output = OpenArchiveForWrite(archivePath);
		StillAsRead(archivePath, asRead);   // MOD MANAGER: whoever had it open until now can have been a launcher
		modified.Add(archivePath);   // not before: one that stays in use has not been changed
		using BinaryWriter bw = new(output);

		// compression dominates the run and is pure CPU, so a chunk is prepared in
		// parallel while the archive itself is still written strictly in order.
		// Chunking keeps the compressed data held in memory bounded.
		int chunkSize = Math.Max(8, Environment.ProcessorCount * 4);

		for (int start = 0; start < matches.Count; start += chunkSize)
		{
			int count = Math.Min(chunkSize, matches.Count - start);
			PreparedFile[] prepared = new PreparedFile[count];

			Parallel.For(0, count, i =>
			{
				prepared[i] = Prepare(matches[start + i], replacementsByHash, namesByHash, highCompressionHashes);
			});

			for (int i = 0; i < count; i++)
			{
				PreparedFile file = prepared[i];

				int lineNumber = lineByHash.TryGetValue(matches[start + i].hash, out int foundLine) ? foundLine : 0;
				string lineSuffix = lineNumber > 0 ? " (settings.txt line " + lineNumber + ")" : "";

				if (file == null || file.error != null)
				{
					logger.Warning("      " + (file?.error ?? "replacement could not be prepared") + lineSuffix);
					tally.missingReplacementFiles++;
					tally.leftOut.Add(matches[start + i].hash);
					if (lineNumber > 0)
					{
						tally.erroredLines.Add(lineNumber);
						tally.leftOutLines.Add(lineNumber);
					}
					onFileWritten?.Invoke();
					continue;
				}

				logger.Log("      " + file.displayName + "  <-  " + file.sourceName
					+ (file.fittedTo != null ? "  (over 12 MB, written at " + file.fittedTo + ")" : ""));

				try
				{
					WriteEntry(bw, matches[start + i], file, appendState);
					tally.modsApplied++;
					if (file.fittedTo != null)
						tally.texturesFitted++;
					tally.appliedHashes.Add(file.hash);

					switch (FileCategory.Of(file.displayName, isNode: false))
					{
						case FileCategory.Kind.Texture:
							tally.texturesApplied++;
							break;
						case FileCategory.Kind.Fx:
							tally.fxApplied++;
							break;
						default:
							tally.otherApplied++;
							break;
					}
				}
				// MOD MANAGER: not when the disk is full and there is a clean copy of each archive. Then the patch stops and is taken back:
				// FAST SWAP would keep these archives without the rest of the mods, and bring them at every PLAY.
				catch (Exception exception) when (!canTakeBack || !SafeFile.DiskFull(exception))
				{
					tally.failed++;
					tally.leftOut.Add(file.hash);
					if (lineNumber > 0)
					{
						tally.erroredLines.Add(lineNumber);
						tally.leftOutLines.Add(lineNumber);
					}
					logger.Error("      failed to write " + file.displayName + ": " + exception.Message + lineSuffix);
				}

				onFileWritten?.Invoke();
			}
		}

		if (appendState.newEntriesAppended > 0)
		{
			bw.BaseStream.Position = appendState.numOfFilesFieldPos;
			bw.Write(appendState.originalNumOfFiles + (uint)appendState.newEntriesAppended);
			logger.Debug("bumped numOfFiles by " + appendState.newEntriesAppended);
		}
	}

	private void WriteEntry(BinaryWriter bw, FileEntry fileEntry, PreparedFile file, AppendState appendState)
	{
		byte[] data = file.data;
		uint storedSize = file.storedSize;
		uint uncomprSize = file.uncomprSize;

		// MOD MANAGER: replacements written into a bigger original's slot have come up invisible in game (hair
		// models), so a texture or a model that is smaller than that slot always gets a new entry instead.
		// MOD MANAGER: the reason is a check in both clients (MYP::AsyncHandler): a file isn't loaded at all when its stored size in
		// the table is larger than its unpacked size, and none of the game's own files is like that. A small file in the place of
		// a much bigger one ends up like that, because the filler counts as stored. The DirectX 12 client hung at the character
		// select when 1,471 icons were stored that way (2026-12-25). Emptied models still go there: they are meant to be invisible.
		// One that can't be packed needs a new place as well: its table entry has to say that it is stored unpacked.
		bool refusedInOldPlace = file.mustLoad && (uncomprSize < fileEntry.storedSize || file.leftUnpacked);

		if (!file.isDependent
			&& file.fittedTo == null
			&& !refusedInOldPlace
			&& storedSize <= fileEntry.storedSize)
		{
			if (fileEntry.compressionType == 1 && storedSize + 8 <= fileEntry.storedSize)
			{
				logger.Debug("replace in place and add skippable frame");
				uint lenBlank = fileEntry.storedSize - storedSize - 8;
				bw.BaseStream.Position = (long)(fileEntry.offset + fileEntry.metaDataSize);
				bw.Write(data);
				bw.Write(0x184D2A50); // skippable frame magic bytes
				bw.Write(lenBlank);
				bw.Write(new byte[lenBlank]);
				bw.BaseStream.Position = fileEntry.tableOffset + 16; // uncomprSize offset
				bw.Write(uncomprSize);
				return;
			}

			// todo potentially compress at lighter levels to see if it matches orig length exactly, in which case replace in place
			// todo is replace in place safe where uncompressed is smaller than original? depends on file type?
			if (storedSize == fileEntry.storedSize)
			{
				logger.Debug("replace in place exactly");
				bw.BaseStream.Position = (long)(fileEntry.offset + fileEntry.metaDataSize);
				bw.Write(data);
				bw.BaseStream.Position = fileEntry.tableOffset + 16; // uncomprSize offset
				bw.Write(uncomprSize);
				return;
			}
		}

		// MOD MANAGER: one new entry per name and patch is enough, because the game reads the last one. Without this
		// check every copy from an earlier patch that can't be written over got a new one too, so an archive that is
		// patched on top of the last patch (no backups, no FAST SWAP) could hold twice as many each time.
		if (appendState.added.Contains(fileEntry.hash))
		{
			logger.Debug("leave the copy from an earlier patch");
			return;
		}

		// Relocate by appending a brand new table entry at the end of the current file table
		// (growing it via GrowFileTable once it runs out of spare capacity) instead of touching
		// the original entry in place. The in-place-update approach that used to live here
		// caused an immediate launcher C5 in practice; this append-based approach, plus the
		// numOfFiles bump below, is the version confirmed working against real archives.
		logger.Debug("replace at end of archive");

		if (appendState.remainingSlots <= 0)
		{
			GrowFileTable(bw, appendState);
		}

		bw.Seek(0, SeekOrigin.End);
		ulong position = (ulong)bw.BaseStream.Position;
		bw.Write(data);
		bw.BaseStream.Position = appendState.appendPos;
		bw.Write(position);
		bw.Write(0); // metaDataSize
		bw.Write(storedSize);
		bw.Write(uncomprSize);
		bw.Write(fileEntry.hash);
		bw.Write(0xDEADBEEF);
		bw.Write(file.leftUnpacked ? (ushort)0 : fileEntry.compressionType);
		appendState.appendPos = bw.BaseStream.Position;
		appendState.remainingSlots--;
		appendState.newEntriesAppended++;
		appendState.added.Add(fileEntry.hash);
	}

	public void RestoreBackup(string[] backups, string installFolder)
	{
		if (backups.Length == 0)
		{
			logger.Warning("Nothing to restore!");
			return;
		}
		logger.Log("Restoring " + backups.Length + " archive(s)...");
		Report(0, backups.Length);

		int index = 0;
		foreach (var path in backups)
		{
			index++;
			string fileName = Path.GetFileName(path);
			string targetPath = fileName.Equals("main_gfx_1.tor", StringComparison.OrdinalIgnoreCase)
				? installFolder + "\\swtor\\retailclient\\" + fileName
				: installFolder + "\\Assets\\" + fileName;

			logger.Log("[" + index + "/" + backups.Length + "] Restoring " + fileName
				+ " (" + FormatSize(new FileInfo(path).Length) + ")...");

			SafeFile.Writable(targetPath);
			File.Copy(path, targetPath, true);
			// the copy of a read-only backup is read-only too: the launcher couldn't update the archive. The backup itself was protected by somebody
			if (SafeFile.Writable(targetPath)) logger.Warning("    this backup is read-only, so it stays in backup\\ too");
			else SafeFile.Delete(path);

			logger.Log("    restored to " + targetPath);
			Report(index, backups.Length);
		}
		logger.Log("Finished restoring backup!");
	}

}
