using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileChanger;

namespace ModManager;

// What one mod's export zip will hold.
sealed class ExportPlan
{
	public string Title = "";
	public readonly List<string> Lines = new();                                 // the zip's settings.txt
	public readonly List<(string Entry, string Source)> Files = new();          // zip entry (as in the replace line) -> file in files\
	public readonly List<string> LeftOut = new();                               // lines that could not be exported, with the reason
	public int DirectiveCount;
}

// Right-click a mod -> EXPORT AS ZIP. The zip is exactly what the importer wants: settings.txt and the files at
// the top, each file at the path its replace line uses (files\_Projects\X\a.dds -> _Projects/X/a.dds), so
// dropping it on any mod manager puts everything back where the lines expect it.
static class ModExport
{
	public const string ReadmeName = "HOW TO INSTALL.txt";

	public static ExportPlan Plan(SettingsDocument doc, ModEntry mod)
	{
		var p = new ExportPlan { Title = SettingsDocument.CleanTitle(mod.DisplayTitle.Replace("·", "-")) };
		if (p.Title.Length == 0) p.Title = "Mod";
		// a mod that is switched off is shared switched on; a partly-on mod keeps its choice of lines
		bool allOff = mod.State == ModState.Off;

		if (!mod.Category.Implicit && mod.Category.HeaderIndex >= 0)
		{
			p.Lines.Add(doc.Raw[mod.Category.HeaderIndex]);
			p.Lines.Add("");
		}
		p.Lines.Add(mod.Untitled ? "#" + p.Title : doc.Raw[mod.TitleIndex]);

		var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		int from = mod.Untitled ? mod.Start : mod.TitleIndex + 1;
		for (int i = from; i < mod.End && i < doc.Raw.Count; i++)
		{
			string raw = doc.Raw[i];
			var l = SettingsDocument.Classify(raw, i);
			if (SettingsDocument.IsLockLine(raw)) continue;   // a lock is the sharer's choice, not part of the mod
			if (!l.IsDirective) { p.Lines.Add(raw); continue; }

			bool needsFile = !(l.Verb == "replacewem" && FileReplacer.TryParseWemId(l.File, out _));
			if (l.File.Length == 0) { p.LeftOut.Add("no replacement file named:  " + raw.Trim()); continue; }
			if (needsFile)
			{
				if (ModPackage.UnsafeToken(l.File)) { p.LeftOut.Add("file is outside the files folder:  " + l.File); continue; }
				string src;
				try { src = Path.Combine(AppPaths.FilesPath, l.File.Replace('/', '\\')); }
				catch { p.LeftOut.Add("not a valid file name:  " + l.File); continue; }
				if (!File.Exists(src)) { p.LeftOut.Add("file not found in files\\:  " + l.File); continue; }
				string entry = l.File.Replace('\\', '/');
				if (!entries.ContainsKey(entry))
				{
					entries[entry] = src;
					p.Files.Add((entry, src));
				}
			}
			p.Lines.Add(allOff && !l.Active ? raw.TrimStart(';').TrimStart() : raw);
			p.DirectiveCount++;
		}
		while (p.Lines.Count > 0 && p.Lines[^1].Trim().Length == 0) p.Lines.RemoveAt(p.Lines.Count - 1);
		return p;
	}

	public static string SafeFileName(string title)
	{
		var bad = Path.GetInvalidFileNameChars();
		string s = new string(title.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
		return s.Length == 0 ? "Mod" : s.Length > 80 ? s[..80].TrimEnd() : s;
	}

	// Writes to a temporary name first, so a failed export never leaves a broken zip behind.
	public static void Write(ExportPlan p, string zipPath)
	{
		string part = zipPath + ".part";
		try
		{
			using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write))
			using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
			{
				AddText(zip, "settings.txt", string.Join("\r\n", p.Lines) + "\r\n");
				if (!p.Files.Any(f => string.Equals(f.Entry, ReadmeName, StringComparison.OrdinalIgnoreCase)))
					AddText(zip, ReadmeName, Readme(p));
				foreach (var (entry, src) in p.Files)
					zip.CreateEntryFromFile(src, entry, CompressionLevel.Optimal);
			}
			File.Move(part, zipPath, true);
		}
		catch
		{
			try { if (File.Exists(part)) File.Delete(part); } catch { }
			throw;
		}
	}

	static void AddText(ZipArchive zip, string name, string text)
	{
		using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
		w.Write(text);
	}

	static string Readme(ExportPlan p) => string.Join("\r\n", new[]
	{
		p.Title,
		"Exported with SWTOR Mod Manager.",
		"",
		"HOW TO INSTALL (SWTOR Mod Manager)",
		"  1. Open SWTOR Mod Manager.",
		"  2. Drag this .zip file onto the mod manager window. You don't need to unzip it.",
		"  3. Click IMPORT. The mod appears in your list.",
		"  4. Patch as usual.",
		"",
		"HOW TO INSTALL (plain SWTOR File Changer)",
		"  1. Unzip this file.",
		"  2. Copy everything except settings.txt and this file into your File Changer's files folder,",
		"     keeping any folders exactly as they are.",
		"  3. Copy the lines from this settings.txt to the end of your own settings.txt.",
		"",
	});
}
