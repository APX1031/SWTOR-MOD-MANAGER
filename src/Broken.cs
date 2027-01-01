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
// under). Once a line is fixed (its file shows up in files\ or can be read again, its path gets
// an extension, or a later patch applies it) it goes back to exactly that spot.

sealed class BrokenLine
{
	public string Raw { get; set; } = "";       // as it is now (edits in BROKEN are followed)
	public string Anchor { get; set; }           // the nearest line above it that stayed behind
	public int Order { get; set; }
	public string Reason { get; set; } = "";
	public DateTime MovedAt { get; set; }
	public string Below { get; set; }            // and the nearest one below it in its mod
	public List<string> Rivals { get; set; }     // the other lines for the same file of the game that were on then, and their mods (null: not known, an older version parked it)
	public List<string> Behind { get; set; }     // those of them that stood behind it: the first line for a file of the game is used
	public OffWith OffWith { get; set; }         // why it is off
	[System.Text.Json.Serialization.JsonIgnore] public bool JustOn { get; set; }   // went on with its mod after the last whole patch, as far as is known
}

// No: it is on, or the user has switched it off in BROKEN. Mod: it was switched off together with its mod, so it goes on with it again.
// Alone: the same, and none of the lines still in the mod was on. Earlier: it was off already the last time that its mod was switched off
enum OffWith { No, Mod, Alone, Earlier }

// What the parked lines mean for the mods that are being switched
sealed class ParkedLines
{
	public readonly HashSet<ModEntry> Homes = new();             // parked lines of these were switched
	public readonly HashSet<ModEntry> Some = new();              // not on or off as a whole: a parked line was off already, or it is a remembered one that goes on
	public readonly HashSet<(ModEntry, string)> Taken = new();   // files of the game that a parked line is on for, without another choice in its mod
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
	public List<string> Unread { get; set; } = new();     // failed as well, but only because the file could not be read (in use, for example)
}

static class Broken
{
	public const string CategoryName = "BROKEN";
	public const string FailedInPatch = "failed in last patch", Unreadable = "file can't be read";
	static readonly Regex Tag = new(@"^\[BROKEN (\d+)\]\s*", RegexOptions.Compiled);
	static string FilePath => AppPaths.Data("broken_lines.json");

	static BrokenState real = Load();
	[ThreadStatic] static BrokenState trial;       // while HomeList works, on its own thread
	[ThreadStatic] static List<string> trialHeld;
	public static BrokenState State
	{
		get => trial ?? real;
		private set { if (trial != null) trial = value; else real = value; }
	}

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
		if (Failed(l)) return FailedInPatch;
		if (State.Unread.Contains(l.Raw.Trim()) && !CanBeRead(l)) return Unreadable;
		return null;
	}

	static bool Failed(SLine l) => State.LastPatchErrors.Contains(l.Raw.Trim());

	// (a sound can also be replaced by another one of the game, that line has no file)
	static bool CanBeRead(SLine l) => Path.Combine(AppPaths.FilesPath, l.File) is var file && (!File.Exists(file) || SafeFile.CanBeRead(file));

	// failed: the files of the game that the last patch couldn't replace. It only tries the first line for each, so it can have been another one
	static bool StillBroken(SLine l, BrokenLine e, HashSet<string> failed)
	{
		if (l.File.Length == 0 || l.FileMissing || l.Issue == SettingsIssueKind.MissingExtension || Failed(l)) return true;
		if (e.Reason is not (FailedInPatch or Unreadable)) return false;
		if (failed.Contains(SettingsDocument.TargetKey(l))) return true;
		// a line parked for failing a patch is only cleared by a later patch, one whose file couldn't be read as soon as it can be
		return e.Reason == FailedInPatch ? State.LastPatch <= e.MovedAt : !CanBeRead(l);
	}

	// A line that failed is fine again, but an earlier one is used for the same file of the game. If that is another mod, and it was switched
	// on in the meantime, back home this one must not push it out. The other lines of its own mod don't count: when this was the only one
	// that was on, one click on the mod switches them on, and the program does it by itself when the mod is locked
	static ModEntry InTheWay(SettingsDocument doc, BrokenGroup g, SLine l, BrokenLine e)
	{
		if (l.ShadowedBy < 0 || e.Reason is not (FailedInPatch or Unreadable) || e.Rivals == null) return null;
		var other = doc.Lines[l.ShadowedBy];
		if (other.Raw.Trim() == l.Raw.Trim() || e.Rivals.Intersect(NamesOf(other)).Any() || IsHome(doc, g, other.Mod)) return null;
		return Problem(other) is null or Unreadable && ComesBefore(doc, g, e, other) ? other.Mod : null;   // (without its file it isn't in the game either)
	}

	// a line and its mod: one of the two is still the same when the user renames the mod or gives the line another file. (A parked one still
	// counts as its mod. Lines without a title only belong together in one category)
	static string[] NamesOf(SLine l) => new[] { l.Raw.Trim(), l.Mod.Untitled ? "# " + l.Mod.Category.Key : "#" + Tag.Replace(l.Mod.Title, "") };
	static List<string> NamesOf(IEnumerable<SLine> some) => some.SelectMany(NamesOf).Distinct().ToList();

	// what only waits for another mod to be switched off, in words
	static readonly List<string> held = new();
	public static List<string> Held => trialHeld ?? held;

	public static List<SLine> Candidates(SettingsDocument doc) =>
		doc.Lines.Where(l => l.Active && l.Mod != null && !l.Mod.Category.Implicit && l.Mod.Category.Key != CategoryName && Problem(l) != null).ToList();

	static ModEntry FindGroupMod(SettingsDocument doc, int id) =>
		doc.FindCategory(CategoryName)?.Mods.FirstOrDefault(m => !m.Untitled && Tag.Match(m.Title) is { Success: true } t && int.Parse(t.Groups[1].Value) == id);

	// ---- park ---------------------------------------------------------------------------------------

	public static int MoveToBroken(SettingsDocument doc) => Park(doc, Candidates(doc));

	// SYNC has put another list in, and before that everything went home. What was parked and is still broken here goes back, with what was known
	// about it: also lines that are off
	public static void ParkAgain(SettingsDocument doc, List<BrokenLine> before)
	{
		var were = before.ToLookup(e => SettingsDocument.Plain(e.Raw).Trim());
		Park(doc, doc.Lines.Where(l => l.IsDirective && l.Mod != null && !l.Mod.Category.Implicit && l.Mod.Category.Key != CategoryName && were.Contains(SettingsDocument.Plain(l.Raw).Trim()) && Problem(l) != null).ToList());
		foreach (var e in State.Groups.SelectMany(g => g.Lines))
			if (were[SettingsDocument.Plain(e.Raw).Trim()].FirstOrDefault(b => b.Raw.Trim() == e.Raw.Trim()) is { } was) (e.Reason, e.MovedAt, e.OffWith) = (was.Reason, was.MovedAt, was.OffWith);
	}

	static int Park(SettingsDocument doc, List<SLine> lines)
	{
		if (lines.Count == 0) return 0;
		var moved = new HashSet<int>(lines.Select(l => l.Index));
		var groups = new List<BrokenGroup>();
		var now = DateTime.Now;
		var rivals = doc.Lines.Where(l => l.Active).ToLookup(SettingsDocument.TargetKey);
		// (also those of the same mod that are parked already and off with it)
		var offToo = Entries(doc).SelectMany(x => Pairs(x.Entry, x.Group).Where(p => p.e.OffWith != OffWith.No).Select(p => (Mod: Home(doc, x.Group), p.l))).ToLookup(x => (x.Mod, SettingsDocument.TargetKey(x.l)), x => x.l);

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
			string next = null;
			var below = new Dictionary<int, string>();
			for (int i = Math.Min(m.End, doc.Raw.Count) - 1; i >= m.Start; i--)
				if (moved.Contains(i)) below[i] = next;
				else if (doc.Raw[i].Trim().Length > 0) next = doc.Raw[i];
			foreach (var l in grp)
			{
				string anchor = null;
				for (int i = l.Index - 1; i >= cat.HeaderIndex; i--)
					if (!moved.Contains(i) && doc.Raw[i].Trim().Length > 0) { anchor = doc.Raw[i]; break; }
				var others = rivals[SettingsDocument.TargetKey(l)].Concat(offToo[(m, SettingsDocument.TargetKey(l))]).Where(r => r.Raw.Trim() != l.Raw.Trim()).ToList();
				// one that is parked already stands at the end of the list. Its own note says whether it was in front of this one before,
				// and when this one wasn't on then, the place counts that it would go back to now
				bool IsBehind(SLine r)
				{
					if (r.Mod.Category.Key != CategoryName) return r.Index > l.Index;
					var (home, e) = State.Groups.SelectMany(x => x.Lines, (x, y) => (x, y)).FirstOrDefault(p => p.y.Raw == r.Raw);
					if (e == null) return true;
					string line = NamesOf(l)[0], mod = NamesOf(l)[1];
					string known = e.Rivals?.Contains(line) == true ? line : e.Rivals?.Contains(mod) == true && home.ModTitle != l.Mod.Title ? mod : null;
					return known != null ? e.Behind?.Contains(known) != true : !ComesBefore(doc, home, e, l);
				}
				var behind = others.ToLookup(IsBehind);   // (the same line can stand in the list twice, on both sides: the one in front counts)
				g.Lines.Add(new BrokenLine
				{
					Raw = l.Raw, Anchor = anchor, Order = order++, Reason = Problem(l) ?? Unreadable, MovedAt = now,
					Below = below[l.Index], Rivals = NamesOf(others), Behind = NamesOf(behind[true]).Except(behind[false].Select(r => r.Raw.Trim())).ToList(),
				});
			}
			groups.Add(g);
		}

		// (a mod's title that is left without lines, and the next title right below it, would read as one)
		doc.ChangeLines(moved, lines.GroupBy(l => l.Mod).Where(x => x.Count() == x.Key.Directives.Count && x.Key.End < doc.Lines.Length && doc.Lines[x.Key.End].Kind == LineKind.Title).Select(x => (x.Key.End, "")));
		if (doc.FindCategory(CategoryName) == null) doc.AddCategory(CategoryName);

		doc.InsertMods(doc.FindCategory(CategoryName), groups.Select(g =>
			($"[BROKEN {g.Id}] {g.GroupTitle}", $"from {g.CatName} - {string.Join(", ", g.Lines.Select(x => x.Reason).Distinct())}", g.Lines.Select(x => x.Raw).ToList())).ToList());
		State.Groups.AddRange(groups);
		return lines.Count;
	}

	// ---- on and off ---------------------------------------------------------------------------------

	// The entries in BROKEN with what is remembered about them
	static List<(ModEntry Entry, BrokenGroup Group)> Entries(SettingsDocument doc)
	{
		var entries = new List<(ModEntry, BrokenGroup)>();
		foreach (var m in doc.FindCategory(CategoryName)?.Mods.Where(m => !m.Untitled) ?? [])
			if (Tag.Match(m.Title) is { Success: true } t && int.Parse(t.Groups[1].Value) is var id && State.Groups.FirstOrDefault(x => x.Id == id) is { } g) entries.Add((m, g));
		return entries;
	}

	static List<(SLine l, BrokenLine e)> Pairs(ModEntry entry, BrokenGroup g)
	{
		// pair the lines in the file with what we remember: same text first, then by order (edited lines)
		var entries = g.Lines.OrderBy(e => e.Order).ToList();
		var pairs = new List<(SLine l, BrokenLine e)>();
		var unmatched = new List<SLine>();
		foreach (var l in entry.Directives)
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
		foreach (var (l, e) in pairs.Where(p => p.e.Raw != p.l.Raw))   // the user's own correction goes home
			(e.Raw, e.Rivals, e.Behind, e.OffWith) = (l.Raw, null, null, l.Active ? OffWith.No : e.OffWith);
		return pairs;
	}

	static int SetActive(SettingsDocument doc, SLine l, BrokenLine e, bool on)
	{
		int changed = doc.SetLineActive(l, on);
		e.Raw = doc.Raw[l.Index];
		if (on) (e.OffWith, e.JustOn) = (OffWith.No, true);
		return changed;
	}

	// how many parked lines were switched together with their mods the last time, for the console
	public static int Followed { get; private set; }

	// Mods are being switched, and their parked lines go with them. So a mod that is off stays off when they come home, and they are on
	// again when it is. Those that the user has switched off in BROKEN stay off. goes: is this entry's home switched? (Its mod is null when it
	// is gone.) all: does all of this mod go on, not only what it remembers? The caller parses the list again
	public static ParkedLines SwitchParked(SettingsDocument doc, bool on, Func<ModEntry, ModEntry, ModCategory, bool> goes, Func<ModEntry, bool> all)
	{
		var result = new ParkedLines();
		Followed = 0;
		foreach (var home in Entries(doc).Select(x => (x.Entry, x.Group, Mod: Home(doc, x.Group))).Where(x => goes(x.Entry, x.Mod, x.Mod?.Category ?? HomeCategory(doc, x.Group)))
			         .ToLookup(x => (object)x.Mod ?? x.Group))
		{
			var mod = home.Key as ModEntry;
			var parked = home.SelectMany(x => Pairs(x.Entry, x.Group)).ToList();
			int before = Followed;
			if (on)
			{
				var chosen = parked.Where(p => p.l.Active || p.e.OffWith == OffWith.Alone).ToList();
				var go = parked.Where(p => p.e.OffWith is OffWith.Mod or OffWith.Alone).ToList();
				if (go.Count > 0 && mod != null) result.Some.Add(mod);
				else if (go.Count == 0 && (mod == null || all(mod)))
				{
					var there = mod?.Directives.Where(d => d.Active).Select(SettingsDocument.TargetKey).ToHashSet() ?? new();
					go = parked.Where(p => p.e.OffWith == OffWith.Earlier && there.Add(SettingsDocument.TargetKey(p.l))).ToList();
					chosen.AddRange(go);
				}
				// (with two mods of the same title there is no telling whose choice it is)
				if (mod != null && mod.Category.Mods.Count(m => m.Title == mod.Title) == 1)
					foreach (var (l, e) in chosen) result.Taken.Add((mod, l.Verb + " " + l.Target));
				foreach (var (l, e) in go) Followed += SetActive(doc, l, e, true);
			}
			else
			{
				bool others = mod?.ActiveCount > 0;
				if (!others && !parked.Any(p => p.l.Active)) continue;   // it is off already
				foreach (var (l, e) in parked)
				{
					if (l.Active) e.OffWith = others ? OffWith.Mod : OffWith.Alone;
					else if (e.OffWith != OffWith.No) e.OffWith = OffWith.Earlier;
					if (l.Active) Followed += SetActive(doc, l, e, false);
					else if (mod != null) result.Some.Add(mod);
				}
			}
			if (mod != null && Followed > before) result.Homes.Add(mod);
		}
		return result;
	}

	// A mod that was switched off is completely on, but not by a click on it: line by line, or in an editor. Then its parked lines are on too,
	// or they would be missing without a word. Not in place of a line that was switched on for the same file of the game
	static void FollowHome(SettingsDocument doc, List<string> messages)
	{
		int changed = 0;
		foreach (var (entry, g) in Entries(doc).Where(x => x.Group.Lines.Any(e => e.OffWith == OffWith.Mod)))
		{
			if (Home(doc, g) is not { State: ModState.On } mod) continue;
			var there = mod.Directives.Select(SettingsDocument.TargetKey).ToHashSet();
			foreach (var (l, e) in Pairs(entry, g).Where(p => p.e.OffWith == OffWith.Mod && !there.Contains(SettingsDocument.TargetKey(p.l)))) changed += SetActive(doc, l, e, true);
		}
		if (changed == 0) return;
		doc.Reparse();
		messages.Add($"BROKEN: {changed} line(s) parked there are on again, like the mod");
	}

	// ---- return -------------------------------------------------------------------------------------

	// Puts every fixed line back where it came from. Returns how many went back; messages say where to.
	// all: every line, fixed or not (for SYNC)
	public static int ReturnFixed(SettingsDocument doc, List<string> messages, bool all = false)
	{
		Held.Clear();
		if (doc.FindCategory(CategoryName) == null)
		{
			// the BROKEN category was deleted by hand: nothing left to track. A list without any lines is another matter:
			// settings.txt could not be read yet (in use when the program started), and the lines are still in there
			if (doc.Raw.Count > 0) State.Groups.Clear();
			return 0;
		}

		FollowHome(doc, messages);
		var errors = State.LastPatchErrors.ToHashSet();   // (a line that has been switched off since then hasn't become right by that)
		var failed = errors.Count == 0 ? new HashSet<string>() : doc.Lines.Where(l => l.IsDirective && errors.Contains(SettingsDocument.Plain(l.Raw).Trim())).Select(SettingsDocument.TargetKey).ToHashSet();
		var work = new List<(BrokenGroup g, List<BrokenLine> lines)>();
		foreach (var (m, g) in Entries(doc))
		{
			var fixedLines = Pairs(m, g).Where(p => all || !StillBroken(p.l, p.e, failed)).Select(p => p.e).OrderBy(e => e.Order).ToList();
			if (fixedLines.Count > 0) work.Add((g, fixedLines));
		}

		int returned = 0;
		foreach (var (g, fine) in work)
		{
			// out of BROKEN (one reparse per group). Only now it shows whether another mod is in the way: the groups before this one are home
			var bm = FindGroupMod(doc, g.Id);
			if (bm == null) continue;
			var fixedLines = new List<BrokenLine>();
			var drop = new HashSet<int>();
			var inTheWay = new HashSet<ModEntry>();
			foreach (var e in fine)
			{
				var l = bm.Directives.FirstOrDefault(d => d.Raw == e.Raw && !drop.Contains(d.Index));
				if (l == null) continue;
				if (!all && InTheWay(doc, g, l, e) is { } other) { inTheWay.Add(other); continue; }
				drop.Add(l.Index);
				fixedLines.Add(e);
			}
			foreach (var other in inTheWay)
				Held.Add($"BROKEN: \"{g.ModTitle ?? g.GroupTitle}\" is fixed, but \"{other.DisplayTitle}\" was switched on in the meantime and replaces the same file. It returns once that one is off.");
			if (fixedLines.Count == 0) continue;
			doc.ChangeLines(drop, []);
			var left = FindGroupMod(doc, g.Id);
			if (left != null && left.Directives.Count == 0) doc.RemoveMod(left);

			// back home
			string where = PutBack(doc, g, fixedLines);
			foreach (var e in fixedLines) g.Lines.Remove(e);
			doc.GoOnWith(Home(doc, g), fixedLines.Where(e => e.OffWith is OffWith.Mod or OffWith.Alone).Select(e => e.Raw), fixedLines.Exists(e => e.OffWith == OffWith.Alone));
			returned += fixedLines.Count;
			int off = fixedLines.Count(e => e.Raw != SettingsDocument.Plain(e.Raw));
			messages.Add($"BROKEN: {fixedLines.Count} fixed line(s) returned to {where}" + (off == 0 ? "" : off == fixedLines.Count ? ", switched off" : $", {off} of them switched off"));
		}

		State.Groups.RemoveAll(g => g.Lines.Count == 0 || FindGroupMod(doc, g.Id) == null);
		var bc = doc.FindCategory(CategoryName);
		if (bc != null && bc.Mods.Count == 0) doc.RemoveCategory(bc);
		return returned;
	}

	// The list as it would be without BROKEN, for SYNC: which lines are parked is a matter of this PC (a file is missing here, for example), and
	// to the other one it would look as if they had been taken out of their mods. With a long list this takes seconds, so it can run on a thread of
	// its own: it only works with what it is given
	public static List<string> HomeList(SettingsDocument doc) => HomeList(doc.Path, new(doc.Raw), Serialize());

	public static List<string> HomeList(string path, List<string> list, string state)
	{
		var doc = new SettingsDocument(path) { OnlyTrying = true, WithoutFiles = true };
		doc.ReplaceAll(list);
		if (doc.FindCategory(CategoryName) == null) return list;
		try
		{
			(trial, trialHeld) = (JsonSerializer.Deserialize<BrokenState>(state) ?? new(), new());
			ReturnFixed(doc, new(), all: true);
			return doc.Raw;
		}
		finally { (trial, trialHeld) = (null, null); }
	}

	// another list comes in, in which everything is at home
	public static List<BrokenLine> TakeAllOut()
	{
		var lines = State.Groups.SelectMany(g => g.Lines).ToList();
		State.Groups.Clear();
		return lines;
	}

	static ModCategory HomeCategory(SettingsDocument doc, BrokenGroup g) =>
		doc.FindCategory(g.CatKey)
		?? doc.Categories.FirstOrDefault(c => !c.Implicit && string.Equals(c.Name, g.CatName, StringComparison.OrdinalIgnoreCase))
		// a header made by AddCategory can't have every name (" : " in it)
		?? doc.Categories.FirstOrDefault(c => !c.Implicit && string.Equals(c.Name, SettingsDocument.CleanTitle(g.CatName).Trim('-').Trim(), StringComparison.OrdinalIgnoreCase));

	static ModEntry HomeMod(SettingsDocument doc, BrokenGroup g)
	{
		if (g.ModTitle == null) return null;
		// the mod may have been moved to another category since
		return HomeCategory(doc, g)?.Mods.FirstOrDefault(m => m.Title == g.ModTitle)
		       ?? doc.AllMods.FirstOrDefault(m => m.Title == g.ModTitle && m.Category.Key != CategoryName);
	}

	static ModEntry Home(SettingsDocument doc, BrokenGroup g) => g.ModTitle != null ? HomeMod(doc, g) : HomeCategory(doc, g)?.Mods.FirstOrDefault(m => m.Untitled);

	// (several mods can have the same title. Without a title it can only be the lines above the first title of the category)
	static bool IsHome(SettingsDocument doc, BrokenGroup g, ModEntry mod) =>
		mod == HomeMod(doc, g) || mod?.Category == HomeCategory(doc, g) && (mod.Untitled ? g.ModTitle == null : mod.Title == g.ModTitle);

	// the place of a line in the list as it is now (-1: its neighbours are gone, and it has no mod)
	static int Place(SettingsDocument doc, ModEntry mod, ModCategory cat, BrokenLine e)
	{
		int lo = Math.Max(0, mod?.Start ?? cat.HeaderIndex), hi = mod?.End ?? cat.End;
		// (lines without a title end where the first mod with one begins)
		int end = mod == null ? cat.Mods.FirstOrDefault(m => !m.Untitled)?.Start ?? hi : hi;
		int Find(string text, int to)
		{
			if (text == null) return -1;
			int at = doc.Raw.FindIndex(lo, to - lo, r => r == text);
			return at >= 0 ? at : doc.Raw.FindIndex(lo, end - lo, r => SettingsDocument.Plain(r) == SettingsDocument.Plain(text));   // switched on or off since
		}
		int above = Find(e.Anchor, hi), below = above < 0 ? Find(e.Below, end) : -1;
		int at = above >= 0 ? above + 1 : below >= 0 ? below : mod?.End ?? -1;
		// two lines of a mod for the same file of the game keep their order
		foreach (string rival in e.Rivals ?? new())
			if (!rival.StartsWith('#') && Find(rival, end) is >= 0 and var i)
				at = e.Behind?.Contains(rival) != true ? Math.Max(at, i + 1) : at < 0 ? i : Math.Min(at, i);
		return at;
	}

	// whether a line would be in front of another one again, back home
	static bool ComesBefore(SettingsDocument doc, BrokenGroup g, BrokenLine e, SLine other)
	{
		var mod = HomeMod(doc, g);
		var cat = mod?.Category ?? HomeCategory(doc, g);
		if (cat == null) return other.Mod?.Category.StaysLast == true;   // that will be a new one, behind all others but those that stay last
		int at = g.ModTitle != null && mod == null ? -1 : Place(doc, mod, cat, e);
		return (at >= 0 ? at : NextMod(doc, g)?.Start ?? cat.End) <= other.Index;
	}

	// what has no place any more comes back as a mod at the end of its category, or in front of this one: the first there that stood behind
	// one of the lines and is for the same file of the game, unless it also has a line that was in front
	static ModEntry NextMod(SettingsDocument doc, BrokenGroup g)
	{
		var behind = g.Lines.SelectMany(e => e.Behind ?? new()).ToHashSet();
		var before = g.Lines.SelectMany(e => (e.Rivals ?? new()).Except(e.Behind ?? new())).Where(n => !n.StartsWith('#')).ToHashSet();
		return HomeCategory(doc, g).Mods.FirstOrDefault(m => m.Directives.Any(l => NamesOf(l).Any(behind.Contains)) && !m.Directives.Any(l => before.Contains(l.Raw.Trim())));
	}

	static string PutBack(SettingsDocument doc, BrokenGroup g, List<BrokenLine> lines)
	{
		ModCategory Cat() => HomeCategory(doc, g);
		ModEntry Mod() => HomeMod(doc, g);
		void Recreate(string title, string note, List<string> raw)
		{
			int before = Cat().Mods.IndexOf(NextMod(doc, g));
			doc.InsertMod(Cat(), title, note, raw);
			if (before >= 0) doc.MoveModTo(Cat().Mods[^1].Key, Cat().Key, before);
		}

		if (Cat() == null && Mod() == null)
		{
			doc.AddCategory(g.CatName);
			var others = doc.Categories.Where(c => c.Key != CategoryName);
			if (Cat() == null && (others.LastOrDefault(c => !c.StaysLast) ?? others.LastOrDefault()) is { } last) (g.CatKey, g.CatName) = (last.Key, last.DisplayName);
		}

		if (g.ModTitle != null && Mod() == null)
		{
			// the mod itself is gone
			Recreate(g.ModTitle, "", lines.Select(e => e.Raw).ToList());
			return $"{g.CatName} / {g.ModTitle} (recreated)";
		}

		// positions are worked out on the file as it is now, then all lines are inserted in one go
		var mod = Mod();
		var cat = mod?.Category ?? Cat();
		var inserts = new List<(int Pos, string Raw)>();
		var leftover = new List<string>();
		foreach (var e in lines)
		{
			int pos = Place(doc, mod, cat, e);
			if (pos < 0) leftover.Add(e.Raw);    // untitled block whose neighbour vanished
			else inserts.Add((pos, e.Raw));
		}
		doc.ChangeLines([], inserts);
		if (leftover.Count > 0)
		{
			Recreate(g.GroupTitle, "returned from BROKEN", leftover);
			return $"{g.CatName} / {g.GroupTitle}";
		}
		return g.CatName + " / " + (g.ModTitle ?? g.GroupTitle);
	}

	// Which mod do the lines of each entry belong to? The document asks before mods get another title or category, and tells afterwards
	public static List<(BrokenGroup Group, ModEntry Mod)> Homes(SettingsDocument doc) => State.Groups.Select(g => (g, Home(doc, g))).Where(x => x.Item2 != null).ToList();

	public static void NowIn(BrokenGroup g, ModEntry mod)
	{
		if (mod.Category.Key == CategoryName) return;   // the user has put it into BROKEN: that is nobody's home
		(g.CatKey, g.CatName, g.ModTitle) = (mod.Category.Key, mod.Category.DisplayName, mod.Untitled ? null : mod.Title);
	}

	// keep the bookkeeping pointing at the right place when the user renames things
	public static void RenamedMod(string catKey, string oldTitle, string newTitle, SettingsDocument doc = null)
	{
		// (SetTitle has told those of the renamed mod already. When another one there still has the old title, only those go along that stood next
		// to a line of the renamed one)
		var there = doc?.FindCategory(catKey)?.Mods ?? new();
		var its = there.Exists(m => m.Title == oldTitle) ? there.Where(m => m.Title == newTitle).SelectMany(m => m.Directives).Select(l => SettingsDocument.Plain(l.Raw)).ToHashSet() : null;
		foreach (var g in State.Groups.Where(g => g.CatKey == catKey && g.ModTitle == oldTitle))
			if (its == null || g.Lines.Exists(e => new[] { e.Anchor, e.Below }.Any(n => n != null && its.Contains(SettingsDocument.Plain(n))))) g.ModTitle = newTitle;
		AlsoCalled("#" + oldTitle, "#" + newTitle);
	}

	public static void RenamedCategory(string oldKey, string newName)
	{
		foreach (var g in State.Groups.Where(g => g.CatKey == oldKey)) { g.CatKey = newName; g.CatName = newName; }
		AlsoCalled("# " + oldKey, "# " + newName);
	}

	static void AlsoCalled(string before, string now)   // as NamesOf writes it
	{
		foreach (var names in State.Groups.SelectMany(g => g.Lines).SelectMany(e => new[] { e.Rivals, e.Behind }))
			if (names != null && names.Contains(before)) names.Add(now);
	}

	// lines: the list the patch ran with; it can have been reloaded since. run: what a rebuild of only some archives had to put in. The
	// lines that are in now haven't failed any more, and nothing changes for those it had nothing to do with. (null: a whole patch)
	public static void RecordPatch(ReplaceResult result, SLine[] lines, Config run = null)
	{
		SLine[] At(IEnumerable<int> numbers) => numbers.Where(n => n > 0 && n <= lines.Length).Select(n => lines[n - 1]).ToArray();
		static List<string> Raw(IEnumerable<SLine> some) => some.Select(l => l.Raw.Trim()).Distinct().ToList();
		// a missing file is watched by itself: its line is fine again as soon as the file is back, there is no patch to wait for. One that
		// can't be read is noted, but it only counts until it can be
		var failed = Raw(At(result.erroredLines.Except(result.leftOutLines)).Where(l => !l.FileMissing));
		var unread = Raw(At(result.leftOutLines).Where(l => !l.FileMissing));
		if (run == null)
		{
			(State.LastPatch, State.LastPatchErrors, State.Unread) = (DateTime.Now, failed, unread);
			// it says nothing about parked lines that were off with their mods, or went on when it was over already. Unless another line put the
			// same file of the game in: that one was the trouble
			static string Name(string raw) => SettingsDocument.Plain(raw).Trim();
			var on = lines.Where(l => l.Active).ToList();
			var wentIn = on.DistinctBy(SettingsDocument.TargetKey).Where(l => !l.FileMissing && !failed.Contains(l.Raw.Trim()) && !unread.Contains(l.Raw.Trim())).Select(SettingsDocument.TargetKey).ToHashSet();
			var told = on.Concat(lines.Where(l => l.Kind == LineKind.Disabled && wentIn.Contains(SettingsDocument.TargetKey(l)))).Select(l => Name(l.Raw)).ToHashSet();
			foreach (var e in State.Groups.SelectMany(g => g.Lines))
			{
				if ((e.OffWith != OffWith.No || e.JustOn) && !told.Contains(Name(e.Raw))) e.MovedAt = State.LastPatch;
				e.JustOn = false;
			}
		}
		else
		{
			var tried = Raw(At(run.changeList.Keys.Select(k => run.lineNumberByGamePath.GetValueOrDefault(k))
				.Concat(run.hashChangeList.Keys.Select(k => run.lineNumberByHash.GetValueOrDefault(k)))
				.Concat(run.wemChangeList.Keys.Select(k => run.lineNumberByWem.GetValueOrDefault(k)))));
			State.LastPatchErrors = State.LastPatchErrors.Except(tried).Union(failed).ToList();
			State.Unread = State.Unread.Except(tried).Union(unread).ToList();
			var fine = tried.Except(failed).Except(unread).ToHashSet();
			foreach (var e in State.Groups.SelectMany(g => g.Lines).Where(e => e.Reason is FailedInPatch or Unreadable && fine.Contains(e.Raw.Trim()))) e.Reason = "";
		}
		Save();
	}
}
