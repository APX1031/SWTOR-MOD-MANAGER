using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileChanger;

namespace ModManager;

// settings.txt as the mod manager sees it:
//
//   #-------------------------CUSTOM DYES-------------------------    category header
//   #MEDIUM GRAY -> MATTE DARK GRAY CUSTOM : extra note              mod title  (" : " starts the note)
//   replacenode dynamic.garmenthue.garmenthue_dye_h43_p x.node       directive (on)
//   ;replacenode ...                                                 directive (off)
//
// A mod is a title plus every line after it up to the next title or header; blank lines do not
// end it. Directives with no title above them become an UNTITLED mod. The patch itself never
// looks at any of this: BuildConfig reads the raw lines exactly the way the File Changer does.

enum LineKind { Blank, Header, Separator, Title, Comment, Directive, Disabled, Inert }

sealed class SLine
{
	public int Index;
	public string Raw;
	public LineKind Kind;
	public string Verb = "", Target = "", File = "";
	public bool IsDirective => Kind is LineKind.Directive or LineKind.Disabled;
	public bool Active => Kind == LineKind.Directive;
	public ModEntry Mod;

	// filled by the document
	public bool FileMissing;
	public int ShadowedBy = -1;           // index of the earlier active line that wins this target
	public bool ShadowedByOtherMod;       // ... and that line belongs to a different mod
	public SettingsIssueKind? Issue;
}

sealed class ModCategory
{
	public string Name = "";
	public int HeaderIndex = -1;          // -1: lines above the first header
	public int End;                       // exclusive
	public readonly List<ModEntry> Mods = new();
	public bool StaysLast;                // every other category comes before it (see KeepLast)
	public bool Implicit => HeaderIndex < 0;
	public string Key => Implicit ? "\u0000TOP" : Name;
	public string DisplayName => Implicit ? "TOP OF FILE" : Name;
	public IEnumerable<ModEntry> RealMods => Mods.Where(m => !m.IsNote);
}

enum ModState { On, Off, Partial, Note }

sealed class ModEntry
{
	public ModCategory Category;
	public int TitleIndex = -1;
	public string Title = "", Note = "";
	public int Start, End;                // [Start, End) lines owned by the mod
	public readonly List<SLine> Directives = new();
	public readonly List<SLine> Extra = new();   // comment / inert lines inside the block
	public string Key = "";
	public string TitleKey = "";          // category and title: the same for mods with the same title
	public string MemoryKey = "";         // for the lines remembered while it is off; unlike Key never used twice

	public bool Untitled => TitleIndex < 0;
	// locked: always on. Stored as a "## MOD MANAGER: LOCKED" comment inside the mod's block, so it moves,
	// renames and undoes with the mod; the File Changer ignores ## lines.
	public bool Locked => !IsNote && HasLock;
	public bool HasLock => Extra.Any(l => SettingsDocument.IsLockLine(l.Raw));   // (also when all of its lines are parked in BROKEN)
	public bool IsNote => Directives.Count == 0;
	public int ActiveCount => Directives.Count(d => d.Active);
	public int Missing => Directives.Count(d => d.Active && d.FileMissing);
	public int Shadowed => Directives.Count(d => d.Active && d.ShadowedByOtherMod);
	public int Flagged => Directives.Count(d => d.Active && d.Issue != null);

	public ModState State
	{
		get
		{
			if (IsNote) return ModState.Note;
			int on = ActiveCount;
			return on == 0 ? ModState.Off : on == Directives.Count ? ModState.On : ModState.Partial;
		}
	}

	public string DisplayTitle
	{
		get
		{
			if (!Untitled) return Title.Length > 0 ? Title : "(blank title)";
			var first = Directives.FirstOrDefault();
			string what = first == null ? "" : Path.GetFileName(first.File.Length > 0 ? first.File : first.Target);
			return "UNTITLED  ·  " + what + (Directives.Count > 1 ? $"  +{Directives.Count - 1}" : "");
		}
	}
}

sealed class SettingsConflictException : Exception
{
	public SettingsConflictException() : base("settings.txt was changed on disk by something else.") { }
}

// the one failed save that leaves settings.txt changed
sealed class SettingsHalfWrittenException : Exception
{
	public SettingsHalfWrittenException(string copy, Exception cause) : base(
		"settings.txt could only be written in part, and its old text could not be put back: " + cause.Message + "\n\n" +
		(copy == null ? "A copy of the list from before this change could not be saved either." : "The list from before this change is saved here. Copy it over settings.txt:\n" + copy), cause) { }
}

sealed class SettingsDocument
{
	public static readonly string[] Verbs = { "replace", "replacehash", "replacenode", "replacewem" };
	static readonly Regex HeaderRx = new(@"^(#\s*-{3,})(.*?)(-{3,}\s*)$", RegexOptions.Compiled);

	public string Path { get; }
	public bool WithoutFiles { get; init; }   // only the lines matter: nobody looks whether their files are there, which takes most of the time
	public bool OnlyTrying { get; init; }   // a copy that is thrown away again: what moves in it doesn't move for BROKEN
	public List<string> Raw { get; private set; } = new();
	public SLine[] Lines { get; private set; } = Array.Empty<SLine>();
	public List<ModCategory> Categories { get; } = new();

	// how the file was written, so a save changes nothing but the edited lines
	Encoding encoding = new UTF8Encoding(false);
	string newline = "\r\n";
	bool trailingNewline = true;
	byte[] onDisk;                        // settings.txt as last read or written here; null: not read yet
	bool fileSeen;
	bool backedUpThisSession;

	readonly HashSet<string> filesPresent = new(StringComparer.OrdinalIgnoreCase);

	public SettingsDocument(string path) { Path = path; }

	// ---- load ----------------------------------------------------------------------------------

	// True: the file is not what was last read or written here (another program changed it, or this is the first time).
	public bool Load()
	{
		// an empty file is only for the very first start. After that a missing file was moved or is just being
		// replaced, and an empty one in its place would be taken for the list
		if (System.IO.File.Exists(Path)) fileSeen = true;
		else if (!fileSeen) System.IO.File.WriteAllText(Path, "");
		byte[] bytes = ReadShared(Path);
		fileSeen = true;
		bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
		string text;
		try
		{
			// strict: a settings.txt saved as ANSI must not be "repaired" into U+FFFD on save
			text = new UTF8Encoding(bom, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
			encoding = new UTF8Encoding(bom);
		}
		catch (DecoderFallbackException)
		{
			text = Encoding.Latin1.GetString(bytes);
			encoding = Encoding.Latin1;
		}
		bool outside = !IsOnDisk(bytes);
		onDisk = bytes;
		newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";
		trailingNewline = text.Length == 0 || text.EndsWith("\n");

		var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
		if (trailingNewline && lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
		Raw = lines;
		ScanFilesFolder();
		Reparse();
		if (outside) { PlaceEntries(); MarkEntries(); }
		return outside;
	}

	bool IsOnDisk(byte[] bytes) => onDisk != null && bytes.AsSpan().SequenceEqual(onDisk);

	static byte[] ReadShared(string path)
	{
		for (int attempt = 0; ; attempt++)
		{
			try
			{
				using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				using var ms = new MemoryStream();
				fs.CopyTo(ms);
				return ms.ToArray();
			}
			catch (IOException) when (attempt < 5) { System.Threading.Thread.Sleep(80); }
			catch (UnauthorizedAccessException) when (attempt < 5) { System.Threading.Thread.Sleep(80); }
		}
	}

	public void ScanFilesFolder()
	{
		filesPresent.Clear();
		try
		{
			if (Directory.Exists(AppPaths.FilesPath))
				foreach (string f in Directory.EnumerateFiles(AppPaths.FilesPath, "*", SearchOption.TopDirectoryOnly))
					filesPresent.Add(System.IO.Path.GetFileName(f));
		}
		catch { }
	}

	// the File Changer opens Path.Combine("files", token), so "voice_swap/amity/x.acb" is a subfolder
	public bool FileExists(string name) => InSubfolder(name) ? FileLookup.Ask(AppPaths.FilesPath, name) : filesPresent.Contains(name);

	static bool InSubfolder(string name) => name.IndexOfAny(new[] { '/', '\\' }) >= 0;

	// ---- parse ---------------------------------------------------------------------------------

	public static SLine Classify(string raw, int index)
	{
		var l = new SLine { Index = index, Raw = raw };
		string t = raw.Trim();
		if (t.Length == 0) { l.Kind = LineKind.Blank; return l; }

		if (raw.StartsWith("#"))
		{
			var m = HeaderRx.Match(raw.TrimEnd());
			if (m.Success)
			{
				string name = m.Groups[2].Value.Trim().Trim('-').Trim();
				l.Kind = name.Length == 0 ? LineKind.Separator : LineKind.Header;
				l.Target = name;
				return l;
			}
			string body = raw.Substring(1);
			if (raw.StartsWith("##") || body.Trim().Length == 0 || StartsWithVerb(body.TrimStart()))
			{
				l.Kind = LineKind.Comment;    // "##..." or a commented-out example directive
				return l;
			}
			l.Kind = LineKind.Title;
			return l;
		}

		if (raw.StartsWith(";"))
		{
			string rest = raw.TrimStart(';').TrimStart();
			if (StartsWithVerb(rest)) { l.Kind = LineKind.Disabled; FillDirective(l, rest); }
			else l.Kind = LineKind.Inert;
			return l;
		}

		// same test the File Changer uses: first space-separated token, lower-cased
		if (Verbs.Contains(raw.Split(' ')[0].ToLowerInvariant())) { l.Kind = LineKind.Directive; FillDirective(l, raw); }
		else l.Kind = LineKind.Inert;
		return l;
	}

	static bool StartsWithVerb(string s)
	{
		string first = s.Split(' ')[0].ToLowerInvariant();
		return Verbs.Contains(first);
	}

	static void FillDirective(SLine l, string text)
	{
		string[] tok = text.Split(' ');
		l.Verb = tok[0].ToLowerInvariant();
		l.Target = tok.Length > 1 ? tok[1] : "";
		l.File = tok.Length > 2 ? tok[2] : "";
	}

	public static (string title, string note) SplitTitle(string raw)
	{
		string text = raw.Substring(1).Trim();
		int i = text.IndexOf(" : ", StringComparison.Ordinal);
		return i < 0 ? (text, "") : (text.Substring(0, i).TrimEnd(), text.Substring(i + 3).Trim());
	}

	public void Reparse()
	{
		var lines = new SLine[Raw.Count];
		for (int i = 0; i < Raw.Count; i++) lines[i] = Classify(Raw[i], i);
		Lines = lines;

		Categories.Clear();
		var cat = new ModCategory { HeaderIndex = -1 };
		Categories.Add(cat);
		ModEntry cur = null;
		int prevNonBlank = -1;

		void Attach(SLine l) { l.Mod = cur; cur.End = l.Index + 1; }

		foreach (var l in lines)
		{
			switch (l.Kind)
			{
				case LineKind.Header:
					cat.End = l.Index;
					cat = new ModCategory { Name = l.Target, HeaderIndex = l.Index };
					Categories.Add(cat);
					cur = null;
					break;

				case LineKind.Title:
					// consecutive comment lines before any directive read as one multi-line title
					if (cur != null && !cur.Untitled && cur.IsNote && prevNonBlank == l.Index - 1 && cur.End == l.Index)
					{
						cur.Extra.Add(l);
						Attach(l);
						break;
					}
					var (title, note) = SplitTitle(l.Raw);
					cur = new ModEntry { Category = cat, TitleIndex = l.Index, Title = title, Note = note, Start = l.Index };
					cat.Mods.Add(cur);
					Attach(l);
					break;

				case LineKind.Directive:
				case LineKind.Disabled:
					if (cur == null)
					{
						cur = new ModEntry { Category = cat, Start = l.Index };
						cat.Mods.Add(cur);
					}
					cur.Directives.Add(l);
					Attach(l);
					break;

				case LineKind.Comment:
				case LineKind.Inert:
					if (cur != null) { cur.Extra.Add(l); Attach(l); }
					else if (!cat.Implicit && IsLastLine(l.Raw)) cat.StaysLast = true;
					break;
			}
			if (l.Kind != LineKind.Blank) prevNonBlank = l.Index;
		}
		cat.End = lines.Length;

		// drop an empty implicit top section
		if (Categories[0].Mods.Count == 0) Categories.RemoveAt(0);

		// stable keys so the tree can keep its selection across reloads
		var namesakes = new Dictionary<string, int>();
		foreach (var c in Categories)
		{
			var seen = new Dictionary<string, int>();
			foreach (var m in c.Mods)
			{
				string baseKey = m.Untitled ? "@" + (m.Directives.FirstOrDefault()?.Raw.TrimStart(';') ?? "") : m.Title;
				seen[baseKey] = seen.TryGetValue(baseKey, out int n) ? n + 1 : 0;
				m.Key = c.Key + "\u0001" + baseKey + "\u0001" + seen[baseKey];
				if (m.IsNote) continue;
				// two mods can have the same title, and two categories the same name: the later ones get a number
				m.TitleKey = c.Key + "\u0001" + (m.Untitled ? m.Key : m.Title);
				namesakes[m.TitleKey] = namesakes.TryGetValue(m.TitleKey, out int k) ? k + 1 : 0;
				m.MemoryKey = namesakes[m.TitleKey] == 0 ? m.TitleKey : m.TitleKey + "\u0001" + namesakes[m.TitleKey];
			}
		}

		Analyse();
	}

	// missing replacement files, extension problems and first-wins shadowing
	void Analyse()
	{
		var winner = new Dictionary<string, int>();
		var subfolders = new FileLookup(AppPaths.FilesPath);   // a new one for every parse, see there
		bool There(string file) => InSubfolder(file) ? subfolders.Exists(file) : filesPresent.Contains(file);
		foreach (var l in Lines)
		{
			if (!l.IsDirective) continue;

			bool needsFile = !(l.Verb == "replacewem" && FileReplacer.TryParseWemId(l.File, out _));
			l.FileMissing = l.File.Length == 0 || (needsFile && !WithoutFiles && !There(l.File));
			if (l.File.Length == 0) l.Issue = SettingsIssueKind.MissingReplacement;
			else if (l.Verb == "replace" && !SettingsValidator.HasExtension(l.Target)) l.Issue = SettingsIssueKind.MissingExtension;

			if (!l.Active) continue;
			string key = TargetKey(l);
			if (winner.TryGetValue(key, out int first))
			{
				l.ShadowedBy = first;
				l.ShadowedByOtherMod = Lines[first].Mod != l.Mod;
			}
			else winner[key] = l.Index;
		}
	}

	// what the File Changer keys "first line wins" on
	public static string TargetKey(SLine l) => l.Verb switch
	{
		"replacehash" => "h:" + l.Target.ToLowerInvariant(),
		"replacenode" => "n:" + l.Target,
		"replacewem" => "w:" + l.Target,
		_ => "r:" + l.Target,
	};

	// target -> the line that actually gets applied
	public Dictionary<string, string> Winners()
	{
		var w = new Dictionary<string, string>();
		foreach (var l in Lines)
			if (l.Active && !w.ContainsKey(TargetKey(l))) w[TargetKey(l)] = l.Raw.Trim();
		return w;
	}

	public int WinnerChanges(Dictionary<string, string> before)
	{
		var after = Winners();
		return before.Count(kv => !after.TryGetValue(kv.Key, out var a) || a != kv.Value) + after.Keys.Count(k => !before.ContainsKey(k));
	}

	public void ReplaceAll(List<string> lines)
	{
		Raw = new List<string>(lines);
		Reparse();
	}

	public IEnumerable<ModEntry> AllMods => Categories.SelectMany(c => c.Mods);
	public ModCategory FindCategory(string key) => Categories.FirstOrDefault(c => c.Key == key);
	public ModEntry FindMod(string key) => AllMods.FirstOrDefault(m => m.Key == key);

	// The same mod or category after the list may have been read again (while a window was open, during a drag): the
	// object from before points at lines that can belong to something else now. Null if it is gone or reads differently.
	public ModEntry FindAgain(ModEntry mod)
	{
		if (AllMods.Contains(mod)) return mod;
		var same = AllMods.Where(m => m.Category.Key == mod.Category.Key && Text(m).SequenceEqual(Text(mod))).ToList();
		return same.FirstOrDefault(m => m.Start == mod.Start) ?? (same.Count == 1 ? same[0] : null);

		static IEnumerable<string> Text(ModEntry m) =>
			m.Directives.Concat(m.Extra).OrderBy(l => l.Index).Select(l => l.Raw).Prepend(m.Note).Prepend(m.Untitled ? null : m.Title);
	}

	public ModCategory FindAgain(ModCategory cat)
	{
		if (Categories.Contains(cat)) return cat;
		var same = Categories.Where(c => c.Key == cat.Key).ToList();
		return same.FirstOrDefault(c => c.HeaderIndex == cat.HeaderIndex) ?? (same.Count == 1 ? same[0] : null);
	}

	// ---- the File Changer's own parse, for patching -------------------------------------------

	// Line for line the PM branch's GUI.ParseSettings: same verbs, same first-wins, same flags. Only the numbers are different: there they are
	// those of the last line for a file of the game, here those of the first one, whose file is used.
	public Config BuildConfig(AppOptions options, ILogger logger, List<SettingsIssue> issues, Dictionary<int, SettingsIssueKind> flagged)
	{
		const string FILES_DIR = "files";
		var config = new Config();
		for (int index = 0; index < Raw.Count; index++)
		{
			string rawLine = Raw[index];
			string[] currentLine = rawLine.Split(' ');
			string replaceOp = currentLine[0].ToLower();

			if (SettingsValidator.IsMissingReplacement(currentLine))
			{
				flagged[index] = SettingsIssueKind.MissingReplacement;
				issues.Add(new SettingsIssue { kind = SettingsIssueKind.MissingReplacement, lineIndex = index, rawLine = rawLine, gamePath = currentLine.Length > 1 ? currentLine[1] : "" });
				continue;
			}
			if (currentLine.Length < 3) continue;

			try
			{
				switch (replaceOp)
				{
					case "replace":
						if (!config.changeList.ContainsKey(currentLine[1]))
							config.changeList.Add(currentLine[1], System.IO.Path.Combine(FILES_DIR, currentLine[2]));
						config.lineNumberByGamePath.TryAdd(currentLine[1], index + 1);
						if (options.checkExtensions && !SettingsValidator.HasExtension(currentLine[1]))
						{
							flagged[index] = SettingsIssueKind.MissingExtension;
							issues.Add(new SettingsIssue { kind = SettingsIssueKind.MissingExtension, lineIndex = index, rawLine = rawLine, gamePath = currentLine[1], replacementFile = currentLine[2] });
						}
						break;
					case "replacehash":
						var parts = currentLine[1].Split("_");
						ulong hash = Convert.ToUInt32(parts[0], 16) | ((ulong)Convert.ToUInt32(parts[1], 16) << 32);
						if (!config.hashChangeList.ContainsKey(hash))
							config.hashChangeList.Add(hash, System.IO.Path.Combine(FILES_DIR, currentLine[2]));
						config.lineNumberByHash.TryAdd(hash, index + 1);
						break;
					case "replacenode":
						if (!config.nodeChangeList.ContainsKey(currentLine[1]))
							config.nodeChangeList.Add(currentLine[1], System.IO.Path.Combine(FILES_DIR, currentLine[2]));
						break;
					case "replacewem":
						if (!FileReplacer.TryParseWemId(currentLine[1], out uint wemId))
						{
							logger.Warning("settings.txt line " + (index + 1) + ": \"" + currentLine[1] + "\" is not a WEM id (expected a number like 123456789)");
							break;
						}
						if (!config.wemChangeList.ContainsKey(wemId))
							config.wemChangeList.Add(wemId, System.IO.Path.Combine(FILES_DIR, currentLine[2]));
						config.lineNumberByWem.TryAdd(wemId, index + 1);
						break;
				}
			}
			catch (Exception ex)
			{
				logger.Warning("settings.txt line " + (index + 1) + " could not be read: " + ex.Message);
			}
		}
		return config;
	}

	// ---- save ------------------------------------------------------------------------------------

	public void Save()
	{
		// refuse to clobber an edit made in Notepad (or by the File Changer) since we loaded
		byte[] disk;
		try { disk = ReadShared(Path); }
		catch (FileNotFoundException ex) { throw new IOException("settings.txt is missing. Put the file back, then press Refresh.", ex); }
		catch (Exception ex) { throw new IOException("Could not re-read settings.txt before saving: " + ex.Message, ex); }
		if (!IsOnDisk(disk)) throw new SettingsConflictException();

		if (!backedUpThisSession)
		{
			BackupNow();
			backedUpThisSession = true;
		}

		string text = string.Join(newline, Raw) + (trailingNewline && Raw.Count > 0 ? newline : "");
		byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
		for (int attempt = 0; ; attempt++)
		{
			try
			{
				// Nobody else can write while this is open. So look once more first: an editor may have saved since the
				// look above, above all if it kept the file busy and this is not the first attempt.
				using var file = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0);
				var old = new byte[file.Length];
				file.ReadExactly(old);
				if (!IsOnDisk(old)) throw new SettingsConflictException();
				Overwrite(file, old, bytes);
				// onto the disk now: after a power cut the file could be a mix of the old and the new text
				try { file.Flush(flushToDisk: true); } catch { }
				break;
			}
			catch (IOException) when (attempt < 5) { System.Threading.Thread.Sleep(100); }
		}
		onDisk = bytes;
		SaveMemory();
	}

	// The new text over the old one. If that fails, the old text goes back, so that the file is as it was. All in one
	// write: if another program has locked any part of the file, it fails before the first byte is changed.
	internal static void Overwrite(Stream file, byte[] old, byte[] text)
	{
		try
		{
			file.Position = 0;
			file.Write(text);
			file.SetLength(text.Length);
		}
		catch (Exception ex)
		{
			for (int attempt = 0; !PutBack(file, old); attempt++)
			{
				if (attempt == 5) throw new SettingsHalfWrittenException(KeepCopy(old), ex);
				System.Threading.Thread.Sleep(100);
			}
			throw;
		}
	}

	static bool PutBack(Stream file, byte[] old)
	{
		try
		{
			var now = new byte[file.Length];
			file.Position = 0;
			file.ReadExactly(now);
			if (now.AsSpan().SequenceEqual(old)) return true;   // nothing was written
			file.Position = 0;
			file.Write(old);
			file.SetLength(old.Length);
			return true;
		}
		catch { return false; }
	}

	static string KeepCopy(byte[] list)
	{
		try
		{
			string copy = NewBackupPath();
			System.IO.File.WriteAllBytes(copy, list);
			return copy;
		}
		catch { return null; }
	}

	static string NewBackupPath()
	{
		string dir = AppPaths.Data("settings_backups");
		Directory.CreateDirectory(dir);
		return System.IO.Path.Combine(dir, "settings_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
	}

	public string BackupNow()
	{
		string dest = NewBackupPath();
		System.IO.File.Copy(Path, dest, overwrite: true);
		// keep the newest 25 of our own backups; nothing else in that folder is ever touched
		foreach (var old in new FileInfo(dest).Directory.GetFiles("settings_*.txt").OrderByDescending(f => f.Name).Skip(25))
			try { old.Delete(); } catch { }
		return dest;
	}

	// ---- edits (in memory; the caller saves) ------------------------------------------------------

	public static string CleanTitle(string s)
	{
		s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim().TrimStart('#', ';').Trim();
		// " : " is the note separator, so it cannot appear inside a title
		while (s.Contains(" : ")) s = s.Replace(" : ", ": ");
		if (s.EndsWith(" :")) s = s[..^2];
		if (s.StartsWith("-")) s = s.TrimStart('-').Trim();
		if (StartsWithVerb(s)) s = "- " + s;   // would otherwise read as a commented directive
		return s;
	}

	public static string CleanNote(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

	static string TitleLine(string title, string note) => "#" + title + (note.Length > 0 ? " : " + note : "");

	public void SetTitle(ModEntry mod, string title, string note)
	{
		title = CleanTitle(title);
		note = CleanNote(note);
		if (title.Length == 0) title = CleanTitle(mod.DisplayTitle.Replace("·", "-"));
		if (mod.Untitled) Raw.Insert(mod.Start, TitleLine(title, note));
		else Raw[mod.TitleIndex] = TitleLine(title, note);
		ReparseNamed(AllMods);
	}

	public void RenameCategory(ModCategory cat, string name)
	{
		name = CleanTitle(name).Trim('-').Trim();
		if (name.Length == 0 || cat.Implicit) return;
		var m = HeaderRx.Match(Raw[cat.HeaderIndex].TrimEnd());
		Raw[cat.HeaderIndex] = m.Success ? m.Groups[1].Value + name + m.Groups[3].Value : HeaderLine(name);
		ReparseMoved(AllMods);
	}

	static string HeaderLine(string name) => "#" + new string('-', 72) + name + new string('-', 72);

	public void AddCategory(string name)
	{
		name = CleanTitle(name).Trim('-').Trim();
		if (name.Length == 0) return;
		if (Categories.Find(c => c.StaysLast) is { } stays)
		{
			// above the ones that stay last, or they would win over its mods
			int above = LastNonBlank(0, stays.HeaderIndex);
			int gap = above < 0 ? 0 : Math.Max(0, 2 - (stays.HeaderIndex - 1 - above));
			Raw.InsertRange(stays.HeaderIndex, Enumerable.Repeat("", gap).Concat(new[] { HeaderLine(name), "", "" }));
		}
		else
		{
			// at the end, but before a closing all-dash line if the file ends with one
			Raw.InsertRange(FooterStart(), new[] { "", "", HeaderLine(name), "", "" });
		}
		Reparse();
	}

	int LastNonBlank(int from, int to)
	{
		for (int i = to - 1; i >= from; i--)
			if (Raw[i].Trim().Length > 0) return i;
		return -1;
	}

	// just after the last line with content in the category
	int InsertPoint(ModCategory cat)
	{
		int from = cat.Implicit ? 0 : cat.HeaderIndex + 1;
		int last = LastNonBlank(from, cat.End);
		if (last >= 0 && Lines[last].Kind == LineKind.Separator && cat.End == Raw.Count)
			last = LastNonBlank(from, last);
		return last < 0 ? from : last + 1;
	}

	public void InsertMod(ModCategory cat, string title, string note, IList<string> lines) => InsertMods(cat, new[] { (title, note, lines.ToList()) });

	// several mods in one write (one reparse), in order, at the end of the category
	public void InsertMods(ModCategory cat, IList<(string Title, string Note, List<string> Lines)> mods)
	{
		int at = InsertPoint(cat);
		var block = new List<string>();
		foreach (var (title, note, lines) in mods)
		{
			block.AddRange(new[] { "", "", TitleLine(CleanTitle(title), CleanNote(note)) });
			block.AddRange(lines);
		}
		// keep a gap before whatever follows (usually the next header)
		if (at < Raw.Count && Raw[at].Trim().Length > 0) block.AddRange(new[] { "", "" });
		ChangeLines([], block.Select(l => (at, l)));
	}

	// An import: at the end of the category, or in front of everything in one that stays last, where the user's own mods win as well.
	// Returns the last one of them.
	public ModEntry AddMods(string categoryKey, IList<(string Title, string Note, List<string> Lines)> mods)
	{
		InsertMods(FindCategory(categoryKey), mods);
		var cat = FindCategory(categoryKey);
		if (!cat.StaysLast) return cat.Mods[^1];
		int first = cat.Mods.Count - mods.Count;
		for (int i = 0; i < mods.Count; i++) MoveModTo(FindCategory(categoryKey).Mods[first + i].Key, categoryKey, i);
		return FindCategory(categoryKey).Mods[mods.Count - 1];
	}

	// Takes lines out and puts others in, all in one go. At: the place in the list as it is now; several for one place keep their order.
	// Mods with the same title can get another number by that: when one before them is new, or has no lines left, or has some again.
	public void ChangeLines(ICollection<int> takeOut, IEnumerable<(int At, string Raw)> putIn)
	{
		var added = putIn.ToLookup(p => p.At, p => p.Raw);
		var text = new List<string>(Raw.Count);
		var first = new Dictionary<ModEntry, int>();   // the first line that is left of each mod, and where it is afterwards
		for (int i = 0; i <= Raw.Count; i++)
		{
			text.AddRange(added[i]);
			if (i == Raw.Count || takeOut.Contains(i)) continue;
			if (Lines[i].IsDirective) first.TryAdd(Lines[i].Mod, text.Count);
			text.Add(Raw[i]);
		}
		Raw = text;
		ReparseMoved(first.Keys.ToList(), () => first.Values.Select(i => Lines[i].Mod).ToList());
	}

	public void RemoveMod(ModEntry mod)
	{
		Raw.RemoveRange(mod.Start, mod.End - mod.Start);
		CollapseBlanks(mod.Start);
		ReparseMoved(AllMods.Where(m => m != mod));
	}

	public void MoveMod(ModEntry mod, string targetCategoryKey) => MoveModTo(mod.Key, targetCategoryKey, int.MaxValue);

	public void RemoveCategory(ModCategory cat)
	{
		if (cat.Implicit) return;
		int end = Math.Min(cat.End, FooterStart());
		Raw.RemoveRange(cat.HeaderIndex, end - cat.HeaderIndex);
		CollapseBlanks(Math.Min(cat.HeaderIndex, Raw.Count));
		Reparse();
	}

	// ---- reorganising: the file as categories of mod blocks -------------------------------------

	sealed class ModSeg { public string Key, PrevKey; public ModEntry Mod; public List<string> Lines; public bool Moved; }
	sealed class CatSeg { public string Key, Name; public bool Implicit, StaysLast, Moved; public List<string> Head = new(), Tail = new(); public List<ModSeg> Mods = new(); }

	// a closing all-dash line at the very end belongs to the file, not to the last category
	int FooterStart()
	{
		int last = LastNonBlank(0, Raw.Count);
		return last >= 0 && Lines[last].Kind == LineKind.Separator ? last : Raw.Count;
	}

	(List<string> prefix, List<CatSeg> cats, List<string> footer) Segment()
	{
		int footerStart = FooterStart();
		var cats = new List<CatSeg>();
		int first = Categories.Count == 0 ? footerStart : Categories[0].Implicit ? 0 : Categories[0].HeaderIndex;
		var prefix = Raw.GetRange(0, Math.Min(first, footerStart));
		foreach (var c in Categories)
		{
			int start = c.Implicit ? 0 : c.HeaderIndex;
			int end = Math.Max(start, Math.Min(c.End, footerStart));
			var seg = new CatSeg { Key = c.Key, Name = c.Name, Implicit = c.Implicit, StaysLast = c.StaysLast };
			int firstMod = c.Mods.Count > 0 ? c.Mods[0].Start : end;
			seg.Head.AddRange(Raw.GetRange(start, firstMod - start));
			for (int i = 0; i < c.Mods.Count; i++)
			{
				var m = c.Mods[i];
				int to = i + 1 < c.Mods.Count ? c.Mods[i + 1].Start : m.End;
				seg.Mods.Add(new ModSeg { Key = m.Key, Mod = m, Lines = Raw.GetRange(m.Start, to - m.Start), PrevKey = i > 0 ? c.Mods[i - 1].Key : null });
			}
			int tailFrom = c.Mods.Count > 0 ? c.Mods[^1].End : end;
			if (end > tailFrom) seg.Tail.AddRange(Raw.GetRange(tailFrom, end - tailFrom));
			cats.Add(seg);
		}
		return (prefix, cats, Raw.GetRange(footerStart, Raw.Count - footerStart));
	}

	// tidy: an empty line before every mod that has none. Without it all rows but the moved ones stay as they are.
	void Emit(List<string> prefix, List<CatSeg> cats, List<string> footer, bool tidy = true)
	{
		var o = new List<string>(Raw.Count + 64);
		void Gap(int n)
		{
			if (o.Count == 0) return;
			int have = 0;
			for (int i = o.Count - 1; i >= 0 && o[i].Trim().Length == 0; i--) have++;
			for (; have < n; have++) o.Add("");
		}
		bool LastHasText() => o.Count > 0 && o[^1].Trim().Length > 0;

		o.AddRange(prefix);
		foreach (var c in cats)
		{
			if (c.Moved || tidy && LastHasText()) Gap(2);
			o.AddRange(c.Head);
			for (int i = 0; i < c.Mods.Count; i++)
			{
				var m = c.Mods[i];
				var lines = m.Lines;
				string prev = i > 0 ? c.Mods[i - 1].Key : null;
				// an untitled block glues onto whatever mod ends up above it, so it gets a title
				bool needsTitle = m.Mod.Untitled && !m.Mod.IsNote && (m.Moved || prev != m.PrevKey) && i > 0;
				if (m.Moved || needsTitle)
				{
					lines = new List<string>(lines);
					while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
					if (m.Mod.Untitled && (needsTitle || m.Moved)) lines.Insert(0, TitleLine(CleanTitle(m.Mod.DisplayTitle.Replace("·", "-")), ""));
					if (LastHasText() || i > 0) Gap(2);
				}
				else if (tidy && LastHasText()) Gap(1);
				o.AddRange(lines);
				if ((m.Moved || needsTitle) && i + 1 < c.Mods.Count) Gap(2);
			}
			o.AddRange(c.Tail);
		}
		if (footer.Count > 0)
		{
			if (LastHasText()) Gap(2);
			o.AddRange(footer);
		}
		Raw = o;
		ReparseNamed(cats.SelectMany(c => c.Mods).Select(m => m.Mod));
	}

	// index = position in the target category's current mod list to insert before (int.MaxValue = end).
	// What comes into one that stays last goes to its top, so that it still wins; inside it the user can put a mod anywhere.
	public bool MoveModTo(string modKey, string categoryKey, int index)
	{
		var (prefix, cats, footer) = Segment();
		var src = cats.FirstOrDefault(c => c.Mods.Any(m => m.Key == modKey)) ?? throw new InvalidOperationException("mod not found");
		var dst = cats.FirstOrDefault(c => c.Key == categoryKey) ?? throw new InvalidOperationException("category not found");
		var seg = src.Mods.First(m => m.Key == modKey);
		int old = src.Mods.IndexOf(seg);
		src.Mods.RemoveAt(old);
		if (dst != src && dst.StaysLast) index = 0;
		if (dst == src && index > old) index--;
		index = Math.Clamp(index, 0, dst.Mods.Count);
		if (dst == src && index == old) return false;
		seg.Moved = true;
		dst.Mods.Insert(index, seg);
		Emit(prefix, cats, footer);
		return true;
	}

	// index = position in Categories to insert before; the TOP OF FILE section always stays first, and what stays last comes after all others
	public bool MoveCategory(string categoryKey, int index)
	{
		var (prefix, cats, footer) = Segment();
		var seg = cats.FirstOrDefault(c => c.Key == categoryKey);
		if (seg == null || seg.Implicit) return false;
		int old = cats.IndexOf(seg);
		cats.RemoveAt(old);
		if (index > old) index--;
		int last = cats.FindIndex(c => c.StaysLast);   // (there they begin)
		if (last < 0) last = cats.Count;
		index = seg.StaysLast ? Math.Clamp(index, last, cats.Count) : Math.Clamp(index, cats.Count > 0 && cats[0].Implicit ? 1 : 0, last);
		if (index == old) return false;
		seg.Moved = true;
		cats.Insert(index, seg);
		Emit(prefix, cats, footer);
		return true;
	}

	public enum SortMode { Everything, Categories, Mods, EverythingDescending }

	// A-Z by title. TOP OF FILE stays first and keepLastKey (BROKEN) stays last, only before what stays last by itself. There
	// the mods are left alone as well: the user's own are in front of the others. Ties keep their order.
	public int Sort(SortMode mode, string keepLastKey)
	{
		var (prefix, cats, footer) = Segment();
		bool desc = mode == SortMode.EverythingDescending;
		var cmp = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreSymbols);
		int changed = 0;
		if (mode != SortMode.Categories)
		{
			foreach (var c in cats.Where(c => !c.Implicit && !c.StaysLast))
			{
				var sorted = desc ? c.Mods.OrderByDescending(m => m.Mod.DisplayTitle, cmp).ToList() : c.Mods.OrderBy(m => m.Mod.DisplayTitle, cmp).ToList();
				for (int i = 0; i < sorted.Count; i++)
					if (sorted[i] != c.Mods[i]) { sorted[i].Moved = true; changed++; }
				c.Mods.Clear();
				c.Mods.AddRange(sorted);
			}
		}
		if (mode != SortMode.Mods)
		{
			var fixedFirst = cats.Where(c => c.Implicit).ToList();
			var fixedLast = cats.Where(c => c.Key == keepLastKey && !c.StaysLast).Concat(cats.Where(c => c.StaysLast)).ToList();
			var middle = cats.Except(fixedFirst).Except(fixedLast);
			var sorted = fixedFirst.Concat(desc ? middle.OrderByDescending(c => c.Name, cmp) : middle.OrderBy(c => c.Name, cmp)).Concat(fixedLast).ToList();
			for (int i = 0; i < sorted.Count; i++)
				if (sorted[i] != cats[i]) { sorted[i].Moved = true; changed++; }
			cats = sorted;
		}
		if (changed > 0) Emit(prefix, cats, footer);
		return changed;
	}

	void CollapseBlanks(int around)
	{
		int s = around, e = around;
		while (s > 0 && Raw[s - 1].Trim().Length == 0) s--;
		while (e < Raw.Count && Raw[e].Trim().Length == 0) e++;
		int extra = (e - s) - 3;
		if (extra > 0) Raw.RemoveRange(s, extra);
	}

	// ---- lock (always on) -----------------------------------------------------------------------

	public const string LockLine = "## MOD MANAGER: LOCKED - this mod always stays on";

	public static bool IsLockLine(string raw) =>
		raw != null && raw.TrimStart().StartsWith("## MOD MANAGER: LOCKED", StringComparison.OrdinalIgnoreCase);

	// Lock also switches the mod on. Returns false when nothing changed.
	public bool SetLocked(ModEntry mod, bool locked)
	{
		if (mod.IsNote || mod.Locked == locked) return false;
		if (locked)
		{
			int at = mod.Untitled ? mod.Directives[0].Index + 1 : mod.TitleIndex + 1;
			Raw.Insert(at, LockLine);
			Reparse();
			var again = AllMods.FirstOrDefault(m => m.Start == mod.Start);   // by its place: a key can fit two mods
			if (again != null && again.State == ModState.Off) SetModActive(again, true);
		}
		else
		{
			for (int i = Math.Min(mod.End, Raw.Count) - 1; i >= mod.Start; i--)
				if (IsLockLine(Raw[i])) Raw.RemoveAt(i);
			Reparse();
		}
		return true;
	}

	// Switches every locked mod that is off back on; returns their titles.
	public List<string> ReEnableLocked()
	{
		// not by key: with two categories of the same name a key can fit two mods
		var off = AllMods.Where(m => m.Locked && m.State == ModState.Off).ToList();
		if (off.Count > 0) SetModsActive(off, true);
		return off.Select(m => m.DisplayTitle).ToList();
	}

	// ---- stays last -----------------------------------------------------------------------------

	// A category with this line right under its header always comes after all others. It is for what only fills in where the user has no mod
	// (a program that upscales every texture writes such a list): the first line for a file wins, so nothing of it may come before a mod,
	// whatever category that is in. Like the lock it is a ## line, which the File Changer ignores.
	public const string LastLine = "## MOD MANAGER: STAYS LAST - every other category comes before this one, so its mods win";

	public static bool IsLastLine(string raw) =>
		raw != null && raw.TrimStart().StartsWith("## MOD MANAGER: STAYS LAST", StringComparison.OrdinalIgnoreCase);

	// Moves up what has come below such a category (an editor or another program has put it at the end of the file); returns the names.
	// Nobody has asked for it, so nothing else in the list changes.
	public List<string> KeepLast()
	{
		int first = Categories.FindIndex(c => c.StaysLast);
		if (first < 0 || Categories.Skip(first).All(c => c.StaysLast)) return new();
		var (prefix, cats, footer) = Segment();
		var after = cats.Skip(first).ToList();
		foreach (var c in after)
		{
			c.Moved = true;
			var end = c.Mods.Count > 0 ? c.Tail : c.Head;   // the empty lines below it: they would pile up at the end of the file
			if (c.StaysLast) while (end.Count > 0 && end[^1].Trim().Length == 0) end.RemoveAt(end.Count - 1);
		}
		Emit(prefix, cats.Take(first).Concat(after.Where(c => !c.StaysLast)).Concat(after.Where(c => c.StaysLast)).ToList(), footer, tidy: false);
		return after.Where(c => !c.StaysLast).Select(c => c.Name).ToList();
	}

	// ---- AUTO FIX for mods older than the game (see StaleListCheck) ------------------------------

	// the StaleListCheck key a line feeds: "file:<path lowercased>" for replace, "node:<name>" for replacenode
	public static string StaleKey(SLine l) => l.Verb switch
	{
		"replace" => "file:" + l.Target.ToLowerInvariant(),
		"replacenode" => "node:" + l.Target,
		_ => null,
	};

	// Switches off every active line for these targets so the game's own version is used again. Lines of
	// locked mods are left on (a lock means always on) and returned in lockedKept. Returns the lines as
	// they now read (with the ; prefix), for UNDO AUTO FIX.
	public List<string> DisableStaleTargets(ICollection<string> keys, out List<string> lockedKept)
	{
		var off = new List<string>();
		lockedKept = new List<string>();
		foreach (var l in Lines.Where(l => l.Active && StaleKey(l) is string k && keys.Contains(k)).ToList())
		{
			if (l.Mod != null && l.Mod.Locked) { lockedKept.Add(l.Raw.Trim()); continue; }
			if (SetLineActive(l, false) > 0) off.Add(Raw[l.Index]);
		}
		if (off.Count > 0) Reparse();
		return off;
	}

	// UNDO AUTO FIX: switches the given (;-prefixed) lines back on, wherever they are now. Returns how many.
	public int ReEnableLines(IEnumerable<string> disabledRaw)
	{
		var want = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (string r in disabledRaw) want[r] = want.GetValueOrDefault(r) + 1;
		int n = 0;
		foreach (var l in Lines.Where(l => l.Kind == LineKind.Disabled).ToList())
			if (want.TryGetValue(Raw[l.Index], out int left) && left > 0)
			{
				want[Raw[l.Index]] = left - 1;
				n += SetLineActive(l, true);
			}
		if (n > 0) Reparse();
		return n;
	}

	// ;-prefix / un-prefix directive lines. Returns how many changed.
	public int SetLineActive(SLine line, bool active)
	{
		if (!line.IsDirective || line.Active == active) return 0;
		Raw[line.Index] = active ? Raw[line.Index].TrimStart(';').TrimStart() : ";" + Raw[line.Index];
		return 1;
	}

	// ---- enable / disable a whole mod, remembering which lines were on ---------------------------

	static readonly string MemoryFile = AppPaths.Data("toggle_memory.json");
	Dictionary<string, List<string>> memory;
	string memoryOnDisk;

	Dictionary<string, List<string>> Memory
	{
		get
		{
			if (memory != null) return memory;
			memoryOnDisk = "{}";
			try
			{
				if (System.IO.File.Exists(MemoryFile))
				{
					string json = System.IO.File.ReadAllText(MemoryFile);
					memory = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json)?.Where(e => e.Value != null && !e.Value.Contains(null)).ToDictionary(e => e.Key, e => e.Value);
					memoryOnDisk = json;
				}
			}
			catch { }
			return memory ??= new();
		}
	}

	// What is remembered now, to put back if a change isn't saved, and with an undo. The lists in it never change.
	public Dictionary<string, List<string>> RememberedLines
	{
		get => new(Memory);
		set => memory = new(value);
	}

	// only after settings.txt itself is saved
	void SaveMemory()
	{
		MarkEntries();
		string json = JsonSerializer.Serialize(Memory);
		if (json == memoryOnDisk) return;
		try { System.IO.File.WriteAllText(MemoryFile, json); memoryOnDisk = json; } catch { }
	}

	public int SetModActive(ModEntry mod, bool active) => SetModsActive(new[] { mod }, active);

	// several mods with one parse at the end: with a long settings.txt, one per mod adds up to half a minute
	public int SetModsActive(IEnumerable<ModEntry> mods, bool active)
	{
		var these = mods.ToHashSet();
		return Switch(these, active, true, (mod, _) => mod != null && these.Contains(mod));
	}

	// Every mod in a category, except that locked ones stay on. Also one that has all its lines in BROKEN
	public int SetCategoryActive(ModCategory cat, bool active) =>
		Switch(cat.RealMods.Where(m => active ? m.State != ModState.On : m.State != ModState.Off && !m.Locked).ToHashSet(), active, false, (mod, home) => home == cat && (active || mod?.HasLock != true));

	// lines that are parked in BROKEN are switched with their mod, except when their entry there is switched itself
	int Switch(HashSet<ModEntry> mods, bool active, bool clicked, Func<ModEntry, ModCategory, bool> parkedToo)
	{
		var its = mods.Where(m => m.Directives.Any(d => d.Active != active)).Select(m => (Mod: m, Remembered: Memory.GetValueOrDefault(m.MemoryKey))).ToList();
		// nothing remembered, or all of that is on already: then every line goes on (see SwitchLines)
		bool All(ModEntry m) => Memory.GetValueOrDefault(m.MemoryKey)?.Select(Plain).ToHashSet() is not { } back || !m.Directives.Any(d => !d.Active && back.Contains(Plain(d.Raw)));
		var parked = Broken.SwitchParked(this, active, (entry, mod, home) => !mods.Contains(entry) && parkedToo(mod, home), All);
		Forget(its.Select(i => i.Mod).Union(parked.Homes).ToList());
		int changed = Broken.Followed + its.Sum(i => SwitchLines(i.Mod, active, i.Remembered, parked, clicked));
		if (changed > 0) Reparse();
		return changed;
	}

	// Lines are back from BROKEN in a mod that is off. They were switched off with it, so they go on with it too. alone: none of its others was on then
	public void GoOnWith(ModEntry mod, IEnumerable<string> lines, bool alone)
	{
		if (mod == null) return;
		var its = PlainLines(mod);
		var too = lines.Select(Plain).Where(its.Contains).ToList();
		if (too.Count == 0) return;
		if (Memory.TryGetValue(mod.MemoryKey, out var entry) && About(mod, entry)) Memory[mod.MemoryKey] = entry.Union(too).ToList();
		else if (alone) Memory[mod.MemoryKey] = too;
	}

	public static string Plain(string raw) => raw.TrimStart(';').TrimStart();

	static HashSet<string> PlainLines(ModEntry mod) => mod.Directives.Select(d => Plain(d.Raw)).ToHashSet();

	// Are these its own? What is remembered under its title can also be about another one that had the title before.
	// Its own has a mark, or one of its lines (see MarkEntries).
	static bool About(ModEntry mod, List<string> lines) => lines.Exists(IsMark) || PlainLines(mod).Overlaps(lines.Select(Plain));

	// These mods are switched, moved or removed: everything remembered about them so far is out of date, also what an older version
	// or a change in an editor left under another title or number. Only what another mod holds stays.
	void Forget(ICollection<ModEntry> mods)
	{
		if (mods.Count == 0 || Memory.Count == 0) return;
		var these = mods.ToHashSet();
		var lines = mods.SelectMany(PlainLines).ToHashSet();
		var holders = AllMods.ToLookup(m => m.MemoryKey);
		bool Held(KeyValuePair<string, List<string>> e, bool byThese) => holders[e.Key].Any(m => these.Contains(m) == byThese && About(m, e.Value));
		foreach (var e in Memory.Where(e => Held(e, true) || lines.Overlaps(e.Value.Select(Plain)) && !Held(e, false)).ToList()) Memory.Remove(e.Key);
	}

	// Mods with the same title are told apart by a number. The program's own changes move the entries along (see ReparseMoved). An
	// editor doesn't, and up to 1.0.10 all of them shared one entry. So when the list comes from outside, each entry goes to the
	// mod that is marked in it (see MarkEntries), or without a mark to one that is off and has its lines.
	void PlaceEntries()
	{
		var linesOf = new Dictionary<ModEntry, HashSet<string>>();   // made once: with thousands of mods of one title it takes seconds otherwise
		bool Has(ModEntry m, List<string> lines)
		{
			if (!linesOf.TryGetValue(m, out var its)) linesOf[m] = its = PlainLines(m);
			return lines.All(l => IsMark(l) || its.Contains(Plain(l)));
		}
		var byTitle = AllMods.Where(m => !m.IsNote).ToLookup(m => m.TitleKey);
		foreach (var entries in Memory.GroupBy(e => byTitle.Contains(e.Key) ? e.Key : e.Key[..Math.Max(e.Key.LastIndexOf('\u0001'), 0)]).ToList())
		{
			var same = byTitle[entries.Key].ToList();
			if (same.Count == 0 || same.Count == 1 && entries.All(e => e.Key == entries.Key)) continue;   // nothing to mix up
			var reading = (entries.Any(e => e.Value.Exists(IsMark)) ? same : new()).ToLookup(MarkOf);
			var marked = entries.ToDictionary(e => e.Key, e => e.Value.Where(IsMark).SelectMany(l => reading[l]).ToList());
			var taken = marked.Values.SelectMany(m => m).ToHashSet();
			bool Fits(ModEntry m, KeyValuePair<string, List<string>> e)
			{
				if (marked[e.Key].Count > 0) return marked[e.Key].Contains(m);
				// if none reads like the mark any more, an editor changed it: then the number has to do
				return !taken.Contains(m) && (e.Value.Exists(IsMark) ? m.MemoryKey == e.Key : m.State == ModState.Off) && Has(m, e.Value);
			}
			var astray = entries.Where(e => !same.Any(m => m.MemoryKey == e.Key && Fits(m, e))).ToList();
			foreach (var e in astray) Memory.Remove(e.Key);
			astray.RemoveAll(e => same.Find(m => Fits(m, e) && !Memory.ContainsKey(m.MemoryKey)) is { } to && Memory.TryAdd(to.MemoryKey, e.Value));
			// the others stay where they are, except when only another mod has those lines. It gets them if it is partly on, without an entry. Else they are out of date
			bool Stays(KeyValuePair<string, List<string>> e) => same.Any(m => m.MemoryKey == e.Key && Has(m, e.Value)) || !same.Any(m => Has(m, e.Value));
			foreach (var e in astray.Where(Stays)) Memory.TryAdd(e.Key, e.Value);
			foreach (var e in astray.Where(e => !Stays(e)))
				if (same.Find(m => m.State == ModState.Partial && Has(m, e.Value)) is { } to) Memory.TryAdd(to.MemoryKey, e.Value);
		}
	}

	// A mod that is off and has all lines of its entry shows that the entry is its own. One where a line was switched on by hand
	// afterwards doesn't, and that line can also go to BROKEN. So its entry gets one more, a mark that says how the mod reads now.
	// It is no line of any mod, so older versions don't mind it.
	void MarkEntries()
	{
		foreach (var m in AllMods)
		{
			if (!Memory.TryGetValue(m.MemoryKey, out var entry)) continue;
			var lines = entry.Where(l => !IsMark(l)).ToList();
			bool shows = m.State == ModState.Off && PlainLines(m).IsSupersetOf(lines.Select(Plain));
			if (!shows && About(m, entry)) lines.Add(MarkOf(m));
			if (!lines.SequenceEqual(entry)) Memory[m.MemoryKey] = lines;
		}
	}

	static bool IsMark(string line) => line.StartsWith('#');
	static string MarkOf(ModEntry m) => "## the mod that reads " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', m.Directives.Select(d => d.Raw)))))[..16];

	// Reparse after mods got another title, category or place, or were removed.
	// mods: as they were before, in the order they have now.
	List<ModEntry> ReparseMoved(IEnumerable<ModEntry> mods)
	{
		var before = mods.ToList();
		return ReparseMoved(before, () => AllMods.Select(m => m.Directives.Count).SequenceEqual(before.Select(m => m.Directives.Count)) ? AllMods.ToList() : null);
	}

	// The same after a change that can also give mods another title or category: their lines in BROKEN stay theirs
	void ReparseNamed(IEnumerable<ModEntry> mods)
	{
		var before = mods.ToList();
		var parked = OnlyTrying ? new() : Broken.Homes(this);
		if (ReparseMoved(before) is not { } now) return;
		foreach (var (group, mod) in parked)
			if (before.IndexOf(mod) is >= 0 and var i) Broken.NowIn(group, now[i]);
	}

	// Reparse, and what a mod remembers while it is off goes with it, whatever its title, category or number is afterwards.
	// before: the mods that are still there. find: the same ones in the new list, or null if there is no telling which is which.
	List<ModEntry> ReparseMoved(List<ModEntry> before, Func<List<ModEntry>> find)
	{
		var own = before.Select(m => Memory.TryGetValue(m.MemoryKey, out var lines) && About(m, lines) ? lines : null).ToList();
		Forget(AllMods.Except(before).ToList());   // the removed ones
		Reparse();
		var now = find();
		if (now == null) { PlaceEntries(); return null; }
		var moved = Enumerable.Range(0, now.Count).Where(i => now[i].MemoryKey != before[i].MemoryKey).ToList();
		Forget(moved.Select(i => now[i]).Concat(AllMods.Except(now)).ToList());   // the new ones have nothing to remember yet
		foreach (int i in moved)
			if (own[i] != null) Memory[now[i].MemoryKey] = own[i];
		return now;
	}

	int SwitchLines(ModEntry mod, bool active, List<string> remembered, ParkedLines parked, bool clicked)
	{
		int changed = 0;
		if (!active)
		{
			var on = mod.Directives.Where(d => d.Active).Select(d => d.Raw).ToList();
			// alternatives (several lines for one target, only one on) come back the same way. (one that is off can also be in BROKEN)
			if (on.Count < mod.Directives.Count || parked.Some.Contains(mod)) Memory[mod.MemoryKey] = on;
			foreach (var d in mod.Directives) changed += SetLineActive(d, false);
		}
		else
		{
			// a set: a list would have to be searched for every line, half a minute with 56,000 of them
			var back = remembered?.Select(Plain).ToHashSet() ?? new();
			var its = mod.Directives.Where(d => back.Contains(Plain(d.Raw))).ToList();
			foreach (var d in its) changed += SetLineActive(d, true);
			if (changed == 0 && !(its.Count > 0 && parked.Some.Contains(mod)))   // (a remembered line in BROKEN went on, and those here are on already)
			{
				// nothing remembered: turn lines on, but only the first line per target, since the
				// File Changer only ever applies the first one anyway
				void Rest(Func<string, bool> free)
				{
					var targets = new HashSet<string>(mod.Directives.Where(d => d.Active).Select(d => d.Verb + " " + d.Target));
					foreach (var d in mod.Directives)
						if (!d.Active && free(d.Verb + " " + d.Target) && targets.Add(d.Verb + " " + d.Target)) changed += SetLineActive(d, true);
				}
				Rest(target => !parked.Taken.Contains((mod, target)));   // no other choice beside one that is on in BROKEN
				if (clicked && changed == 0 && mod.ActiveCount == 0 && !parked.Homes.Contains(mod)) Rest(_ => true);   // but a click on a mod that is off does something
			}
		}
		return changed;
	}
}
