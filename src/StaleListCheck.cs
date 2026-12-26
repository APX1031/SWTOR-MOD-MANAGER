using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileChanger;

namespace ModManager;

// STALE LIST CHECK: warns when a game update changed a file or node that a mod replaces WHOLE.
//
// A `replace` of a data file (string table, rules, area data, ...) or a `replacenode` swaps in a copy saved
// from the game version the mod was made on. When an update adds to that file - new NPC names in
// npc.stb, new weapon models in itmAppearanceDatatable - the old copy silently takes them away again
// (8.0, 2026-12-15: blank NPC names, MISSING GRANNY on every new weapon).
//
// How: after each patch, the clean original of every such target is fingerprinted from backup\ (the
// engine keeps those current after an update). data\stale_watch.json remembers the fingerprint the mod was
// last checked against, plus the replacement file's size and time:
//   - first time seen, or the mod's replacement file changed (rebuilt): remember the current original;
//   - original changed but the mod didn't: STALE, warned until the user marks it checked. Not when the mod's file is newer than the
//     changed archive: it was rebuilt after the update, and the backup was still the old one at that time.
// Art (textures, models, effects, sounds) is left out: a replaced model doesn't take anything else away.
sealed class StaleListCheck
{
	static readonly string[] ArtExt =
	{
		".dds", ".tex", ".gr2", ".mat", ".fxspec", ".prt", ".acb", ".bnk", ".wem", ".jba", ".jpg", ".png",
		".collision", ".lod", ".clo", ".mph", ".mag", ".emt", ".svy", ".fxe", ".fxa",
	};

	const string GlobalArchive = "swtor_main_global_1.tor";
	const int BucketLimit = 996;

	readonly ILogger log;
	public string BackupDir { get; set; } = AppPaths.BackupPath;
	public string WatchPath { get; set; } = AppPaths.Data("stale_watch.json");
	// the clean original each mod was last checked against, so a later update can be merged instead of
	// only flagged (the old version is gone from backup\ once the engine refreshes it after an update)
	public string BaseDir { get; set; } = AppPaths.Data("stale_base");

	public StaleListCheck(ILogger log) { this.log = log; }

	sealed class Watch
	{
		public string Game { get; set; } = "";   // fingerprint of the clean original
		public string Mod { get; set; } = "";    // size:ticks of the replacement file
		public string Base { get; set; } = "";   // fingerprint of the copy kept in BaseDir ("" = none)
	}

	// key -> reads the clean original's bytes; filled by Fingerprints for the targets it found
	Dictionary<string, Func<byte[]>> sources = new(StringComparer.OrdinalIgnoreCase);
	// key -> when its archive came into the game folder: the launcher writes that date, and the backup keeps it
	Dictionary<string, DateTime> since = new(StringComparer.OrdinalIgnoreCase);
	bool MadeSince(string key, string modFile) => since.TryGetValue(key, out var game) && File.Exists(modFile) && File.GetLastWriteTimeUtc(modFile) > game;

	public string BasePath(string key) => Path.Combine(BaseDir, Sha(Encoding.UTF8.GetBytes(key)) + ".bin");

	// keeps the clean original the record now points at; a failure only means no merge later
	void KeepBase(string key, Watch rec)
	{
		if (rec.Base == rec.Game && File.Exists(BasePath(key))) return;
		if (!sources.TryGetValue(key, out var read)) return;
		try
		{
			Directory.CreateDirectory(BaseDir);
			string path = BasePath(key), tmp = path + ".tmp";
			File.WriteAllBytes(tmp, read());
			File.Move(tmp, path, overwrite: true);
			rec.Base = rec.Game;
		}
		catch (Exception ex) { log.Warning("Stale list check: could not keep the original of " + key + ": " + ex.Message); }
	}

	public sealed class Stale
	{
		public string Key = "";       // "file:<path>" or "node:<name>"
		public string Target = "";
		public string ModFile = "";
		public int Line;
		public bool Gone;             // the game no longer has it at all
		public string Kind => Key.StartsWith("node:") ? "node" : "file";
	}

	public static bool IsWatched(string gamePath)
	{
		string ext = Path.GetExtension(gamePath).ToLowerInvariant();
		if (gamePath.EndsWith(".tiny.dds", StringComparison.OrdinalIgnoreCase)) return false;
		return ext.Length > 0 && !ArtExt.Contains(ext);
	}

	static string ModStamp(string file)
	{
		var fi = new FileInfo(file);
		return fi.Exists ? fi.Length + ":" + fi.LastWriteTimeUtc.Ticks : "missing";
	}

	// ---- watch file --------------------------------------------------------------------------------------

	Dictionary<string, Watch> Load()
	{
		try
		{
			if (File.Exists(WatchPath))
				return new Dictionary<string, Watch>(JsonSerializer.Deserialize<Dictionary<string, Watch>>(File.ReadAllText(WatchPath)) ?? new(), StringComparer.OrdinalIgnoreCase);
		}
		catch (Exception ex) { log.Warning("Stale list check: could not read " + Path.GetFileName(WatchPath) + " (" + ex.Message + ") - starting fresh."); }
		return new(StringComparer.OrdinalIgnoreCase);
	}

	void Save(Dictionary<string, Watch> w)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(WatchPath));
			string tmp = WatchPath + ".tmp";
			File.WriteAllText(tmp, JsonSerializer.Serialize(w, new JsonSerializerOptions { WriteIndented = true }));
			File.Move(tmp, WatchPath, overwrite: true);
		}
		catch (Exception ex) { log.Warning("Stale list check: could not save " + Path.GetFileName(WatchPath) + ": " + ex.Message); }
	}

	// ---- the check ---------------------------------------------------------------------------------------

	// Returns the watched replacements whose game original changed since the mod was last checked.
	public List<Stale> Check(Config config)
	{
		var targets = new List<(string Key, string Target, string ModFile, int Line)>();
		foreach (var (path, file) in config.changeList)
			if (IsWatched(path))
				targets.Add(("file:" + path.ToLowerInvariant(), path, file, config.lineNumberByGamePath.TryGetValue(path, out int n) ? n : 0));
		foreach (var (node, file) in config.nodeChangeList)
			targets.Add(("node:" + node, node, file, 0));
		if (targets.Count == 0) return new();

		var game = Fingerprints(targets.Where(t => t.Key.StartsWith("file:")).Select(t => t.Target),
		                        targets.Where(t => t.Key.StartsWith("node:")).Select(t => t.Target).ToHashSet(StringComparer.Ordinal),
		                        out bool nodesRead);

		var w = Load();
		var stale = new List<Stale>();
		bool dirty = false;
		var rebuilt = new List<string>();
		foreach (var t in targets)
		{
			bool isNode = t.Key.StartsWith("node:");
			if (isNode && !nodesRead) continue;                 // no clean global archive to compare with
			string have = game.TryGetValue(t.Key, out var h) ? h : null;
			string mod = ModStamp(t.ModFile);
			if (have == null && !isNode && !game.ContainsKey("#archives")) continue;
			bool newer = false;
			if (!w.TryGetValue(t.Key, out var rec) || rec.Mod != mod || (newer = have != rec.Game && MadeSince(t.Key, t.ModFile)))
			{
				if (newer) rebuilt.Add(Path.GetFileName(t.ModFile));
				// new, or the mod was rebuilt: assume it matches the game as it is now
				if (have != null) { w[t.Key] = rec = new Watch { Game = have, Mod = mod }; KeepBase(t.Key, rec); dirty = true; }
				continue;
			}
			// records from before originals were kept: keep it now, while the game still matches the mod
			if (have != null && have == rec.Game && rec.Base != have) { KeepBase(t.Key, rec); dirty |= rec.Base == have; }
			if (have == rec.Game) continue;
			stale.Add(new Stale { Key = t.Key, Target = t.Target, ModFile = t.ModFile, Line = t.Line, Gone = have == null });
		}
		if (rebuilt.Count > 0)
			log.Log($"Stale list check: a game update has changed what {rebuilt.Count} mod file(s) replace, but they are newer than that and count as rebuilt since: {string.Join(", ", rebuilt.Take(5))}{(rebuilt.Count > 5 ? ", ..." : "")}");
		if (dirty) Save(w);
		return stale;
	}

	// "I've checked these": the mods stay as they are and stop being flagged until the game changes them again.
	public void MarkChecked(Config config, IEnumerable<Stale> items)
	{
		var keys = items.ToList();
		var game = Fingerprints(keys.Where(k => k.Kind == "file").Select(k => k.Target),
		                        keys.Where(k => k.Kind == "node").Select(k => k.Target).ToHashSet(StringComparer.Ordinal), out _);
		var w = Load();
		foreach (var k in keys)
		{
			if (game.TryGetValue(k.Key, out var h)) { var rec = w[k.Key] = new Watch { Game = h, Mod = ModStamp(k.ModFile) }; KeepBase(k.Key, rec); }
			else w.Remove(k.Key);
		}
		Save(w);
	}

	// ---- fingerprints from the clean backups --------------------------------------------------------------

	readonly record struct Entry(ulong Offset, uint HeaderSize, uint Stored, uint Size, uint Crc, ushort Compression);

	static Dictionary<ulong, Entry> ReadTable(string archive, Func<ulong, bool> want)
	{
		var found = new Dictionary<ulong, Entry>();
		using var fs = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using var br = new BinaryReader(fs);
		if (br.ReadUInt32() != 0x0050594D) return found;
		br.ReadUInt32(); br.ReadUInt32();
		ulong table = br.ReadUInt64();
		while (table != 0)
		{
			fs.Position = (long)table;
			uint cap = br.ReadUInt32();
			table = br.ReadUInt64();
			for (int i = 0; i < cap; i++)
			{
				ulong off = br.ReadUInt64(); uint hs = br.ReadUInt32(); uint cs = br.ReadUInt32(); uint us = br.ReadUInt32();
				ulong hash = br.ReadUInt64(); uint crc = br.ReadUInt32(); ushort comp = br.ReadUInt16();
				if (off != 0 && want(hash)) found[hash] = new Entry(off, hs, cs, us, crc, comp);
			}
		}
		return found;
	}

	static byte[] ReadData(string archive, Entry e)
	{
		using var fs = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		fs.Position = (long)e.Offset + e.HeaderSize;
		var buf = new byte[e.Stored];
		fs.ReadExactly(buf);
		return e.Compression != 0 && e.Stored != e.Size ? Helpers.Decompress(buf) : buf;
	}

	static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA1.HashData(data));

	Dictionary<string, string> Fingerprints(IEnumerable<string> files, HashSet<string> nodes, out bool nodesRead)
	{
		var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		sources = new(StringComparer.OrdinalIgnoreCase);
		since = new(StringComparer.OrdinalIgnoreCase);
		nodesRead = false;
		if (!Directory.Exists(BackupDir)) return result;
		var archives = Directory.GetFiles(BackupDir, "*.tor");
		if (archives.Length > 0) result["#archives"] = "";

		// files: size + checksum straight from the file tables, no data read
		var byHash = files.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToDictionary(f => Helpers.FileNameToHash(f.ToLowerInvariant()), f => "file:" + f.ToLowerInvariant());
		if (byHash.Count > 0)
			foreach (string a in archives)
			{
				try
				{
					foreach (var (hash, e) in ReadTable(a, byHash.ContainsKey))
					{
						result[byHash[hash]] = e.Size + ":" + e.Crc.ToString("X8");
						string archive = a; var entry = e;
						sources[byHash[hash]] = () => ReadData(archive, entry);
						since[byHash[hash]] = File.GetLastWriteTimeUtc(archive);
					}
				}
				catch (Exception ex) { log.Warning("Stale list check: could not read " + Path.GetFileName(a) + ": " + ex.Message); }
			}

		// nodes: each node's own bytes inside the clean bucket files
		string global = Path.Combine(BackupDir, GlobalArchive);
		if (nodes.Count > 0 && File.Exists(global))
		{
			try
			{
				var bucketHashes = new HashSet<ulong>(Enumerable.Range(0, BucketLimit + 1)
					.Select(i => Helpers.FileNameToHash("/resources/systemgenerated/buckets/" + i + ".bkt")));
				foreach (var e in ReadTable(global, bucketHashes.Contains).Values)
					foreach (var (name, fp, bytes) in NodesIn(ReadData(global, e), nodes))
					{
						result["node:" + name] = fp;
						sources["node:" + name] = () => bytes;
						since["node:" + name] = File.GetLastWriteTimeUtc(global);
					}
				nodesRead = true;
			}
			catch (Exception ex) { log.Warning("Stale list check: could not read the node buckets: " + ex.Message); }
		}
		return result;
	}

	// ---- --swaptest ---------------------------------------------------------------------------------------

	sealed class Recorder : ILogger   // for the test
	{
		public readonly List<string> Lines = new();
		public void Log(object message, LogLevel level = LogLevel.Info) => Lines.Add(message + "");
		public void Error(object message) => Lines.Add(message + "");
		public void Warning(object message) => Lines.Add(message + "");
		public void Debug(object message) { }
		public void Flush() { }
	}

	public static string SelfTest()
	{
		var log = new StringBuilder();
		int pass = 0, fail = 0;
		void Check(string name, bool ok, string detail = null)
		{
			if (ok) pass++; else fail++;
			log.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (string.IsNullOrEmpty(detail) ? "" : "  //  " + detail));
		}

		string root = Path.Combine(AppPaths.FileChangerRoot, "fakegame_stale");
		if (Directory.Exists(root)) Directory.Delete(root, true);
		string backup = Path.Combine(root, "backup"), mods = Path.Combine(root, "mods");
		Directory.CreateDirectory(backup);
		Directory.CreateDirectory(mods);

		// a .bkt with one DBLB of named nodes (layout as read by NodesIn and the engine)
		byte[] Bucket(params (string name, byte fill)[] nodes)
		{
			var body = new MemoryStream();
			foreach (var (name, fill) in nodes)
			{
				var e = new MemoryStream();
				e.Write(new byte[4]);                  // length, set below
				e.Write(new byte[46]);
				e.Write(Encoding.ASCII.GetBytes(name)); e.WriteByte(0);
				e.Write(Enumerable.Repeat(fill, 20).ToArray());
				var b = e.ToArray();
				BitConverter.GetBytes(b.Length).CopyTo(b, 0);
				body.Write(b);
			}
			var o = new MemoryStream();
			var w = new BinaryWriter(o);
			w.Write(0x4B554250u); w.Write((ushort)2); w.Write((ushort)5);
			w.Write(12u); w.Write(0x424C4244u); w.Write(1u); w.Write(0u);              // empty first DBLB
			w.Write((uint)(8 + body.Length)); w.Write(0x424C4244u); w.Write(2u);       // the node DBLB
			w.Write(body.ToArray());
			return o.ToArray();
		}

		// a MYP archive holding uncompressed files
		void Archive(string name, params (string path, byte[] data)[] files)
		{
			var o = new MemoryStream();
			var w = new BinaryWriter(o);
			w.Write(0x0050594Du); w.Write(6u); w.Write(0xFD23EC43u);
			w.Write(40UL); w.Write((uint)files.Length); w.Write((uint)files.Length);
			while (o.Length < 40) w.Write((byte)0);
			long dataAt = 40 + 12 + 34L * files.Length;
			w.Write((uint)files.Length); w.Write(0UL);
			foreach (var (path, data) in files)
			{
				ulong h = Helpers.FileNameToHash(path);
				w.Write((ulong)dataAt); w.Write(0u); w.Write((uint)data.Length); w.Write((uint)data.Length);
				w.Write(h); w.Write((uint)data.Sum(x => x) * 2654435761u); w.Write((ushort)0);
				dataAt += data.Length;
			}
			foreach (var (_, data) in files) w.Write(data);
			File.WriteAllBytes(Path.Combine(backup, name), o.ToArray());
		}

		const string stb = "/resources/en-us/str/npc.stb", tex = "/resources/art/thing_d.dds", bkt = "/resources/systemgenerated/buckets/7.bkt";
		void Game(byte stbFill, byte nodeFill)
		{
			Archive("swtor_en-us_global_1.tor", (stb, Enumerable.Repeat(stbFill, 64).ToArray()), (tex, new byte[] { 1, 2, 3 }));
			Archive(GlobalArchive, (bkt, Bucket(("itmAppearanceDatatable", nodeFill), ("some.other.node", 9))));
		}
		string ModFile(string n, string text) { string p = Path.Combine(mods, n); File.WriteAllText(p, text); return p; }

		var cfg = new Config();
		cfg.changeList[stb] = ModFile("npc.stb", "pet name");
		cfg.changeList[tex] = ModFile("thing_d.dds", "texture");
		cfg.lineNumberByGamePath[stb] = 1976;
		cfg.nodeChangeList["itmAppearanceDatatable"] = ModFile("table.node", "saber");
		var c = new StaleListCheck(new NullLogger()) { BackupDir = backup, WatchPath = Path.Combine(root, "watch.json"), BaseDir = Path.Combine(root, "base") };

		Check("art is not watched, data files are", !IsWatched(tex) && !IsWatched("/a/b.tiny.dds") && IsWatched(stb) && IsWatched("/resources/art/dynamic/testrules.rul"));

		Game(1, 1);
		Check("first patch only remembers the game as it is", c.Check(cfg).Count == 0);
		Check("clean originals kept for a later merge (file and node, not art)",
			File.Exists(c.BasePath("file:" + stb)) && File.ReadAllBytes(c.BasePath("file:" + stb)).SequenceEqual(Enumerable.Repeat((byte)1, 64))
			&& File.Exists(c.BasePath("node:itmAppearanceDatatable")) && !File.Exists(c.BasePath("file:" + tex)));
		Check("unchanged game: nothing flagged", c.Check(cfg).Count == 0);

		Game(2, 2);   // a game update changes the name table and the node
		var stale = c.Check(cfg);
		string found = string.Join(",", stale.Select(s => s.Target).OrderBy(s => s, StringComparer.Ordinal));
		Check("game update: both whole-copy mods flagged", found == stb + ",itmAppearanceDatatable", found);
		Check("line number reported for file lines", stale.Any(s => s.Target == stb && s.Line == 1976));
		Check("still flagged on the next patch (REMIND ME)", c.Check(cfg).Count == 2);
		Check("while flagged, the kept original stays the version the mod was made on", File.ReadAllBytes(c.BasePath("file:" + stb)).All(x => x == 1));

		c.MarkChecked(cfg, stale.Where(s => s.Kind == "node"));
		Check("MARK CHECKED clears only what was marked", c.Check(cfg).Select(s => s.Target).SequenceEqual(new[] { stb }));

		File.WriteAllText(cfg.changeList[stb], "pet name, rebuilt on the new table");
		File.SetLastWriteTimeUtc(cfg.changeList[stb], DateTime.UtcNow.AddMinutes(1));
		Check("rebuilding the mod's file clears it", c.Check(cfg).Count == 0);
		Check("rebuilt mod: the new original is kept", File.ReadAllBytes(c.BasePath("file:" + stb)).All(x => x == 2));

		Archive(GlobalArchive, (bkt, Bucket(("some.other.node", 9))));
		var gone = c.Check(cfg);
		Check("node removed from the game: flagged as gone", gone.Count == 1 && gone[0].Gone);

		// The mods were rebuilt after an update, and patched in while the backups were still of the version before: the record has the old original.
		var day = new DateTime(2026, 12, 23, 22, 0, 0, DateTimeKind.Utc);
		void Dates(DateTime archives, DateTime made)
		{
			foreach (string a in Directory.GetFiles(backup)) File.SetLastWriteTimeUtc(a, archives);
			foreach (string m in new[] { cfg.changeList[stb], cfg.nodeChangeList["itmAppearanceDatatable"] }) File.SetLastWriteTimeUtc(m, made);
		}
		var said = new Recorder();
		c = new StaleListCheck(said) { BackupDir = backup, WatchPath = c.WatchPath, BaseDir = c.BaseDir };
		Game(3, 3); Dates(day.AddDays(-9), day.AddHours(2));
		c.Check(cfg);
		Game(4, 4); Dates(day, day.AddHours(2));   // now the backups are renewed
		stale = c.Check(cfg);
		Check("rebuilt after the update, but recorded with an old backup: not flagged", stale.Count == 0, string.Join(",", stale.Select(s => s.Target)));
		Check("...and the record has the new original", File.ReadAllBytes(c.BasePath("file:" + stb)).All(x => x == 4));
		int Told() => said.Lines.Count(l => l.Contains("count as rebuilt since"));
		c.Check(cfg);
		Check("...and the console names both, once", Told() == 1 && said.Lines.Any(l => l.Contains("what 2 mod file(s) replace") && l.EndsWith("npc.stb, table.node")), string.Join(" | ", said.Lines));
		Game(5, 5); Dates(day.AddDays(9), day.AddHours(2));
		Check("the next update: both are older than it, both flagged", c.Check(cfg).Count == 2 && Told() == 1);

		// read-only pass over the real backups: the fingerprints are found where the 8.0 fixes were made
		if (Directory.Exists(AppPaths.BackupPath) && File.Exists(Path.Combine(AppPaths.BackupPath, GlobalArchive)))
		{
			var real = new StaleListCheck(new NullLogger()) { WatchPath = Path.Combine(root, "real_watch.json"), BaseDir = Path.Combine(root, "real_base") };
			var rc = new Config();
			rc.changeList[stb] = cfg.changeList[stb];
			rc.nodeChangeList["itmAppearanceDatatable"] = cfg.nodeChangeList["itmAppearanceDatatable"];
			var sw = System.Diagnostics.Stopwatch.StartNew();
			int n = real.Check(rc).Count;
			string json = File.Exists(real.WatchPath) ? File.ReadAllText(real.WatchPath) : "";
			Check("real backups: npc.stb and itmAppearanceDatatable fingerprinted", n == 0 && json.Contains("file:" + stb) && json.Contains("node:itmAppearanceDatatable"),
				$"{sw.ElapsedMilliseconds} ms, flagged {n}, watch: {json.Replace(Environment.NewLine, " ")}");
		}

		try { Directory.Delete(root, true); } catch { }
		log.Insert(0, $"=== STALE LIST CHECK: {pass} passed, {fail} failed{Environment.NewLine}");
		return log.ToString();
	}

	// Walks a .bkt file (see docs\bkt.txt): PBUK header, an empty DBLB, then the DBLB of nodes.
	static IEnumerable<(string Name, string Fingerprint, byte[] Bytes)> NodesIn(byte[] b, HashSet<string> wanted)
	{
		if (b.Length < 36 || BitConverter.ToUInt32(b, 0) != 0x4B554250) yield break;
		int first = (int)BitConverter.ToUInt32(b, 8);
		int lenPos = 12 + first;
		int start = lenPos + 4;
		int end = start + (int)BitConverter.ToUInt32(b, lenPos);
		int pos = start + 8;   // DBLB tag + version
		while (pos + 4 < end && pos + 4 <= b.Length)
		{
			int len = (int)BitConverter.ToUInt32(b, pos);
			if (len <= 0 || pos + len > b.Length) yield break;
			int n = pos + 50, z = n;
			while (z < pos + len && b[z] != 0) z++;
			string name = Encoding.ASCII.GetString(b, n, z - n);
			if (wanted.Contains(name)) yield return (name, len + ":" + Sha(b.AsSpan(pos, len)), b.AsSpan(pos, len).ToArray());
			pos += len;
			pos += (8 - (pos - start) % 8) % 8;   // entries are 8-byte aligned from the DBLB start, like the engine reads them
		}
	}
}
