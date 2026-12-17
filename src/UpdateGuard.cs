using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FileChanger;

namespace ModManager;

// UPDATE GUARD: the launcher must never start while modded archives are in the game folder.
//
// The launcher's own check repairs a modded archive within the same game version. A game update applied
// over one is different: it builds the new version on top of the modded file and leaves it broken. The
// mod tool's file table stays, pointing at data that is gone (2026-12-03, 7.9.1c: 47 archives, game
// would not start). FAST SWAP prevents this when it has a cache, by putting the clean set back when the
// game closes. This covers everything else: no cache, FAST SWAP off, a patch that failed part-way, or
// archives modded by an older tool.
//
// What counts as modded:
//   - an archive the last patch wrote to, whose size and timestamp are still what the patch left
//     (data\modded_live.json); the launcher repairing it changes both, and it drops out;
//   - an archive whose size differs from the launcher's signed file list (catches older tools; mods
//     written in place keep the size and can't be seen this way).
// Archives FAST SWAP has modded in are left to FAST SWAP. An archive with a .solidpartial is the
// launcher's own unfinished update, and is left to the launcher.
//
// Putting clean ones back: the backup\ copy, when it's the current game version (same size as the file
// list says). It is copied, never moved, so RESTORE BACKUP keeps working. With no current copy, the
// archive can only be moved aside for the launcher to download again. That is asked first.
//
// Backups stop going stale: the engine used to keep the first backup of an archive forever. Now
// a backup whose size no longer matches the file list is replaced at the next patch, but only when
// the live archive is a clean copy of the current version (BackupIsStale).
sealed class UpdateGuard
{
	readonly ILogger log;
	public string GameDir { get; set; } = "";
	public string JournalPath { get; set; } = AppPaths.Data("modded_live.json");
	public string BackupDir { get; set; } = AppPaths.BackupPath;

	public UpdateGuard(ILogger log) { this.log = log; }

	public sealed class Finding
	{
		public string Rel = "";
		public string Path = "";
		public string Why = "";
		public string Backup;          // a current clean copy, or null
		public long Size;
		public string Name => System.IO.Path.GetFileName(Path);
	}

	string Live(string rel) => Path.Combine(GameDir, rel);
	string Rel(string full) => Path.GetRelativePath(GameDir, Path.GetFullPath(full));

	static long[] Stamp(string path)
	{
		var fi = new FileInfo(path);
		return fi.Exists ? new[] { fi.Length, fi.LastWriteTimeUtc.Ticks } : null;
	}

	// ---- journal ------------------------------------------------------------------------------------------

	Dictionary<string, long[]> LoadJournal()
	{
		try
		{
			return File.Exists(JournalPath)
				? new Dictionary<string, long[]>(JsonSerializer.Deserialize<Dictionary<string, long[]>>(File.ReadAllText(JournalPath)) ?? new(), StringComparer.OrdinalIgnoreCase)
				: new(StringComparer.OrdinalIgnoreCase);
		}
		catch { return new(StringComparer.OrdinalIgnoreCase); }
	}

	void SaveJournal(Dictionary<string, long[]> j)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(JournalPath));
			string tmp = JournalPath + ".tmp";
			File.WriteAllText(tmp, JsonSerializer.Serialize(j));
			File.Move(tmp, JournalPath, overwrite: true);
		}
		catch (Exception ex) { log.Warning("Update guard: could not save " + Path.GetFileName(JournalPath) + ": " + ex.Message); }
	}

	// After a patch run (finished or not): remember what it left in every archive it wrote to.
	public void RecordPatched(IEnumerable<string> archivePaths)
	{
		var j = LoadJournal();
		foreach (string p in archivePaths)
		{
			var s = Stamp(p);
			if (s != null) j[Rel(p)] = s;
		}
		SaveJournal(j);
	}

	bool IsTrackedModded(string rel, Dictionary<string, long[]> j) =>
		j.TryGetValue(rel, out var rec) && Stamp(Live(rel)) is { } s && s[0] == rec[0] && s[1] == rec[1];

	// ---- backups ------------------------------------------------------------------------------------------

	// Engine callback: replace an existing backup only when it no longer matches the game's file list
	// and the live archive does, and the last patch didn't leave that archive modded.
	public bool BackupIsStale(string archivePath, string backupPath)
	{
		try
		{
			var (sizes, _) = SwapManager.ReadManifest(GameDir, new NullLogger());
			string rel = Rel(archivePath);
			if (!sizes.TryGetValue(rel, out long want)) return false;
			return new FileInfo(backupPath).Length != want
				&& new FileInfo(archivePath).Length == want
				&& !IsTrackedModded(rel, LoadJournal());
		}
		catch { return false; }
	}

	// A backup that matches the current game version (Steam, with no file lists: any backup).
	public bool BackupIsCurrent(string backupPath, string rel, Dictionary<string, long> sizes) =>
		File.Exists(backupPath) && (sizes.Count == 0 || (sizes.TryGetValue(rel, out long want) && new FileInfo(backupPath).Length == want));

	// ---- the check ----------------------------------------------------------------------------------------

	public List<Finding> Check(SwapManager swap = null)
	{
		var findings = new List<Finding>();
		if (!Directory.Exists(Path.Combine(GameDir, "Assets"))) return findings;
		var (sizes, _) = SwapManager.ReadManifest(GameDir, log);
		var j = LoadJournal();

		var fastSwapOwned = swap != null && swap.State.Live is "modded" or "swapping-in" or "swapping-out"
			? new HashSet<string>(swap.State.Files, StringComparer.OrdinalIgnoreCase)
			: new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		var why = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		bool pruned = false;
		foreach (string rel in j.Keys.ToList())
		{
			if (IsTrackedModded(rel, j)) why[rel] = "modded by the last patch";
			else { j.Remove(rel); pruned = true; }   // the launcher or FAST SWAP has replaced it since
		}
		if (pruned) SaveJournal(j);
		foreach (var (rel, want) in sizes)
		{
			// archives only: other files on the list (LoadingScreen.jpg, which the loading screen handler
			// rotates on purpose) are harmless for an update - the launcher just downloads them again
			if (!rel.EndsWith(".tor", StringComparison.OrdinalIgnoreCase)) continue;
			var fi = new FileInfo(Live(rel));
			if (fi.Exists && fi.Length != want && !why.ContainsKey(rel))
				why[rel] = $"size differs from the game's file list ({fi.Length:N0} vs {want:N0} bytes)";
		}

		foreach (var (rel, reason) in why.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
		{
			string live = Live(rel);
			if (fastSwapOwned.Contains(rel) || !File.Exists(live) || File.Exists(live + StuckUpdateFix.PartialExt)) continue;
			if (Path.GetFileName(rel).StartsWith("swtor_test_", StringComparison.OrdinalIgnoreCase)) continue;   // test server: the live launcher never updates these
			string backup = Path.Combine(BackupDir, Path.GetFileName(rel));
			findings.Add(new Finding
			{
				Rel = rel,
				Path = live,
				Why = reason,
				Backup = BackupIsCurrent(backup, rel, sizes) ? backup : null,
				Size = new FileInfo(live).Length,
			});
		}
		return findings;
	}

	// Copies the current clean backup over each modded archive that has one. Returns how many were put back.
	public int RestoreClean(IEnumerable<Finding> findings, IProgress<(int done, int total)> progress = null)
	{
		var list = findings.Where(f => f.Backup != null).ToList();
		var j = LoadJournal();
		int n = 0;
		for (int k = 0; k < list.Count; k++)
		{
			var f = list[k];
			string tmp = f.Path + ".mmclean.tmp";
			try
			{
				var holders = FileLocks.WhoHas(f.Path);
				if (holders.Count > 0) { log.Error($"Update guard: {f.Name} is open in {string.Join(", ", holders)} - not changed."); continue; }
				File.Copy(f.Backup, tmp, overwrite: true);
				File.Move(tmp, f.Path, overwrite: true);
				j.Remove(f.Rel);
				n++;
				log.Log($"Update guard: {f.Name} - clean copy put back ({f.Why}).");
			}
			catch (Exception ex)
			{
				log.Error($"Update guard: could not put back a clean {f.Name}: {ex.Message}");
				try { File.Delete(tmp); } catch { }
			}
			progress?.Report((k + 1, list.Count));
		}
		SaveJournal(j);
		return n;
	}

	// For archives with no current clean copy: moved to _broken_<date>\ so the launcher downloads them.
	public int SetAside(IEnumerable<Finding> findings)
	{
		var j = LoadJournal();
		int n = 0;
		foreach (var f in findings)
			if (StuckUpdateFix.SetAside(GameDir, log, f.Path))
			{
				j.Remove(f.Rel);
				n++;
				log.Log($"Update guard: {f.Name} set aside - no clean copy for this game version, the launcher downloads one.");
			}
		SaveJournal(j);
		return n;
	}

	// ---- --swaptest -------------------------------------------------------------------------------------------

	public static string SelfTest()
	{
		var log = new StringBuilder();
		int pass = 0, fail = 0;
		void Check(string name, bool ok, string detail = null)
		{
			if (ok) pass++; else fail++;
			log.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (string.IsNullOrEmpty(detail) ? "" : "  //  " + detail));
		}

		string root = Path.Combine(AppPaths.FileChangerRoot, "fakegame_guard");
		if (Directory.Exists(root)) Directory.Delete(root, true);
		string game = Path.Combine(root, "game"), assets = Path.Combine(game, "Assets"), backup = Path.Combine(root, "backup");
		Directory.CreateDirectory(assets);
		Directory.CreateDirectory(backup);

		// a launcher file list: base64url JSON between two dots, like the signed one
		void FileList(params (string name, long size)[] files)
		{
			string json = JsonSerializer.Serialize(new { id = "test", files = files.Select(f => new { name = f.name, size = f.size }) });
			string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
			File.WriteAllText(Path.Combine(assets, "assets_shared.swtor.metafile.json"), "x." + b64 + ".y");
		}
		byte[] Bytes(int n, byte v) => Enumerable.Repeat(v, n).ToArray();
		string A(string n) => Path.Combine(assets, n);

		// a: patched by us, current backup       b: patched by us, stale backup (older version size)
		// c: grown by an older tool, no backup    d: clean                     e: launcher mid-update (.solidpartial)
		FileList(("a.tor", 100), ("b.tor", 100), ("c.tor", 100), ("d.tor", 100), ("e.tor", 100), ("LoadingScreen.jpg", 100));
		File.WriteAllBytes(A("LoadingScreen.jpg"), Bytes(140, 3));   // rotated by the loading screen handler: not an archive, never flagged
		File.WriteAllBytes(A("a.tor"), Bytes(100, 1)); File.WriteAllBytes(Path.Combine(backup, "a.tor"), Bytes(100, 9));
		File.WriteAllBytes(A("b.tor"), Bytes(100, 1)); File.WriteAllBytes(Path.Combine(backup, "b.tor"), Bytes(90, 9));
		File.WriteAllBytes(A("c.tor"), Bytes(130, 1));
		File.WriteAllBytes(A("d.tor"), Bytes(100, 9));
		File.WriteAllBytes(A("e.tor"), Bytes(120, 1)); File.WriteAllBytes(A("e.tor") + StuckUpdateFix.PartialExt, Bytes(10, 0));

		var g = new UpdateGuard(new NullLogger()) { GameDir = game, JournalPath = Path.Combine(root, "journal.json"), BackupDir = backup };
		g.RecordPatched(new[] { A("a.tor"), A("b.tor") });

		var found = g.Check();
		string names = string.Join(",", found.Select(f => f.Name));
		Check("finds the two patched archives and the grown one", names == "a.tor,b.tor,c.tor", names);
		Check("clean archive and the launcher's unfinished one are left alone", !names.Contains("d.tor") && !names.Contains("e.tor"));
		Check("files that are not archives are never flagged (LoadingScreen.jpg)", !names.Contains("LoadingScreen.jpg"));
		Check("only the current backup is used", found.Single(f => f.Name == "a.tor").Backup != null && found.Single(f => f.Name == "b.tor").Backup == null);
		Check("a backup is never replaced from an archive our patch left modded",
			!g.BackupIsStale(A("b.tor"), Path.Combine(backup, "b.tor")));   // still modded by our patch: never replace from it

		int restored = g.RestoreClean(found);
		Check("puts the clean copy back", restored == 1 && File.ReadAllBytes(A("a.tor")).All(x => x == 9));
		Check("backup kept after restoring", File.Exists(Path.Combine(backup, "a.tor")));
		int aside = g.SetAside(found.Where(f => f.Backup == null));
		Check("archives with no clean copy moved aside", aside == 2 && !File.Exists(A("b.tor")) && !File.Exists(A("c.tor"))
			&& File.Exists(Path.Combine(StuckUpdateFix.QuarantineDir(game), "c.tor")));
		Check("nothing left to fix", g.Check().Count == 0);

		// the launcher repairing a patched archive takes it off the list
		File.WriteAllBytes(A("d.tor"), Bytes(100, 1));
		g.RecordPatched(new[] { A("d.tor") });
		Check("patched archive is flagged", g.Check().Any(f => f.Name == "d.tor"));
		File.WriteAllBytes(A("d.tor"), Bytes(100, 9));
		File.SetLastWriteTimeUtc(A("d.tor"), DateTime.UtcNow.AddMinutes(5));
		Check("repaired archive is no longer flagged", g.Check().Count == 0);

		// stale backup: the live archive is the current clean version and nothing patched it since
		File.WriteAllBytes(A("b.tor"), Bytes(100, 9));
		Check("older-version backup is replaced at the next patch", g.BackupIsStale(A("b.tor"), Path.Combine(backup, "b.tor")));
		Check("current backup is kept", !g.BackupIsStale(A("a.tor"), Path.Combine(backup, "a.tor")));

		try { Directory.Delete(root, true); } catch { }
		log.Insert(0, $"=== UPDATE GUARD: {pass} passed, {fail} failed{Environment.NewLine}");
		return log.ToString();
	}
}
