using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using FileChanger;

namespace ModManager;

// FAST SWAP: keep a clean and a modded copy of every archive the patch touches, and swap them
// with renames (same volume = instant, size and timestamps kept) instead of patching each session.
//
//   game closes      -> clean set back into the game folder, modded set parked in swapcache\modded
//   launcher starts  -> sees untouched clean archives, quick check passes, nothing to repair
//   PLAY is ready    -> modded set swapped in (< 1s) instead of a 45s patch
//
// The cache is (re)built by a normal patch run: right before the engine first writes to an
// archive, a clean copy of it goes to swapcache\clean. It is rebuilt whenever the mods
// (settings.txt + the files it uses) or the game version (the signed manifests) change.
//
// swapcache\state.json is a journal: a swap marks itself "swapping-in/out" before the first move
// and "modded/clean" after the last, and an interrupted swap is rolled forward on the next start
// (every step is a presence check + rename, so it can be repeated safely).

sealed class SwapState
{
	public int Version { get; set; } = 1;
	public string Live { get; set; } = "none";        // none | clean | modded | swapping-in | swapping-out
	public string ManifestKey { get; set; } = "";
	public string ModsKey { get; set; } = "";
	public List<string> Files { get; set; } = new(); // relative to the game folder
	public Dictionary<string, long[]> Modded { get; set; } = new();   // rel -> [size, mtime ticks utc]
	public DateTime BuiltAt { get; set; }
	public double BuildSeconds { get; set; }
	public bool ForceCheckNext { get; set; }

	// for incremental rebuilds
	public Dictionary<string, string> Entries { get; set; } = new();              // line hash -> file fingerprint
	public Dictionary<string, List<string>> ArchiveHashes { get; set; } = new();  // rel -> hashes written into it
	public Dictionary<string, long[]> CleanStamps { get; set; } = new();
	public List<string> PredictFiles { get; set; } = new();   // survives a reset: what to copy ahead next full build          // rel -> clean [size, mtime] at build
	public string NodesFp { get; set; } = "";
	public string WemsFp { get; set; } = "";
}

sealed class SwapManager
{
	readonly ILogger log;
	public string GameDir { get; set; } = "";
	public SwapState State { get; private set; } = new();

	public SwapManager(ILogger log) { this.log = log; Load(); }

	public static string CacheRoot => Path.Combine(AppPaths.FileChangerRoot, "swapcache");
	static string CleanDir => Path.Combine(CacheRoot, "clean");
	static string ModdedDir => Path.Combine(CacheRoot, "modded");
	static string StateFile => Path.Combine(CacheRoot, "state.json");

	string Live(string rel) => Path.Combine(GameDir, rel);
	static string Clean(string rel) => Path.Combine(CleanDir, rel);
	static string Mod(string rel) => Path.Combine(ModdedDir, rel);
	string Rel(string full) => Path.GetRelativePath(GameDir, Path.GetFullPath(full));

	public bool HasCache => State.Live is "clean" or "modded" && State.Files.Count > 0 && State.ModsKey.Length > 0;

	void Load()
	{
		try { State = File.Exists(StateFile) ? JsonSerializer.Deserialize<SwapState>(File.ReadAllText(StateFile)) ?? new() : new(); }
		catch { State = new(); }
	}

	void Save()
	{
		Directory.CreateDirectory(CacheRoot);
		string tmp = StateFile + ".tmp";
		File.WriteAllText(tmp, JsonSerializer.Serialize(State, new JsonSerializerOptions { WriteIndented = true }));
		File.Move(tmp, StateFile, overwrite: true);
	}

	// ---- what "clean" means: the signed manifests the launcher just checked against ---------------

	(Dictionary<string, long> sizes, string key) Manifest() => ReadManifest(GameDir, log);

	// archive path relative to the game folder -> its size in the launcher's signed file lists; empty on Steam
	public static (Dictionary<string, long> sizes, string key) ReadManifest(string GameDir, ILogger log)
	{
		var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
		var ids = new List<string>();
		var sources = new List<(string dir, string pattern)>
		{
			(Path.Combine(GameDir, "Assets"), "assets_*.swtor.metafile.json"),
			(Path.Combine(GameDir, "swtor", "retailclient"), "retailclient.swtor.metafile.json"),
		};
		foreach (var (dir, pattern) in sources)
		{
			if (!Directory.Exists(dir)) continue;
			foreach (string f in Directory.GetFiles(dir, pattern).OrderBy(x => x))
			{
				try
				{
					string payload = File.ReadAllText(f).Trim().Split('.')[1];
					payload = payload.Replace('-', '+').Replace('_', '/');
					payload += new string('=', (4 - payload.Length % 4) % 4);
					using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
					ids.Add(json.RootElement.GetProperty("id").GetString());
					foreach (var e in json.RootElement.GetProperty("files").EnumerateArray())
						sizes[Path.GetRelativePath(GameDir, Path.Combine(dir, e.GetProperty("name").GetString()))] = e.GetProperty("size").GetInt64();
				}
				catch (Exception ex) { log.Warning("FAST SWAP: could not read " + Path.GetFileName(f) + ": " + ex.Message); }
			}
		}
		return (sizes, string.Join("|", ids));
	}

	// Steam installs have no launcher file lists (*.swtor.metafile.json). Without them, an archive's clean
	// size is the one recorded when it was cached, and "clean" at build time means what the launcher left
	// at PLAY - the same thing normal patching relies on.
	long? CleanSize(string rel, Dictionary<string, long> sizes)
	{
		if (sizes.TryGetValue(rel, out long s)) return s;
		// no launcher list, or an archive the live lists don't cover (swtor_test_* belongs to the PTS
		// list): its size when we last saw it clean. Returning null here made every cache holding a
		// swtor_test_ archive look "not clean" forever, so every PLAY did a full rebuild.
		return State.CleanStamps?.GetValueOrDefault(rel)?[0];
	}

	// the live file is exactly our cached modded copy (never mistake that for a clean one)
	bool IsOurModded(string rel, long[] live) => SameStamp(live, State.Modded?.GetValueOrDefault(rel));

	// the mods as the patch would apply them: active lines + the files they use
	public static string ModsKey(SettingsDocument doc)
	{
		var sb = new StringBuilder();
		foreach (var l in doc.Lines.Where(l => l.Active))
		{
			sb.Append(l.Raw.Trim()).Append('\n');
			try
			{
				var fi = new FileInfo(Path.Combine(AppPaths.FilesPath, l.File.Replace('/', '\\')));
				if (l.File.Length > 0 && fi.Exists) sb.Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append(Fitted(fi)).Append('\n');
			}
			catch { }
		}
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
	}

	static long[] Stamp(string path)
	{
		var fi = new FileInfo(path);
		return fi.Exists ? new[] { fi.Length, fi.LastWriteTimeUtc.Ticks } : null;
	}

	static bool SameStamp(long[] a, long[] b) => a != null && b != null && a[0] == b[0] && a[1] == b[1];

	public bool SameVolume()
	{
		try { return string.Equals(Path.GetPathRoot(Path.GetFullPath(GameDir)), Path.GetPathRoot(Path.GetFullPath(CacheRoot)), StringComparison.OrdinalIgnoreCase); }
		catch { return false; }
	}

	// the files of the last move, so a failure can be traced to whatever has them open
	public static string[] LastMove { get; private set; }

	static void Move(string from, string to)
	{
		LastMove = new[] { from, to };
		Directory.CreateDirectory(Path.GetDirectoryName(to));
		File.Move(from, to, overwrite: false);
	}

	// every file a swap touches (game folder and cache), for finding what has one of them open
	public IEnumerable<string> SwapPaths() => State.Files.SelectMany(r => new[] { Live(r), Clean(r), Mod(r) });

	public string Describe() => State.Live switch
	{
		"modded" => "MODDED IN",
		"clean" when HasCache => "READY",
		"clean" => "CLEAN",
		"swapping-in" or "swapping-out" => "INTERRUPTED",
		_ => "NO CACHE",
	};

	// ---- recovery --------------------------------------------------------------------------------

	// Finish a swap that was interrupted (crash, power loss) in the direction it was going.
	public void Recover()
	{
		if (State.Live == "building")
		{
			log.Warning("FAST SWAP: the last cache build did not finish - restoring the clean archives it had copied.");
			AbortBuild();
			return;
		}
		if (State.Live == "swapping-out")
		{
			log.Warning("FAST SWAP: the last swap-out was interrupted - finishing it.");
			SwapOut();
			return;
		}
		if (State.Live != "swapping-in") return;
		bool inward = true;
		log.Warning($"FAST SWAP: the last swap ({State.Live}) was interrupted - finishing it.");
		foreach (string rel in State.Files)
		{
			string live = Live(rel), park = inward ? Clean(rel) : Mod(rel), bring = inward ? Mod(rel) : Clean(rel);
			if (File.Exists(live) && File.Exists(bring) && !File.Exists(park)) Move(live, park);
			if (!File.Exists(live) && File.Exists(bring)) Move(bring, live);
		}
		State.Live = inward ? "modded" : "clean";
		Save();
		log.Log("FAST SWAP: recovered, " + (inward ? "modded" : "clean") + " set is in the game folder.");
	}

	// ---- swap in (at PLAY) ---------------------------------------------------------------------------

	// Null when it cannot swap (then the caller patches normally); otherwise how long it took.
	public double? TrySwapIn(string modsKey, out string why)
	{
		why = null;
		if (State.Live != "clean" || !HasCache) { why = State.Live == "modded" ? null : "no cached modded set yet"; return null; }
		var (sizes, key) = Manifest();
		bool noLists = sizes.Count == 0;
		if (!noLists && key != State.ManifestKey) { why = "the game was updated since the cache was built"; return null; }
		if (modsKey != State.ModsKey) { why = "mods changed since the cache was built"; return null; }
		foreach (string rel in State.Files)
		{
			var live = Stamp(Live(rel));
			if (live == null || CleanSize(rel, sizes) is not long expected || live[0] != expected || IsOurModded(rel, live))
			{
				why = rel + (noLists ? " changed since the cache was built (game update?)" : " in the game folder is not the clean version");
				return null;
			}
			if (!SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel))) { why = "cached modded " + rel + " is missing or changed"; return null; }
			if (File.Exists(Clean(rel))) File.Delete(Clean(rel));   // leftover; the live file is the clean one
		}

		var sw = Stopwatch.StartNew();
		State.Live = "swapping-in";
		Save();
		foreach (string rel in State.Files)
		{
			Move(Live(rel), Clean(rel));
			Move(Mod(rel), Live(rel));
		}
		State.Live = "modded";
		Save();
		return sw.Elapsed.TotalSeconds;
	}

	public bool ModdedIntact() => State.Live == "modded" && State.Files.All(r => SameStamp(Stamp(Live(r)), State.Modded.GetValueOrDefault(r)));

	public void SetForceCheck(bool on)
	{
		State.ForceCheckNext = on;
		Save();
	}

	// ---- swap out (game closed) ---------------------------------------------------------------------

	// Safe to call again after it failed part-way (a file in use): archives already parked are only
	// given their clean copy back, the rest are swapped as usual.
	public int SwapOut()
	{
		if (State.Live is not ("modded" or "swapping-out")) return 0;
		bool resuming = State.Live == "swapping-out";

		// Every modded archive about to be parked needs its clean copy to take its place. Without one the
		// archive is just moved out of the game folder and nothing comes back (on 2026-12-15 all 61 went
		// missing this way after swapcache\clean disappeared). Check first and move nothing.
		var noClean = State.Files.Where(rel => !File.Exists(Clean(rel))
			&& (File.Exists(Live(rel)) ? SameStamp(Stamp(Live(rel)), State.Modded.GetValueOrDefault(rel)) : File.Exists(Mod(rel))))
			.ToList();
		if (noClean.Count > 0)
		{
			// an interrupted swap-out may already have parked some: bring their modded copies back so no
			// archive is missing, then leave the modded set to the launcher's full check
			foreach (string rel in noClean)
				if (!File.Exists(Live(rel)) && File.Exists(Mod(rel))) Move(Mod(rel), Live(rel));
			log.Warning($"FAST SWAP: {noClean.Count} clean cop{(noClean.Count == 1 ? "y is" : "ies are")} missing from swapcache\\clean (e.g. {Path.GetFileName(noClean[0])}) - "
			            + "not swapping out, so no archive leaves the game folder. The modded archives stay in place for the launcher to repair.");
			State.Live = "modded";
			ReleaseForLauncherCheck();
			return 0;
		}

		var (sizes, _) = Manifest();
		var sw = Stopwatch.StartNew();
		State.Live = "swapping-out";
		Save();
		int lost = 0;
		foreach (string rel in State.Files)
		{
			string live = Live(rel);
			if (resuming && SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel)))
			{
				if (!File.Exists(live) && File.Exists(Clean(rel))) Move(Clean(rel), live);
				continue;
			}
			if (SameStamp(Stamp(live), State.Modded.GetValueOrDefault(rel)))
			{
				Move(live, Mod(rel));
				if (File.Exists(Clean(rel))) Move(Clean(rel), live);
			}
			else
			{
				// not our modded file any more (the launcher repaired it, or something else wrote it):
				// the cached clean copy is redundant and the modded one is gone
				lost++;
				if (File.Exists(Clean(rel)))
				{
					if (File.Exists(live) && CleanSize(rel, sizes) is long exp && Stamp(live)[0] == exp) File.Delete(Clean(rel));
					else { if (File.Exists(live)) File.Delete(live); Move(Clean(rel), live); }
				}
			}
		}
		State.Live = "clean";
		if (lost > 0) { State.ModsKey = ""; log.Warning($"FAST SWAP: {lost} archive(s) were changed outside the mod manager - the cache will be rebuilt at the next PLAY."); }
		Save();
		log.Log($"FAST SWAP: clean archives back in the game folder ({State.Files.Count - lost} swapped in {sw.Elapsed.TotalSeconds:F2}s) - the launcher will find nothing to repair.");
		return State.Files.Count - lost;
	}

	// Leave the modded set in place: the next launcher start does its full check/repair like before.
	public void ReleaseForLauncherCheck()
	{
		if (State.Live != "modded") return;
		foreach (string rel in State.Files) if (File.Exists(Clean(rel))) File.Delete(Clean(rel));
		State.Live = "none";
		State.ModsKey = "";
		State.ForceCheckNext = false;
		Save();
		log.Log("FAST SWAP: modded archives left in place - the next launcher start does its full check, and the following PLAY rebuilds the cache.");
	}

	// ---- build (during a normal patch run) ---------------------------------------------------------

	// The swap tests use KB-sized fake archives, but a first build with no cache assumes 50 GB of real
	// ones - on a disk with under ~110 GB free every test after the first build failed for that alone.
	internal static bool SkipSpaceCheckForTests;

	// Checks the live archives are clean, clears the cache and hooks the engine. False = patch without caching.
	public bool PrepareBuild(Config config, out string why)
	{
		why = null;
		if (!SameVolume()) { why = "the cache folder is on a different drive than the game"; return false; }
		var (sizes, _) = Manifest();
		bool noLists = sizes.Count == 0;
		if (noLists) log.Log("FAST SWAP: this install has no launcher file lists (normal for Steam) - using the launcher's own check before PLAY to know the archives are clean.");
		foreach (string tor in config.torFiles)
		{
			string rel = Rel(tor);
			if (!noLists && sizes.TryGetValue(rel, out long exp) && File.Exists(tor) && new FileInfo(tor).Length != exp)
			{ why = rel + " is not the clean version (the launcher has not reset it)"; return false; }
			if (noLists && IsOurModded(rel, Stamp(tor)))
			{ why = rel + " is still the modded copy from the last session (the launcher has not reset it)"; return false; }
		}
		long LiveSize(string r) { var st = Stamp(Live(r)); return st?[0] ?? 0; }
		long need = State.Files.Count > 0 ? State.Files.Sum(r => noLists ? LiveSize(r) : sizes.GetValueOrDefault(r)) : 50L << 30;
		long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(GameDir))).AvailableFreeSpace;
		if (!SkipSpaceCheckForTests && free < need * 2 + (10L << 30)) { why = $"not enough free space ({free >> 30} GB free, ~{(need * 2) >> 30} GB needed)"; return false; }

		var predicted = (State.Files.Count > 0 ? State.Files : State.PredictFiles ?? new()).ToList();
		Discard();
		Hook(config, predicted);
		State = new SwapState { Live = "building" };
		Save();
		return true;
	}

	public void CompleteBuild(Config config, Fingerprint fp, string modsKey, double seconds)
	{
		var (_, key) = Manifest();
		State.Files = config.modifiedArchives.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
		FinishPrefetch(State.Files);
		State.CleanStamps = State.Files.ToDictionary(r => r, r => cleanStampsThisRun.GetValueOrDefault(r) ?? Stamp(Clean(r)), StringComparer.OrdinalIgnoreCase);
		State.Modded = State.Files.ToDictionary(r => r, r => Stamp(Live(r)));
		State.ArchiveHashes = config.archiveHashes.ToDictionary(kv => Rel(kv.Key), kv => kv.Value.Select(H).ToList(), StringComparer.OrdinalIgnoreCase);
		State.Entries = fp.Entries;
		State.NodesFp = fp.Nodes;
		State.WemsFp = fp.Wems;
		State.ManifestKey = key;
		State.ModsKey = modsKey;
		State.BuiltAt = DateTime.Now;
		State.BuildSeconds = seconds;
		State.Live = "modded";
		Save();
		log.Log($"FAST SWAP: cache built - {State.Files.Count} archive(s). From the next session PLAY swaps them in instead of patching.");
	}

	// ---- incremental rebuild ------------------------------------------------------------------------

	// What each replace line would put into the archives: hash -> replacement file + its size/date.
	// Node and WEM lines get one fingerprint per group: nodes only ever rewrite buckets in
	// main_global, WEMs only the bnk archives.
	public sealed class Fingerprint
	{
		public Dictionary<string, string> Entries = new();
		public string Nodes = "", Wems = "";
	}

	// Marks textures the patch writes smaller than the file. A cache built before it did that has them whole,
	// so it no longer matches and just the archives that hold one are rebuilt.
	static string Fitted(FileInfo fi) => TextureLimit.IsTooBig(fi) ? "|fit" : "";

	static string FileFp(string path)
	{
		try
		{
			var fi = new FileInfo(path);
			return fi.Exists ? path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + Fitted(fi) : path + "|missing";
		}
		catch { return path + "|?"; }
	}

	static string H(ulong h) => h.ToString("X16");

	public static Fingerprint Fingerprints(Config cfg)
	{
		var fp = new Fingerprint();
		foreach (var (gamePath, file) in cfg.changeList) fp.Entries[H(Helpers.FileNameToHash(gamePath))] = FileFp(file);
		foreach (var (hash, file) in cfg.hashChangeList) fp.Entries[H(hash)] = FileFp(file);
		fp.Nodes = Hash(cfg.nodeChangeList.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + FileFp(k.Value)));
		fp.Wems = Hash(cfg.wemChangeList.OrderBy(k => k.Key).Select(k => k.Key + "=" + FileFp(k.Value)));
		return fp;
	}

	static string Hash(IEnumerable<string> parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts))));

	// Clean copies: the archives we expect the patch to write are copied in the background (two at a
	// time) while the engine works; the hook only waits if the engine catches up. An
	// archive nobody predicted is copied on the spot.
	readonly ConcurrentDictionary<string, long[]> cleanStampsThisRun = new(StringComparer.OrdinalIgnoreCase);
	List<string> prefetched = new();
	Task prefetchTask = Task.CompletedTask;
	volatile bool prefetchCancel;

	// Buffered on purpose: measured on this machine, buffered copies ran at 2.5 GB/s (3.2 GB/s two at a
	// time) against 2.0 / 1.9 GB/s unbuffered. File.Copy keeps the timestamp.
	static void FastCopy(string src, string dst)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(dst));
		File.Copy(src, dst, overwrite: true);
	}

	void Hook(Config config, IEnumerable<string> predicted)
	{
		cleanStampsThisRun.Clear();
		prefetchCancel = false;
		var order = config.torFiles.Select(Rel).ToList();
		var queue = predicted.Where(r => order.Contains(r, StringComparer.OrdinalIgnoreCase) && File.Exists(Live(r)))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(r => order.FindIndex(o => string.Equals(o, r, StringComparison.OrdinalIgnoreCase)))
			.ToList();
		prefetched = queue;
		var done = new ConcurrentDictionary<string, TaskCompletionSource>(StringComparer.OrdinalIgnoreCase);
		foreach (string rel in queue) done[rel] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var work = new ConcurrentQueue<string>(queue);
		var total = Stopwatch.StartNew();
		long bytes = 0;

		async Task Worker()
		{
			while (!prefetchCancel && work.TryDequeue(out string rel))
			{
				try
				{
					await Task.Run(() => FastCopy(Live(rel), Clean(rel)));
					Interlocked.Add(ref bytes, new FileInfo(Clean(rel)).Length);
					done[rel].TrySetResult();
				}
				catch (Exception ex) { done[rel].TrySetException(ex); }
			}
			// cancelled: release anyone still waiting
			while (work.TryDequeue(out string rel)) done[rel].TrySetCanceled();
		}
		prefetchTask = queue.Count == 0 ? Task.CompletedTask : Task.WhenAll(Worker(), Worker()).ContinueWith(_ =>
			log.Log($"    FAST SWAP: {queue.Count} clean copies made in the background ({bytes / 1e9:F1} GB in {total.Elapsed.TotalSeconds:F0}s)"));
		if (queue.Count > 0) log.Log($"    FAST SWAP: copying {queue.Count} clean archive(s) in the background while patching");

		config.beforeArchiveWrite = path =>
		{
			string rel = Rel(path);
			if (done.TryGetValue(rel, out var tcs))
			{
				var wait = Stopwatch.StartNew();
				tcs.Task.GetAwaiter().GetResult();   // rethrows a failed copy: then nothing gets written
				if (wait.ElapsedMilliseconds > 500) log.Log($"    FAST SWAP: waited {wait.Elapsed.TotalSeconds:F1}s for the clean copy of {Path.GetFileName(path)}");
			}
			else
			{
				var t = Stopwatch.StartNew();
				FastCopy(path, Clean(rel));
				log.Log($"    FAST SWAP: clean copy of {Path.GetFileName(path)} kept ({t.Elapsed.TotalSeconds:F1}s)");
			}
			cleanStampsThisRun[rel] = Stamp(Clean(rel));
		};
	}

	// stop the background copier and drop copies of archives the run did not end up writing
	void FinishPrefetch(IEnumerable<string> writtenRel)
	{
		prefetchCancel = true;
		try { prefetchTask.Wait(); } catch { }
		var written = new HashSet<string>(writtenRel, StringComparer.OrdinalIgnoreCase);
		foreach (string rel in prefetched)
			if (!written.Contains(rel) && File.Exists(Clean(rel))) File.Delete(Clean(rel));
		prefetched = new();
	}

	public sealed class PartialPlan
	{
		public Config Config;                 // the run: only the affected archives and the lines that land in them
		public List<string> Affected = new(); // rel
		public List<string> Reused = new();   // rel, cached modded copy still valid
		public int ChangedLines;
		public bool GameUpdated;
	}

	static bool IsBank(string rel) => Path.GetFileName(rel).StartsWith("swtor_main_bnk_", StringComparison.OrdinalIgnoreCase);
	static bool IsMainGlobal(string rel) => Path.GetFileName(rel).Contains("main_global_1.tor", StringComparison.OrdinalIgnoreCase);

	// Mods changed but the game did not: rebuild only the archives whose content changes.
	// Null (with a reason) when a full rebuild is needed instead.
	public PartialPlan TryPlanPartial(Config full, Fingerprint fp, FileReplacer engine, out string why)
	{
		why = null;
		if (State.Live != "clean" || State.Files.Count == 0) { why = "no cache to reuse"; return null; }
		if (State.Entries == null || State.Entries.Count == 0 || State.ArchiveHashes == null) { why = "the cache predates incremental rebuilds"; return null; }
		if (!SameVolume()) { why = "different drive"; return null; }
		var (sizes, key) = Manifest();
		bool noLists = sizes.Count == 0;
		// without launcher file lists: an archive whose size no longer matches its recorded clean size was rewritten by an update
		bool gameUpdated = noLists
			? State.Files.Any(r => Stamp(Live(r)) is long[] l && State.CleanStamps?.GetValueOrDefault(r) is long[] c && l[0] != c[0])
			: key != State.ManifestKey;
		if (gameUpdated && (State.CleanStamps == null || State.CleanStamps.Count == 0)) { why = "the game was updated (and the cache predates update-aware rebuilds)"; return null; }
		var updated = new List<string>();
		foreach (string rel in State.Files)
		{
			var live = Stamp(Live(rel));
			if (live == null || IsOurModded(rel, live) || (!noLists && CleanSize(rel, sizes) is long exp && live[0] != exp)) { why = rel + " in the game folder is not clean"; return null; }
			if (!SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel))) { why = "cached " + rel + " is missing or changed"; return null; }
			// after a game update: an archive the launcher rewrote has a new clean version under its mod
			if (gameUpdated && !SameStamp(live, State.CleanStamps.GetValueOrDefault(rel))) updated.Add(rel);
		}

		// lines added, removed or pointing at a different/updated file
		var changed = new HashSet<string>(fp.Entries.Where(e => State.Entries.GetValueOrDefault(e.Key) != e.Value).Select(e => e.Key));
		changed.UnionWith(State.Entries.Keys.Where(k => !fp.Entries.ContainsKey(k)));

		var whereRecorded = new Dictionary<string, string>();
		foreach (var (rel, hashes) in State.ArchiveHashes)
			foreach (string h in hashes) whereRecorded.TryAdd(h, rel);

		var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var unknown = new List<ulong>();
		foreach (string h in changed)
		{
			if (whereRecorded.TryGetValue(h, out string rel)) affected.Add(rel);
			else if (fp.Entries.ContainsKey(h)) unknown.Add(Convert.ToUInt64(h, 16));
		}
		// new targets: find their archive by reading file tables only
		var located = unknown.Count == 0 ? new Dictionary<ulong, string>() : engine.LocateHashes(full.torFiles, unknown);
		foreach (var (h, path) in located) affected.Add(Rel(path));

		if (gameUpdated)
		{
			affected.UnionWith(updated);
			// an update can move a file to another archive: re-locate every line, rebuild both ends of any move
			var all = fp.Entries.Keys.Select(h => Convert.ToUInt64(h, 16)).ToList();
			foreach (var (h, path) in engine.LocateHashes(full.torFiles, all))
			{
				string now = Rel(path), hx = H(h);
				if (whereRecorded.TryGetValue(hx, out string was) && string.Equals(was, now, StringComparison.OrdinalIgnoreCase)) continue;
				affected.Add(now);
				if (was != null) affected.Add(was);
				located[h] = path;
			}
		}

		string mainGlobal = full.torFiles.Select(Rel).FirstOrDefault(IsMainGlobal);
		if (fp.Nodes != State.NodesFp && mainGlobal != null) affected.Add(mainGlobal);
		// WEM swaps only touch the bnk archives, but one sound can live in many banks: a WEM change, or any
		// bank archive rebuilt from clean, re-runs the WEM pass over every bnk archive
		bool wemPass = (fp.Wems != State.WemsFp || affected.Any(IsBank)) && (full.wemChangeList.Count > 0 || State.WemsFp != fp.Wems);
		if (wemPass)
			foreach (string rel in full.torFiles.Select(Rel).Where(IsBank)) affected.Add(rel);

		// every line that belongs in an affected archive (unchanged ones too: the archive restarts from clean)
		var inAffected = new HashSet<string>();
		foreach (var (h, rel) in whereRecorded) if (affected.Contains(rel) && fp.Entries.ContainsKey(h)) inAffected.Add(h);
		foreach (var (h, path) in located) inAffected.Add(H(h));

		var run = new Config
		{
			torFiles = full.torFiles.Where(t => affected.Contains(Rel(t))).ToList(),
			createBackup = full.createBackup,
			stopCheck = full.stopCheck,
			lineNumberByGamePath = full.lineNumberByGamePath,
			lineNumberByHash = full.lineNumberByHash,
			lineNumberByWem = full.lineNumberByWem,
		};
		foreach (var (gamePath, file) in full.changeList)
			if (inAffected.Contains(H(Helpers.FileNameToHash(gamePath)))) run.changeList[gamePath] = file;
		foreach (var (hash, file) in full.hashChangeList)
			if (inAffected.Contains(H(hash))) run.hashChangeList[hash] = file;
		if (mainGlobal != null && affected.Contains(mainGlobal))
			foreach (var kv in full.nodeChangeList) run.nodeChangeList[kv.Key] = kv.Value;
		if (wemPass)
			foreach (var kv in full.wemChangeList) run.wemChangeList[kv.Key] = kv.Value;

		var plan = new PartialPlan
		{
			Config = run,
			Affected = affected.OrderBy(x => x).ToList(),
			Reused = State.Files.Where(r => !affected.Contains(r)).ToList(),
			GameUpdated = gameUpdated,
			ChangedLines = changed.Count,
		};

		// the affected archives' old modded copies are about to be rebuilt
		foreach (string rel in plan.Affected) if (File.Exists(Mod(rel))) File.Delete(Mod(rel));
		Hook(run, plan.Affected);
		pendingReused = plan.Reused;
		State.Live = "building";   // a crash from here is rolled back by AbortBuild (then a full rebuild)
		Save();
		return plan;
	}

	List<string> pendingReused = new();

	// After the partial run: swap the reused archives in, record the merged cache.
	public void CompletePartial(PartialPlan plan, Fingerprint fp, string modsKey, double seconds)
	{
		var (_, key) = Manifest();
		var written = plan.Config.modifiedArchives.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		FinishPrefetch(written);
		var cleanStamps = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
		foreach (string rel in plan.Reused) cleanStamps[rel] = State.CleanStamps?.GetValueOrDefault(rel);
		foreach (string rel in written) cleanStamps[rel] = cleanStampsThisRun.GetValueOrDefault(rel) ?? Stamp(Clean(rel));
		var hashes = State.ArchiveHashes ?? new();
		foreach (string rel in plan.Affected) hashes.Remove(rel);
		foreach (var (path, list) in plan.Config.archiveHashes) hashes[Rel(path)] = list.Select(H).ToList();

		var modded = new Dictionary<string, long[]>();
		foreach (string rel in plan.Reused) modded[rel] = State.Modded.GetValueOrDefault(rel);
		foreach (string rel in written) modded[rel] = Stamp(Live(rel));

		// journal first: Recover() can finish this swap-in (written archives are already live and modded)
		State.Files = modded.Keys.OrderBy(x => x).ToList();
		State.Modded = modded;
		State.ArchiveHashes = hashes;
		State.Live = "swapping-in";
		Save();
		var sw = Stopwatch.StartNew();
		foreach (string rel in plan.Reused)
		{
			if (File.Exists(Clean(rel))) File.Delete(Clean(rel));
			Move(Live(rel), Clean(rel));
			Move(Mod(rel), Live(rel));
		}
		State.Entries = fp.Entries;
		State.CleanStamps = cleanStamps;
		State.NodesFp = fp.Nodes;
		State.WemsFp = fp.Wems;
		State.ManifestKey = key;
		State.ModsKey = modsKey;
		State.BuiltAt = DateTime.Now;
		State.BuildSeconds = seconds;
		State.Live = "modded";
		Save();
		log.Log($"FAST SWAP: incremental rebuild - {written.Count} archive(s) rebuilt, {plan.Reused.Count} reused from the cache (swapped in {sw.Elapsed.TotalSeconds:F2}s).");
	}

	// The patch failed part-way: put the clean copies back over whatever was half written.
	public void AbortBuild()
	{
		prefetchCancel = true;
		try { prefetchTask.Wait(); } catch { }
		var prefetchedBefore = prefetched.Count > 0 ? prefetched : State.PredictFiles ?? new();
		prefetched = new();
		int n = 0;
		if (Directory.Exists(CleanDir))
			foreach (string f in Directory.EnumerateFiles(CleanDir, "*", SearchOption.AllDirectories))
			{
				string rel = Path.GetRelativePath(CleanDir, f);
				File.Move(f, Live(rel), overwrite: true);
				n++;
			}
		State = new SwapState { Live = "clean", PredictFiles = prefetchedBefore };
		Save();
		if (n > 0) log.Warning($"FAST SWAP: patch failed - {n} archive(s) put back to their clean copies.");
	}

	// Drop the cache (only our own files in swapcache\).
	public void Discard()
	{
		// while the modded set is live, swapcache\clean holds the only clean copies
		if (State.Live is "modded" or "swapping-in" or "swapping-out")
			throw new InvalidOperationException("the modded archives are in the game folder - swap them out first");
		foreach (string d in new[] { CleanDir, ModdedDir })
			if (Directory.Exists(d)) Directory.Delete(d, recursive: true);
		var keep = State.Files.Count > 0 ? State.Files : State.PredictFiles ?? new();
		State = new SwapState { Live = "clean", PredictFiles = keep };
		Save();
	}
}
