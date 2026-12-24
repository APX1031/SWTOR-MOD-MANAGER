using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FileChanger;

namespace ModManager;

// The PM branch's patch workflow, ported from its GUI.cs with the behaviour kept as-is:
// launcher/game watch, headless "PLAY is lit" auto-patch, launcher-sound auto-patch, the
// Apply Mods overlay, auto-click PLAY, re-patch warning, run timer + personal best, restore,
// extract, login automation and loading screens. Only the controls it drives are new.
sealed partial class MainForm
{
	AppOptions options;
	readonly CategoryColorSettings categoryColors = CategoryColorSettings.Load();
	ILogger logger;
	FileReplacer replacer;
	Config config = new();
	readonly List<SettingsIssue> settingsIssues = new();
	readonly Dictionary<int, SettingsIssueKind> flaggedLines = new();

	// deck
	BigButton applyButton;
	ProgressStrip progressBar;
	SummaryLine summary;
	Toggle chkAutoPatch, chkAutoClick, chkBackup, chkChime, chkFastSwap;
	SwapManager swap;
	UpdateGuard guard;
	bool guardInFlight;
	Button btnLauncher, btnRestore, btnFixStuck, btnOptions, btnTools;
	ComboBox cmbLoginProfile;
	Label installLabel;
	ContextMenuStrip toolsMenu;

	readonly System.Windows.Forms.Timer processWatchTimer = new() { Interval = 1000 };
	readonly System.Windows.Forms.Timer readyWatchTimer = new() { Interval = 500 };
	readonly System.Windows.Forms.Timer audioWatchTimer = new() { Interval = 200 };
	readonly System.Windows.Forms.Timer overlayTimer = new() { Interval = 300 };
	readonly System.Windows.Forms.Timer launcherLockTimer = new() { Interval = 1000 };
	readonly System.Windows.Forms.Timer settingsReloadTimer = new() { Interval = 400 };
	readonly System.Windows.Forms.Timer runTimer = new() { Interval = 1000 };
	// FAST SWAP: putting the clean archives back failed (a file still in use) - try again every 5 s until it works
	readonly System.Windows.Forms.Timer swapOutRetryTimer = new() { Interval = 5000 };
	int swapOutAttempts;
	bool SwapOutPending => swapOutRetryTimer.Enabled;
	string swapLockHolder = "";           // "swtor.exe (PID 1234)" - what has the file open, if it could be found
	bool launcherOverride;                // opened the launcher anyway while the swap-out was pending
	readonly Queue<int> lockedClicks = new();
	int lockedHintTick;

	string installFolder = "";
	bool hasPatched, patchedThisCycle, gameStartHandled, processCheckInFlight, isBusy, fixDialogOpen;
	bool launcherRunning, gameRunning, fileChangerOpen;
	bool swtorUp;   // launcher.exe or the game (either client) from the game folder is running, however it was started
	Stopwatch runStopwatch;
	string runCaption = "", lastElapsedText = "";
	ReplaceResult lastPatchResult;
	bool suppressLoginProfileSave;

	const string LAUNCHER_PROCESS = "launcher";
	// swtor_RC2.exe is the DirectX 12 client (the arrow beside PLAY in the launcher). Same folder, same archives.
	static readonly string[] GAME_PROCESSES = { "swtor", "swtor_RC2" };
	const string FILE_CHANGER_PROCESS = "SWTOR-File-Changer";

	const float AUDIO_TRIGGER_PEAK = 0.02f;
	const int AUDIO_GRACE_MS = 3000;
	const int AUDIO_SUSTAIN_TICKS = 3;

	LauncherOverlay overlay;
	bool overlayDismissed;
	IntPtr reportedLauncherWindow = IntPtr.Zero;
	bool lastPlayReady, lastHeadlessReady;
	Stopwatch lastLumaLog, lastOverlayDiagLog, lastReadyDiagLog;
	readonly ProcessAudioMonitor audioMonitor = new();
	Stopwatch launcherUptime;
	int launcherProcessId = -1;
	bool autoPatchArmed;
	int audioPeakStreak;
	CancellationTokenSource loginAutomationCts;
	readonly LoadingScreenHandler loadingScreenHandler = new();
	bool launchLockCheckInFlight;

	// ---- deck --------------------------------------------------------------------------------------------

	Panel BuildDeck()
	{
		var deck = new GlowPanel { Height = S(142), BackColor = Skin.Panel };

		applyButton = new BigButton { Text = "APPLY MODS", Accent = Skin.On };
		applyButton.Click += async (_, _) => { if (applyButton.Enabled) await OnApplyClicked(); };
		progressBar = new ProgressStrip();
		summary = new SummaryLine();

		chkAutoPatch = new Toggle { Text = "AUTO-PATCH ON PLAY READY" };
		chkAutoClick = new Toggle { Text = "AUTO-CLICK PLAY" };
		chkBackup = new Toggle { Text = "BACKUP ARCHIVES" };
		chkChime = new Toggle { Text = "CHIME" };
		chkFastSwap = new Toggle { Text = "FAST SWAP" };
#if PUBLIC_BUILD
		// public build: these two live only in Options (create a backup / play a chime); the hidden toggles still sync
		chkBackup.Visible = chkChime.Visible = false;
#endif

		btnLauncher = DeckButton("▶ OPEN LAUNCHER", Skin.Amber, btnLaunchLauncher_Click);
		cmbLoginProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(170) };
		Skin.StyleInput(cmbLoginProfile);
		cmbLoginProfile.SelectedIndexChanged += (_, _) =>
		{
			if (suppressLoginProfileSave) return;
			options.activeLoginProfile = (cmbLoginProfile.SelectedItem as LoginProfile)?.name ?? "";
			options.Save();
		};
		btnRestore = DeckButton("RESTORE BACKUP", Skin.Warn, btnRestoreBackup_Click);
		btnFixStuck = DeckButton("FIX STUCK UPDATE", Skin.Warn, btnFixStuckUpdate_Click);
		btnOptions = DeckButton("OPTIONS", Skin.Dim, btnOptions_Click);
		btnTools = DeckButton("TOOLS ▾", Skin.Dim, () => toolsMenu.Show(btnTools, new Point(0, btnTools.Height)));
		installLabel = new Label { AutoSize = false, ForeColor = Skin.Faint, Font = Skin.Mono(7.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Cursor = Cursors.Hand };
		installLabel.Click += (_, _) => BrowseInstallFolder();   // result not needed here

		deck.Target = btnLauncher;   // animated golden glow around OPEN LAUNCHER
		deck.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && btnLauncher.Bounds.Contains(e.Location)) OnLockedLauncherClick(); };
		btnLauncher.EnabledChanged += (_, _) => deck.Invalidate();
		deck.Controls.AddRange(new Control[] { applyButton, progressBar, summary, chkAutoPatch, chkAutoClick, chkBackup, chkChime, chkFastSwap, btnLauncher, cmbLoginProfile, btnRestore, btnFixStuck, btnOptions, btnTools, installLabel });
		deck.Resize += (_, _) => LayoutDeck(deck);
		toolsMenu = BuildToolsMenu();
		return deck;
	}

	Button DeckButton(string text, Color accent, Action click)
	{
		var b = new Button { Text = Skin.L(text), Font = Skin.Mono(7.75f, FontStyle.Bold), Height = S(28) };
		using (var g = CreateGraphics())
			b.Width = TextRenderer.MeasureText(g, text, b.Font).Width + S(22);
		Skin.StyleButton(b, accent);
		b.Click += (_, _) => click();
		return b;
	}

	void LayoutDeck(Panel deck)
	{
		int pad = S(12);
		applyButton.SetBounds(pad, S(10), S(250), S(66));
		int x0 = applyButton.Right + S(14), w = Math.Max(S(200), deck.Width - x0 - pad);
		progressBar.SetBounds(x0, S(10), w, S(26));
		summary.SetBounds(x0, S(38), w, S(16));
		int tx = x0;
#if PUBLIC_BUILD
		foreach (var t in new[] { chkAutoPatch, chkAutoClick, chkFastSwap })
#else
		foreach (var t in new[] { chkAutoPatch, chkAutoClick, chkBackup, chkChime, chkFastSwap })
#endif
		{
			t.Size = t.GetPreferredSize(Size.Empty);
			t.Location = new Point(tx, S(56));
			tx = t.Right + S(18);
		}
		int y = S(98), x = pad + S(12);
		foreach (Control c in new Control[] { btnLauncher, cmbLoginProfile, btnRestore, btnFixStuck, btnOptions, btnTools })
		{
			if (!c.Visible) continue;
			c.Location = new Point(x, c is ComboBox ? y + (S(28) - c.Height) / 2 : y);
			x = c.Right + (c == btnLauncher ? S(26) : S(8));   // room for the glow
		}
		installLabel.SetBounds(x + S(6), y, Math.Max(S(40), deck.Width - x - pad - S(6)), S(28));
	}

	ContextMenuStrip BuildToolsMenu()
	{
		var m = NewMenu();
		void Add(string text, Action a) { var it = new ToolStripMenuItem(text); it.Click += (_, _) => a(); m.Items.Add(it); }
		Add("EXTRACT A FILE (or WEM id) ...", () => _ = ExtractFileAsync());
		Add("EXTRACT A NODE ...", () => _ = ExtractNodeAsync());
		Add("NODE EDITOR", () => new NodeGui(logger).Show());
		m.Items.Add(new ToolStripSeparator());
		Add("LOGIN TROUBLESHOOTER", () => { using var f = new LoginTroubleshooterForm((_, _) => ResetPatchStateManual()); f.ShowDialog(this); });
		Add("RESET PATCH STATE", ResetPatchStateManual);
		Add("FIX STUCK LAUNCHER UPDATE ...", btnFixStuckUpdate_Click);
		Add("CHECK GAME ARCHIVES ...", CheckGameArchives_Click);
		Add("SET GAME FOLDER ...", () => BrowseInstallFolder());
		m.Items.Add(new ToolStripSeparator());
		Add("FAST SWAP: FULL LAUNCHER CHECK NEXT TIME", () =>
		{
			swap.GameDir = installFolder;
			swap.SetForceCheck(true);
			logger.Log("FAST SWAP: when the game closes the modded archives stay in place, so the next launcher start does its full check and repair. The PLAY after that rebuilds the cache.");
			UpdateReadouts();
		});
		Add("FAST SWAP: CLEAR CACHE", ClearSwapCache);
		Add("FAST SWAP: OPEN CACHE FOLDER", () => { Directory.CreateDirectory(SwapManager.CacheRoot); Skin.Open(SwapManager.CacheRoot); });
		m.Items.Add(new ToolStripSeparator());
		Add("CHECK settings.txt FOR PROBLEMS", () => { ReloadDocument(false, null); RefreshIssues(promptForFixes: true); });
		Add("BACK UP settings.txt NOW", () => { try { logger.Log("settings.txt backed up to " + doc.BackupNow()); } catch (Exception ex) { logger.Error("Backup failed: " + ex.Message); } });
		Add("UNDO STALE AUTO FIX", UndoStaleAutoFix);
		undoStaleItem = (ToolStripMenuItem)m.Items[^1];
		m.Opening += (_, _) => UpdateUndoStaleItem();
		Add("PM BRANCH HELP", () =>
		{
			using var f = new HelpForm((_, _) => btnRestoreBackup_Click(), (_, _) => _ = ExtractFileAsync(), (_, _) => _ = ExtractNodeAsync());
			f.ShowDialog(this);
		});
		return m;
	}

	void InitPatching()
	{
		chkAutoPatch.Checked = options.autoPatchWhenReady;
		chkAutoClick.Checked = options.autoClickPlayAfterPatch;
		chkBackup.Checked = options.createBackup;
		chkChime.Checked = options.playSoundOnPatchComplete;
		chkAutoPatch.CheckedChanged += (_, _) =>
		{
			options.autoPatchWhenReady = chkAutoPatch.Checked;
			options.Save();
			// readyWatchTimer only starts/stops inside StartProcessWatch - without this an already
			// running timer would keep watching PLAY and patch anyway (PM branch fix aaef19a)
			StartProcessWatch();
		};
		chkAutoClick.CheckedChanged += (_, _) => { options.autoClickPlayAfterPatch = chkAutoClick.Checked; options.Save(); };
		chkBackup.CheckedChanged += (_, _) => { options.createBackup = chkBackup.Checked; options.Save(); };
		chkChime.CheckedChanged += (_, _) => { options.playSoundOnPatchComplete = chkChime.Checked; options.Save(); };
		swap = new SwapManager(logger);
		guard = new UpdateGuard(logger);
		chkFastSwap.Checked = ui.FastSwap;
		chkFastSwap.CheckedChanged += (_, _) =>
		{
			ui.FastSwap = chkFastSwap.Checked;
			ui.Save();
			logger.Log(ui.FastSwap
				? "FAST SWAP on: PLAY swaps a cached modded set in, the game closing swaps the clean set back so the launcher has nothing to repair."
				: "FAST SWAP off: PLAY patches normally (an existing cache is kept and still swapped out when the game closes).");
			UpdateReadouts();
		};

		processWatchTimer.Tick += processWatchTimer_Tick;
		readyWatchTimer.Tick += readyWatchTimer_Tick;
		audioWatchTimer.Tick += audioWatchTimer_Tick;
		overlayTimer.Tick += (_, _) => { try { UpdateOverlay(); } catch { } };
		launcherLockTimer.Tick += launcherLockTimer_Tick;
		settingsReloadTimer.Tick += (_, _) =>
		{
			settingsReloadTimer.Stop();
			// a copy over settings.txt can leave it missing or still growing for a moment: wait until it settles
			var now = ReadSettingsStamp();
			if ((now == default || now != pendingStamp) && ++reloadWaits < 25)
			{
				pendingStamp = now;
				settingsReloadTimer.Start();
				return;
			}
			if (now == settingsStamp) return;   // nothing new (our own save, or a touch without changes)
			RefreshFromDisk(announce: false);
		};
		runTimer.Tick += runTimer_Tick;
		swapOutRetryTimer.Tick += swapOutRetryTimer_Tick;

		RefreshLoginProfiles();
		UpdatePatchStatus();
		UpdateChangeButtonState();
	}

	void OnShownPatching()
	{
		if (!File.Exists("installfolder.txt")) File.WriteAllText("installfolder.txt", "");
		string dirPath = File.ReadAllText("installfolder.txt").Trim();
		if (Directory.Exists(dirPath)) installFolder = dirPath;
		ShowInstallFolder();

		// created here so it picks up the WinForms synchronisation context
		replacer.progress = new Progress<ReplaceProgress>(OnReplaceProgress);

		SwapStartup();
		StartProcessWatch();
	}

	void ShowInstallFolder()
	{
		bool ok = Directory.Exists(Path.Combine(installFolder, "Assets"));
		installLabel.Text = ok ? Skin.L("GAME") + "  " + installFolder : Skin.L("GAME FOLDER NOT SET  //  CLICK TO CHOOSE");
		installLabel.ForeColor = ok ? Skin.Faint : Skin.Alert;
	}

	static bool IsGameFolder(string dir) => !string.IsNullOrWhiteSpace(dir) && Directory.Exists(Path.Combine(dir, "Assets"));

	// True when a valid game folder was chosen. Picking Assets or swtor by mistake uses the folder above it.
	bool BrowseInstallFolder()
	{
		using var dlg = new FolderBrowserDialog
		{
			Description = "Select your SWTOR folder - the one with launcher.exe and the Assets folder in it",
			UseDescriptionForTitle = true,
			SelectedPath = installFolder,
		};
		string chosen;
		while (true)
		{
			if (dlg.ShowDialog(this) != DialogResult.OK) return false;
			chosen = dlg.SelectedPath;
			if (IsGameFolder(chosen)) break;
			string parent = Path.GetDirectoryName(chosen);
			if (IsGameFolder(parent)) { chosen = parent; break; }
			MessageBox.Show(this, "That folder doesn't look like SWTOR - it has no Assets folder.\n\nChoose the main Star Wars - The Old Republic folder, the one with launcher.exe in it. For example:\n" +
				@"  C:\Program Files (x86)\Electronic Arts\BioWare\Star Wars - The Old Republic" + "\n" +
				@"  C:\Program Files (x86)\Steam\steamapps\common\Star Wars - The Old Republic",
				Skin.Caption("GAME FOLDER"), MessageBoxButtons.OK, MessageBoxIcon.Information);
		}
		installFolder = chosen;
		try { File.WriteAllText("installfolder.txt", installFolder); } catch (Exception ex) { logger.Error("Could not save installfolder.txt: " + ex.Message); }
		ShowInstallFolder();
		logger.Log("Game folder set: " + installFolder);
		SwapStartup();
		return true;
	}

	void RefreshLoginProfiles()
	{
		suppressLoginProfileSave = true;
		try
		{
			cmbLoginProfile.Items.Clear();
			cmbLoginProfile.Items.AddRange(options.loginProfiles.ToArray());
			cmbLoginProfile.Visible = options.loginProfiles.Count > 0;
			var active = options.loginProfiles.Find(p => p.name == options.activeLoginProfile);
			cmbLoginProfile.SelectedItem = active ?? (options.loginProfiles.Count > 0 ? options.loginProfiles[0] : null);
		}
		finally { suppressLoginProfileSave = false; }
		if (btnLauncher.Parent is Panel p) LayoutDeck(p);
	}

	// ---- settings.txt checks (same as the PM branch's ParseSettings) --------------------------------

	void NormalizeSlashesIfNeeded()
	{
		if (!options.fixSlashes) return;
		var arr = doc.Raw.ToArray();
		int fixes = SettingsValidator.NormalizeSlashes(arr);
		if (fixes == 0) return;
		Mutate("settings.txt: replaced \\ with / on " + fixes + " line(s)", () =>
		{
			for (int i = 0; i < arr.Length; i++) doc.Raw[i] = arr[i];
			doc.Reparse();
			return true;
		});
	}

	void RefreshIssues(bool promptForFixes)
	{
		settingsIssues.Clear();
		flaggedLines.Clear();
		config = doc.BuildConfig(options, promptForFixes ? logger : new NullLogger(), settingsIssues, flaggedLines);
		if (settingsIssues.Count > 0 && promptForFixes)
		{
			logger.Warning(settingsIssues.Count + " line(s) in settings.txt look broken:");
			foreach (var issue in settingsIssues) logger.Warning("  " + SettingsValidator.Describe(issue));
			PromptExtensionFix();
		}
	}

	void PromptExtensionFix()
	{
		var fixable = settingsIssues.FindAll(i => i.kind == SettingsIssueKind.MissingExtension);
		if (fixDialogOpen || fixable.Count == 0) return;
		if (MessageBox.Show(this,
			    fixable.Count + " line(s) in settings.txt point at a game path with no file extension.\n\nEntries like this never match anything in the archives, so the change is silently skipped.\n\nReview and fix them now?",
			    "Problems found in settings.txt", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
			return;

		var fixes = new List<SettingsIssue>();
		fixDialogOpen = true;
		try
		{
			using var form = new ExtensionFixForm(fixable);
			if (form.ShowDialog(this) == DialogResult.OK) fixes.AddRange(form.Fixes);
		}
		finally { fixDialogOpen = false; }
		if (fixes.Count == 0) return;

		var done = new List<string>();
		var result = Mutate(null, () =>
		{
			foreach (var issue in fixes)
			{
				if (issue.lineIndex < 0 || issue.lineIndex >= doc.Raw.Count) continue;
				if (doc.Raw[issue.lineIndex] != issue.rawLine) { logger.Warning("Skipped line " + issue.lineNumber + ", it changed since it was scanned."); continue; }
				doc.Raw[issue.lineIndex] = SettingsValidator.ApplyExtension(issue.rawLine, issue.gamePath, issue.chosenExtension);
				done.Add("Line " + issue.lineNumber + ": added \"" + issue.chosenExtension + "\" to " + issue.gamePath);
			}
			if (done.Count == 0) return false;
			doc.Reparse();
			return true;
		});
		if (result != EditResult.Saved) return;
		foreach (string line in done) logger.Log(line);
		logger.Log("Fixed " + done.Count + " line(s) in settings.txt");
	}

	// ---- process watch ------------------------------------------------------------------------------

	void StartProcessWatch()
	{
		if (ShotMode) return;
		if (options.watchLauncher) processWatchTimer.Start();
		else
		{
			processWatchTimer.Stop();
			StopAudioWatch();
			readyWatchTimer.Stop();
			launcherRunning = false;
			patchedThisCycle = false;
		}

		if (options.watchLauncher && options.autoPatchWhenReady) readyWatchTimer.Start();
		else readyWatchTimer.Stop();

		if (options.showLauncherOverlay) overlayTimer.Start();
		else { overlayTimer.Stop(); HideOverlay(); }

		if (!options.autoPatchOnLauncherSound) StopAudioWatch();

		// the File Changer check runs regardless of launcher watching
		if (!processWatchTimer.Enabled) processWatchTimer.Start();

		UpdatePatchStatus();
		UpdateChangeButtonState();
		UpdateReadouts();
	}

	async void processWatchTimer_Tick(object sender, EventArgs e)
	{
		if (processCheckInFlight) return;
		processCheckInFlight = true;
		try
		{
			string folder = installFolder;
			var state = await Task.Run(() => (
				launcher: IsProcessRunning(LAUNCHER_PROCESS, folder),
				game: IsGameRunning(folder),
				changer: IsFileChangerOpen()));
			if (IsDisposed || !IsHandleCreated) return;

			if (state.changer != fileChangerOpen)
			{
				fileChangerOpen = state.changer;
				if (fileChangerOpen)
					logger.Warning("The SWTOR File Changer is open. Patching is locked here until it is closed - two patchers on one launcher session would double patch (C5).");
				else
					logger.Log("File Changer closed - patching unlocked.");
			}

			swtorUp = state.launcher || state.game;
			UpdateLauncherButton();

			bool wasGame = gameRunning;
			if (options.watchLauncher) ApplyProcessState(state.launcher, state.game);
			else gameRunning = state.game;
			if (wasGame && !state.game) OnGameClosed();
			UpdatePatchStatus();
			UpdateChangeButtonState();
			UpdateReadouts();
		}
		catch { }
		finally { processCheckInFlight = false; }
	}

	static bool IsFileChangerOpen()
	{
		try
		{
			var found = Process.GetProcessesByName(FILE_CHANGER_PROCESS);
			bool any = found.Length > 0;
			foreach (var p in found) p.Dispose();
			return any;
		}
		catch { return false; }
	}

	void ApplyProcessState(bool launcher, bool game)
	{
		if (launcher && !launcherRunning)
		{
			logger.Log("Launcher detected - reloading settings.txt");
			ReloadDocument(false, null);
			RefreshIssues(false);

			launcherUptime = Stopwatch.StartNew();
			audioMonitor.Reset();
			overlayDismissed = false;
			lastHeadlessReady = false;
			lastReadyDiagLog = null;

			if (options.autoPatchOnLauncherSound && !patchedThisCycle)
			{
				autoPatchArmed = true;
				audioWatchTimer.Start();
				logger.Log("Listening for the launcher's ready sound...");
			}
		}
		else if (!launcher && launcherRunning)
		{
			logger.Log("Launcher closed.");
			StopAudioWatch();
			progressBar.Value = 0;
			ShowPatchSummary(null);
		}

		launcherRunning = launcher;
		gameRunning = game;

		// the launcher handing over to the game is the start of a fresh cycle
		if (!launcher && game && !gameStartHandled)
		{
			gameStartHandled = true;
			if (patchedThisCycle || hasPatched)
			{
				logger.Log("Game started - patch button reset.");
				ResetPatchState();
			}
		}
		if (!game) gameStartHandled = false;
	}

	void StopAudioWatch()
	{
		audioWatchTimer.Stop();
		autoPatchArmed = false;
		audioPeakStreak = 0;
		launcherProcessId = -1;
		launcherUptime = null;
		audioMonitor.Reset();
	}

	async void audioWatchTimer_Tick(object sender, EventArgs e)
	{
		if (!autoPatchArmed || isBusy || patchedThisCycle || !launcherRunning) return;
		if (launcherUptime != null && launcherUptime.ElapsedMilliseconds < AUDIO_GRACE_MS) return;
		if (launcherProcessId <= 0)
		{
			launcherProcessId = FindProcessId(LAUNCHER_PROCESS, installFolder);
			if (launcherProcessId <= 0) return;
		}
		float peak;
		try { peak = audioMonitor.GetPeak(launcherProcessId); }
		catch { return; }
		if (peak < AUDIO_TRIGGER_PEAK) { audioPeakStreak = 0; return; }
		audioPeakStreak++;
		if (audioPeakStreak < AUDIO_SUSTAIN_TICKS) return;
		autoPatchArmed = false;
		audioPeakStreak = 0;
		audioWatchTimer.Stop();
		await AutoPatchTriggered("Launcher sound detected (peak " + peak.ToString("F2") + ")");
	}

	async Task AutoPatchTriggered(string reason)
	{
		if (isBusy || patchStarting || patchedThisCycle) return;
		if (fileChangerOpen)
		{
			logger.Warning(reason + " - NOT patching: the File Changer is open, close it first.");
			return;
		}
		logger.Log(reason + " - patching automatically.");
		FocusThisApp();
		await RunPatchAsync();
		if (patchedThisCycle) FocusLauncherWindow();
	}

	void FocusThisApp()
	{
		try
		{
			if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
			Show();
			Activate();
			SetForegroundWindow(Handle);
		}
		catch (Exception ex) { logger.Warning("Could not focus this window: " + ex.Message); }
	}

	static int FindProcessId(string processName, string folder)
	{
		Process[] found = null;
		try
		{
			found = Process.GetProcessesByName(processName);
			foreach (var p in found)
			{
				if (string.IsNullOrWhiteSpace(folder)) return p.Id;
				try
				{
					string path = p.MainModule?.FileName;
					if (string.IsNullOrEmpty(path) || path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return p.Id;
				}
				catch { return p.Id; }
			}
			return -1;
		}
		catch { return -1; }
		finally { if (found != null) foreach (var p in found) p.Dispose(); }
	}

	static bool IsGameRunning(string folder) => GAME_PROCESSES.Any(name => IsProcessRunning(name, folder));

	static bool IsProcessRunning(string processName, string folder)
	{
		Process[] found = null;
		try
		{
			found = Process.GetProcessesByName(processName);
			if (found.Length == 0) return false;
			if (string.IsNullOrWhiteSpace(folder)) return true;
			foreach (var p in found)
			{
				try
				{
					string path = p.MainModule?.FileName;
					if (string.IsNullOrEmpty(path)) return true;
					if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
				}
				catch { return true; }   // access denied / bitness: accept rather than miss the launcher
			}
			return false;
		}
		catch { return false; }
		finally { if (found != null) foreach (var p in found) p.Dispose(); }
	}

	void FocusLauncherWindow()
	{
		try
		{
			IntPtr handle = FindLauncherWindow(out _);
			if (handle == IntPtr.Zero) { logger.Warning("Launcher window not found, focus was left where it was."); return; }
			if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
			if (SetForegroundWindow(handle)) logger.Log("Switched focus back to the launcher.");
			else logger.Warning("Could not bring the launcher to the front - switch to it manually.");
		}
		catch (Exception ex) { logger.Warning("Could not focus the launcher: " + ex.Message); }
	}

	async Task AutoClickPlayButtonAsync()
	{
		try
		{
			IntPtr launcher = FindLauncherWindow(out _);
			if (launcher == IntPtr.Zero) { logger.Warning("Auto-click PLAY: launcher window not found."); return; }
			if (IsIconic(launcher)) ShowWindow(launcher, SW_RESTORE);
			if (!SetForegroundWindow(launcher)) { logger.Warning("Auto-click PLAY: could not bring the launcher to the front - not clicking."); return; }
			await Task.Delay(300);
			if (!TryGetWindowBounds(launcher, out Rectangle window) || window.Width < 200 || window.Height < 150)
			{
				logger.Warning("Auto-click PLAY: launcher window too small or not found - not clicking.");
				return;
			}
			Rectangle sample = RelativeRect(window, options.playSampleLeft, options.playSampleTop, options.playSampleRight, options.playSampleBottom);
			var click = new Point(sample.Left + sample.Width / 2, sample.Top + sample.Height / 2);
			// SetCursorPos is re-scaled on a DPI-unaware thread; per-monitor-v2 for just the click
			IntPtr previous = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
			try
			{
				SetCursorPos(click.X, click.Y);
				mouse_event(MOUSEEVENTF_LEFTDOWN | MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
			}
			finally { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
			logger.Log("Auto-click PLAY: clicked at " + click.X + "," + click.Y);
		}
		catch (Exception ex) { logger.Warning("Auto-click PLAY failed: " + ex.Message); }
	}

	// ---- overlay over the launcher's PLAY button ---------------------------------------------------

	void UpdateOverlay()
	{
		if (!options.showLauncherOverlay) { HideOverlay(); return; }

		IntPtr launcher = FindLauncherWindow(out uint launcherPid);
		if (launcher == IntPtr.Zero || IsIconic(launcher) || !IsWindowVisible(launcher))
		{
			if (launcher == IntPtr.Zero && (lastOverlayDiagLog == null || lastOverlayDiagLog.Elapsed.TotalSeconds >= 5))
			{
				lastOverlayDiagLog = Stopwatch.StartNew();
				bool running = Process.GetProcessesByName(LAUNCHER_PROCESS).Length > 0;
				logger.Log(running ? "Overlay: launcher.exe is running but no window big enough was found yet." : "Overlay: launcher.exe is not running.");
			}
			HideOverlay();
			overlayDismissed = false;
			reportedLauncherWindow = IntPtr.Zero;
			return;
		}

		bool working = overlay != null && overlay.Visible && overlay.State == LauncherOverlay.OverlayState.Working;
		if ((patchedThisCycle || overlayDismissed) && !working) { HideOverlay(); return; }
		if (!TryGetWindowBounds(launcher, out Rectangle window) || window.Width < 200 || window.Height < 150) { HideOverlay(); return; }

		Rectangle target = RelativeRect(window, options.overlayLeft, options.overlayTop, options.overlayRight, options.overlayBottom);
		EnsureOverlay();
		if (overlay.Bounds != target) overlay.Bounds = target;

		if (launcher != reportedLauncherWindow)
		{
			reportedLauncherWindow = launcher;
			lastPlayReady = false;
			logger.Log("Overlay: launcher window found, " + window.Width + "x" + window.Height + " at " + window.Left + "," + window.Top);
			logger.Log("Overlay: Apply Mods box " + target.Width + "x" + target.Height + " at " + target.Left + "," + target.Top);
		}

		IntPtr foreground = GetForegroundWindow();
		GetWindowThreadProcessId(foreground, out uint foregroundPid);
		bool launcherInFront = foregroundPid == launcherPid || (overlay.IsHandleCreated && foreground == overlay.Handle) || foreground == Handle;
		if (!launcherInFront) { if (overlay.Visible) overlay.Hide(); return; }
		if (!overlay.Visible) overlay.Show();
		if (working) return;

		bool ready = IsPlayButtonReady(window, out double brightness);
		if (ready != lastPlayReady)
		{
			lastPlayReady = ready;
			logger.Log("Overlay: PLAY is " + (ready ? "lit" : "dark") + " (brightness " + brightness.ToString("F0") + ", threshold " + options.playReadyLuma.ToString("F0") + ")");
		}
		else if (!ready && (lastLumaLog == null || lastLumaLog.Elapsed.TotalSeconds >= 5))
		{
			lastLumaLog = Stopwatch.StartNew();
			logger.Log("Overlay: waiting, PLAY brightness " + brightness.ToString("F0") + " (needs " + options.playReadyLuma.ToString("F0") + ")");
		}
		overlay.State = ready ? LauncherOverlay.OverlayState.Ready : LauncherOverlay.OverlayState.Waiting;
	}

	void EnsureOverlay()
	{
		if (overlay != null && !overlay.IsDisposed) return;
		overlay = new LauncherOverlay();
		overlay.ApplyClicked += async (_, _) => { await AutoPatchTriggered("Apply Mods pressed on the launcher overlay"); HideOverlay(); };
		overlay.DismissRequested += (_, _) => { overlayDismissed = true; HideOverlay(); logger.Log("Overlay hidden for this launcher session."); };
	}

	void HideOverlay()
	{
		if (overlay != null && !overlay.IsDisposed && overlay.Visible) overlay.Hide();
	}

	// ---- headless "PLAY is ready" auto-patch --------------------------------------------------------

	async void readyWatchTimer_Tick(object sender, EventArgs e)
	{
		if (isBusy || patchStarting || patchedThisCycle || !launcherRunning || fileChangerOpen) return;

		IntPtr launcher = FindLauncherWindow(out uint launcherPid);
		if (launcher == IntPtr.Zero || IsIconic(launcher) || !IsWindowVisible(launcher)) return;
		if (!TryGetWindowBounds(launcher, out Rectangle window) || window.Width < 200 || window.Height < 150) return;

		// pixels only mean something while the launcher is the window actually at those coordinates
		IntPtr foreground = GetForegroundWindow();
		GetWindowThreadProcessId(foreground, out uint foregroundPid);
		if (foregroundPid != launcherPid)
		{
			if (lastReadyDiagLog == null || lastReadyDiagLog.Elapsed.TotalSeconds >= 5)
			{
				lastReadyDiagLog = Stopwatch.StartNew();
				logger.Log("Launcher found but not in front - switch to it so PLAY can be read.");
			}
			return;
		}

		bool ready = IsPlayButtonReady(window, out double brightness);
		if (ready != lastHeadlessReady)
		{
			lastHeadlessReady = ready;
			logger.Log("PLAY is " + (ready ? "lit" : "dark") + " (brightness " + brightness.ToString("F0") + ", threshold " + options.playReadyLuma.ToString("F0") + ")");
		}
		else if (!ready && (lastReadyDiagLog == null || lastReadyDiagLog.Elapsed.TotalSeconds >= 5))
		{
			lastReadyDiagLog = Stopwatch.StartNew();
			logger.Log("Waiting for launcher, PLAY brightness " + brightness.ToString("F0") + " (needs " + options.playReadyLuma.ToString("F0") + ")");
		}
		if (!ready) return;
		await AutoPatchTriggered("PLAY button is ready");
	}

	static Rectangle RelativeRect(Rectangle window, double left, double top, double right, double bottom)
	{
		int x = window.Left + (int)Math.Round(window.Width * left);
		int y = window.Top + (int)Math.Round(window.Height * top);
		int w = (int)Math.Round(window.Width * (right - left));
		int h = (int)Math.Round(window.Height * (bottom - top));
		return new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
	}

	bool IsPlayButtonReady(Rectangle window, out double brightness)
	{
		brightness = 0;
		Rectangle sample = RelativeRect(window, options.playSampleLeft, options.playSampleTop, options.playSampleRight, options.playSampleBottom);
		if (sample.Width < 2 || sample.Height < 2) return false;
		try
		{
			using var bitmap = new Bitmap(sample.Width, sample.Height);
			using (var graphics = Graphics.FromImage(bitmap)) graphics.CopyFromScreen(sample.Left, sample.Top, 0, 0, sample.Size);
			long total = 0; int count = 0;
			for (int y = 0; y < bitmap.Height; y += 2)
				for (int x = 0; x < bitmap.Width; x += 2)
				{
					Color p = bitmap.GetPixel(x, y);
					total += (long)(p.R * 0.299 + p.G * 0.587 + p.B * 0.114);
					count++;
				}
			if (count == 0) return false;
			brightness = (double)total / count;
			return brightness >= options.playReadyLuma;
		}
		catch { return false; }
	}

	static IntPtr FindLauncherWindow(out uint launcherProcessId)
	{
		var pids = new HashSet<uint>();
		Process[] found = null;
		try { found = Process.GetProcessesByName(LAUNCHER_PROCESS); foreach (var p in found) pids.Add((uint)p.Id); }
		catch { }
		finally { if (found != null) foreach (var p in found) p.Dispose(); }

		IntPtr best = IntPtr.Zero; uint bestPid = 0; long bestArea = 0;
		if (pids.Count > 0)
		{
			try
			{
				EnumWindows((handle, _) =>
				{
					if (!IsWindowVisible(handle) || IsIconic(handle)) return true;
					GetWindowThreadProcessId(handle, out uint pid);
					if (!pids.Contains(pid)) return true;
					if (!TryGetWindowBounds(handle, out Rectangle b)) return true;
					if (b.Width < 400 || b.Height < 300) return true;   // Chromium helper windows
					long area = (long)b.Width * b.Height;
					if (area > bestArea) { bestArea = area; best = handle; bestPid = pid; }
					return true;
				}, IntPtr.Zero);
			}
			catch { }
		}
		launcherProcessId = bestPid;
		return best;
	}

	static bool TryGetWindowBounds(IntPtr handle, out Rectangle bounds)
	{
		bounds = Rectangle.Empty;
		try
		{
			if (DwmGetWindowAttribute(handle, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0 && frame.Right > frame.Left && frame.Bottom > frame.Top)
			{
				bounds = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
				return true;
			}
			if (GetWindowRect(handle, out RECT w) && w.Right > w.Left)
			{
				bounds = Rectangle.FromLTRB(w.Left, w.Top, w.Right, w.Bottom);
				return true;
			}
		}
		catch { }
		return false;
	}

	const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
	const int SW_RESTORE = 9;
	const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
	static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

	[StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
	delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr param);
	[DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
	[DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
	[DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
	[DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
	[DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
	[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
	[DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
	[DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
	[DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
	[DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
	[DllImport("user32.dll")] static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
	[DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

	// ---- the patch button --------------------------------------------------------------------------

	void UpdateChangeButtonState()
	{
		if (isBusy) return;
		applyButton.Sub = "";
		if (fileChangerOpen)
		{
			applyButton.Enabled = false;
			applyButton.Text = "APPLY MODS";
			applyButton.Sub = "CLOSE THE FILE CHANGER FIRST";
		}
		else if (!options.watchLauncher)
		{
			applyButton.Enabled = true;
			applyButton.Text = "APPLY MODS";
		}
		else if (!launcherRunning)
		{
			applyButton.Enabled = false;
			applyButton.Text = "APPLY MODS";
			applyButton.Sub = "WAITING FOR LAUNCHER";
		}
		else if (patchedThisCycle)
		{
			applyButton.Enabled = false;
			applyButton.Text = "LAUNCH THE GAME";
			applyButton.Sub = "PATCHED FOR THIS LAUNCHER SESSION";
		}
		else
		{
			applyButton.Enabled = true;
			applyButton.Text = "APPLY MODS";
			applyButton.Sub = options.autoPatchWhenReady ? "OR WAIT: AUTO-PATCH IS ARMED" : "";
		}
		applyButton.Invalidate();
	}

	void OnReplaceProgress(ReplaceProgress value)
	{
		if (!isBusy || value == null || value.total <= 0) return;
		progressBar.Maximum = value.total;
		progressBar.Value = Math.Clamp(value.current, 0, value.total);
		if (overlay != null && !overlay.IsDisposed && overlay.State == LauncherOverlay.OverlayState.Working)
			overlay.SetProgress(progressBar.Value, value.total);
	}

	void SetBusy(bool busy)
	{
		isBusy = busy;
		applyButton.Enabled = !busy;
		btnRestore.Enabled = btnFixStuck.Enabled = btnOptions.Enabled = btnTools.Enabled = !busy;
		UpdateLauncherButton();
		tree.Enabled = lines.Enabled = modActions.Enabled = !busy;   // no settings.txt edits mid-run
		UseWaitCursor = busy;
		if (!busy) UpdateChangeButtonState();
		UpdateReadouts();
	}

	async Task OnApplyClicked()
	{
		if (isBusy) return;
		if (fileChangerOpen)
		{
			MessageBox.Show(this, "The SWTOR File Changer is open.\n\nClose it first: two patchers on the same launcher session would patch the archives twice (C5 error).",
				"File Changer is open", MessageBoxButtons.OK, MessageBoxIcon.Warning);
			return;
		}
		if (MessageBox.Show(this,
			    "Has the SWTOR launcher finished checking files, and is the PLAY button clickable?\n\nPatching while the launcher is still checking files will corrupt your archives and the launcher will fail to start with a C5 error.",
			    "Is the launcher ready?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
		{
			logger.Log("Patch aborted - waiting for the launcher to finish.");
			return;
		}
		if (hasPatched && options.warnOnRepatch &&
		    MessageBox.Show(this,
			    "Your files have already been patched once in this session.\n\nPatching on top of already patched archives will corrupt them and the launcher will fail with a C5 error.\n\nIf you need to run the patch again, restore your backup first.\n\nPatch again anyway?",
			    "Already patched - are you sure?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
			return;

		await RunPatchAsync();
		if (patchedThisCycle && !options.autoPatchWhenReady) FocusLauncherWindow();
	}

	List<string> GetTorFileList()
	{
		if (!Directory.Exists(Path.Combine(installFolder, "Assets")))
		{
			logger.Error("Assets folder not found in the game folder - set it under TOOLS > SET GAME FOLDER.");
			return null;
		}
		var files = Directory.GetFiles(Path.Combine(installFolder, "Assets"), "swtor_*.tor", SearchOption.TopDirectoryOnly).ToList();
		files.Add(installFolder + "\\swtor\\retailclient\\main_gfx_1.tor");
		return files;
	}

	// Set the moment a run starts, before its first await. isBusy only goes up after the FAST SWAP
	// planning awaits, and in that gap the PLAY watcher (an async timer) started a second run on top of
	// the first - two patchers on the same archives (log 2026-12-16 18:51:21 / 18:51:23).
	bool patchStarting;

	async Task RunPatchAsync()
	{
		if (isBusy || patchStarting) return;
		patchStarting = true;
		try { await RunPatchCoreAsync(); }
		finally { patchStarting = false; }
	}

	async Task RunPatchCoreAsync()
	{
		if (isBusy) return;
		if (SwapOutPending && !TrySwapOutNow())
		{
			logger.Warning("FAST SWAP: a game file is still in use, so the clean archives aren't all back yet - not patching on top of that. It keeps trying every 5 seconds; patch again once the console says they're back.");
			return;
		}

		// always patch from what is on disk right now
		ReloadDocument(false, null);
		RefreshIssues(false);

		config.torFiles = GetTorFileList();
		if (config.torFiles == null) return;
		config.createBackup = options.createBackup;
		guard.GameDir = installFolder;
		config.backupIsStale = guard.BackupIsStale;   // after a game update, refresh backups from the new clean archives
		// the game opening archives mid-patch reads them half-written and crashes on its first loading screen
		string gameFolder = installFolder;
		config.stopCheck = () => IsGameRunning(gameFolder)
			? "The game was started while patching was still running. Close the game, patch again, and wait for FILES PATCHED before clicking PLAY."
			: null;

		// FAST SWAP: swap the cached modded set in, or patch and cache the result
		string modsKey = SwapManager.ModsKey(doc);
		var fingerprint = SwapManager.Fingerprints(config);
		bool building = false;
		SwapManager.PartialPlan partial = null;
		Config runConfig = config;
		bool anythingToPatch = config.changeList.Count + config.hashChangeList.Count + config.nodeChangeList.Count + config.wemChangeList.Count > 0;
		if (ui.FastSwap && !anythingToPatch && swap.State.Live != "modded")
			logger.Log("FAST SWAP: no mods are switched on - nothing to cache.");
		if (ui.FastSwap && (anythingToPatch || swap.State.Live == "modded"))
		{
			try
			{
				swap.GameDir = installFolder;
				swap.Recover();
				if (swap.State.Live == "modded")
				{
					if (swap.ModdedIntact() && swap.State.ModsKey == modsKey)
					{
						logger.Log("FAST SWAP: the modded archives are already in the game folder - nothing to do.");
						await FinishSwapIn(0);
						return;
					}
					swap.SwapOut();
				}
				var took = swap.TrySwapIn(modsKey, out string why);
				if (took != null)
				{
					await FinishSwapIn(took.Value);
					return;
				}
				string noPartial = null;
				var full = config;
				// file-table reads and cache housekeeping: off the UI thread
				partial = await Task.Run(() => swap.TryPlanPartial(full, fingerprint, replacer, out noPartial));
				if (partial != null)
				{
					runConfig = partial.Config;
					building = true;
					logger.Log($"FAST SWAP: {(partial.GameUpdated ? "game updated" : "mods changed")} ({partial.ChangedLines} line(s) changed) - rebuilding only {partial.Affected.Count} archive(s), reusing {partial.Reused.Count} from the cache.");
				}
				else
				{
					logger.Log("FAST SWAP: full rebuild this time (" + (why ?? "no cache yet") + (noPartial != null && why != null && !why.Contains("no cache") ? "; " + noPartial : "") + ") - the result is cached for next time.");
					string notCaching = null;
					building = await Task.Run(() => swap.PrepareBuild(full, out notCaching));
					if (!building) logger.Warning("FAST SWAP: not caching this run - " + notCaching + ".");
				}
			}
			catch (Exception ex)
			{
				logger.Error("FAST SWAP problem, patching normally: " + ex.Message);
				config.beforeArchiveWrite = null;
				if (partial != null) try { await Task.Run(swap.AbortBuild); } catch { }
				partial = null;
				runConfig = config;
				building = false;
			}
		}

		if (overlay != null && !overlay.IsDisposed && overlay.Visible) overlay.BeginWork();

		SetBusy(true);
		ShowPatchSummary(null);
		progressBar.Maximum = Math.Max(1, config.torFiles.Count);
		progressBar.Value = 0;
		StartRunTimer("PATCHING...");

		ReplaceResult result = null;
		var cfg = runConfig;
		try
		{
			// an incremental rebuild with nothing to rewrite (e.g. only a line nobody wins with changed)
			result = partial != null && cfg.torFiles.Count == 0 ? new ReplaceResult() : await Task.Run(() => replacer.Replace(cfg));
		}
		catch (Exception ex)
		{
			logger.Error("Patching failed: " + ex.Message);
			logger.Error(ex.ToString());
		}
		finally
		{
			Helpers.ReleaseCodecs();
			// update guard: whatever this run wrote is modded until FAST SWAP, the guard or the launcher replaces it
			try { if (cfg.modifiedArchives.Count > 0) guard.RecordPatched(cfg.modifiedArchives); }
			catch (Exception ex) { logger.Warning("Update guard: could not record the patched archives: " + ex.Message); }
			logger.Flush();
			SetBusy(false);
			ReleaseMemoryLater();
		}

		if (result == null)
		{
			if (building) try { await Task.Run(swap.AbortBuild); } catch (Exception ex) { logger.Error("FAST SWAP: could not put the clean copies back: " + ex.Message); }
			StopRunTimer("FAILED");
			return;
		}
		if (building)
		{
			try
			{
				var res = result;
				var plan = partial;
				if (plan != null) await Task.Run(() => swap.CompletePartial(plan, fingerprint, modsKey, res.seconds));
				else await Task.Run(() => swap.CompleteBuild(cfg, fingerprint, modsKey, res.seconds));
			}
			catch (Exception ex) { logger.Error("FAST SWAP: could not record the cache: " + ex.Message); }
		}

		progressBar.Value = progressBar.Maximum;
		StopRunTimer("FILES PATCHED");
		HideOverlay();

		hasPatched = true;
		patchedThisCycle = true;
		UpdatePatchStatus();
		UpdateChangeButtonState();
		ShowPatchSummary(result);
		if (partial != null)
		{
			summary.Clear();
			summary.Add($"incremental: {partial.Affected.Count} archive(s) rebuilt ({result.modsApplied} mods), {partial.Reused.Count} reused from the cache", Skin.On);
			if (result.totalErrors > 0) summary.Add($", {result.totalErrors} errors - see console", Skin.Alert);
		}
		if (options.playSoundOnPatchComplete) System.Media.SystemSounds.Asterisk.Play();
		// before PLAY is clicked for the user: a stale whole-file mod is worth stopping for
		await CheckStaleListsAsync(config);
		if (options.autoClickPlayAfterPatch) await AutoClickPlayButtonAsync();
		// a partial run only covers some lines: personal best and "failed in last patch" need a full one
		if (partial == null) RecordPersonalBest(result);
		if (partial == null) Broken.RecordPatch(result, doc);
		if (result.erroredLines.Count > 0)
			logger.Warning("Lines that failed can be parked with LIBRARY > BROKEN > MOVE PROBLEM LINES TO BROKEN; they come back after a patch applies them.");
		ReturnFixedBroken();

		if (result.erroredLines.Count > 0)
		{
			foreach (int n in result.erroredLines.OrderBy(n => n).Take(20))
			{
				var l = n - 1 >= 0 && n - 1 < doc.Lines.Length ? doc.Lines[n - 1] : null;
				logger.Warning($"  line {n}: {l?.Mod?.DisplayTitle ?? "?"}  //  {l?.Target}");
			}
		}
		UpdateReadouts();
	}

	void UpdatePatchStatus()
	{
		if (isBusy) return;
		if (hasPatched)
		{
			progressBar.Caption = lastElapsedText.Length > 0 ? "FILES PATCHED  " + lastElapsedText : "FILES PATCHED";
			progressBar.CaptionColor = Skin.On;
		}
		else if (fileChangerOpen)
		{
			progressBar.Caption = "FILE CHANGER IS OPEN - CLOSE IT TO PATCH FROM HERE";
			progressBar.CaptionColor = Skin.Alert;
		}
		else if (options.watchLauncher && !launcherRunning)
		{
			progressBar.Caption = "WAITING FOR LAUNCHER";
			progressBar.CaptionColor = Skin.Warn;
		}
		else
		{
			progressBar.Caption = "READY TO PATCH";
			progressBar.CaptionColor = Skin.On;
		}
	}

	void ResetPatchState()
	{
		patchedThisCycle = false;
		hasPatched = false;
		lastElapsedText = "";
		ShowPatchSummary(null);
		progressBar.Value = 0;
		UpdatePatchStatus();
		UpdateChangeButtonState();
		UpdateReadouts();
	}

	void ResetPatchStateManual()
	{
		if (isBusy) return;
		ResetPatchState();
		logger.Log("Patch state reset.");
	}

	void ShowPatchSummary(ReplaceResult result)
	{
		lastPatchResult = result;
		summary.Clear();
		if (result == null) return;
		string breakdown = result.texturesApplied + " textures, " + result.fxApplied + " FX, " + result.nodesApplied + " nodes, "
		                   + (result.soundsApplied > 0 ? result.soundsApplied + " sounds, " : "") + result.otherApplied + " other";
		summary.Add(result.modsApplied + " mods applied (" + breakdown + ")", Skin.On);
		if (result.totalErrors > 0)
		{
			string err = ", " + result.totalErrors + " errors";
			if (result.erroredLines.Count > 0)
			{
				var sorted = result.erroredLines.OrderBy(n => n).ToList();
				err += " - see line" + (sorted.Count > 1 ? "s " : " ") + string.Join(", ", sorted);
			}
			summary.Add(err, Skin.Alert);
		}
	}

	void StartRunTimer(string caption)
	{
		runCaption = caption;
		runStopwatch = Stopwatch.StartNew();
		progressBar.Caption = runCaption + "  0s";
		progressBar.CaptionColor = null;
		runTimer.Start();
	}

	void runTimer_Tick(object sender, EventArgs e)
	{
		if (runStopwatch == null) return;
		string elapsed = ((int)runStopwatch.Elapsed.TotalSeconds) + "s";
		progressBar.Caption = runCaption + "  " + elapsed;
		if (overlay != null && !overlay.IsDisposed && overlay.State == LauncherOverlay.OverlayState.Working) overlay.Caption = "PATCHING  " + elapsed;
	}

	void StopRunTimer(string caption)
	{
		runTimer.Stop();
		var elapsed = runStopwatch?.Elapsed ?? TimeSpan.Zero;
		runStopwatch = null;
		lastElapsedText = elapsed.TotalSeconds.ToString("F2") + "s";
		progressBar.Caption = caption.Length == 0 ? "" : caption + "  " + lastElapsedText;
	}

	void RecordPersonalBest(ReplaceResult result)
	{
		if (result == null || result.seconds <= 0) return;
		double? best = PersonalBest.Load();
		if (best == null || result.seconds < best.Value)
		{
			PersonalBest.Save(result.seconds);
			logger.Log(best == null ? "Personal best set: " + result.seconds.ToString("F2") + "s"
				: "New personal best: " + result.seconds.ToString("F2") + "s (previous " + best.Value.ToString("F2") + "s)");
			progressBar.Caption += "   best " + result.seconds.ToString("F2") + "s";
		}
		else progressBar.Caption += "   best " + best.Value.ToString("F2") + "s";
	}

	// ---- launcher ------------------------------------------------------------------------------------

	// OPEN LAUNCHER is locked while the launcher or the game is running (started here or anywhere else)
	void UpdateLauncherButton()
	{
		bool enable = !isBusy && !guardInFlight && !swtorUp && !launcherLockTimer.Enabled && !SwapOutPending;
		if (btnLauncher.Enabled != enable) btnLauncher.Enabled = enable;
	}

	async void btnLaunchLauncher_Click()
	{
		if (isBusy || guardInFlight) return;
		if (swtorUp || IsProcessRunning(LAUNCHER_PROCESS, installFolder) || IsGameRunning(installFolder))
		{
			logger.Log("The launcher or the game is already running - Open launcher unlocks when both are closed.");
			swtorUp = true;
			UpdateLauncherButton();
			return;
		}
		if (!IsGameFolder(installFolder))
		{
			logger.Log("Choose your SWTOR folder first - the one with launcher.exe in it.");
			if (!BrowseInstallFolder()) return;
		}
		string launcherPath = Path.Combine(installFolder, "launcher.exe");
		if (!File.Exists(launcherPath)) { logger.Error("Could not find launcher.exe in " + installFolder); return; }

		// a game update applied over modded archives breaks them - the launcher only ever sees clean ones
		if (!await GuardBeforeLauncherAsync(interactive: true)) return;
		if (IsProcessRunning(LAUNCHER_PROCESS, installFolder) || IsGameRunning(installFolder)) return;   // started elsewhere meanwhile

		// login automation only ever runs against a launcher that wasn't already up
		bool alreadyRunning = IsProcessRunning(LAUNCHER_PROCESS, installFolder) || IsGameRunning(installFolder);
		try
		{
			Process.Start(new ProcessStartInfo(launcherPath) { UseShellExecute = true, WorkingDirectory = installFolder });
			logger.Log("Launcher started.");
		}
		catch (Exception ex) { logger.Error("Could not start the launcher: " + ex.Message); return; }

		swtorUp = true;
		launcherLockTimer.Start();
		UpdateLauncherButton();

		if (options.loginAlwaysResetIntro) LoginAutomation.ResetIntroFlag(options.loginAccountIniPath, logger);
		if (options.loginAutoPlayMp3) LoginAutomation.PlaySound(options.loginMp3Path, logger);

		loginAutomationCts?.Cancel();
		loginAutomationCts = new CancellationTokenSource();
		if (alreadyRunning)
		{
			logger.Warning("Login automation: launcher was already running - not pasting, since it isn't showing a fresh login screen. Close the launcher first if you want to switch accounts.");
		}
		else
		{
			string name = (cmbLoginProfile.SelectedItem as LoginProfile)?.name;
			var profile = options.loginProfiles.Find(p => p.name == name);
			if (profile != null) logger.Log("Login automation: using account \"" + profile.name + "\".");
			_ = LoginAutomation.RunAsync(options, profile, () => FindLauncherWindow(out _), logger, loginAutomationCts.Token);
		}
	}

	async void launcherLockTimer_Tick(object sender, EventArgs e)
	{
		if (launchLockCheckInFlight) return;
		launchLockCheckInFlight = true;
		try
		{
			string folder = installFolder;
			var state = await Task.Run(() => (launcher: IsProcessRunning(LAUNCHER_PROCESS, folder), game: IsGameRunning(folder)));
			if (IsDisposed || !IsHandleCreated) return;
			loadingScreenHandler.Tick(options, state.launcher, logger);
			swtorUp = state.launcher || state.game;
			if (!swtorUp) launcherLockTimer.Stop();
			UpdateLauncherButton();
		}
		catch { }
		finally { launchLockCheckInFlight = false; }
	}

	// ---- fix stuck launcher update (see StuckUpdateFix) -------------------------------------------

	// The game folder, once the launcher and game are closed (asks first); null if the user backs out.
	async Task<string> GameFolderWithGameClosedAsync(string title, string again)
	{
		if (!IsGameFolder(installFolder))
		{
			logger.Log("Choose your SWTOR folder first - the one with launcher.exe in it.");
			if (!BrowseInstallFolder()) return null;
		}
		string folder = installFolder;
		if (IsProcessRunning(LAUNCHER_PROCESS, folder) || IsGameRunning(folder))
		{
			if (MessageBox.Show(this, "The SWTOR launcher (or the game) is still running.\n\nClose it now?",
				    Skin.Caption(title), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
				return null;
			if (!await Task.Run(() => CloseGameProcesses(folder)))
			{
				MessageBox.Show(this, $"The launcher could not be closed from here (it probably runs as administrator).\n\nClose it yourself with the X in its corner, then press {again} again.",
					Skin.Caption(title), MessageBoxButtons.OK, MessageBoxIcon.Information);
				return null;
			}
			logger.Log("Launcher closed.");
		}
		return folder;
	}

	async void btnFixStuckUpdate_Click()
	{
		if (isBusy) return;
		const string title = "Fix stuck update";
		// the launcher must be closed: it holds the .solidpartial and would just write it again
		string folder = await GameFolderWithGameClosedAsync(title, "FIX STUCK UPDATE");
		if (folder == null) return;

		var plan = await Task.Run(() => StuckUpdateFix.Find(folder));
		if (plan.Empty)
		{
			string why = plan.TooOld
				? "The launcher has unfinished update files, but none changed in the last " + StuckUpdateFix.RecentWindow.TotalMinutes + " minutes, so nothing is stuck right now."
				: "No unfinished launcher update was found, so there is nothing to fix.";
			logger.Log("FIX STUCK UPDATE: " + why);
			MessageBox.Show(this, why + "\n\nUse this only straight after closing a launcher that sat at the same \"MB remaining\" for a few minutes. If the game won't start after an update, use TOOLS → CHECK GAME ARCHIVES instead.",
				Skin.Caption(title), MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}
		if (MessageBox.Show(this, StuckUpdateFix.Describe(plan) + $"\nFix it? The stuck file and the archive it came from are moved to {Path.GetFileName(StuckUpdateFix.QuarantineDir(folder))}\\ (nothing is deleted) and the launcher downloads a clean copy. Then start the launcher and let it finish before applying mods.",
			    Skin.Caption(title), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
			return;

		SetBusy(true);
		StartRunTimer("FIXING UPDATE...");
		try
		{
			int n = await Task.Run(() => StuckUpdateFix.Apply(plan, folder, logger));
			StopRunTimer(n == plan.Stuck.Count ? "UPDATE FIXED" : "PARTLY FIXED");
			if (n > 0) logger.Log($"FIX STUCK UPDATE: {n} archive(s) set aside. Open the launcher and let the update finish, then apply mods.");
		}
		catch (Exception ex)
		{
			StopRunTimer("FAILED");
			logger.Error("Fix stuck update failed: " + ex.Message);
		}
		finally
		{
			logger.Flush();
			SetBusy(false);
		}
		ResetPatchState();
	}

	async void CheckGameArchives_Click()
	{
		if (isBusy) return;
		const string title = "Check game archives";
		string folder = await GameFolderWithGameClosedAsync(title, "CHECK GAME ARCHIVES");
		if (folder == null) return;

		SetBusy(true);
		ShowPatchSummary(null);
		StartRunTimer("CHECKING ARCHIVES...");
		List<StuckUpdateFix.Broken> broken;
		try
		{
			var prog = new Progress<(int done, int total)>(p => { progressBar.Maximum = Math.Max(1, p.total); progressBar.Value = Math.Min(p.done, progressBar.Maximum); });
			broken = await Task.Run(() => StuckUpdateFix.CheckArchives(folder, prog));
			StopRunTimer(broken.Count == 0 ? "ARCHIVES OK" : broken.Count + " BROKEN");
		}
		catch (Exception ex)
		{
			StopRunTimer("FAILED");
			logger.Error("Archive check failed: " + ex.Message);
			SetBusy(false);
			return;
		}
		SetBusy(false);

		if (broken.Count == 0)
		{
			logger.Log("CHECK GAME ARCHIVES: every archive is whole.");
			MessageBox.Show(this, "Every game archive is whole.", Skin.Caption(title), MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}
		foreach (var b in broken) logger.Warning($"CHECK GAME ARCHIVES: {b.Name} is broken - {b.Why}");
		double gb = broken.Sum(b => b.Size) / 1024.0 / 1024 / 1024;
		string shown = string.Join("\n", broken.Take(15).Select(b => "   " + b.Name)) + (broken.Count > 15 ? $"\n   ... and {broken.Count - 15} more (see the console)" : "");
		if (MessageBox.Show(this, $"{broken.Count} archive(s) are broken ({gb:F1} GB):\n\n{shown}\n\nMove them to {Path.GetFileName(StuckUpdateFix.QuarantineDir(folder))}\\ so the launcher downloads clean copies? Nothing is deleted.\n\nAfterwards: start the launcher, let it finish, check the game starts, then apply mods.",
			    Skin.Caption(title), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
			return;

		SetBusy(true);
		try
		{
			int n = await Task.Run(() => StuckUpdateFix.SetAsideBroken(broken, folder, logger));
			logger.Log($"CHECK GAME ARCHIVES: {n} of {broken.Count} broken archive(s) set aside. Open the launcher and let it download them, then apply mods.");
			if (Directory.Exists(AppPaths.BackupPath))
				logger.Warning("backup\\ still holds copies from before this game update. RESTORE BACKUP would put those older versions back; move the folder aside once the game works so the next patch makes fresh ones.");
		}
		finally { logger.Flush(); SetBusy(false); }
		ResetPatchState();
	}

	// Closes launcher.exe and the game (either client) from this game folder. False when one is still running afterwards.
	static bool CloseGameProcesses(string folder)
	{
		foreach (string name in GAME_PROCESSES.Prepend(LAUNCHER_PROCESS))
			foreach (var p in Process.GetProcessesByName(name))
				using (p)
				{
					try
					{
						string path = p.MainModule?.FileName;
						if (path != null && !path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
						p.Kill(entireProcessTree: true);
						p.WaitForExit(5000);
					}
					catch { }   // elevated launcher: access denied - reported below
				}
		Thread.Sleep(500);
		return !IsProcessRunning(LAUNCHER_PROCESS, folder) && !IsGameRunning(folder);
	}

	// ---- restore / extract / options --------------------------------------------------------------

	async void btnRestoreBackup_Click()
	{
		if (isBusy) return;
		if (fileChangerOpen) { MessageBox.Show(this, "Close the File Changer first.", "Restore backup", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
		if (MessageBox.Show(this,
			    "Restoring puts the original archives back exactly as they were before patching.\n\nThe SWTOR launcher will then treat them as unverified and do a full file check the next time it starts, which can take a long time.\n\nRestore the backup anyway?",
			    "Restore backup - are you sure?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
			return;

		try
		{
			swap.GameDir = installFolder;
			if (swap.State.Live == "modded") swap.SwapOut();
			swap.Discard();
		}
		catch (Exception ex) { logger.Warning("FAST SWAP: could not clear the cache before restoring: " + ex.Message); }

		string[] files = Directory.Exists("backup") ? Directory.GetFiles("backup", "*.tor", SearchOption.TopDirectoryOnly) : Array.Empty<string>();
		string folder = installFolder;

		// a backup from an older game version is not clean any more: the launcher would update over it and break it
		var (sizes, _) = SwapManager.ReadManifest(folder, logger);
		string RelOf(string f) => Path.GetFileName(f).Equals("main_gfx_1.tor", StringComparison.OrdinalIgnoreCase)
			? Path.Combine("swtor", "retailclient", Path.GetFileName(f)) : Path.Combine("Assets", Path.GetFileName(f));
		var stale = files.Where(f => !guard.BackupIsCurrent(Path.GetFullPath(f), RelOf(f), sizes)).ToList();
		if (stale.Count > 0)
		{
			foreach (var f in stale) logger.Warning($"RESTORE BACKUP: {Path.GetFileName(f)} is from an older game version - skipped.");
			files = files.Except(stale).ToArray();
			MessageBox.Show(this, $"{stale.Count} backup(s) are from an older game version and are skipped (see the console). Restoring them would break those archives at the next launcher update.\n\nThe next patch replaces them with fresh backups.",
				"Restore backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
		}
		SetBusy(true);
		ShowPatchSummary(null);
		progressBar.Maximum = Math.Max(1, files.Length);
		progressBar.Value = 0;
		StartRunTimer("RESTORING...");
		try
		{
			await Task.Run(() => replacer.RestoreBackup(files, folder));
			progressBar.Value = progressBar.Maximum;
			StopRunTimer("RESTORED");
		}
		catch (Exception ex)
		{
			StopRunTimer("FAILED");
			logger.Error("Restore failed: " + ex.Message);
			logger.Error(ex.ToString());
		}
		finally
		{
			logger.Flush();
			SetBusy(false);
		}
		ResetPatchState();
	}

	async Task ExtractFileAsync()
	{
		if (isBusy) return;
#if PUBLIC_BUILD
		const string savedTo = "the mod folder";
#else
		const string savedTo = "the File Changer folder";
#endif
		string fileName = InputDialog.Ask(this, "EXTRACT", "EXTRACT A FILE", "Game path (e.g. /resources/art/...dds) or a WEM id. Saved to extracted\\ in " + savedTo + ".", "GAME PATH OR WEM ID", "");
		if (string.IsNullOrWhiteSpace(fileName)) return;
		fileName = fileName.Trim();
		config.torFiles = GetTorFileList();
		if (config.torFiles == null) return;
		progressBar.Maximum = Math.Max(1, config.torFiles.Count);
		SetBusy(true);
		try
		{
			bool isWem = FileReplacer.TryParseWemId(fileName, out uint wemId);
			var cfg = config;
			byte[] data = await Task.Run(() => isWem ? replacer.ExtractWem(cfg, wemId) : replacer.ExtractFile(cfg, fileName));
			if (data != null)
			{
				Directory.CreateDirectory("extracted");
				string outputPath = isWem ? Path.Combine("extracted", wemId + ".wem") : Path.Combine("extracted", fileName.Substring(fileName.LastIndexOf('/') + 1));
				File.WriteAllBytes(outputPath, data);
				logger.Log("Extracted " + fileName + " -> " + outputPath);
				Skin.Reveal(Path.Combine(AppPaths.FileChangerRoot, outputPath));
			}
			else logger.Error("Could not find " + fileName);
		}
		catch (Exception ex) { logger.Error("Extract failed: " + ex.Message); }
		finally
		{
			logger.Flush();
			progressBar.Value = 0;
			SetBusy(false);
			UpdatePatchStatus();
		}
	}

	async Task ExtractNodeAsync()
	{
		if (isBusy) return;
		string nodeKey = InputDialog.Ask(this, "EXTRACT", "EXTRACT A NODE", "Full node path, e.g. itm.gen.social_shared.dvl.dark_weapons.darksaber", "NODE", "");
		if (string.IsNullOrWhiteSpace(nodeKey)) return;
		nodeKey = nodeKey.Trim();
		string assets = Path.Combine(installFolder, "Assets");
		if (!Directory.Exists(assets)) { logger.Error("Assets folder not found - set the game folder first."); return; }
		config.torFiles = Directory.GetFiles(assets, "swtor_*main_global_1.tor").ToList();
		SetBusy(true);
		try
		{
			var cfg = config;
			byte[] data = await Task.Run(() => replacer.ExtractNode(cfg, nodeKey));
			if (data != null)
			{
				Directory.CreateDirectory("extracted");
				string outputPath = Path.Combine("extracted", nodeKey.Replace("/", "_").Replace("\\", "_") + ".node");
				File.WriteAllBytes(outputPath, data);
				logger.Log("Extracted node " + nodeKey + " -> " + outputPath);
				Skin.Reveal(Path.Combine(AppPaths.FileChangerRoot, outputPath));
			}
			else logger.Error("Could not find node " + nodeKey);
		}
		catch (Exception ex) { logger.Error("Extract failed: " + ex.Message); }
		finally
		{
			logger.Flush();
			progressBar.Value = 0;
			SetBusy(false);
			UpdatePatchStatus();
		}
	}

	void btnOptions_Click()
	{
		OptionsForm.ThemeChoices.Clear();
		foreach (var t in Skin.Available) OptionsForm.ThemeChoices.Add((t.Id, t.Name, t.Description));
		OptionsForm.CurrentTheme = Skin.P.Id;
		OptionsForm.HideUiSwitch = true;
		using var form = new OptionsForm(options, categoryColors, () => isBusy);
		var result = form.ShowDialog(this);
		if (result != DialogResult.OK) { options = AppOptions.Load(); return; }
		if (form.ChosenTheme != null && form.ChosenTheme != Skin.P.Id)
		{
			ui.Theme = form.ChosenTheme;
			ui.Save();
			string name = Skin.All.First(p => p.Id == form.ChosenTheme).Name;
			logger.Log("Theme set to " + name + " - applies on restart.");
			if (!isBusy && MessageBox.Show(this, $"Restart now to switch to the {name} theme?", Skin.Caption("Theme"),
				    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
				restartForTheme = true;
		}
		options.Save();
		categoryColors.Save();
		RefreshLoginProfiles();
		chkAutoPatch.Checked = options.autoPatchWhenReady;
		chkAutoClick.Checked = options.autoClickPlayAfterPatch;
		chkBackup.Checked = options.createBackup;
		chkChime.Checked = options.playSoundOnPatchComplete;
		StartProcessWatch();
		logger.Log("Options saved (" + AppOptions.FILE_NAME + ").");
		ReloadDocument(false, null);
		RefreshIssues(false);
		if (restartForTheme) BeginInvoke(new Action(RestartApp));
	}

	bool restartForTheme;

	// the new instance waits for this one to release the single-instance lock (see Program)
	void RestartApp()
	{
		try
		{
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--restarted") { UseShellExecute = true });
			Close();
		}
		catch (Exception ex) { logger.Error("Could not restart: " + ex.Message + " - close and reopen the mod manager to apply the theme."); }
	}

	// ---- FAST SWAP glue -------------------------------------------------------------------------------

	void SwapStartup()
	{
		if (ShotMode) return;
		try
		{
			swap.GameDir = installFolder;
			if (!Directory.Exists(Path.Combine(installFolder, "Assets"))) return;
			swap.Recover();
			if (swap.State.Live == "modded")
			{
				bool game = IsGameRunning(installFolder), launcher = IsProcessRunning(LAUNCHER_PROCESS, installFolder);
				if (game) logger.Log("FAST SWAP: the game is running with the modded archives - they are swapped out when it closes.");
				else if (!launcher) { logger.Log("FAST SWAP: modded archives were left in the game folder - putting the clean ones back."); swap.SwapOut(); }
				else logger.Warning("FAST SWAP: the launcher is already open with the modded archives in place - it will repair them, and the next PLAY rebuilds the cache. Start the mod manager before the launcher to avoid this.");
			}
			logger.Log("FAST SWAP: " + (ui.FastSwap ? "on" : "off") + "  //  cache " + swap.Describe().ToLowerInvariant()
			           + (swap.HasCache ? $"  //  {swap.State.Files.Count} archives, built {swap.State.BuiltAt:MMM d HH:mm}" : ""));
		}
		catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && swap.State.Live is "swapping-out" or "swapping-in" or "modded")
		{
			if (!IsGameRunning(installFolder)) TrySwapOutNow();
		}
		catch (Exception ex) { logger.Error("FAST SWAP startup check failed: " + ex.Message); }
		UpdateReadouts();
		_ = GuardBeforeLauncherAsync(interactive: false);
	}

	void OnGameClosed()
	{
		TrySwapOutNow();
		_ = GuardBeforeLauncherAsync(interactive: false);
	}

	// ---- stale list check (see StaleListCheck) ----------------------------------------------------

	// After a patch: mods that replace a whole data file or node the game has changed since. Those copies
	// take the update's additions away again (blank NPC names, MISSING GRANNY on new items).
	async Task CheckStaleListsAsync(Config cfg)
	{
		if (ShotMode) return;
		try
		{
			var check = new StaleListCheck(logger);
			var stale = await Task.Run(() => check.Check(cfg));
			if (stale.Count == 0) return;

			// node lines carry no line number in the config: take the first active line from settings.txt
			foreach (var s in stale.Where(s => s.Line == 0))
				s.Line = (doc.Lines.FirstOrDefault(l => l.Active && SettingsDocument.StaleKey(l) == s.Key)?.Index ?? -1) + 1;
			string Where(StaleListCheck.Stale s) => s.Line > 0 ? $"line {s.Line}" : s.Kind;
			foreach (var s in stale)
				logger.Warning($"Stale mod: {s.Target} ({Where(s)}) - " + (s.Gone
					? "the game no longer has it."
					: "the game changed it since this mod was made; the mod's copy may undo the update's changes."));

			var answer = SkinDialog.Show(this, "Mods older than the game", "MODS OLDER THAN THE GAME", Skin.Warn,
				$"A game update changed {stale.Count} file(s) or node(s) that your mods replace whole. " +
				"Each mod still swaps in the copy it was made from, so whatever the update added there is gone again in game " +
				"(for example blank NPC names, or MISSING GRANNY on new items).",
				stale.Select(s => $"{(s.Gone ? "GONE  " : "")}{s.Target}   [{Where(s)}]").ToList(),
				"AUTO FIX switches these lines off so the game's new version is used (from the next patch). The rest of each mod stays on. " +
				"TOOLS > UNDO STALE AUTO FIX switches them back on. To keep a mod's change, rebuild its file from the new game version. " +
				"MARK CHECKED hides these until the game changes them again.",
				new SkinDialog.Choice("REMIND ME", DialogResult.Cancel, Skin.Amber),   // first = Enter: the harmless one
				new SkinDialog.Choice("AUTO FIX", DialogResult.Yes, Skin.Accent),
				new SkinDialog.Choice("MARK CHECKED", DialogResult.OK, Skin.Dim));
			if (answer == DialogResult.Yes)
				AutoFixStale(stale);
			else if (answer == DialogResult.OK)
			{
				await Task.Run(() => check.MarkChecked(cfg, stale));
				logger.Log($"Stale mod check: {stale.Count} marked as checked.");
			}
		}
		catch (Exception ex) { logger.Warning("Stale mod check failed: " + ex.Message); }
		finally { logger.Flush(); }
	}

	// lines switched off by AUTO FIX, as they read afterwards (;-prefixed), for UNDO STALE AUTO FIX
	static string StaleAutoFixFile => AppPaths.Data("stale_autofix.json");

	static List<string> LoadStaleAutoFix()
	{
		try { return File.Exists(StaleAutoFixFile) ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StaleAutoFixFile)) ?? new() : new(); }
		catch { return new(); }
	}

	static void SaveStaleAutoFix(List<string> lines)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(StaleAutoFixFile));
		if (lines.Count == 0) { File.Delete(StaleAutoFixFile); return; }
		File.WriteAllText(StaleAutoFixFile, System.Text.Json.JsonSerializer.Serialize(lines, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
	}

	// AUTO FIX: the stale lines go off so the game's own (updated) version is used; the rest of each mod stays.
	void AutoFixStale(List<StaleListCheck.Stale> stale)
	{
		var keys = stale.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		List<string> off = null, locked = null;
		var result = Mutate(null, () =>
		{
			off = doc.DisableStaleTargets(keys, out locked);
			return off.Count > 0;
		});
		if (result == EditResult.Failed) return;
		if (locked?.Count > 0)
			logger.Warning($"Stale mod AUTO FIX: {locked.Count} line(s) belong to LOCKED mods and stay on - unlock them to fix: "
			               + string.Join(", ", locked.Take(5)) + (locked.Count > 5 ? ", ..." : ""));
		if (result == EditResult.Nothing)
		{
			if (locked == null || locked.Count == 0) logger.Log("Stale mod AUTO FIX: nothing to switch off (the lines are already off).");
			return;
		}
		try { var all = LoadStaleAutoFix(); all.AddRange(off); SaveStaleAutoFix(all); }
		catch (Exception ex) { logger.Warning("Stale mod AUTO FIX: could not save the undo list (Ctrl+Z still works this session): " + ex.Message); }
		logger.Log($"Stale mod AUTO FIX: {off.Count} line(s) switched off - the game's new version is used from the next patch. "
		           + "TOOLS > UNDO STALE AUTO FIX (or Ctrl+Z) switches them back on.");
		UpdateUndoStaleItem();
	}

	void UndoStaleAutoFix()
	{
		var saved = LoadStaleAutoFix();
		if (saved.Count == 0) { logger.Log("UNDO STALE AUTO FIX: nothing to undo."); return; }
		// without any lines settings.txt hasn't been read yet (in use when the program started)
		if (doc.Raw.Count == 0) { logger.Warning("UNDO STALE AUTO FIX: there are no lines in the list. Press Refresh, then try again."); return; }
		int n = 0;
		var result = Mutate(null, () => (n = doc.ReEnableLines(saved)) > 0);
		if (result == EditResult.Failed) { logger.Warning("UNDO STALE AUTO FIX: not saved, so the lines are still off. They stay remembered - try again."); return; }
		if (result == EditResult.Nothing)
		{
			logger.Log("UNDO STALE AUTO FIX: none of those lines are switched off any more - list cleared.");
			try { SaveStaleAutoFix(new()); } catch { }
			UpdateUndoStaleItem();
			return;
		}
		try { SaveStaleAutoFix(new()); } catch { }
		logger.Log($"UNDO STALE AUTO FIX: {n} line(s) switched back on (they are flagged again after the next patch until rebuilt or marked checked).");
		UpdateUndoStaleItem();
	}

	ToolStripMenuItem undoStaleItem;

	void UpdateUndoStaleItem()
	{
		if (undoStaleItem == null) return;
		int n = LoadStaleAutoFix().Count;
		undoStaleItem.Text = n > 0 ? $"UNDO STALE AUTO FIX ({n} line{(n == 1 ? "" : "s")})" : "UNDO STALE AUTO FIX";
		undoStaleItem.Enabled = n > 0;
	}

	// ---- update guard (see UpdateGuard) -----------------------------------------------------------

	// Makes sure no modded archive is left for the launcher to update over. Clean backups are copied back
	// straight away. Archives with no clean copy for this game version can only be set aside for the launcher
	// to download again: asked first when interactive, otherwise only reported. True when the launcher can
	// safely start.
	async Task<bool> GuardBeforeLauncherAsync(bool interactive)
	{
		if (ShotMode || guardInFlight || isBusy) return !interactive;
		string folder = installFolder;
		if (!IsGameFolder(folder)) return true;
		guardInFlight = true;
		try
		{
			if (IsGameRunning(folder)) return false;
			bool launcherUp = IsProcessRunning(LAUNCHER_PROCESS, folder);
			guard.GameDir = folder;
			guard.BackupDir = AppPaths.BackupPath;
			swap.GameDir = folder;
			var findings = await Task.Run(() => guard.Check(swap));
			if (findings.Count == 0) return true;

			if (launcherUp)
			{
				foreach (var f in findings) logger.Warning($"Update guard: {f.Name} is still modded ({f.Why}).");
				logger.Error("The launcher is open while modded archives are in the game folder. If it installs a game update now, those archives break. Close the launcher, let the mod manager put the clean ones back, then open it again.");
				return false;
			}

			var restorable = findings.Where(f => f.Backup != null).ToList();
			if (restorable.Count > 0)
			{
				logger.Log($"Update guard: {restorable.Count} modded archive(s) in the game folder - putting the clean copies back before the launcher sees them.");
				SetBusy(true);
				StartRunTimer("CLEANING ARCHIVES...");
				int n;
				try
				{
					var prog = new Progress<(int done, int total)>(p => { progressBar.Maximum = Math.Max(1, p.total); progressBar.Value = Math.Min(p.done, progressBar.Maximum); });
					n = await Task.Run(() => guard.RestoreClean(restorable, prog));
				}
				finally { logger.Flush(); SetBusy(false); }
				StopRunTimer(n == restorable.Count ? "CLEAN ARCHIVES BACK" : "PARTLY CLEANED");
				ResetPatchState();
				if (n < restorable.Count) return false;
			}

			var noCopy = findings.Where(f => f.Backup == null).ToList();
			if (noCopy.Count == 0) return true;
			foreach (var f in noCopy) logger.Warning($"Update guard: {f.Name} is modded ({f.Why}) and has no clean copy for this game version.");
			if (!interactive)
			{
				logger.Warning($"Update guard: {noCopy.Count} archive(s) above have no clean copy. OPEN LAUNCHER will ask what to do before starting the launcher.");
				return false;
			}
			double gb = noCopy.Sum(f => f.Size) / 1024.0 / 1024 / 1024;
			var answer = SkinDialog.Show(this, "Modded archives in the game folder", "MODDED ARCHIVES IN THE GAME FOLDER", Skin.Warn,
				$"{noCopy.Count} archive(s) are still modded and there is no clean copy of them for this game version ({gb:F1} GB). " +
				"If the launcher installs a game update over a modded archive, the archive breaks and the game won't start.",
				noCopy.Select(f => $"{f.Name,-48} {f.Size / 1024.0 / 1024:N0} MB").ToList(),
				$"SET ASIDE moves them to {Path.GetFileName(StuckUpdateFix.QuarantineDir(folder))}\\ so the launcher downloads clean copies (nothing is deleted). " +
				"OPEN ANYWAY is fine when there is no game update.",
				new SkinDialog.Choice("SET ASIDE", DialogResult.Yes, Skin.Amber),
				new SkinDialog.Choice("OPEN ANYWAY", DialogResult.No, Skin.Warn),
				new SkinDialog.Choice("CANCEL", DialogResult.Cancel, Skin.Dim));
			if (answer == DialogResult.Cancel) return false;
			if (answer == DialogResult.No) { logger.Warning("Update guard: opening the launcher with modded archives in place, as asked."); return true; }
			int moved = await Task.Run(() => guard.SetAside(noCopy));
			logger.Flush();
			return moved == noCopy.Count;
		}
		catch (Exception ex)
		{
			logger.Error("Update guard check failed: " + ex.Message);
			return !interactive;
		}
		finally { guardInFlight = false; UpdateLauncherButton(); }
	}

	// Puts the clean archives back (or leaves the modded ones for a full launcher check). A file that is
	// still in use - the game letting go of it, an antivirus scan - starts the 5-second retry instead of
	// giving up. True when nothing is left to do.
	bool TrySwapOutNow()
	{
		try
		{
			swap.GameDir = installFolder;
			if (swap.State.Live is "swapping-in" or "building") swap.Recover();
			if (swap.State.Live is "modded" or "swapping-out")
			{
				if (swap.State.Live == "modded" && swap.State.ForceCheckNext) swap.ReleaseForLauncherCheck();
				else swap.SwapOut();
			}
			if (SwapOutPending)
			{
				swapOutRetryTimer.Stop();
				logger.Log($"FAST SWAP: clean archives are back (attempt {swapOutAttempts + 1}) - Open launcher is unlocked.");
			}
			swapLockHolder = "";
			launcherOverride = false;
			UpdateLauncherButton();
			UpdateReadouts();
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			swapOutAttempts++;
			string file = SwapManager.LastMove != null ? Path.GetFileName(SwapManager.LastMove[0]) : "a game archive";
			var holders = FileLocks.WhoHas(SwapManager.LastMove ?? Array.Empty<string>());
			if (holders.Count == 0) holders = FileLocks.WhoHas(swap.SwapPaths().ToArray());
			string holder = string.Join(", ", holders);
			string inUse = holder.Length > 0 ? $"{file} is in use by {holder}" : $"{file} is in use ({ex.Message.TrimEnd('.')}; the program holding it could not be identified)";
			if (!SwapOutPending)
			{
				swapOutAttempts = 1;
				logger.Warning($"FAST SWAP: could not put the clean archives back yet - {inUse}. Trying again every 5 seconds until it works; Open launcher stays locked until then.");
				swapOutRetryTimer.Start();
			}
			else if (holder != swapLockHolder && holder.Length > 0)
				logger.Warning($"FAST SWAP: still waiting - {inUse}.");
			else if (swapOutAttempts % 12 == 0)
				logger.Warning($"FAST SWAP: still trying to put the clean archives back ({swapOutAttempts} attempts, about {swapOutAttempts * 5 / 60} min) - {inUse}.");
			swapLockHolder = holder;
			UpdateLauncherButton();
			UpdateReadouts();
			return false;
		}
		catch (Exception ex)
		{
			swapOutRetryTimer.Stop();
			swapLockHolder = "";
			logger.Error("FAST SWAP: could not swap the clean archives back: " + ex.Message + " - the launcher will repair them as before.");
			UpdateLauncherButton();
			UpdateReadouts();
			return true;
		}
	}

	void swapOutRetryTimer_Tick(object sender, EventArgs e)
	{
		// the game is up again, or the launcher was opened anyway: wait until they close
		if (isBusy || gameRunning || (launcherOverride && swtorUp)) return;
		TrySwapOutNow();
	}

	// OPEN LAUNCHER is disabled, so its clicks land on the deck. While FAST SWAP is still putting the clean
	// archives back, 5 quick clicks offer to open the launcher anyway.
	void OnLockedLauncherClick()
	{
		if (btnLauncher.Enabled || !SwapOutPending || isBusy || swtorUp) return;
		int now = Environment.TickCount;
		while (lockedClicks.Count > 0 && unchecked(now - lockedClicks.Peek()) > 3000) lockedClicks.Dequeue();
		lockedClicks.Enqueue(now);
		if (lockedClicks.Count < 5)
		{
			if (unchecked(now - lockedHintTick) > 10000 || lockedHintTick == 0)
			{
				lockedHintTick = now;
				logger.Log("Open launcher is locked until FAST SWAP has put the clean archives back" + (swapLockHolder.Length > 0 ? $" (waiting on {swapLockHolder})" : "") + ". Click it 5 times quickly to open the launcher anyway.");
			}
			return;
		}
		lockedClicks.Clear();
		string who = swapLockHolder.Length > 0 ? $"A game file is still in use by:\n    {swapLockHolder}\n\n" : "A game file is still in use by another program.\n\n";
		if (MessageBox.Show(this,
			    "FAST SWAP is still trying to put the clean game archives back.\n\n" + who +
			    "If you open the launcher now, it will find modded archives and repair them (this can take a minute or more), " +
			    "and the next PLAY rebuilds the FAST SWAP cache.\n\n" +
			    "Closing the program above and waiting a few seconds avoids this.\n\nOpen the launcher anyway?",
			    Skin.Caption("FAST SWAP STILL WORKING"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
			return;
		launcherOverride = true;
		logger.Warning("Opening the launcher while FAST SWAP is still pending" + (swapLockHolder.Length > 0 ? $" ({swapLockHolder})" : "") + " - retries pause until the launcher and the game have closed.");
		btnLaunchLauncher_Click();
	}

	async Task FinishSwapIn(double seconds)
	{
		progressBar.Maximum = 1;
		progressBar.Value = 1;
		lastElapsedText = seconds.ToString("F2") + "s";
		HideOverlay();
		hasPatched = true;
		patchedThisCycle = true;
		UpdatePatchStatus();
		progressBar.Caption = "MODS SWAPPED IN  " + lastElapsedText;
		UpdateChangeButtonState();
		summary.Clear();
		summary.Add($"{swap.State.Files.Count} archives swapped in from the cache (built {swap.State.BuiltAt:MMM d HH:mm}, patching took {swap.State.BuildSeconds:F0}s) - nothing patched", Skin.On);
		if (seconds > 0) logger.Log($"FAST SWAP: {swap.State.Files.Count} modded archives swapped in in {seconds:F2}s.");
		if (options.playSoundOnPatchComplete) System.Media.SystemSounds.Asterisk.Play();
		if (options.autoClickPlayAfterPatch) await AutoClickPlayButtonAsync();
		UpdateReadouts();
	}

	void ClearSwapCache()
	{
		if (isBusy) return;
		try
		{
			swap.GameDir = installFolder;
			if (swap.State.Live == "modded")
			{
				if (IsGameRunning(installFolder)) { logger.Warning("FAST SWAP: close the game first - its archives are the cached ones."); return; }
				swap.SwapOut();
			}
			swap.Discard();
			logger.Log("FAST SWAP: cache cleared. The next PLAY patches normally and builds it again.");
		}
		catch (Exception ex) { logger.Error("FAST SWAP: could not clear the cache: " + ex.Message); }
		UpdateReadouts();
	}

	// After a patch the GC keeps the large buffers it used (gigabytes of compressed data passed through)
	// reserved; compact once and hand the free pages back to Windows. Background, low priority.
	void ReleaseMemoryLater()
	{
		Task.Run(async () =>
		{
			await Task.Delay(1500);   // let the run's last allocations go out of scope
			long before = Environment.WorkingSet;
			System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
			GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
			GC.WaitForPendingFinalizers();
			logger.Log($"Memory released after the patch: {before >> 20} MB -> {Environment.WorkingSet >> 20} MB");
		});
	}

	void ClosePatching()
	{
		overlayTimer.Stop();
		readyWatchTimer.Stop();
		processWatchTimer.Stop();
		loginAutomationCts?.Cancel();
		if (overlay != null && !overlay.IsDisposed) { overlay.Hide(); overlay.Dispose(); overlay = null; }
	}
}
