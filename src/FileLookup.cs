using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ModManager;

// "Is this file there?" for every line of settings.txt, for one pass over the list.
//
// The list can name tens of thousands of files in subfolders of files\ (a big texture pack does), and asking Windows
// about each of them took seconds, on every switch of a mod. Here each folder is listed once, and the names are looked
// up in that listing.
//
// Make a new one for each pass and don't keep it. A folder in files\ can be a link to another drive, and the watcher on
// files\ sees nothing of what happens behind a link: an older listing would miss files that came, went or were unplugged.
//
// The answers are those of File.Exists. Where a listing could say something else, Windows is asked about the name itself.
sealed class FileLookup
{
	// the files in one folder, found in any upper/lower case
	sealed class Listing : HashSet<string>
	{
		public bool Twins;     // two of the names differ only in upper/lower case
		public bool AnyCase;   // Windows doesn't tell upper and lower case apart in this folder
		public Listing() : base(StringComparer.OrdinalIgnoreCase) { }
	}

	static readonly char[] Cuts = { '/', '\\' };
	static readonly Listing Nothing = new();

	readonly string root;
	readonly Dictionary<string, Listing> folders = new();   // as written in the list; null = can't be listed
	readonly HashSet<string> there = new(), gone = new();   // folders asked about; below one that's gone nothing is there

	public FileLookup(string root) { this.root = root; }

	public static bool Ask(string root, string name)
	{
		try { return File.Exists(Path.Combine(root, name)); }
		catch { return false; }
	}

	public bool Exists(string name)
	{
		if (!IsPlain(name, out int cut)) return Ask(root, name);
		string folder = name.Substring(0, cut), file = name.Substring(cut + 1);
		if (!folders.TryGetValue(folder, out var files)) folders[folder] = files = List(folder);
		if (files == null) return Ask(root, name);
		if (!files.TryGetValue(file, out string real)) return false;
		if (real == file || files.AnyCase) return true;

		// written in other upper/lower case: the same file, except in the rare folder that is set to tell them apart.
		// One yes from Windows goes for the whole folder
		if (!Ask(root, name)) return false;
		files.AnyCase = !files.Twins;
		return true;
	}

	// folder/file in ordinary characters. Not plain: "..", full paths, dots or spaces Windows would drop, "~" (short names),
	// ":" (streams), "nul" (a device when a path ends in it), letters that Windows and .NET may not match the same way in upper
	// and lower case, and endless names
	static bool IsPlain(string name, out int cut)
	{
		cut = -1;
		if (name.Length > 1000 || name.Contains("nul", StringComparison.OrdinalIgnoreCase)) return false;
		char before = '/';
		for (int i = 0; i < name.Length; i++)
		{
			char c = name[i];
			if (c is '/' or '\\')
			{
				if (before is '/' or '\\' or '.') return false;
				cut = i;
			}
			else if (c is <= ' ' or > '}' or ':') return false;
			before = c;
		}
		return cut >= 0 && before is not ('/' or '\\' or '.');
	}

	Listing List(string folder)
	{
		for (int i = folder.Length; i > 0 && gone.Count > 0; i = folder.LastIndexOfAny(Cuts, i - 1))
			if (gone.Contains(folder.Substring(0, i))) return Nothing;

		SetThreadErrorMode(1, out uint before);   // no "there is no disk in the drive" box from Windows. File.Exists sees to that itself
		try
		{
			var files = new Listing();
			foreach (string f in Directory.EnumerateFiles(Path.Combine(root, folder)))
				if (!files.Add(Path.GetFileName(f))) files.Twins = true;
			return files;
		}
		catch (DirectoryNotFoundException) { }
		catch { if (IsThere(folder)) return null; }
		finally { SetThreadErrorMode(before, out _); }

		// not there. If its drive is unplugged, neither is anything beside it: find where the missing part starts, so that
		// not every folder in it has to wait for the drive
		for (int i = folder.IndexOfAny(Cuts); i > 0; i = folder.IndexOfAny(Cuts, i + 1))
			if (!IsThere(folder.Substring(0, i))) { folder = folder.Substring(0, i); break; }
		gone.Add(folder);
		return Nothing;
	}

	bool IsThere(string folder)
	{
		if (there.Contains(folder)) return true;
		try { if ((int)new FileInfo(Path.Combine(root, folder)).Attributes == -1) return false; }
		catch (UnauthorizedAccessException) { }   // there, only closed to us, and files below it may be open
		catch { return false; }
		there.Add(folder);
		return true;
	}

	[DllImport("kernel32.dll")] static extern bool SetThreadErrorMode(uint mode, out uint before);
}
