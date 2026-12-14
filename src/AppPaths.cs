using System;
using System.IO;
using System.Linq;

namespace ModManager;

// Where things live.
//
//   FileChangerRoot  the real File Changer install (V4\net9.0-windows): settings.txt, files\,
//                    backup\ (the clean archives Restore depends on), installfolder.txt. The
//                    process runs with this as its working directory, exactly like the File
//                    Changer itself, so the copied engine's relative paths all resolve there.
//   AppRoot          DEVKIT\Apps\MOD MANAGER
//   DataDir          AppRoot\data: the mod manager's own options, colours, backups of settings.txt
static class AppPaths
{
	public const string FileChangerExe = "SWTOR-File-Changer.exe";
	public const string SettingsFile = "settings.txt";
	public const string FilesDir = "files";

	public static string AppRoot { get; } = FindAppRoot();
	public static string DataDir { get; } = Path.Combine(AppRoot, "data");
	public static string FileChangerRoot { get; set; }
	// public build: its own folder, next to the exe (holds settings.txt, files\, backup\, swapcache\ ...)
	public static string PublicRoot => AppContext.BaseDirectory.TrimEnd('\\', '/');

	public static string Data(string name)
	{
		try { Directory.CreateDirectory(DataDir); } catch { }
		return Path.Combine(DataDir, name);
	}

	public static string SettingsPath => Path.Combine(FileChangerRoot, SettingsFile);
	public static string FilesPath => Path.Combine(FileChangerRoot, FilesDir);
	public static string BackupPath => Path.Combine(FileChangerRoot, "backup");
	public static string ProjectsPath => Path.Combine(FilesPath, "_Projects");

	// exe sits in AppRoot\bin\<config>\net9.0-windows\; AppRoot is the folder holding src\ModManager.csproj
	static string FindAppRoot()
	{
		string exeDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
		for (var d = new DirectoryInfo(exeDir); d != null; d = d.Parent)
			if (File.Exists(Path.Combine(d.FullName, "src", "ModManager.csproj")))
				return d.FullName;
		return exeDir;
	}

	// The File Changer the DEVKIT lives in, found by walking up. DEVKIT\Apps has a decoy empty
	// settings.txt + files\, so the exe is what identifies the real one.
	public static string FindFileChanger()
	{
		string saved = ReadSavedRoot();
		if (IsFileChanger(saved)) return saved;

		foreach (string start in new[] { AppContext.BaseDirectory, AppRoot })
			for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
				if (IsFileChanger(d.FullName))
					return d.FullName;
		return null;
	}

	public static bool IsFileChanger(string dir) =>
		!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, FileChangerExe));

	static string RootFile => Data("filechanger_folder.txt");

	static string ReadSavedRoot()
	{
		try { return File.Exists(RootFile) ? File.ReadAllText(RootFile).Trim() : null; }
		catch { return null; }
	}

	public static void SaveRoot(string dir)
	{
		try { File.WriteAllText(RootFile, dir ?? ""); } catch { }
	}

	// First run: start from the File Changer's own options (login profiles, overlay calibration,
	// loading screens ...) instead of defaults. Only ever read from the File Changer folder.
	public static void SeedFromFileChanger()
	{
		foreach (string name in new[] { "changer_options.txt", "categorycolors.txt", "troubleshooter_notes.txt", "personalbest.txt" })
		{
			try
			{
				string mine = Data(name), theirs = Path.Combine(FileChangerRoot, name);
				if (!File.Exists(mine) && File.Exists(theirs))
					File.Copy(theirs, mine, overwrite: false);
			}
			catch { }
		}
	}
}
