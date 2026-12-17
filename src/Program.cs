using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ModManager;

static class Program
{
	[STAThread]
	static void Main(string[] args)
	{
		ApplicationConfiguration.Initialize();
		Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
		Application.ThreadException += (_, e) => ReportCrash(e.Exception);
		AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception);

		Skin.Init(UiState.Load().Theme);

		// --root <folder>: run against another File Changer folder (a sandbox copy for testing)
		int ri = Array.IndexOf(args, "--root");
		// A --root that doesn't exist must never fall back to the real folder: the test switches would then
		// edit the live settings.txt and delete the live FAST SWAP cache. Same for a test switch with no --root.
		bool testRun = args.Contains("--selftest") || args.Contains("--swaptest") || args.Contains("--shots") || args.Contains("--dump");
#if PUBLIC_BUILD
		bool rootValid = ri >= 0 && ri + 1 < args.Length && Directory.Exists(args[ri + 1]);
#else
		bool rootValid = ri >= 0 && ri + 1 < args.Length && AppPaths.IsFileChanger(args[ri + 1]);
#endif
		if ((ri >= 0 || testRun) && !rootValid)
		{
			string why = ri < 0 ? "Test switches need --root <sandbox folder>."
				: "--root folder not found or not a File Changer folder: " + (ri + 1 < args.Length ? args[ri + 1] : "(missing)");
			try { Console.Error.WriteLine(why); } catch { }
			if (!testRun) MessageBox.Show(why + "\n\nNothing was opened.", "MOD MANAGER", MessageBoxButtons.OK, MessageBoxIcon.Error);
			Environment.Exit(3);
		}
#if PUBLIC_BUILD
		// the public build is self-contained: settings.txt, files\, backup\, swapcache\ and
		// installfolder.txt live next to its own exe, never in a File Changer install
		string root = ri >= 0 && ri + 1 < args.Length && Directory.Exists(args[ri + 1]) ? Path.GetFullPath(args[ri + 1]) : AppPaths.PublicRoot;
		if (!File.Exists(Path.Combine(root, AppPaths.SettingsFile)))
			try { File.WriteAllText(Path.Combine(root, AppPaths.SettingsFile), ""); } catch { }
#else
		string root = ri >= 0 && ri + 1 < args.Length && AppPaths.IsFileChanger(args[ri + 1]) ? Path.GetFullPath(args[ri + 1]) : AppPaths.FindFileChanger();
#endif
		if (root == null)
		{
			using var dlg = new FolderBrowserDialog
			{
				Description = "Select the SWTOR File Changer folder (the one with SWTOR-File-Changer.exe, settings.txt and files\\)",
				UseDescriptionForTitle = true,
			};
			while (root == null)
			{
				if (dlg.ShowDialog() != DialogResult.OK) return;
				if (AppPaths.IsFileChanger(dlg.SelectedPath)) root = dlg.SelectedPath;
				else MessageBox.Show("SWTOR-File-Changer.exe was not found in that folder.", "MOD MANAGER", MessageBoxButtons.OK, MessageBoxIcon.Warning);
			}
			AppPaths.SaveRoot(root);
		}

		// Two copies on the same File Changer folder would both patch = double patch = C5.
		string lockName = @"Local\SWTOR_MOD_MANAGER_" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\').ToLowerInvariant())))[..16];
		using var single = new Mutex(true, lockName, out bool first);
		// restarted for a theme change: give the old instance a moment to close
		if (!first && args.Contains("--restarted"))
		{
			try { first = single.WaitOne(15000); } catch (AbandonedMutexException) { first = true; }
		}
		if (!first && !args.Contains("--selftest") && !args.Contains("--swaptest") && !args.Contains("--shots") && !args.Contains("--dump"))
		{
			MessageBox.Show("SWTOR Mod Manager is already running for this File Changer folder.", "MOD MANAGER", MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		AppPaths.FileChangerRoot = root;
		// the engine (and the File Changer's own conventions) resolve settings.txt, files\,
		// backup\, generated\ and installfolder.txt relative to the working directory
		Directory.SetCurrentDirectory(root);
		AppPaths.SeedFromFileChanger();

		// The DEVKIT and public builds keep separate folders but can point at the same game. FAST SWAP
		// renames that game's archives, so only one mod manager may run per game folder.
		string gameDir = "";
		string gameKey = root;
		try
		{
			if (File.Exists("installfolder.txt")) gameDir = File.ReadAllText("installfolder.txt").Trim();
			if (gameDir.Length > 0) gameKey = Path.GetFullPath(gameDir);
		}
		catch { }
		using var gameLock = new Mutex(true, @"Local\SWTOR_MOD_MANAGER_GAME_" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(
			gameKey.TrimEnd('\\').ToLowerInvariant())))[..16], out bool gameFirst);
		if (!gameFirst && args.Contains("--restarted"))
		{
			try { gameFirst = gameLock.WaitOne(15000); } catch (AbandonedMutexException) { gameFirst = true; }
		}
		if (!gameFirst && !args.Contains("--selftest") && !args.Contains("--swaptest") && !args.Contains("--shots") && !args.Contains("--dump"))
		{
			MessageBox.Show("Another SWTOR Mod Manager (the DEVKIT or the public build) is already running for this game folder:\n\n" + gameDir +
				"\n\nClose it first. Two mod managers on one game would both swap its archives.", Skin.Caption("ALREADY RUNNING"), MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

#if !PUBLIC_BUILD
		if (args.Length >= 2 && args[0] == "--dump")
		{
			Dump(args[1]);
			return;
		}
		if (args.Length >= 2 && args[0] == "--shots")
		{
			Shots.Run(args[1]);
			return;
		}
		if (args.Length >= 2 && args[0] == "--swaptest")
		{
			string realGame = File.Exists("installfolder.txt") ? File.ReadAllText("installfolder.txt").Trim() : "";
			SwapManager.SkipSpaceCheckForTests = true;   // fake KB-sized archives: the real 50 GB estimate does not apply
			// the real patch runs on a worker (MTA) thread; so do the tests
			string report = "";
			var worker = new Thread(() => report = SwapTest.Run() + Environment.NewLine + SwapTestPartial.Run(realGame) + Environment.NewLine + StuckUpdateFix.SelfTest() + Environment.NewLine + UpdateGuard.SelfTest() + Environment.NewLine + StaleListCheck.SelfTest());
			worker.SetApartmentState(ApartmentState.MTA);
			worker.Start();
			while (worker.IsAlive) Thread.Sleep(50);   // no COM-pumping wait on the STA main thread
			File.WriteAllText(args[1], report);
			return;
		}
		if (args.Length >= 2 && args[0] == "--selftest")
		{
			File.WriteAllText(args[1], SelfTest.Run());
			return;
		}

#endif

		// anything else on the command line (files dropped on the exe) gets imported
		var drops = args.Where((a, i) => a != "--root" && a != "--restarted" && (i == 0 || args[i - 1] != "--root") && (File.Exists(a) || Directory.Exists(a))).ToArray();
		Application.Run(new MainForm(drops));
	}

#if !PUBLIC_BUILD
	// Test aid: writes the parsed category/mod tree to a text file and exits.
	static void Dump(string outPath)
	{
		var doc = new SettingsDocument(AppPaths.SettingsPath);
		doc.Load();
		var sb = new System.Text.StringBuilder();
		sb.AppendLine($"{doc.Raw.Count} lines, {doc.Categories.Count} categories, {doc.AllMods.Count()} mods");
		foreach (var c in doc.Categories)
		{
			sb.AppendLine($"[{c.DisplayName}] header={c.HeaderIndex + 1} mods={c.Mods.Count}");
			foreach (var m in c.Mods)
				sb.AppendLine($"    {m.State,-7} L{m.Start + 1}-{m.End} {m.ActiveCount}/{m.Directives.Count} miss={m.Missing} shadow={m.Shadowed} | {m.DisplayTitle}" + (m.Note.Length > 0 ? "  :: " + m.Note : ""));
		}
		File.WriteAllText(outPath, sb.ToString());
	}

#endif

	static void ReportCrash(Exception ex)
	{
		if (ex == null) return;
		try
		{
			File.AppendAllText(AppPaths.Data("crash.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
			MessageBox.Show("Something went wrong, but the mod manager is still running.\n\n" + ex.GetType().Name + ": " + ex.Message,
				Skin.Caption("UNEXPECTED ERROR"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
		catch { }
	}
}
