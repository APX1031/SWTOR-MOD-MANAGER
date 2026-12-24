using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileChanger;

namespace ModManager;

// "BROKEN": problem lines are parked in their own category, one group per mod they came from:
//
//   #-----------BROKEN-----------
//   #[BROKEN 3] Swap OEM STATIC BARRIER icon with RED BARRIER icon : from DREAD GUARD - missing file
//   replace /resources/gfx/icons/... red_barrier.dds
//
// data\broken_lines.json remembers where each line was (category, mod, and the line it sat
// under). Once a line is fixed (its file shows up in files\, its path gets an extension, or a
// later patch applies it) it goes back to exactly that spot.

sealed class BrokenLine
{
	public string Raw { get; set; } = "";       // as it is now (edits in BROKEN are followed)
	public string Anchor { get; set; }           // the nearest line above it that stayed behind
	public int Order { get; set; }
	public string Reason { get; set; } = "";
	public DateTime MovedAt { get; set; }
}

sealed class BrokenGroup
{
	public int Id { get; set; }
	public string CatKey { get; set; } = "";
	public string CatName { get; set; } = "";
	public string ModTitle { get; set; }         // null when the lines came from an untitled block
	public string GroupTitle { get; set; } = "";
	public List<BrokenLine> Lines { get; set; } = new();
}

sealed class BrokenState
{
	public int NextId { get; set; } = 1;
	public List<BrokenGroup> Groups { get; set; } = new();
	public DateTime LastPatch { get; set; }
	public List<string> LastPatchErrors { get; set; } = new();
}

static class Broken
{
	public const string CategoryName = "BROKEN";
	public const string FailedInPatch = "failed in last patch";
	static readonly Regex Tag = new(@"^\[BROKEN (\d+)\]\s*", RegexOptions.Compiled);
	static string FilePath => AppPaths.Data("broken_lines.json");

	public static BrokenState State { get; private set; } = Load();

	static BrokenState Load()
	{
		try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<BrokenState>(File.ReadAllText(FilePath)) ?? new() : new(); }
		catch { return new(); }
	}

	public static void Save()
	{
		try { File.WriteAllText(FilePath, Serialize()); } catch { }
	}

	public static string Serialize() => JsonSerializer.Serialize(State, new JsonSerializerOptions { WriteIndented = true });

	public static void Restore(string json)
	{
		try { State = JsonSerializer.Deserialize<BrokenState>(json) ?? new(); } catch { State = new(); }
		Save();
	}

	public static int Waiting => State.Groups.Sum(g => g.Lines.Count);

	// why a line counts as broken, or null
	public static string Problem(SLine l)
	{
		if (!l.IsDirective) return null;
		if (l.File.Length == 0) return "no replacement file";
		if (l.FileMissing) return "missing file";
		if (l.Issue == SettingsIssueKind.MissingExtension) return "no extension";
		if (State.LastPatchErrors.Contains(l.Raw.Trim())) return FailedInPatch;
		return null;
	}

	static bool StillBroken(SLine l, BrokenLine e)
	{
		if (l.File.Length == 0 || l.FileMissing || l.Issue == SettingsIssueKind.MissingExtension) return true;
		// a line parked for failing a patch is only cleared by a later patch that applies it
		if (e.Reason == FailedInPatch && State.LastPatch <= e.MovedAt) return true;
		return State.LastPatchErrors.Contains(l.Raw.Trim());
	}

	public static List<SLine> Candidates(SettingsDocument doc) =>
		doc.Lines.Where(l => l.Active && l.Mod != null && !l.Mod.Category.Implicit && l.Mod.Category.Key != CategoryName && Problem(l) != null).ToList();

	static ModEntry FindGroupMod(SettingsDocument doc, int id) =>
		doc.FindCategory(CategoryName)?.Mods.FirstOrDefault(m => !m.Untitled && Tag.Match(m.Title) is { Success: true } t && int.Parse(t.Groups[1].Value) == id);

	// ---- park ---------------------------------------------------------------------------------------

	public static int MoveToBroken(SettingsDocument doc)
	{
		var lines = Candidates(doc);
		if (lines.Count == 0) return 0;
		var moved = new HashSet<int>(lines.Select(l => l.Index));
		var groups = new List<BrokenGroup>();
		var now = DateTime.Now;

		foreach (var grp in lines.GroupBy(l => l.Mod))
		{
			var m = grp.Key;
			var cat = m.Category;
			var g = new BrokenGroup
			{
				Id = State.NextId++,
				CatKey = cat.Key,
				CatName = cat.Name,
				ModTitle = m.Untitled ? null : m.Title,
				GroupTitle = m.Untitled ? SettingsDocument.CleanTitle(m.DisplayTitle.Replace("·", "-")) : m.Title,
			};
			int order = 0;
			foreach (var l in grp)
			{
				string anchor = null;
				for (int i = l.Index - 1; i >= cat.HeaderIndex; i--)
					if (!moved.Contains(i) && doc.Raw[i].Trim().Length > 0) { anchor = doc.Raw[i]; break; }
				g.Lines.Add(new BrokenLine { Raw = l.Raw, Anchor = anchor, Order = order++, Reason = Problem(l), MovedAt = now });
			}
			groups.Add(g);
		}

		foreach (int i in moved.OrderByDescending(x => x)) doc.Raw.RemoveAt(i);
		doc.Reparse();
		if (doc.FindCategory(CategoryName) == null) doc.AddCategory(CategoryName);

		doc.InsertMods(doc.FindCategory(CategoryName), groups.Select(g =>
			($"[BROKEN {g.Id}] {g.GroupTitle}", $"from {g.CatName} - {string.Join(", ", g.Lines.Select(x => x.Reason).Distinct())}", g.Lines.Select(x => x.Raw).ToList())).ToList());
		State.Groups.AddRange(groups);
		return lines.Count;
	}

	// ---- return -------------------------------------------------------------------------------------

	// Puts every fixed line back where it came from. Returns how many went back; messages say where to.
	public static int ReturnFixed(SettingsDocument doc, List<string> messages)
	{
		var cat = doc.FindCategory(CategoryName);
		if (cat == null)
		{
			// the BROKEN category was deleted by hand: nothing left to track. A list without any lines is another matter:
			// settings.txt could not be read yet (in use when the program started), and the lines are still in there
			if (doc.Raw.Count > 0) State.Groups.Clear();
			return 0;
		}

		var work = new List<(BrokenGroup g, List<BrokenLine> lines)>();
		foreach (var m in cat.Mods)
		{
			if (m.Untitled) continue;
			var t = Tag.Match(m.Title);
			if (!t.Success) continue;
			var g = State.Groups.FirstOrDefault(x => x.Id == int.Parse(t.Groups[1].Value));
			if (g == null) continue;

			// pair the lines in the file with what we remember: same text first, then by order (edited lines)
			var entries = g.Lines.OrderBy(e => e.Order).ToList();
			var pairs = new List<(SLine l, BrokenLine e)>();
			var unmatched = new List<SLine>();
			foreach (var l in m.Directives)
			{
				var e = entries.FirstOrDefault(x => x.Raw == l.Raw);
				if (e != null) { entries.Remove(e); pairs.Add((l, e)); }
				else unmatched.Add(l);
			}
			foreach (var l in unmatched)
			{
				if (entries.Count == 0) break;
				pairs.Add((l, entries[0]));
				entries.RemoveAt(0);
			}
			foreach (var e in entries) g.Lines.Remove(e);   // deleted from BROKEN by hand
			foreach (var (l, e) in pairs) e.Raw = l.Raw;

			var fixedLines = pairs.Where(p => !StillBroken(p.l, p.e)).Select(p => p.e).OrderBy(e => e.Order).ToList();
			if (fixedLines.Count > 0) work.Add((g, fixedLines));
		}

		int returned = 0;
		foreach (var (g, fixedLines) in work)
		{
			// out of BROKEN (one reparse per group)
			var bm = FindGroupMod(doc, g.Id);
			if (bm != null)
			{
				var drop = new HashSet<int>();
				foreach (var e in fixedLines)
				{
					var l = bm.Directives.FirstOrDefault(d => d.Raw == e.Raw && !drop.Contains(d.Index));
					if (l != null) drop.Add(l.Index);
				}
				foreach (int i in drop.OrderByDescending(x => x)) doc.Raw.RemoveAt(i);
				doc.Reparse();
			}
			var left = FindGroupMod(doc, g.Id);
			if (left != null && left.Directives.Count == 0) doc.RemoveMod(left);

			// back home
			string where = PutBack(doc, g, fixedLines);
			foreach (var e in fixedLines) g.Lines.Remove(e);
			returned += fixedLines.Count;
			messages.Add($"BROKEN: {fixedLines.Count} fixed line(s) returned to {where}");
		}

		State.Groups.RemoveAll(g => g.Lines.Count == 0 || FindGroupMod(doc, g.Id) == null);
		var bc = doc.FindCategory(CategoryName);
		if (bc != null && bc.Mods.Count == 0) doc.RemoveCategory(bc);
		return returned;
	}

	static string PutBack(SettingsDocument doc, BrokenGroup g, List<BrokenLine> lines)
	{
		ModCategory Cat() => doc.FindCategory(g.CatKey)
		                     ?? doc.Categories.FirstOrDefault(c => !c.Implicit && string.Equals(c.Name, g.CatName, StringComparison.OrdinalIgnoreCase));
		ModEntry Mod()
		{
			if (g.ModTitle == null) return null;
			// the mod may have been moved to another category since
			return Cat()?.Mods.FirstOrDefault(m => m.Title == g.ModTitle)
			       ?? doc.AllMods.FirstOrDefault(m => m.Title == g.ModTitle && m.Category.Key != CategoryName);
		}

		if (Cat() == null && Mod() == null) doc.AddCategory(g.CatName);

		if (g.ModTitle != null && Mod() == null)
		{
			// the mod itself is gone: recreate it at the end of its category
			doc.InsertMod(Cat(), g.ModTitle, "", lines.Select(e => e.Raw).ToList());
			return $"{g.CatName} / {g.ModTitle} (recreated)";
		}

		// positions are worked out on the file as it is now, then inserted bottom-up in one go
		var mod = Mod();
		var cat = mod?.Category ?? Cat();
		int lo = Math.Max(0, mod?.Start ?? cat.HeaderIndex), hi = mod?.End ?? cat.End;
		var inserts = new List<(int Pos, int Seq, string Raw)>();
		var leftover = new List<string>();
		for (int k = 0; k < lines.Count; k++)
		{
			var e = lines[k];
			int pos = -1;
			if (e.Anchor != null)
				for (int i = lo; i < hi; i++)
					if (doc.Raw[i] == e.Anchor) { pos = i + 1; break; }
			if (pos < 0 && mod != null) pos = mod.End;
			if (pos < 0) leftover.Add(e.Raw);    // untitled block whose neighbour vanished
			else inserts.Add((pos, k, e.Raw));
		}
		foreach (var ins in inserts.OrderByDescending(x => x.Pos).ThenByDescending(x => x.Seq))
			doc.Raw.Insert(ins.Pos, ins.Raw);
		doc.Reparse();
		if (leftover.Count > 0)
		{
			doc.InsertMod(Cat(), g.GroupTitle, "returned from BROKEN", leftover);
			return $"{g.CatName} / {g.GroupTitle}";
		}
		return g.CatName + " / " + (g.ModTitle ?? g.GroupTitle);
	}

	// keep the bookkeeping pointing at the right place when the user renames things
	public static void RenamedMod(string catKey, string oldTitle, string newTitle)
	{
		foreach (var g in State.Groups.Where(g => g.CatKey == catKey && g.ModTitle == oldTitle)) g.ModTitle = newTitle;
	}

	public static void RenamedCategory(string oldKey, string newName)
	{
		foreach (var g in State.Groups.Where(g => g.CatKey == oldKey)) { g.CatKey = newName; g.CatName = newName; }
	}

	public static void RecordPatch(ReplaceResult result, SettingsDocument doc)
	{
		State.LastPatch = DateTime.Now;
		State.LastPatchErrors = result.erroredLines
			.Where(n => n - 1 >= 0 && n - 1 < doc.Raw.Count)
			.Select(n => doc.Raw[n - 1].Trim()).Distinct().ToList();
		Save();
	}
}
