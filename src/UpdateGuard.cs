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
//     written in place keep the size and can't be seen this way). Not while a game update is unfinished:
//     the launcher writes the list last, so the archives it is through with differ from it too;
//   - an archive that FAST SWAP had to leave modded, because its clean copy was gone.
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
		public long[] Found;           // size and date when it was found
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

	// After a patch run (finished or not): remember what it left in every archive it wrote to. (left: how it did. Without it, as they are now)
	public void RecordPatched(IEnumerable<string> archivePaths, Func<string, long[]> left = null)
	{
		var j = LoadJournal();
		foreach (string p in archivePaths)
		{
			var s = (left ?? Stamp)(p);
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

	// The launcher has begun a game update (or a repair) and isn't through: one of its unfinished files is newer than its file list, which it
	// writes last. Until then the archives it has finished have the new size and the list has the old one, so sizes say nothing. (2026-12-27: seven
	// updated archives were taken for modded and set aside at every start of a launcher that was stuck.) An older one is a leftover.
	public static bool UpdateUnfinished(string gameDir)
	{
		foreach (var (dir, lists) in new[] { ("Assets", "assets_*.swtor.metafile.json"), (Path.Combine("swtor", "retailclient"), "retailclient.swtor.metafile.json") })
		{
			var d = new DirectoryInfo(Path.Combine(gameDir, dir));
			if (!d.Exists) continue;
			var written = d.GetFiles(lists).Select(f => f.LastWriteTimeUtc).DefaultIfEmpty(DateTime.MaxValue).Max();   // no list (Steam): nothing to compare
			if (d.GetFiles("*.tor" + StuckUpdateFix.PartialExt).Any(f => f.LastWriteTimeUtc > written)) return true;
		}
		return false;
	}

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
		// (a missing archive: the launcher has yet to write it, or its stuck one was set aside)
		bool unfinished = UpdateUnfinished(GameDir) || sizes.Keys.Any(rel => rel.EndsWith(".tor", StringComparison.OrdinalIgnoreCase) && !File.Exists(Live(rel)));
		int leftAlone = 0;
		foreach (var (rel, want) in sizes)
		{
			// archives only: other files on the list (LoadingScreen.jpg, which the loading screen handler
			// rotates on purpose) are harmless for an update - the launcher just downloads them again
			if (!rel.EndsWith(".tor", StringComparison.OrdinalIgnoreCase)) continue;
			var fi = new FileInfo(Live(rel));
			if (!fi.Exists || fi.Length == want || why.ContainsKey(rel)) continue;
			if (unfinished) leftAlone++;
			else why[rel] = $"size differs from the game's file list ({fi.Length:N0} vs {want:N0} bytes)";
		}

		if (leftAlone > 0) log.Log($"Update guard: the launcher isn't through with a game update. {leftAlone} archive(s) with another size than in its file list are left to it.");

		var left = swap?.LeftModded() ?? new();   // the launcher only repairs those whose size is wrong, and on Steam none
		foreach (string rel in left.Keys) why.TryAdd(rel, "left modded by FAST SWAP");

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
				Backup = BackupIsCurrent(backup, rel, sizes) && (left.GetValueOrDefault(rel) ?? new FileInfo(backup).Length) == new FileInfo(backup).Length ? backup : null,   // (Steam: one of another version isn't put back when that is known)
				Size = new FileInfo(live).Length,
				Found = Stamp(live),
			});
		}
		return findings;
	}

	// Copies the current clean backup over each modded archive that has one. Returns how many were put back.
	// (launcherOpen: one that is opened meanwhile repairs the rest itself. It would read or replace the same files at the same time)
	public int RestoreClean(IEnumerable<Finding> findings, IProgress<(int done, int total)> progress = null, Func<bool> launcherOpen = null)
	{
		var list = findings.Where(f => f.Backup != null).ToList();
		var j = LoadJournal();
		int n = 0;
		for (int k = 0; k < list.Count; k++)
		{
			var f = list[k];
			string tmp = f.Path + ".mmclean.tmp";
			if (launcherOpen?.Invoke() == true) break;
			try
			{
				var holders = FileLocks.WhoHas(f.Path);
				if (holders.Count > 0) { log.Error($"Update guard: {f.Name} is open in {string.Join(", ", holders)} - not changed."); continue; }
				SafeFile.Delete(tmp);
				File.Copy(f.Backup, tmp);
				SafeFile.Writable(tmp);   // a read-only backup would hand that on: it couldn't be deleted, and the launcher couldn't update the archive
				if (launcherOpen?.Invoke() == true) { SafeFile.Delete(tmp); break; }
				if (!SwapManager.SameStamp(Stamp(f.Path), f.Found))
				{
					SafeFile.Delete(tmp);
					log.Warning($"Update guard: {f.Name} has been changed by another program meanwhile - left as it is.");
					continue;
				}
				SafeFile.Writable(f.Path);   // write-protected since the patch: it couldn't be replaced, and OPEN LAUNCHER would refuse every time
				File.Move(tmp, f.Path, overwrite: true);
				j.Remove(f.Rel);
				n++;
				log.Log($"Update guard: {f.Name} - clean copy put back ({f.Why}).");
			}
			catch (Exception ex)
			{
				log.Error($"Update guard: could not put back a clean {f.Name}: {ex.Message}");
				try { SafeFile.Delete(tmp); } catch { }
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
		string listFile = Path.Combine(assets, "assets_shared.swtor.metafile.json");
		FileList(("a.tor", 100), ("b.tor", 100), ("c.tor", 100), ("d.tor", 100), ("e.tor", 100), ("LoadingScreen.jpg", 100));
		File.WriteAllBytes(A("LoadingScreen.jpg"), Bytes(140, 3));   // rotated by the loading screen handler: not an archive, never flagged
		File.WriteAllBytes(A("a.tor"), Bytes(100, 1)); File.WriteAllBytes(Path.Combine(backup, "a.tor"), Bytes(100, 9));
		File.WriteAllBytes(A("b.tor"), Bytes(100, 1)); File.WriteAllBytes(Path.Combine(backup, "b.tor"), Bytes(90, 9));
		File.WriteAllBytes(A("c.tor"), Bytes(130, 1));
		File.WriteAllBytes(A("d.tor"), Bytes(100, 9));
		File.WriteAllBytes(A("e.tor"), Bytes(120, 1)); File.WriteAllBytes(A("e.tor") + StuckUpdateFix.PartialExt, Bytes(10, 0));
		File.SetLastWriteTimeUtc(A("e.tor") + StuckUpdateFix.PartialExt, File.GetLastWriteTimeUtc(listFile).AddDays(-1));   // a leftover from before the list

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

		// it has repaired one of two before the patch was through: only the other one is modded
		long[] was = Stamp(A("a.tor"));
		File.WriteAllBytes(A("a.tor"), Bytes(100, 9));
		File.SetLastWriteTimeUtc(A("a.tor"), DateTime.UtcNow.AddMinutes(6));
		g.RecordPatched(new[] { A("a.tor"), A("d.tor") }, p => p == A("a.tor") ? was : Stamp(p));
		names = string.Join(",", g.Check().Select(f => f.Name));
		Check("an archive that was repaired during the patch doesn't count as modded", names == "d.tor", names);
		File.SetLastWriteTimeUtc(A("d.tor"), DateTime.UtcNow.AddMinutes(7));

		// stale backup: the live archive is the current clean version and nothing patched it since
		File.WriteAllBytes(A("b.tor"), Bytes(100, 9));
		Check("older-version backup is replaced at the next patch", g.BackupIsStale(A("b.tor"), Path.Combine(backup, "b.tor")));
		Check("current backup is kept", !g.BackupIsStale(A("a.tor"), Path.Combine(backup, "a.tor")));

		// a launcher is opened, or another program changes an archive, while the clean copies are being put back
		foreach (string n in new[] { "a.tor", "b.tor", "d.tor" })
		{
			File.WriteAllBytes(A(n), Bytes(100, 1));
			File.WriteAllBytes(Path.Combine(backup, n), Bytes(100, 9));
		}
		g.RecordPatched(new[] { A("a.tor"), A("b.tor"), A("d.tor") });
		string Now() => string.Join(",", new[] { "a.tor", "b.tor", "d.tor" }.Select(n => File.ReadAllBytes(A(n))[0])) + (Directory.GetFiles(assets, "*.tmp").Length > 0 ? " and a .tmp" : "");
		int asked = 0;
		restored = g.RestoreClean(g.Check(), null, () => ++asked > 2);   // it asks twice for each archive
		Check("a launcher is opened after the first archive: the rest is left to it, nothing more is copied", restored == 1 && Now() == "9,1,1" && asked == 3, Now() + ", asked " + asked);
		names = string.Join(",", g.Check().Select(f => f.Name));
		Check("...and those are still known as modded", names == "b.tor,d.tor", names);
		asked = 0;
		restored = g.RestoreClean(g.Check(), null, () => ++asked > 1);
		Check("it is opened during the copying: that copy isn't put in any more", restored == 0 && Now() == "9,1,1", Now());
		asked = 0;
		restored = g.RestoreClean(g.Check(), null, () => { if (++asked == 2) File.WriteAllBytes(A("b.tor"), Bytes(100, 7)); return false; });
		Check("an archive that has changed since the check is left as it is, the others are put back", restored == 1 && Now() == "9,7,9", Now());

		// the same with read-only backups: the copy of one is read-only too
		foreach (string n in new[] { "a.tor", "b.tor", "d.tor" }) { File.WriteAllBytes(A(n), Bytes(100, 1)); new FileInfo(Path.Combine(backup, n)).IsReadOnly = true; }
		g.RecordPatched(new[] { A("a.tor"), A("b.tor"), A("d.tor") });
		asked = 0;
		g.RestoreClean(g.Check(), null, () => ++asked > 1);
		Check("read-only backups, a launcher is opened during the copying: nothing is left behind", Now() == "1,1,1", Now());
		File.WriteAllBytes(A("b.tor") + ".mmclean.tmp", Bytes(10, 5)); new FileInfo(A("b.tor") + ".mmclean.tmp").IsReadOnly = true;   // left by the version before
		asked = 0;
		restored = g.RestoreClean(g.Check(), null, () => { if (++asked == 2) File.WriteAllBytes(A("a.tor"), Bytes(100, 7)); return false; });
		Check("...nor when an archive has changed, and an old copy that lies there doesn't stop the others", restored == 2 && Now() == "7,9,9", Now());
		Check("the archives in the game folder aren't read-only then", !new FileInfo(A("b.tor")).IsReadOnly && !new FileInfo(A("d.tor")).IsReadOnly);
		foreach (string n in new[] { "a.tor", "b.tor" }) File.WriteAllBytes(A(n), Bytes(100, 1));
		new FileInfo(A("a.tor")).IsReadOnly = true;
		g.RecordPatched(new[] { A("a.tor"), A("b.tor") });
		restored = g.RestoreClean(g.Check());
		Check("an archive that was made read-only after the patch is put back too", restored == 2 && Now() == "9,9,9" && !new FileInfo(A("a.tor")).IsReadOnly, Now());
		foreach (string n in new[] { "a.tor", "b.tor", "d.tor" }) new FileInfo(Path.Combine(backup, n)).IsReadOnly = false;

		// a game update that isn't through: a is still modded by our patch, b is updated already (new size, old list), c is what the launcher is writing
		foreach (string f in Directory.GetFiles(assets)) File.Delete(f);
		FileList(("a.tor", 100), ("b.tor", 100), ("c.tor", 100));
		var listed = File.GetLastWriteTimeUtc(listFile);
		File.WriteAllBytes(A("a.tor"), Bytes(130, 1)); File.WriteAllBytes(A("b.tor"), Bytes(110, 2)); File.WriteAllBytes(A("c.tor") + StuckUpdateFix.PartialExt, Bytes(120, 0));
		File.SetLastWriteTimeUtc(A("c.tor") + StuckUpdateFix.PartialExt, listed.AddMinutes(1));
		g.RecordPatched(new[] { A("a.tor") });
		string Flagged() => string.Join(",", g.Check().Select(f => f.Name));
		Check("unfinished game update: an archive the launcher has updated isn't taken for modded, one our patch wrote is", UpdateUnfinished(game) && Flagged() == "a.tor", Flagged());
		File.Delete(A("c.tor") + StuckUpdateFix.PartialExt);
		Check("...also after FIX STUCK UPDATE has set the stuck one aside (it is missing then)", Flagged() == "a.tor", Flagged());
		File.WriteAllBytes(A("c.tor"), Bytes(100, 9)); File.WriteAllBytes(A("c.tor") + StuckUpdateFix.PartialExt, Bytes(120, 0));
		File.SetLastWriteTimeUtc(A("c.tor") + StuckUpdateFix.PartialExt, listed.AddDays(-1));
		Check("a leftover from before the list was written doesn't count: the wrong size is flagged again", !UpdateUnfinished(game) && Flagged() == "a.tor,b.tor", Flagged());
		FileList(("a.tor", 130), ("b.tor", 110), ("c.tor", 100));
		Check("the update is through (new list): the updated archive is clean", Flagged() == "a.tor", Flagged());

		try { Directory.Delete(root, true); } catch { }
		log.Insert(0, $"=== UPDATE GUARD: {pass} passed, {fail} failed{Environment.NewLine}");
		return log.ToString();
	}
}
