using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileChanger;

namespace ModManager;

enum CopyAction { Copy, Identical, Rename, Overwrite, KeepExisting, NoFile, NotFound }

// One replace line waiting to be imported.
sealed class ImportRow
{
	public bool Include = true;
	public string Mod = "";
	public string Verb = "replace";
	public string Target = "";
	public string Token = "";          // the file token as written in the package
	public string DestToken = "";      // the token that goes into settings.txt (renamed on conflict)
	public string Source;              // full path of the file in the package, null if none/not found
	public bool Active = true;
	public CopyAction Action;
	public string Status = "";
	public System.Drawing.Color StatusColor = Skin.Dim;
}

// A dropped mod: a folder or zip (ideally with a settings.txt snippet, the way the files\_Projects
// folders are laid out), a loose snippet .txt, or loose replacement files.
sealed class ModPackage
{
	public string Name = "";
	public string Folder;              // where the files are (null for loose files)
	public List<string> LooseFiles;    // loose-file drops
	public string SnippetPath;
	public string SuggestedCategory;
	public readonly List<ImportRow> Rows = new();
	public readonly Dictionary<string, string> Notes = new();   // mod title -> note from the snippet
	public string TempDir;             // extracted zip, deleted after import
	public string SourceDescription = "";

	static readonly string[] IgnoredExtensions = { ".txt", ".md", ".orig", ".bak", ".ini", ".url", ".lnk", ".db", ".json", ".log" };

	public int DistinctMods => Rows.Select(r => r.Mod).Distinct().Count();

	// ---- building packages from a drop -----------------------------------------------------------

	public static List<ModPackage> FromDrop(string[] paths, List<string> problems)
	{
		var result = new List<ModPackage>();
		var loose = new List<string>();
		foreach (string p in paths)
		{
			try
			{
				if (Directory.Exists(p)) result.Add(FromFolder(p, new DirectoryInfo(p).Name));
				else if (p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) result.Add(FromZip(p));
				else if (p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) result.Add(FromSnippet(p, Path.GetDirectoryName(p), Path.GetFileNameWithoutExtension(p)));
				else if (p.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
					problems.Add(Path.GetFileName(p) + ": .rar/.7z are not supported - extract it and drop the folder");
				else if (File.Exists(p)) loose.Add(p);
			}
			catch (Exception ex) { problems.Add(Path.GetFileName(p) + ": " + ex.Message); }
		}
		if (loose.Count > 0) result.Add(FromLooseFiles(loose));
		return result;
	}

	static ModPackage FromZip(string zip)
	{
		string tmp = Path.Combine(AppPaths.Data("import_tmp"), Guid.NewGuid().ToString("N")[..8]);
		Directory.CreateDirectory(tmp);
		ZipFile.ExtractToDirectory(zip, tmp);
		// a zip holding a single folder is that folder
		string root = tmp;
		var dirs = Directory.GetDirectories(tmp);
		if (dirs.Length == 1 && Directory.GetFiles(tmp).Length == 0) root = dirs[0];
		var pkg = FromFolder(root, Path.GetFileNameWithoutExtension(zip));
		pkg.TempDir = tmp;
		pkg.SourceDescription = zip;
		return pkg;
	}

	static ModPackage FromFolder(string folder, string name)
	{
		string snippet = FindSnippet(folder);
		if (snippet != null)
		{
			var pkg = FromSnippet(snippet, folder, name);
			pkg.SourceDescription = folder;
			return pkg;
		}
		var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
			.Where(f => !IgnoredExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
			.ToList();
		var p = FromLooseFiles(files);
		p.Name = name;
		p.Folder = folder;
		p.SourceDescription = folder + "  (no settings.txt found - fill in the game paths)";
		foreach (var r in p.Rows) r.Mod = name;
		return p;
	}

	// settings.txt at the top, else any top-level .txt with a replace line, else a settings.txt a couple of levels down
	static string FindSnippet(string folder)
	{
		string top = Path.Combine(folder, "settings.txt");
		if (File.Exists(top)) return top;
		foreach (string txt in Directory.GetFiles(folder, "*.txt"))
			if (HasDirective(txt)) return txt;
		foreach (string deep in Directory.EnumerateFiles(folder, "settings.txt", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }))
			return deep;
		return null;
	}

	static bool HasDirective(string txt)
	{
		try { return File.ReadLines(txt).Take(4000).Any(l => SettingsDocument.Classify(l, 0).IsDirective); }
		catch { return false; }
	}

	static ModPackage FromSnippet(string snippetPath, string folder, string name)
	{
		var pkg = new ModPackage { Name = name, Folder = folder, SnippetPath = snippetPath, SourceDescription = snippetPath };
		string title = null;
		int i = 0;
		foreach (string raw in File.ReadAllLines(snippetPath))
		{
			var l = SettingsDocument.Classify(raw, i++);
			switch (l.Kind)
			{
				case LineKind.Header:
					pkg.SuggestedCategory ??= l.Target;
					break;
				case LineKind.Title:
					var (t, note) = SettingsDocument.SplitTitle(raw);
					title = t;
					if (note.Length > 0) pkg.Notes[t] = note;
					break;
				case LineKind.Directive:
				case LineKind.Disabled:
					pkg.Rows.Add(new ImportRow
					{
						Mod = title ?? name,
						Verb = l.Verb,
						Target = l.Target,
						Token = l.File,
						Active = l.Active,
						Source = ResolveSource(folder, l.File, l.Verb),
					});
					break;
			}
		}
		if (pkg.Rows.Count == 0) throw new InvalidDataException("no replace lines in " + Path.GetFileName(snippetPath));
		return pkg;
	}

	static string ResolveSource(string folder, string token, string verb)
	{
		if (token.Length == 0 || folder == null) return null;
		if (verb == "replacewem" && FileReplacer.TryParseWemId(token, out _)) return null;
		try
		{
			string direct = Path.Combine(folder, token.Replace('/', Path.DirectorySeparatorChar));
			if (File.Exists(direct)) return direct;
			string name = Path.GetFileName(token);
			return Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault();
		}
		catch { return null; }
	}

	static ModPackage FromLooseFiles(List<string> files)
	{
		string name = files.Count == 1 ? Path.GetFileNameWithoutExtension(files[0]) : "IMPORTED " + DateTime.Now.ToString("yyyy-MM-dd HH-mm");
		var pkg = new ModPackage { Name = name, LooseFiles = files, SourceDescription = files.Count == 1 ? files[0] : files.Count + " loose files" };
		foreach (string f in files)
		{
			string ext = Path.GetExtension(f).ToLowerInvariant();
			pkg.Rows.Add(new ImportRow
			{
				Mod = name,
				Verb = ext == ".node" ? "replacenode" : ext == ".wem" ? "replacewem" : "replace",
				Token = Path.GetFileName(f),
				Source = f,
			});
		}
		return pkg;
	}

	// ---- analysis against the current install ------------------------------------------------------

	// Fills blanks (game paths from existing lines that use the same file), decides what happens
	// to each file, and warns about lines the File Changer would ignore (first line wins).
	public void Analyse(SettingsDocument doc, bool firstTime)
	{
		var byFile = new Dictionary<string, SLine>(StringComparer.OrdinalIgnoreCase);
		var activeTargets = new Dictionary<string, SLine>();
		foreach (var l in doc.Lines)
		{
			if (!l.IsDirective) continue;
			if (l.File.Length > 0 && !byFile.ContainsKey(Path.GetFileName(l.File))) byFile[Path.GetFileName(l.File)] = l;
			// (what stays last comes after the new mod, wherever that goes)
			if (l.Active && l.Mod?.Category.StaysLast != true && !activeTargets.ContainsKey(l.Verb + " " + l.Target)) activeTargets[l.Verb + " " + l.Target] = l;
		}

		var usedDest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		// files this package will copy, by destination: a texture pack often uses one file for several lines
		var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var r in Rows)
		{
			if (firstTime && r.Target.Length == 0 && byFile.TryGetValue(Path.GetFileName(r.Token), out var known) && known.Verb == r.Verb)
				r.Target = known.Target;

			// file
			if (r.Verb == "replacewem" && FileReplacer.TryParseWemId(r.Token, out _))
			{
				r.Action = CopyAction.NoFile;
				r.DestToken = r.Token;
			}
			else if (r.Source == null)
			{
				r.Action = doc.FileExists(r.Token) ? CopyAction.KeepExisting : CopyAction.NotFound;
				r.DestToken = r.Token;
			}
			else
			{
				string dest = Path.Combine(AppPaths.FilesPath, r.Token.Replace('/', Path.DirectorySeparatorChar));
				if (firstTime || r.Action is CopyAction.Copy or CopyAction.Identical or CopyAction.NotFound or CopyAction.NoFile)
				{
					if (!File.Exists(dest)) r.Action = CopyAction.Copy;
					else if (SameFile(dest, r.Source)) r.Action = CopyAction.Identical;
					else r.Action = CopyAction.Rename;   // never clobber a file another mod uses
				}
				// the same name claimed earlier in this package by a different file (e.g. Tex.dds vs tex.dds)
				if (r.Action == CopyAction.Copy && pending.TryGetValue(r.Token, out string other)
				    && !string.Equals(other, r.Source, StringComparison.OrdinalIgnoreCase) && !SameFile(other, r.Source))
					r.Action = CopyAction.Rename;
				r.DestToken = r.Action == CopyAction.Rename ? UniqueToken(r.Token, usedDest) : r.Token;
				if (r.Action is CopyAction.Copy or CopyAction.Rename or CopyAction.Overwrite) pending.TryAdd(r.DestToken, r.Source);
			}
			usedDest.Add(r.DestToken);

			// status
			if (!r.Include) { r.Status = "SKIPPED"; r.StatusColor = Skin.Faint; continue; }
			if (r.Target.Length == 0) { r.Status = "NEEDS A GAME PATH"; r.StatusColor = Skin.Alert; continue; }
			if (UnsafeToken(r.Token)) { r.Status = "FILE PATH LEAVES files\\ - NOT IMPORTED"; r.StatusColor = Skin.Alert; continue; }
			if (r.Action == CopyAction.NotFound) { r.Status = "FILE NOT IN PACKAGE - ADDED OFF"; r.StatusColor = Skin.Alert; continue; }
			if (r.Verb == "replace" && !SettingsValidator.HasExtension(r.Target)) { r.Status = "GAME PATH HAS NO EXTENSION"; r.StatusColor = Skin.Alert; continue; }
			if (activeTargets.TryGetValue(r.Verb + " " + r.Target, out var winner))
			{
				r.Status = $"L{winner.Index + 1} ALREADY REPLACES THIS ({winner.Mod?.DisplayTitle ?? "?"}) - FIRST WINS";
				r.StatusColor = Skin.Warn;
				continue;
			}
			(r.Status, r.StatusColor) = r.Action switch
			{
				CopyAction.Identical => ("OK  //  SAME FILE ALREADY IN files\\", Skin.On),
				CopyAction.Rename => ("OK  //  NAME TAKEN, COPIED AS " + r.DestToken, Skin.Info),
				CopyAction.Overwrite => ("OVERWRITES files\\" + r.Token, Skin.Warn),
				CopyAction.KeepExisting => ("OK  //  USES THE COPY ALREADY IN files\\", Skin.On),
				CopyAction.NoFile => ("OK  //  GAME WEM ID, NO FILE", Skin.On),
				_ => ("OK", Skin.On),
			};
		}
	}

	// A file path from a settings.txt is used as written (files\name or files\_Projects\...\name),
	// but it must stay inside files\: a shared mod could otherwise write anywhere on the disk.
	public static bool UnsafeToken(string token)
	{
		if (string.IsNullOrEmpty(token)) return false;
		string t = token.Replace('\\', '/');
		return t.StartsWith("/") || t.Contains(':') || t.Split('/').Any(s => s.Trim() == "..");
	}

	string UniqueToken(string token, HashSet<string> used)
	{
		string dir = Path.GetDirectoryName(token.Replace('/', Path.DirectorySeparatorChar)) ?? "";
		string stem = Path.GetFileNameWithoutExtension(token), ext = Path.GetExtension(token);
		string tag = new string(Name.Where(char.IsLetterOrDigit).Take(16).ToArray()).ToLowerInvariant();
		if (tag.Length == 0) tag = "mod";
		for (int n = 1; ; n++)
		{
			string cand = stem + "_" + tag + (n > 1 ? n.ToString() : "") + ext;
			string tok = dir.Length > 0 ? Path.Combine(dir, cand).Replace('\\', '/') : cand;
			if (!used.Contains(tok) && !File.Exists(Path.Combine(AppPaths.FilesPath, tok.Replace('/', Path.DirectorySeparatorChar))))
				return tok;
		}
	}

	static bool SameFile(string a, string b)
	{
		try
		{
			var fa = new FileInfo(a); var fb = new FileInfo(b);
			if (fa.Length != fb.Length) return false;
			using var sa = fa.OpenRead(); using var sb = fb.OpenRead();
			return SHA256.HashData(sa).AsSpan().SequenceEqual(SHA256.HashData(sb));
		}
		catch { return false; }
	}

	// ---- doing it ------------------------------------------------------------------------------------

	// Copies the files. Returns the settings lines grouped by mod title, in package order.
	// All or nothing: if a copy fails, the files this import already copied are removed again, so a failed
	// import never leaves files behind without their settings.txt lines.
	public List<(string Title, List<string> Lines)> CopyFiles(bool enabled, ILogger log)
	{
		var groups = new List<(string, List<string>)>();
		var created = new List<string>();
		int copied = 0, shared = 0;
		try
		{
			foreach (var r in Rows.Where(r => r.Include && r.Target.Length > 0 && !UnsafeToken(r.Token) && !UnsafeToken(r.DestToken)))
			{
				if (r.Source != null && r.Action is CopyAction.Copy or CopyAction.Rename or CopyAction.Overwrite)
				{
					string dest = Path.Combine(AppPaths.FilesPath, r.DestToken.Replace('/', Path.DirectorySeparatorChar));
					if (r.Action != CopyAction.Overwrite && File.Exists(dest))
					{
						// already there: copied for an earlier line of this package (one texture used for several
						// game paths), or left by an earlier attempt - fine as long as it is the same file
						if (!SameFile(dest, r.Source))
							throw new IOException("files\\" + r.DestToken.Replace('/', '\\') + " already exists with different content.");
						shared++;
					}
					else
					{
						bool existed = File.Exists(dest);
						Directory.CreateDirectory(Path.GetDirectoryName(dest));
						File.Copy(r.Source, dest, overwrite: r.Action == CopyAction.Overwrite);
						if (!existed) created.Add(dest);
						copied++;
					}
				}
				bool on = enabled && r.Active && r.Action != CopyAction.NotFound;
				string line = (on ? "" : ";") + r.Verb + " " + r.Target + " " + r.DestToken;
				int g = groups.FindIndex(x => x.Item1 == r.Mod);
				if (g < 0) { groups.Add((r.Mod, new List<string>())); g = groups.Count - 1; }
				groups[g].Item2.Add(line);
			}
		}
		catch
		{
			foreach (string f in created) try { File.Delete(f); } catch { }
			if (created.Count > 0) log.Warning($"Import {Name}: removed the {created.Count} file(s) it had already copied - nothing was imported.");
			throw;
		}
		log.Log($"Import {Name}: {copied} file(s) copied into files\\" + (shared > 0 ? $", {shared} line(s) reuse a file already there" : ""));
		return groups;
	}

	// The user's habit: a storage copy of each mod under files\_Projects\<name>.
	public string KeepProjectCopy(ILogger log)
	{
		try
		{
			string safe = string.Concat(Name.Split(Path.GetInvalidFileNameChars())).Trim();
			if (safe.Length == 0) safe = "Imported mod";
			string dest = Path.Combine(AppPaths.ProjectsPath, safe);
			for (int n = 2; Directory.Exists(dest) || File.Exists(dest); n++) dest = Path.Combine(AppPaths.ProjectsPath, safe + " (" + n + ")");
			Directory.CreateDirectory(dest);
			if (Folder != null)
			{
				foreach (string f in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
				{
					string rel = Path.GetRelativePath(Folder, f);
					string to = Path.Combine(dest, rel);
					Directory.CreateDirectory(Path.GetDirectoryName(to));
					File.Copy(f, to, overwrite: false);
				}
			}
			else if (LooseFiles != null)
			{
				foreach (string f in LooseFiles) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: false);
			}
			log.Log("Import " + Name + ": storage copy kept in " + Path.GetRelativePath(AppPaths.FileChangerRoot, dest));
			return dest;
		}
		catch (Exception ex)
		{
			log.Warning("Import " + Name + ": could not keep a copy in files\\_Projects: " + ex.Message);
			return null;
		}
	}

	public void Cleanup()
	{
		if (TempDir == null) return;
		try { Directory.Delete(TempDir, recursive: true); } catch { }
	}
}
