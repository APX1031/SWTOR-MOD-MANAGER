using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileChanger;

namespace ModManager;

// Two repairs for when a launcher update and the mods get in each other's way. Neither one ever uses
// backup\: the patch engine keeps the first backup of an archive forever, so after a game update those
// copies are an older game version. Handing one to the launcher makes it build a broken archive
// (seen 2026-12-03 with swtor_main_global_1.tor). Instead, broken files are moved into
// <game>\_broken_<date>\ and the launcher downloads clean copies. Nothing is deleted; once the game
// works that folder can go.
//
// FIX STUCK UPDATE: the launcher sits at "Updating  N MB remaining" forever. While updating it builds each
//   changed archive as <name>.tor.solidpartial. When it starts from a modded archive it can't produce the
//   file it expects, and rebuilds the same .solidpartial every few seconds. The fix sets aside that partial
//   and the archive it came from. It only runs when a partial was written in the last few minutes (an
//   update really is stuck). Partials that finished earlier are left alone.
//
// CHECK GAME ARCHIVES: an update applied over modded archives can "finish" and still leave them broken:
//   the launcher restores the original data but keeps the mod tool's file table. That table points at
//   data that is no longer there, which shows up as "Decompressed content size cannot be determined" in
//   the node pass and a game that never starts. The check reads every file table and flags an archive
//   when a table or an entry points outside the file, or a compressed entry doesn't start with a zstd frame.
static class StuckUpdateFix
{
	public const string PartialExt = ".solidpartial";

	// A .solidpartial written within this long of the newest one counts as part of the stuck retry loop.
	public static readonly TimeSpan StuckWindow = TimeSpan.FromSeconds(90);
	// ... and the newest one must be this recent, or nothing is stuck right now.
	public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(15);

	public sealed class Item
	{
		public string Partial = "";     // full path of the .solidpartial
		public string Target = "";      // the archive it becomes
		public DateTime Written;
		public string Name => Path.GetFileName(Target);
	}

	public sealed class Plan
	{
		public List<Item> Stuck { get; } = new();
		public List<Item> Finished { get; } = new();   // left for the launcher to finish
		public bool Empty => Stuck.Count == 0;
		public bool TooOld;                             // partials exist, but none was written recently
	}

	static IEnumerable<string> ArchiveDirs(string gameDir) =>
		new[] { Path.Combine(gameDir, "Assets"), Path.Combine(gameDir, "swtor", "retailclient") }.Where(Directory.Exists);

	public static Plan Find(string gameDir, DateTime? nowUtc = null)
	{
		var all = new List<Item>();
		foreach (string dir in ArchiveDirs(gameDir))
			foreach (string p in Directory.GetFiles(dir, "*" + PartialExt, SearchOption.TopDirectoryOnly))
				all.Add(new Item { Partial = p, Target = p.Substring(0, p.Length - PartialExt.Length), Written = File.GetLastWriteTimeUtc(p) });

		var plan = new Plan();
		if (all.Count == 0) return plan;
		DateTime newest = all.Max(i => i.Written);
		if ((nowUtc ?? DateTime.UtcNow) - newest > RecentWindow)
		{
			plan.TooOld = true;
			plan.Finished.AddRange(all);
			return plan;
		}
		foreach (var i in all.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
			(newest - i.Written <= StuckWindow ? plan.Stuck : plan.Finished).Add(i);
		return plan;
	}

	// Moves the stuck partials and their archives aside. Returns how many archives were dealt with.
	public static int Apply(Plan plan, string gameDir, ILogger log)
	{
		int n = 0;
		foreach (var i in plan.Stuck)
			if (SetAside(gameDir, log, i.Partial, i.Target)) { n++; log.Log($"{i.Name}: stuck update set aside - the launcher downloads a clean copy."); }
		return n;
	}

	public static string Describe(Plan plan)
	{
		var sb = new StringBuilder();
		sb.AppendLine("The launcher is stuck retrying:");
		foreach (var i in plan.Stuck) sb.AppendLine("   " + i.Name);
		if (plan.Finished.Count > 0)
		{
			sb.AppendLine();
			sb.AppendLine("Already finished, left alone:");
			foreach (var i in plan.Finished) sb.AppendLine("   " + i.Name);
		}
		return sb.ToString();
	}

	// ---- archive check ------------------------------------------------------------------------------------

	public sealed class Broken
	{
		public string Path = "";
		public string Why = "";
		public long Size;
		public string Name => System.IO.Path.GetFileName(Path);
	}

	// Test-server archives (swtor_test_*) are skipped: the live launcher never repairs them.
	public static List<Broken> CheckArchives(string gameDir, IProgress<(int done, int total)> progress = null)
	{
		var files = ArchiveDirs(gameDir)
			.SelectMany(d => Directory.GetFiles(d, "*.tor", SearchOption.TopDirectoryOnly))
			.Where(f => !System.IO.Path.GetFileName(f).StartsWith("swtor_test_", StringComparison.OrdinalIgnoreCase))
			.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
		var broken = new List<Broken>();
		for (int k = 0; k < files.Count; k++)
		{
			string why = CheckArchive(files[k]);
			if (why != null) broken.Add(new Broken { Path = files[k], Why = why, Size = new FileInfo(files[k]).Length });
			progress?.Report((k + 1, files.Count));
		}
		return broken;
	}

	static readonly byte[] ZstdMagic = { 0x28, 0xB5, 0x2F, 0xFD };

	// null when the archive looks whole, otherwise a short reason.
	public static string CheckArchive(string path)
	{
		try
		{
			using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
			using var br = new BinaryReader(fs);
			long length = fs.Length;
			if (length < 28 || br.ReadUInt32() != 0x0050594D) return "not a .tor archive";
			fs.Position = 12;
			ulong table = br.ReadUInt64();
			int bad = 0, tables = 0;
			string first = null;
			var magic = new byte[4];
			while (table != 0)
			{
				if (++tables > 100_000) return "file table loops";
				if ((long)table + 12 > length) return "a file table lies past the end of the file";
				fs.Position = (long)table;
				uint capacity = br.ReadUInt32();
				ulong next = br.ReadUInt64();
				if ((long)table + 12 + 34L * capacity > length) return "a file table runs past the end of the file";
				byte[] rows = br.ReadBytes((int)(34 * capacity));
				for (int i = 0; i < capacity; i++)
				{
					int r = 34 * i;
					ulong offset = BitConverter.ToUInt64(rows, r);
					uint meta = BitConverter.ToUInt32(rows, r + 8);
					uint stored = BitConverter.ToUInt32(rows, r + 12);
					ulong hash = BitConverter.ToUInt64(rows, r + 20);
					ushort compression = BitConverter.ToUInt16(rows, r + 32);
					if (hash == 0) continue;
					if (offset + meta + stored > (ulong)length) { bad++; first ??= "an entry points past the end of the file"; continue; }
					if (compression != 1 || stored < 4) continue;
					fs.Position = (long)(offset + meta);
					if (fs.Read(magic, 0, 4) != 4 || !magic.SequenceEqual(ZstdMagic)) { bad++; first ??= "entries point at the wrong data"; }
				}
				table = next;
			}
			return bad == 0 ? null : $"{first} ({bad} entr{(bad == 1 ? "y" : "ies")})";
		}
		catch (Exception ex) { return "could not be read: " + ex.Message; }
	}

	public static int SetAsideBroken(IEnumerable<Broken> broken, string gameDir, ILogger log)
	{
		int n = 0;
		foreach (var b in broken)
			if (SetAside(gameDir, log, b.Path, b.Path + PartialExt)) { n++; log.Log($"{b.Name}: set aside ({b.Why}) - the launcher downloads a clean copy."); }
		return n;
	}

	// ---- moving files aside -------------------------------------------------------------------------------

	public static string QuarantineDir(string gameDir) => Path.Combine(gameDir, "_broken_" + DateTime.Now.ToString("yyyy-MM-dd"));

	// Moves whichever of the files exist into the quarantine folder. False if any of them could not be moved.
	internal static bool SetAside(string gameDir, ILogger log, params string[] paths)
	{
		var present = paths.Where(File.Exists).ToArray();
		if (present.Length == 0) return true;
		var holders = FileLocks.WhoHas(present);
		if (holders.Count > 0)
		{
			log.Error($"{Path.GetFileName(present[0])}: still open in {string.Join(", ", holders)} - not changed. Close it and try again.");
			return false;
		}
		string dir = QuarantineDir(gameDir);
		bool ok = true;
		foreach (string p in present)
		{
			try
			{
				Directory.CreateDirectory(dir);
				string dest = Path.Combine(dir, Path.GetFileName(p));
				for (int k = 2; File.Exists(dest); k++) dest = Path.Combine(dir, Path.GetFileName(p) + "." + k);
				File.Move(p, dest);   // same drive: instant, and nothing is lost
			}
			catch (Exception ex) { ok = false; log.Error($"{Path.GetFileName(p)}: could not be moved aside - {ex.Message}"); }
		}
		return ok;
	}

	// ---- --swaptest: runs on a fake game folder inside the sandbox ----------------------------------------

	public static string SelfTest()
	{
		var log = new StringBuilder();
		int pass = 0, fail = 0;
		void Check(string name, bool ok, string detail = null)
		{
			if (ok) pass++; else fail++;
			log.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (string.IsNullOrEmpty(detail) ? "" : "  //  " + detail));
		}

		string root = Path.Combine(AppPaths.FileChangerRoot, "fakegame_stuck");
		if (Directory.Exists(root)) Directory.Delete(root, true);
		string game = Path.Combine(root, "game"), assets = Path.Combine(game, "Assets");
		Directory.CreateDirectory(assets);
		Directory.CreateDirectory(Path.Combine(game, "swtor", "retailclient"));
		string quarantine = QuarantineDir(game);

		// ---- stuck update
		var now = DateTime.UtcNow;
		void Partial(string name, DateTime when)
		{
			string p = Path.Combine(assets, name + PartialExt);
			File.WriteAllBytes(p, new byte[100]);
			File.SetLastWriteTimeUtc(p, when);
		}
		Partial("swtor_main_gamedata_1.tor", now);                         // stuck
		Partial("swtor_main_zed_1.tor", now.AddSeconds(-20));              // stuck
		Partial("swtor_main_global_1.tor", now.AddMinutes(-10));           // finished long ago
		File.WriteAllBytes(Path.Combine(assets, "swtor_main_gamedata_1.tor"), new byte[] { 1, 2, 3 });

		var plan = Find(game);
		Check("finds the 2 recently written partials as stuck", plan.Stuck.Count == 2, string.Join(",", plan.Stuck.Select(i => i.Name)));
		Check("leaves the finished one alone", plan.Finished.Count == 1 && plan.Finished[0].Name == "swtor_main_global_1.tor");
		Check("nothing stuck when the newest partial is old", Find(game, now.AddMinutes(30)) is { Empty: true, TooOld: true });

		int n = Apply(plan, game, new NullLogger());
		Check("deals with both", n == 2, n.ToString());
		Check("stuck partial and its archive moved aside", !File.Exists(Path.Combine(assets, "swtor_main_gamedata_1.tor" + PartialExt))
			&& !File.Exists(Path.Combine(assets, "swtor_main_gamedata_1.tor"))
			&& File.Exists(Path.Combine(quarantine, "swtor_main_gamedata_1.tor"))
			&& File.Exists(Path.Combine(quarantine, "swtor_main_gamedata_1.tor" + PartialExt)));
		Check("finished partial untouched", File.Exists(Path.Combine(assets, "swtor_main_global_1.tor" + PartialExt)));
		Check("nothing to do on an empty folder", Find(Path.Combine(root, "nope")).Empty);

		// ---- archive check: fake MYP v6 archives
		static byte[] Archive(Func<long, (ulong off, uint meta, uint stored, ushort comp, byte[] data)[]> entries)
		{
			using var ms = new MemoryStream();
			using var w = new BinaryWriter(ms);
			w.Write(0x0050594Du); w.Write(6u); w.Write(0xFD23EC43u); w.Write(0UL); w.Write(0u); w.Write(0u);
			long dataStart = ms.Position;
			var list = entries(dataStart);
			foreach (var e in list) if (e.data != null) { ms.Position = (long)e.off; w.Write(e.data); }
			long table = ms.Length;
			ms.Position = table;
			w.Write((uint)list.Length); w.Write(0UL);
			ulong hash = 1;
			foreach (var e in list) { w.Write(e.off); w.Write(e.meta); w.Write(e.stored); w.Write(e.stored); w.Write(hash++); w.Write(0u); w.Write(e.comp); }
			ms.Position = 12; w.Write((ulong)table); w.Write(0u); w.Write((uint)list.Length);
			return ms.ToArray();
		}
		byte[] Frame(int size) { var b = new byte[size]; ZstdMagic.CopyTo(b, 0); return b; }
		var good = Archive(s => new[] { ((ulong)s, 0u, 64u, (ushort)1, Frame(64)), ((ulong)s + 64, 0u, 32u, (ushort)0, new byte[32]) });
		var shifted = Archive(s => new[] { ((ulong)s, 0u, 64u, (ushort)1, new byte[64]) });
		var pastEnd = Archive(s => new[] { ((ulong)s, 0u, 64u, (ushort)1, Frame(64)), ((ulong)s + 1_000_000, 0u, 64u, (ushort)1, (byte[])null) });
		File.WriteAllBytes(Path.Combine(assets, "swtor_main_good_1.tor"), good);
		File.WriteAllBytes(Path.Combine(assets, "swtor_main_shifted_1.tor"), shifted);
		File.WriteAllBytes(Path.Combine(assets, "swtor_main_pastend_1.tor"), pastEnd);
		File.WriteAllBytes(Path.Combine(assets, "swtor_test_main_x_1.tor"), shifted);   // test server: skipped
		var tableGone = (byte[])good.Clone();
		BitConverter.GetBytes((ulong)tableGone.Length + 500).CopyTo(tableGone, 12);
		File.WriteAllBytes(Path.Combine(assets, "swtor_main_tablegone_1.tor"), tableGone);

		Check("a whole archive passes", CheckArchive(Path.Combine(assets, "swtor_main_good_1.tor")) == null);
		var broken = CheckArchives(game);
		string names = string.Join(",", broken.Select(b => b.Name));
		Check("finds the 3 broken archives", broken.Count == 3 && names.Contains("shifted") && names.Contains("pastend") && names.Contains("tablegone"), names);
		Check("skips test-server archives", !names.Contains("swtor_test_"));
		int moved = SetAsideBroken(broken, game, new NullLogger());
		Check("broken archives moved aside", moved == 3 && broken.All(b => !File.Exists(b.Path) && File.Exists(Path.Combine(quarantine, b.Name))));
		Check("whole archive left in place", File.Exists(Path.Combine(assets, "swtor_main_good_1.tor")));

		try { Directory.Delete(root, true); } catch { }
		log.Insert(0, $"=== STUCK UPDATE FIX + ARCHIVE CHECK: {pass} passed, {fail} failed{Environment.NewLine}");
		return log.ToString();
	}
}
