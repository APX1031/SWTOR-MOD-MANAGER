using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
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
// archive, a clean copy of it goes to swapcache\clean (by way of swapcache\copying, so what is in
// clean is always complete). It is rebuilt whenever the mods (settings.txt + the files it uses) or
// the game version (the signed manifests) change.
//
// swapcache\state.json is a journal: a swap marks itself "swapping-in/out" before the first move
// and "modded/clean" after the last, and an interrupted swap is rolled forward on the next start
// (every step is a presence check + rename, so it can be repeated safely). A swap in that meets an
// archive in use is taken back instead: clean and modded archives never stay side by side.

sealed class SwapState
{
	public int Version { get; set; } = 1;
	public string Live { get; set; } = "none";        // none | clean | modded | swapping-in | swapping-out
	public string ManifestKey { get; set; } = "";
	public string ModsKey { get; set; } = "";
	public List<string> Files { get; set; } = new(); // relative to the game folder
	public Dictionary<string, long[]> Modded { get; set; } = new();   // rel -> [size, mtime ticks utc]
	public Dictionary<string, long[]> Patched { get; set; } = new();   // the same for what patches without the cache have written
	public DateTime BuiltAt { get; set; }
	public double BuildSeconds { get; set; }
	public bool ForceCheckNext { get; set; }

	// for incremental rebuilds
	public Dictionary<string, string> Entries { get; set; } = new();              // line hash -> file fingerprint
	public Dictionary<string, List<string>> ArchiveHashes { get; set; } = new();  // rel -> hashes written into it
	public Dictionary<string, long[]> CleanStamps { get; set; } = new();
	public List<string> PredictFiles { get; set; } = new();   // survives a reset: what to copy ahead next full build          // rel -> clean [size, mtime] at build
	public long PredictSize { get; set; }   // the same for the room it takes: as much as the last modded set, 0 when that isn't known
	public long FullAt { get; set; }   // with this much room the disk ran full, so the next cache waits for more. 0: that hasn't happened, or its size is known since (Measure)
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
	static string CopyingDir => Path.Combine(CacheRoot, "copying");   // clean copies that are still being made
	static string StateFile => Path.Combine(CacheRoot, "state.json");

	string Live(string rel) => Path.Combine(GameDir, rel);
	static string Clean(string rel) => Path.Combine(CleanDir, rel);
	static string Mod(string rel) => Path.Combine(ModdedDir, rel);
	string Rel(string full) => Path.GetRelativePath(GameDir, Path.GetFullPath(full));

	public bool HasCache => State.Live is "clean" or "modded" && State.Files.Count > 0 && State.ModsKey.Length > 0;

	// Without a readable journal nothing says how far a swap or a build had come. But as long as there is a clean copy in
	// swapcache\clean, the archive in the game folder may not be the clean one. That is what an unfinished build looks like
	// too, so it is treated like one: Recover puts all of them back.
	void Load()
	{
		SwapState read = null;
		bool there = false;
		try
		{
			SafeFile.Retry(() =>
			{
				there = File.Exists(StateFile);
				if (there) read = JsonSerializer.Deserialize<SwapState>(File.ReadAllText(StateFile));
			}, tries: 5);
		}
		catch { }
		State = read ?? new();
		if (read != null) return;
		try { if (Directory.Exists(CleanDir) && Directory.EnumerateFiles(CleanDir, "*", SearchOption.AllDirectories).Any()) State.Live = "building"; }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			log.Warning("FAST SWAP: swapcache\\clean can't be read (" + ex.Message.TrimEnd('.') + "), so clean copies in it can't be put back.");
			log.Warning("FAST SWAP: if the game folder still holds modded archives, let the launcher repair them before you patch.");
		}
		if (there || State.Live == "building") log.Warning("FAST SWAP: swapcache\\state.json " + (there ? "can't be read" : "is missing") + " - the cache starts over.");
	}

	void Save(int tries = 5)
	{
		try
		{
			Directory.CreateDirectory(CacheRoot);
			SafeFile.WriteText(StateFile, JsonSerializer.Serialize(State, new JsonSerializerOptions { WriteIndented = true }), tries);
		}
		catch { LastMove = new[] { StateFile }; throw; }
	}

	// The journal says what comes next before anything is changed. If it can't be written, it doesn't start.
	void Begin(string live, int tries = 5)
	{
		string before = State.Live;
		State.Live = live;
		try { Save(tries); }
		catch { State.Live = before; throw; }
	}

	// ---- what "clean" means: the signed manifests the launcher just checked against ---------------

	(Dictionary<string, long> sizes, string key) Manifest() => ReadManifest(GameDir, log);

	// before: the key of the lists that were there at the patch. One that has gone since is about to be written anew too
	internal static (Dictionary<string, long> sizes, string key, bool all) Lists(string GameDir, ILogger log, string before)
	{
		static int Count(string k) => string.IsNullOrEmpty(k) ? 0 : k.Split('|').Length;
		var (sizes, key) = ReadManifest(GameDir, log, out bool all);
		return (sizes, key, all && Count(key) >= Count(before));
	}

	// archive path relative to the game folder -> its size in the launcher's signed file lists; empty on Steam
	public static (Dictionary<string, long> sizes, string key) ReadManifest(string GameDir, ILogger log) => ReadManifest(GameDir, log, out _);

	// all: false when one of them can't be read: the launcher is just writing it
	static (Dictionary<string, long> sizes, string key) ReadManifest(string GameDir, ILogger log, out bool all)
	{
		all = true;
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
				catch (Exception ex) { all = false; log.Warning("FAST SWAP: could not read " + Path.GetFileName(f) + ": " + ex.Message); }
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

	// The archive in the game folder is our modded copy (never mistake that for a clean one). When nothing could be written into an
	// archive (its mod files are gone), its "modded" copy is still the clean one, with the same size and date. That doesn't count.
	bool ModdedIsLive(string rel) => Stamp(Live(rel)) is long[] live
		&& SameStamp(live, State.Modded?.GetValueOrDefault(rel)) && !SameStamp(live, State.CleanStamps?.GetValueOrDefault(rel));

	// The same, or a patch without the cache has written it: one with FAST SWAP off, or one that stopped half-way. For whatever would take it for a clean one.
	// (Nothing waits for the launcher because of that, see ModdedLeft)
	bool StillModded(string rel) => ModdedIsLive(rel) || SameStamp(Stamp(Live(rel)), State.Patched?.GetValueOrDefault(rel));

	// The same for a swap and a quick rebuild. Nobody resets an archive that is on no list (swtor_test_*), so PrepareBuild takes it as the patch without the cache has left it.
	// After every game it is back like that, with the size and the date of the note: that would mean a full rebuild at every PLAY.
	bool NotClean(string rel, Dictionary<string, long> sizes) => ModdedIsLive(rel) || (sizes.Count == 0 || sizes.ContainsKey(rel)) && StillModded(rel);

	Dictionary<string, long[]> StillPatched() => (State.Patched ?? new()).Where(a => SameStamp(Stamp(Live(a.Key)), a.Value)).ToDictionary(a => a.Key, a => a.Value);

	// After every patch without the cache, however it ended. written: the archives it has changed, and how it left them
	public void NotePatched(Dictionary<string, long[]> written)
	{
		if (written.Count == 0) return;
		State.Patched = StillPatched();
		foreach (var (tor, stamp) in written) State.Patched[Rel(tor)] = stamp;
		Save();
	}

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

	internal static long[] Stamp(string path)
	{
		var fi = new FileInfo(path);
		return fi.Exists ? new[] { fi.Length, fi.LastWriteTimeUtc.Ticks } : null;
	}

	internal static bool SameStamp(long[] a, long[] b) => a != null && b != null && a[0] == b[0] && a[1] == b[1];

	// The archive is still as it was left. Another date alone needn't mean anything when the patch has changed its size (that is what the third number
	// is for: the size it had before). And drives that aren't NTFS round the date a moment later, to 0.01 seconds or even two.
	internal static bool StillAs(long[] left, long[] now) => SameStamp(left, now)
		|| left != null && now != null && now[0] == left[0]
			&& (left.Length > 2 && left[2] != left[0] || now[1] % 100_000 == 0 && Math.Abs(now[1] - left[1]) <= 2 * TimeSpan.TicksPerSecond);

	// How a patch has left an archive. That can be a while ago when the run is over: a launcher that was opened meanwhile, or that was still
	// checking, takes it for damaged and repairs it. (One that the run stopped in is taken as it is now)
	// exactly: for the cache. When only its date is another one, nobody knows what has been written into it since (see ModdedIntact)
	internal static long[] Left(Config run, string archive, bool exactly = false)
	{
		var now = Stamp(archive);
		if (!run.writtenAs.TryGetValue(archive, out var left)) return now;
		return StillAs(exactly ? left[..2] : left, now) ? Dated(left, now) : left;
	}

	static long[] Dated(long[] left, long[] now) => now.Concat(left.Skip(2)).ToArray();   // with the date that it has now

	// The archives of a patch that something else has changed since: their mods are gone.
	internal static List<string> Undone(Config run) => run.modifiedArchives.Where(a => !SameStamp(Left(run, a), Stamp(a))).ToList();

	public bool SameVolume()
	{
		try { return string.Equals(Path.GetPathRoot(Path.GetFullPath(GameDir)), Path.GetPathRoot(Path.GetFullPath(CacheRoot)), StringComparison.OrdinalIgnoreCase); }
		catch { return false; }
	}

	// the files of the last move, so a failure can be traced to whatever has them open
	public static string[] LastMove { get; private set; }
	string missingSaid;   // the clean copies that the console has named as missing: SwapOut is tried again every few seconds

	static void Move(string from, string to, bool overwrite = false)
	{
		LastMove = new[] { from, to };
		Directory.CreateDirectory(Path.GetDirectoryName(to));
		if (overwrite) SafeFile.Replace(from, to); else File.Move(from, to);
	}

	// A file of the cache that isn't needed any more. It can be in use for a moment too.
	static void Remove(string file, int tries = 20)
	{
		if (!File.Exists(file)) return;
		LastMove = new[] { file };
		SafeFile.Delete(file, tries);
	}

	// Everything in a folder and below it, but nothing behind a link in there (a junction, for example): that isn't ours to delete.
	static string[] FilesIn(string folder) => Directory.GetFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint });

	// An archive that is in use doesn't keep the others from getting where they belong. The first failure is thrown at the end.
	static void EachArchive(IEnumerable<string> archives, Action<string> move)
	{
		ExceptionDispatchInfo failed = null;
		string[] files = null;
		foreach (string a in archives)
			try { move(a); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				if (failed == null) (failed, files) = (ExceptionDispatchInfo.Capture(ex), LastMove);
			}
		if (failed == null) return;
		LastMove = files;
		failed.Throw();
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
	public void Recover(bool launcherOpen = false)
	{
		if (State.Live == "building")
		{
			log.Warning("FAST SWAP: the last cache build did not finish - restoring the clean archives it had copied.");
			AbortBuild();   // (nobody knows any more how it has left its archives, so none of them is waited for)
			return;
		}
		if (State.Live == "swapping-out")
		{
			log.Warning("FAST SWAP: the last swap-out was interrupted - finishing it.");
			SwapOut(launcherOpen: launcherOpen);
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
	// asItIs: right after a rebuild. A mod file that was left out then waits for the next PLAY, also when it can be read by now.
	public double? TrySwapIn(string modsKey, out string why, bool asItIs = false)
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
			if (live == null || CleanSize(rel, sizes) is not long expected || live[0] != expected || NotClean(rel, sizes))
			{
				why = rel + (noLists ? " changed since the cache was built (game update?)" : " in the game folder is not the clean version");
				return null;
			}
			if (!SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel))) { why = "cached modded " + rel + " is missing or changed"; return null; }
		}
		if (!asItIs && LeftOutCanGoIn())
		{
			why = "a mod file that was left out can be read now";
			log.Log("FAST SWAP: " + why + ".");
			return null;
		}

		var sw = Stopwatch.StartNew();
		SwapIn(State.Files, tries: 1);
		return sw.Elapsed.TotalSeconds;
	}

	// Clean archives out, modded ones in, each tried once. When one can't be moved, all of it is taken back: every archive in the game
	// folder is the clean one again and the cache is complete, so the caller can simply try again later. (Only if that meets an archive
	// in use for longer too, the state stays "swapping-out": then SwapOut has to be called again before anything else.)
	// tries: for what comes before the first move
	void SwapIn(List<string> archives, int tries)
	{
		foreach (string rel in archives) Remove(Clean(rel), tries);   // leftovers; the live files are the clean ones
		Begin("swapping-in", tries);
		try
		{
			foreach (string rel in archives)
			{
				Move(Live(rel), Clean(rel));
				Move(Mod(rel), Live(rel));
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			var inUse = LastMove;
			try { SafeFile.Retry(() => SwapOut(quiet: true, tries: 1), tries: 8); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
			LastMove = inUse;
			throw;
		}
		State.Live = "modded";
		try { Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // all are in, and "swapping-in" ends up here too
	}

	// False while a modded archive is in the game folder or one is missing. "none" alone doesn't say that: the modded set may have
	// been left there for the launcher to repair. (An archive that isn't on the launcher's lists any more was removed by a game update.)
	public bool AllClean
	{
		get
		{
			if (State.Live is not ("clean" or "none") || State.Files.Any(ModdedIsLive)) return false;
			var missing = State.Files.Where(r => !File.Exists(Live(r))).ToList();
			return missing.Count == 0 || Manifest().sizes is { Count: > 0 } sizes && !missing.Any(sizes.ContainsKey);
		}
	}

	// The modded set was left in the game folder for the launcher to repair, and it hasn't yet: nothing is patched before that.
	// Only what it does repair can be waited for. It goes by the size in its lists, so an archive that a mod has fitted into stays as it is, and so does
	// one that is on no list (swtor_test_*). A Steam install has no lists at all. Those are patched as they are, but not cached (see PrepareBuild).
	public bool ModdedLeft()
	{
		if (!SomeLeft) return false;
		var (sizes, _) = Manifest();
		return State.Files.Any(r => ModdedIsLive(r) && sizes.TryGetValue(r, out long size) && Stamp(Live(r))[0] != size);
	}

	bool SomeLeft => State.Live == "none" && State.Files.Any(ModdedIsLive);

	// All of those that were left modded, each with the size of its clean version (null when nobody knows it). For the update guard.
	public Dictionary<string, long?> LeftModded()
	{
		if (!SomeLeft) return new();
		var (sizes, _) = Manifest();
		return State.Files.Where(ModdedIsLive).ToDictionary(r => r, r => CleanSize(r, sizes), StringComparer.OrdinalIgnoreCase);
	}

	// This archive in the game folder still holds the mods of an earlier patch, so a copy of it is no backup
	public bool HoldsMods(string archive) => StillModded(Rel(archive));

	// (With another date it doesn't count: it can be half repaired then, or hold what another program has put in. Nothing like that gets into the cache.)
	public bool ModdedIntact() => State.Live == "modded" && State.Files.All(r => StillAs(State.Modded.GetValueOrDefault(r)?[..2], Stamp(Live(r))));

	// Something else has changed it since. (One that is missing: maybe only the drive is away for a moment, or a launcher is just replacing it)
	internal static bool Replaced(string archive, long[] left) => Stamp(archive) is long[] now && !StillAs(left, now);

	// An archive that isn't the modded one any more, although the mods are in
	public string ModsLost() => State.Live == "modded" ? State.Files.FirstOrDefault(r => Replaced(Live(r), State.Modded.GetValueOrDefault(r))) : null;

	public void SetForceCheck(bool on)
	{
		State.ForceCheckNext = on;
		Save();
	}

	// ---- swap out (game closed) ---------------------------------------------------------------------

	// Something else has written this archive, and it isn't as the launcher's lists say. When a launcher is open, that one isn't through with it: a repair
	// that is still going on, or a game update, which writes its lists last. Nobody knows before that which version is right, or whether it is whole
	// (an update on top of a modded archive breaks it). So its clean copy stays in the cache, and the next try looks again.
	internal sealed class LauncherAtWork : IOException
	{
		public LauncherAtWork(string archive) : base($"the launcher isn't through with {Path.GetFileName(archive)} yet") { }
	}

	// now: how the archive is (null: missing, as a rule the launcher is just replacing it), left: how the patch has left it
	// all: false when it is just writing a list. Nobody knows what is on that one, so everything that is new in an archive has to wait
	static bool NotThrough(string rel, long[] now, long[] left, Dictionary<string, long> sizes, bool all)
		=> !all ? !StillAs(left, now) : sizes.TryGetValue(rel, out long size) && now?[0] != size && (now == null || now[0] != left?[0]);

	// The archives that this swap out has given their clean copy back. When it has to try again, one of them can be missing: a launcher is just
	// replacing it, or a game update has removed it. Then it isn't the clean copy that is missing.
	readonly HashSet<string> givenBack = new(StringComparer.OrdinalIgnoreCase);

	// Safe to call again after it failed part-way (a file in use): archives already parked are only
	// given their clean copy back, the rest are swapped as usual. That also takes back a swap in that
	// stopped half-way.
	// launcherOpen: see LauncherAtWork
	public int SwapOut(bool quiet = false, int tries = 5, bool launcherOpen = false)
	{
		if (State.Live is not ("modded" or "swapping-out" or "swapping-in")) return 0;
		bool resuming = State.Live != "modded";
		if (State.Live != "swapping-out") givenBack.Clear();

		// Every modded archive about to be parked needs its clean copy to take its place. Without one the
		// archive is just moved out of the game folder and nothing comes back (on 2026-12-15 all 61 went
		// missing this way after swapcache\clean disappeared). Check first and move nothing.
		// (When the first try got as far as this one, its clean copy is in the game folder already. With nothing written into it, that
		// looks like the modded one.)
		bool Done(string rel) => givenBack.Contains(rel)
			|| resuming && File.Exists(Live(rel)) && !ModdedIsLive(rel) && SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel));
		// (After a restart nobody knows whether one that is missing had got it. With a launcher open it is that one's turn first)
		bool Away(string rel) => launcherOpen && !givenBack.Contains(rel) && !File.Exists(Live(rel)) && !File.Exists(Clean(rel));
		var noClean = State.Files.Where(rel => !Done(rel) && !Away(rel) && !File.Exists(Clean(rel))
			&& (File.Exists(Live(rel)) ? StillAs(State.Modded.GetValueOrDefault(rel), Stamp(Live(rel))) : File.Exists(Mod(rel))))
			.ToList();
		if (noClean.Count > 0)
		{
			// an interrupted swap may have taken some out of the game folder: bring them back so no archive
			// is missing (the modded copy where the clean one is gone), then leave the set to the launcher's full check
			foreach (string rel in State.Files.Where(r => !File.Exists(Live(r))))
				if (File.Exists(Clean(rel))) Move(Clean(rel), Live(rel));
				else if (File.Exists(Mod(rel))) Move(Mod(rel), Live(rel));
			string missing = string.Join("|", noClean);
			if (missing != missingSaid)
				log.Warning($"FAST SWAP: {noClean.Count} clean cop{(noClean.Count == 1 ? "y is" : "ies are")} missing from swapcache\\clean (e.g. {Path.GetFileName(noClean[0])}) - "
				            + "not swapping out, so no archive leaves the game folder.");
			missingSaid = missing;
			State.Live = "modded";
			ReleaseForLauncherCheck(asked: false, launcherOpen);
			missingSaid = null;
			return 0;
		}

		var (sizes, key, all) = Lists(GameDir, log, before: State.ManifestKey);
		var sw = Stopwatch.StartNew();
		Begin("swapping-out", tries);
		missingSaid = null;
		int lost = 0;
		EachArchive(State.Files, rel =>
		{
			string live = Live(rel);
			LastMove = new[] { live, Clean(rel) };
			if (resuming && SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel)))
			{
				if (Away(rel)) throw new LauncherAtWork(rel);
				if (!File.Exists(live) && !givenBack.Contains(rel)) Move(Clean(rel), live);
				givenBack.Add(rel);
				return;
			}
			long[] now = Stamp(live), left = State.Modded.GetValueOrDefault(rel);
			if (StillAs(left?[..2], now))   // (see ModdedIntact)
			{
				State.Modded[rel] = Dated(left, now);
				Move(live, Mod(rel));
				Move(Clean(rel), live);   // if it has disappeared since the check above, this fails, and the next try brings the modded one back
				givenBack.Add(rel);
			}
			else
			{
				// not our modded file any more: the launcher has repaired or updated it, or something else wrote it. The modded one is gone.
				// The clean copy goes back, except when it is of the version before a game update. The right size doesn't say that the one in the game
				// folder is clean: a mod that fits into the old place doesn't change it.
				lost++;
				if (File.Exists(Clean(rel)))
				{
					if (launcherOpen && NotThrough(rel, now, left, sizes, all)) throw new LauncherAtWork(rel);
					long? size = now?[0], clean = CleanSize(rel, sizes);
					bool newer = size != null && size == clean && (key.Length == 0 || key != State.ManifestKey || Stamp(Clean(rel))?[0] != clean);
					if (newer) SafeFile.Delete(Clean(rel), tries: 1);
					// (in one step: when the copy is in use, the archive must not be missing. That would count as the launcher's work)
					else { SafeFile.Writable(live); Move(Clean(rel), live, overwrite: true); }
				}
			}
		});
		State.Live = "clean";
		if (lost > 0) { State.ModsKey = ""; log.Warning($"FAST SWAP: {lost} archive(s) were changed outside the mod manager - the cache will be rebuilt at the next PLAY."); }
		Save();
		if (!quiet) log.Log($"FAST SWAP: clean archives back in the game folder ({State.Files.Count - lost} swapped in {sw.Elapsed.TotalSeconds:F2}s) - the launcher will find nothing to repair.");
		return State.Files.Count - lost;
	}

	// Leave the modded set in place: the next launcher start does its full check/repair like before.
	// That is only for what it does repair (see ModdedLeft). Nobody would put the others back any more, so they get their clean copy now.
	// asked: by FULL LAUNCHER CHECK NEXT TIME. Otherwise some clean copies are missing, and all the others go back.
	// launcherOpen: see LauncherAtWork
	public void ReleaseForLauncherCheck(bool asked = true, bool launcherOpen = false)
	{
		if (State.Live != "modded") return;
		var (sizes, key, all) = Lists(GameDir, log, before: State.ManifestKey);
		int left = 0;
		EachArchive(State.Files, rel =>
		{
			long[] now = Stamp(Live(rel)), was = State.Modded.GetValueOrDefault(rel), clean = Stamp(Clean(rel));
			if (SameStamp(now, State.CleanStamps?.GetValueOrDefault(rel))) return;   // nothing was written into it
			if (!StillAs(was, now))
			{
				// Repaired or updated since. When it has only got another date, or isn't as the lists say, its clean copy goes back (as in SwapOut)
				if (now == null || clean == null) return;
				LastMove = new[] { Live(rel), Clean(rel) };
				if (launcherOpen && NotThrough(rel, now, was, sizes, all)) throw new LauncherAtWork(rel);
				bool newer = sizes.TryGetValue(rel, out long listed) ? now[0] == listed && (key != State.ManifestKey || clean[0] != listed) : now[0] != was?[0];
				if (newer) return;
				SafeFile.Writable(Live(rel));
				Move(Clean(rel), Live(rel), overwrite: true);
				return;
			}
			State.Modded[rel] = Dated(was, now);
			LastMove = new[] { Live(rel), Clean(rel) };
			if (!File.Exists(Clean(rel)) || asked && sizes.TryGetValue(rel, out long size) && size != now[0]) { left++; return; }
			SafeFile.Writable(Live(rel));
			Move(Clean(rel), Live(rel), overwrite: true);
		});
		foreach (string rel in State.Files) Remove(Clean(rel), tries: 1);
		State.Live = "none";
		State.ModsKey = "";
		State.ForceCheckNext = false;
		Save();
		log.Log(left == 0 ? "FAST SWAP: clean archives back in the game folder. The next PLAY rebuilds the cache."
			: sizes.Count == 0 || !asked ? $"FAST SWAP: {left} archive(s) stay modded, the others are clean. Once those are clean too, the next PLAY rebuilds the cache."
			: "FAST SWAP: modded archives left in place - the next launcher start does its full check, and the following PLAY rebuilds the cache.");
	}

	// ---- build (during a normal patch run) ---------------------------------------------------------

	// The swap tests use KB-sized fake archives, but a first build with no cache assumes 100 GB
	// - on a disk with under ~110 GB free every test after the first build failed for that alone.
	internal static bool SkipSpaceCheckForTests;
	internal static Func<long> FreeSpaceForTests = null;

	const long SPARE = 10L << 30;   // stays free

	// 0 when Windows can't tell: a network folder without a drive letter is no drive.
	long FreeSpace()
	{
		if (FreeSpaceForTests != null) return FreeSpaceForTests();
		try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(GameDir))).AvailableFreeSpace; }
		catch (ArgumentException) { return 0; }
	}

	// The room a cache takes is that of its modded set: the archives in the game folder grow to that, and each has a clean copy beside it.
	long CacheSize => State.Files.Count > 0 ? State.Modded?.Values.Sum(m => m?[0] ?? 0) ?? 0 : State.PredictSize;

	public bool RanFull { get; set; }   // the patch that has just failed found the disk full (for AbortBuild)

	// The rebuild that is going on, or was the last one: a launcher that is opened meanwhile can repair archives, or even install the next game update.
	Config rebuild;       // (null after a restart)
	string builtFor;      // the game version that it began with
	readonly Dictionary<string, long[]> found = new(StringComparer.OrdinalIgnoreCase);   // how it found the archives

	// Not when an update has replaced it: what was read from it before that is of the older version (node swaps, its cached modded copy).
	void StillAsFound(string rel)
	{
		if (!StillAs(found.GetValueOrDefault(rel), Stamp(Live(rel)))) throw new ArchiveChanged(rel);
	}

	internal sealed class ArchiveChanged : InvalidOperationException
	{
		public ArchiveChanged(string archive) : base($"{Path.GetFileName(archive)} was changed by another program while the patch was running. As a rule that is a launcher that repairs it or installs a game update.") { }
	}

	// What a full build finds: the free space, and what is left of the old cache, because that goes first.
	long Room()
	{
		try { return FreeSpace() + (Directory.Exists(ModdedDir) ? Directory.GetFiles(ModdedDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
	}

	internal static long UpToGB(long bytes) => bytes + (1L << 30) - 1 >> 30;

	// The room that has to be free for a full build. backups: it makes one of each archive that has none yet.
	long RoomNeeded(bool backups, Dictionary<string, long> sizes, out bool ranFull)
	{
		long size = CacheSize;
		if (size == 0) size = 100L << 30;   // not known yet: that is enough for the backups too
		else if (backups)
			size += (State.Files.Count > 0 ? State.Files : State.PredictFiles ?? new()).Where(r => !File.Exists(Backup(r)))
				.Sum(r => sizes.TryGetValue(r, out long clean) ? clean : Stamp(Live(r))?[0] ?? 0);
		ranFull = State.FullAt > size;
		return Math.Max(size, State.FullAt) + SPARE;
	}

	// Free: what Windows shows. Missing: how much more it has to be. SizeKnown: false as long as no patch has shown how much these mods take.
	public sealed record NoRoom(long Free, long Missing, bool SizeKnown);

	// Before the launcher starts: is the drive too full for the cache that the next PLAY would have to make? Null when there is room, or when the
	// cache is there already. PrepareBuild decides that at PLAY. By then the old cache is gone and the archives in the game folder are clean, so
	// what both of them give back counts as free here.
	public NoRoom ShortOfRoom(bool backups)
	{
		if (State.Live is not ("clean" or "none") || !SameVolume()) return null;
		if (HasCache && State.Files.All(r => SameStamp(Stamp(Mod(r)), State.Modded.GetValueOrDefault(r)))) return null;
		var (sizes, _) = Manifest();
		long comesFree = Directory.Exists(ModdedDir) ? Directory.GetFiles(ModdedDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;
		foreach (string rel in sizes.Count > 0 ? sizes.Keys : StillPatched().Keys.AsEnumerable())
		{
			if (!rel.EndsWith(".tor", StringComparison.OrdinalIgnoreCase) || Stamp(Live(rel)) is not long[] live) continue;
			long clean = sizes.Count > 0 ? sizes[rel] : Stamp(Backup(rel))?[0] ?? live[0];   // (Steam: only a backup makes it clean again)
			comesFree += Math.Max(0, live[0] - clean);
		}
		long free = FreeSpace(), missing = RoomNeeded(backups, sizes, out _) - free - comesFree;
		return missing > 0 ? new(free, missing, CacheSize > 0) : null;
	}

	public const string VERIFY = "right-click the game in your Steam library > Properties > Installed Files > Verify integrity of game files";
	public bool OnTop { get; private set; }   // the next patch goes on top of mods that are still in there, and only the user can change that (see why)

	// Checks the live archives are clean, clears the cache and hooks the engine. False = patch without caching.
	public bool PrepareBuild(Config config, out string why)
	{
		why = null;
		OnTop = false;
		LastMove = null;
		if (!SameVolume()) { why = "the cache folder is on a different drive than the game"; return false; }
		var (sizes, key) = Manifest();
		bool noLists = sizes.Count == 0;
		if (noLists) log.Log("FAST SWAP: this install has no launcher file lists (normal for Steam) - using the launcher's own check before PLAY to know the archives are clean.");
		foreach (string tor in config.torFiles)
		{
			string rel = Rel(tor);
			if (!noLists && sizes.TryGetValue(rel, out long exp) && File.Exists(tor) && new FileInfo(tor).Length != exp)
			{ why = rel + " is not the clean version (the launcher has not reset it)"; return false; }
			if (StillModded(rel) && (noLists || sizes.ContainsKey(rel)))   // (an archive that isn't on the lists is never reset, see ModdedLeft)
			{
				OnTop = true;
				why = rel + " is still the modded copy from the last session. " + (noLists ? "Nothing repairs it here, so let Steam do that once: " + VERIFY
					: "It is as big as it should be, so the launcher doesn't repair it. Open the launcher with OPEN LAUNCHER and choose SET ASIDE, then it downloads a clean one");
				return false;
			}
		}
		// The old cache can't be used any more, so it goes before the free space is looked at. After a quick rebuild that had failed, what was
		// left of it stayed on the disk, and because of that there was never enough room for a new one.
		Discard(tries: 20);
		long need = RoomNeeded(config.createBackup, sizes, out bool ranFull), free = FreeSpace();
		if (!SkipSpaceCheckForTests && free < need)
		{
			why = $"not enough free space ({free >> 30} GB free, ~{UpToGB(need)} GB needed{(ranFull ? ": the last cache ran the disk full" : "")})";
			return false;
		}

		State = new SwapState { PredictFiles = State.PredictFiles, PredictSize = State.PredictSize, Patched = StillPatched() };
		builtFor = key;
		found.Clear();
		Begin("building", tries: 20);
		Hook(config, State.PredictFiles);
		return true;
	}

	// After a patch without the cache. written: the archives it has changed, and how it left them. Their size may be the same as before, so only that
	// tells the next one whether the launcher has reset them. (Those of an earlier patch stay in the list: this one may not have touched them.)
	public void Measure(Config config, Dictionary<string, long[]> written)
	{
		if (State.Files.Count == 0 || State.Live == "none")   // (with a cache it says how the archives in there are)
			foreach (var (tor, stamp) in written) State.Modded[Rel(tor)] = stamp;
		// It has shown how much room one takes, so the next one doesn't go by the 110 GB, or by a disk that once ran full.
		// With hardly any room left, a mod may not have fitted: then it is still not known.
		var files = config.modifiedArchives.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (files.Count > 0 && FreeSpace() >= SPARE)
		{
			State.PredictFiles = files;
			State.PredictSize = config.modifiedArchives.Sum(a => Left(config, a)?[0] ?? 0);
			State.FullAt = 0;
		}
		Save();
	}

	public void CompleteBuild(Config config, Fingerprint fp, string modsKey, double seconds)
	{
		State.Files = config.modifiedArchives.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
		FinishPrefetch(State.Files);
		FlushPatched(State.Files);
		State.CleanStamps = State.Files.ToDictionary(r => r, r => cleanStampsThisRun.GetValueOrDefault(r) ?? Stamp(Clean(r)), StringComparer.OrdinalIgnoreCase);
		State.Modded = config.modifiedArchives.GroupBy(Rel, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => Left(config, g.First(), exactly: true));
		State.ArchiveHashes = config.archiveHashes.ToDictionary(kv => Rel(kv.Key), kv => kv.Value.Select(H).ToList(), StringComparer.OrdinalIgnoreCase);
		Remember(fp, config);
		State.ManifestKey = builtFor;
		State.ModsKey = modsKey;
		State.BuiltAt = DateTime.Now;
		State.BuildSeconds = seconds;
		State.Live = "modded";
		Save();
		log.Log($"FAST SWAP: cache built - {State.Files.Count} archive(s). From the next session PLAY swaps them in instead of patching.");
	}

	// Part of what the patch wrote is still on its way to the disk. If the journal called the archives good before all of it is there,
	// a power cut could leave a damaged one that is swapped in at every PLAY: its size and date are right. An archive that something
	// else has open can't be flushed. That is only noted, Windows writes it within a minute or so anyway.
	void FlushPatched(List<string> written)
	{
		var sw = Stopwatch.StartNew();
		Parallel.ForEach(written, new ParallelOptions { MaxDegreeOfParallelism = 4 }, rel =>
		{
			try { SafeFile.Retry(() => SafeFile.Flush(Live(rel)), tries: sw.Elapsed.TotalSeconds < 5 ? 8 : 1); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				log.Log($"    FAST SWAP: {Path.GetFileName(rel)} is open in another program - not waiting until all of it is on the disk");
			}
		});
		if (sw.ElapsedMilliseconds > 500) log.Log($"    FAST SWAP: waited {sw.Elapsed.TotalSeconds:F1}s until the patched archives were on the disk");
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
		catch (ArgumentOutOfRangeException) { return path + "|date"; }   // later than the year 9999: the file is there, only .NET can't tell its date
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

	// Stands behind the fingerprint of a mod file that is not in the cached archive, although it was there: another program had it open
	// when the archive was patched, for example. Without it the cache looked complete, and that mod was missing at every PLAY from then on.
	const string Mark = "|left out";
	static bool Marked(string fp) => fp != null && fp.EndsWith(Mark, StringComparison.Ordinal);

	// What the cached archives were made from. A line with a mark counts as changed, so the next rebuild takes its archive again.
	void Remember(Fingerprint fp, Config run)
	{
		(State.Entries, State.NodesFp, State.WemsFp) = (fp.Entries, fp.Nodes, fp.Wems);
		foreach (var (archive, hashes) in run.archiveHashes)
			foreach (string h in hashes.Where(run.leftOut.Contains).Select(H).Distinct())
			{
				if (!fp.Entries.TryGetValue(h, out string file))   // a bucket or a sound bank that the patch made from node or WEM lines
				{
					if (IsBank(archive)) State.WemsFp = fp.Wems + Mark; else State.NodesFp = fp.Nodes + Mark;
				}
				// a missing file needs no mark: once it appears, the mods have changed. And a name that can't even be looked up never gets in
				else if (!file.EndsWith("|missing", StringComparison.Ordinal) && !file.EndsWith("|?", StringComparison.Ordinal)) fp.Entries[h] = file + Mark;
			}
		if (LeftOut() is { Count: > 0 } files)
			log.Warning($"FAST SWAP: {files.Count} mod file(s) left out: {Names(files)}. The next PLAY that can read them puts them in.");
	}

	// the mod files that are not in the cached archives, although they were there
	public List<string> LeftOut() => (State.Entries ?? new()).Values.Where(Marked).Select(e => e[..e.IndexOf('|')]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

	public static string Names(List<string> files) => string.Join(", ", files.Take(5).Select(Path.GetFileName)) + (files.Count > 5 ? $" and {files.Count - 5} more" : "");

	// Whether a rebuild would put in what was left out. As long as the other program has the file open, the cache is swapped in as it is.
	public bool LeftOutCanGoIn() => Marked(State.NodesFp) || Marked(State.WemsFp) || LeftOut().Any(SafeFile.CanBeRead);

	static string Hash(IEnumerable<string> parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts))));

	// Clean copies: the archives we expect the patch to write are copied in the background (two at a
	// time) while the engine works; the hook only waits if the engine catches up. An
	// archive nobody predicted is copied on the spot.
	readonly ConcurrentDictionary<string, long[]> cleanStampsThisRun = new(StringComparer.OrdinalIgnoreCase);
	List<string> prefetched = new();
	internal Task prefetchTask = Task.CompletedTask;   // (the tests wait for it)
	volatile bool prefetchCancel;

	// Buffered on purpose: measured on this machine, buffered copies ran at 2.5 GB/s (3.2 GB/s two at a
	// time) against 2.0 / 1.9 GB/s unbuffered. File.Copy keeps the timestamp.
	//
	// After a crash AbortBuild puts everything in swapcache\clean back over the game's archives, so a copy
	// that was cut off must never be in there. Its size can't tell: Windows can reserve the full size before
	// the data is written. So the copy is made in swapcache\copying, and moves to clean once all of it is on
	// the disk. The engine only writes to the archive after that: a power cut must not leave it half-written
	// with its clean copy still counted as unfinished.
	// It only counts when the archive is still as the patch had found it: made while a launcher was writing it, it can be half of it, whatever its size is.
	void FastCopy(string rel)
	{
		string src = Live(rel), dst = Clean(rel);
		string part = Path.Combine(CopyingDir, Path.GetRelativePath(CleanDir, dst));
		Directory.CreateDirectory(Path.GetDirectoryName(part));
		Directory.CreateDirectory(Path.GetDirectoryName(dst));
		SafeFile.Delete(dst);   // of an earlier run; if this copy failed, AbortBuild would put that one back
		SafeFile.Copy(src, dst, part, copied: () => StillAsFound(rel));
	}

	// Copies that were never finished. The engine waits for a copy before it writes, so their archives in the
	// game folder are still the clean ones.
	static void DropHalfCopies()
	{
		try
		{
			if (!Directory.Exists(CopyingDir)) return;
			foreach (string file in FilesIn(CopyingDir)) SafeFile.Writable(file);
			Directory.Delete(CopyingDir, recursive: true);
		}
		catch { }   // one that is in use: the next copy of that archive waits for it
	}

	void Hook(Config config, IEnumerable<string> predicted)
	{
		rebuild = config;
		cleanStampsThisRun.Clear();
		prefetchCancel = RanFull = false;
		var order = config.torFiles.Select(Rel).ToList();
		foreach (string rel in order) found.TryAdd(rel, Stamp(Live(rel)));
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
					await Task.Run(() => FastCopy(rel));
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
				FastCopy(rel);
				log.Log($"    FAST SWAP: clean copy of {Path.GetFileName(path)} kept ({t.Elapsed.TotalSeconds:F1}s)");
			}
			StillAsFound(rel);
			cleanStampsThisRun[rel] = Stamp(Clean(rel));
		};
	}

	// stop the background copier and drop copies of archives the run did not end up writing
	void FinishPrefetch(IEnumerable<string> writtenRel)
	{
		prefetchCancel = true;
		try { prefetchTask.Wait(); } catch { }
		DropHalfCopies();
		var written = new HashSet<string>(writtenRel, StringComparer.OrdinalIgnoreCase);
		foreach (string rel in prefetched)
			if (!written.Contains(rel)) Remove(Clean(rel));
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
		LastMove = null;   // this reads archives too: a failure there has nothing to do with the last swap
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
		found.Clear();
		foreach (string rel in State.Files)
		{
			var live = Stamp(Live(rel));
			if (live == null || NotClean(rel, sizes) || (!noLists && CleanSize(rel, sizes) is long exp && live[0] != exp)) { why = rel + " in the game folder is not clean"; return null; }
			if (!SameStamp(Stamp(Mod(rel)), State.Modded.GetValueOrDefault(rel))) { why = "cached " + rel + " is missing or changed"; return null; }
			// after a game update: an archive the launcher rewrote has a new clean version under its mod
			if (gameUpdated && !SameStamp(live, State.CleanStamps.GetValueOrDefault(rel))) updated.Add(rel);
			found[rel] = live;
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

		if (affected.FirstOrDefault(r => (noLists || sizes.ContainsKey(r)) && StillModded(r)) is string modded) { why = modded + " in the game folder is not clean"; return null; }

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
			holdsMods = full.holdsMods,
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

		foreach (string rel in plan.Affected) found.TryAdd(rel, Stamp(Live(rel)));
		if (full.createBackup) RenewBackups(plan.Affected.Concat(plan.Reused), sizes, full);
		// PLAY was pressed meanwhile. The engine would stop too, but only after the next lines, and that costs the cache.
		if (full.stopCheck?.Invoke() is string stop) throw new OperationCanceledException(stop);
		// the affected archives' old modded copies are about to be rebuilt
		foreach (string rel in plan.Affected) Remove(Mod(rel));
		pendingReused = plan.Reused;
		builtFor = key;
		Begin("building", tries: 20);   // a crash from here is rolled back by AbortBuild (then a full rebuild)
		Hook(run, plan.Affected);
		return plan;
	}

	static string Backup(string rel) => Path.Combine(AppPaths.BackupPath, Path.GetFileName(rel));

	// After a game update a full rebuild replaces the backups that are of the older version. A quick one didn't, so nothing noticed any more which
	// mods the update has made outdated. The archives are all clean here, also those that are only swapped in. A backup that can't be replaced
	// doesn't stop the patch: it stays, and the next rebuild tries again. (backupIsStale: the update guard, it knows archives patched without the cache)
	void RenewBackups(IEnumerable<string> archives, Dictionary<string, long> sizes, Config full)
	{
		foreach (string rel in archives)
		{
			string name = Path.GetFileName(rel), backup = Backup(rel), unfinished = backup + FileReplacer.UNFINISHED_BACKUP;
			try
			{
				if (!sizes.TryGetValue(rel, out long size) || !File.Exists(backup) || new FileInfo(backup).Length == size || full.backupIsStale?.Invoke(Live(rel), backup) != true) continue;
				if (full.stopCheck?.Invoke() != null) return;   // the game was started
				log.Log($"    backup of {name} is from an older game version - replacing it with the current clean archive ({size / 1e9:F1} GB)");
				SafeFile.Copy(Live(rel), backup, unfinished, tries: 8, copied: () => StillAsFound(rel));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				log.Warning($"    the old backup of {name} stays for now: {ex.Message}");
				try { SafeFile.Delete(unfinished, tries: 1); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }   // the next patch does it
			}
		}
	}

	List<string> pendingReused = new();

	// After the partial run: swap the reused archives in, record the merged cache. When a reused archive is in use, the swap is taken
	// back (see SwapIn): nothing is modded then, but the new cache is complete, and TrySwapIn is all that is left to do.
	public void CompletePartial(PartialPlan plan, Fingerprint fp, string modsKey, double seconds)
	{
		var written = plan.Config.modifiedArchives.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		FinishPrefetch(written);
		FlushPatched(written);   // that can take a while
		foreach (string rel in plan.Reused) StillAsFound(rel);
		var cleanStamps = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
		foreach (string rel in plan.Reused) cleanStamps[rel] = State.CleanStamps?.GetValueOrDefault(rel);
		foreach (string rel in written) cleanStamps[rel] = cleanStampsThisRun.GetValueOrDefault(rel) ?? Stamp(Clean(rel));
		var hashes = State.ArchiveHashes ?? new();
		foreach (string rel in plan.Affected) hashes.Remove(rel);
		foreach (var (path, list) in plan.Config.archiveHashes) hashes[Rel(path)] = list.Select(H).ToList();

		var modded = new Dictionary<string, long[]>();
		foreach (string rel in plan.Reused) modded[rel] = State.Modded.GetValueOrDefault(rel);
		foreach (string archive in plan.Config.modifiedArchives) modded[Rel(archive)] = Left(plan.Config, archive, exactly: true);

		// journal first: Recover() can finish this swap-in (written archives are already live and modded).
		// It has to say which mods these are too. With the previous key and entries still in it, a swap-in that
		// was finished later counted as the previous mods, and going back to those got the new ones.
		State.Files = modded.Keys.OrderBy(x => x).ToList();
		State.Modded = modded;
		State.ArchiveHashes = hashes;
		State.CleanStamps = cleanStamps;
		Remember(fp, plan.Config);
		State.ManifestKey = builtFor;
		State.ModsKey = modsKey;
		State.BuiltAt = DateTime.Now;
		State.BuildSeconds = seconds;
		var sw = Stopwatch.StartNew();
		SwapIn(plan.Reused, tries: 20);
		log.Log($"FAST SWAP: incremental rebuild - {written.Count} archive(s) rebuilt, {plan.Reused.Count} reused from the cache (swapped in {sw.Elapsed.TotalSeconds:F2}s).");
	}

	// How the last run has left this archive. null: it hasn't opened it (after a restart nobody knows)
	long[] LeftByPatch(string rel) =>
		rebuild?.modifiedArchives.FirstOrDefault(a => string.Equals(Rel(a), rel, StringComparison.OrdinalIgnoreCase)) is string opened ? Left(rebuild, opened) : null;

	// The patch failed part-way: put the clean copies back over whatever was half written.
	// Safe to call again after an archive was in use (often the reason why the patch failed).
	// launcherOpen: see LauncherAtWork
	public void AbortBuild(bool launcherOpen = false)
	{
		prefetchCancel = true;
		try { prefetchTask.Wait(); } catch { }
		DropHalfCopies();
		var (sizes, key, all) = Lists(GameDir, log, before: builtFor);
		int n = 0;
		if (Directory.Exists(CleanDir))
			EachArchive(Directory.GetFiles(CleanDir, "*", SearchOption.AllDirectories), copy =>
			{
				string rel = Path.GetRelativePath(CleanDir, copy), live = Live(rel);
				LastMove = new[] { copy, live };
				long[] now = Stamp(live), left = LeftByPatch(rel);
				bool listed = sizes.TryGetValue(rel, out long size) && now?[0] == size;
				if (launcherOpen && rebuild != null && NotThrough(rel, now, left ?? found.GetValueOrDefault(rel), sizes, all)) throw new LauncherAtWork(rel);
				// the launcher has updated this archive (or it ran before the mod manager): the copy is of the version before that
				if (listed && (Stamp(copy)[0] != size || rebuild != null && key != builtFor && !SameStamp(left, now))) { SafeFile.Delete(copy, tries: 1); return; }
				SafeFile.Writable(live);
				SafeFile.Replace(copy, live);
				n++;
			});
		var known = State.Files.Count > 0 ? State.Files : State.PredictFiles ?? new();
		var more = prefetched.Except(known, StringComparer.OrdinalIgnoreCase).ToList();   // a quick rebuild can add archives to the last cache
		State = new SwapState
		{
			Live = "clean",
			PredictFiles = known.Concat(more).ToList(),
			PredictSize = CacheSize == 0 ? 0 : CacheSize + more.Sum(r => Stamp(Live(r))?[0] ?? 0),
			// It takes more than was thought. The next one would stop at the same place: it waits until there is more room than this one had.
			FullAt = RanFull ? Room() : 0,
			Patched = StillPatched(),
		};
		prefetched = new();
		Save();
		if (n > 0) log.Warning($"FAST SWAP: {n} archive(s) put back to their clean copies.");
		if (RanFull) log.Warning("FAST SWAP: the disk ran full. The next patch goes without the cache, that needs less room.");
	}

	// Drop the cache (only our own files in swapcache\).
	public void Discard() => Discard(tries: 5);

	void Discard(int tries)
	{
		// while the modded set is live, swapcache\clean holds the only clean copies
		if (State.Live is "modded" or "swapping-in" or "swapping-out" or "building")
			throw new InvalidOperationException("the clean archives are not all back in the game folder yet");
		foreach (string d in new[] { CleanDir, ModdedDir })
		{
			if (!Directory.Exists(d)) continue;
			foreach (string file in FilesIn(d)) Remove(file, tries);
			try { Directory.Delete(d, recursive: true); } catch { }   // empty now; it can stay when it is open in some window
		}
		DropHalfCopies();
		var keep = State.Files.Count > 0 ? State.Files : State.PredictFiles ?? new();
		State = SomeLeft   // still to be known then: the next cache would take them for clean ones
			? new SwapState { Live = "none", Files = State.Files, Modded = State.Modded, CleanStamps = State.CleanStamps, PredictFiles = keep, Patched = StillPatched() }
			: new SwapState { Live = "clean", Modded = State.Files.Count == 0 ? State.Modded : new(), PredictFiles = keep, PredictSize = CacheSize, FullAt = State.FullAt, Patched = StillPatched() };
		Save(tries);
	}
}
