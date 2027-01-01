using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;
using FileChanger;

namespace ModManager;

// Layout:  header / hazard tape
//          [01] MOD LIBRARY (tree)  |  SELECTED  (card + the mod's replace lines)
//          [02] ENVIRONMENT (EnvironmentPage.cs)
//          [03] PATCH DECK  over the CONSOLE
//          footer
// Each is a tab, and SPLIT VIEW shows two of them side by side: see MainForm.Environment.cs and PageHolder.cs
sealed partial class MainForm : Form
{
	readonly SettingsDocument doc = new(AppPaths.SettingsPath);
	readonly UiState ui = UiState.Load();
	readonly string version;
	readonly bool elevated = IsElevated();

	readonly HeaderBar header;
	readonly HazardStrip hazard;
	readonly FooterBar footer;
	readonly SectionCaption libraryCaption, selectedCaption, consoleCaption, deckCaption;
	readonly ModTree tree;
	readonly TextBox search;
	readonly ComboBox filter;
	readonly Toggle notesToggle;
	readonly DetailCard card;
	readonly LinesView lines;
	readonly FlowLayoutPanel modActions;
	readonly LogConsole console;
	readonly SplitContainer bodySplit;
	readonly DropOverlay dropOverlay;
	readonly ContextMenuStrip modMenu, catMenu;
	readonly System.Windows.Forms.Timer searchTimer = new() { Interval = 250 };
	FileSystemWatcher watcher, filesWatcher;
	readonly System.Windows.Forms.Timer filesTimer = new() { Interval = 1500 };

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	// The tabs (MainForm.Environment.cs)
	enum Page { Library, Deck, Environment }   // (saved by number in ui_state.json; the order in the window is in MainForm.Environment.cs)
	string makingSkies = null;   // the ENVIRONMENT tab is writing into files\ right now, and this is what the patch button says meanwhile
	partial void ShowPage(Page page);
	partial void PagesShown();
	partial void PagesClosing(CloseReason why, ref bool wait);
	partial void PageKeys(Keys keys, ref bool done);
	partial void UpdateTabs(string readouts);
	partial void LookAtEnvironment(bool gameClosedNow);
	partial void TestStyle(CreateParams p);   // EnvironmentTest.cs

	readonly string[] startupImports;

	public MainForm(string[] startupImports = null)
	{
		this.startupImports = startupImports ?? Array.Empty<string>();
		version = typeof(MainForm).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

#if PUBLIC_BUILD
		Text = "SWTOR Mod Manager " + version.Split('-')[0] + (elevated ? "" : "  (not running as administrator)");
#else
		Text = (Skin.Devkit ? "SWTOR MOD MANAGER " + version.Split('-')[0] + "  //  PM BRANCH ENGINE  —  DEVKIT, FOR INTERNAL USE ONLY" : "SWTOR Mod Manager " + version.Split('-')[0] + "  (DEVKIT build)")
		       + (elevated ? "" : Skin.Devkit ? "  [NOT ELEVATED]" : "  (not running as administrator)");
#endif
		AutoScaleMode = AutoScaleMode.Dpi;
		BackColor = Skin.Bg;
		ForeColor = Skin.Text;
		Font = Skin.Mono(9f);
		DoubleBuffered = true;
		StartPosition = FormStartPosition.CenterScreen;
		ClientSize = new Size(S(1440), S(880));
		MinimumSize = new Size(S(1100), S(700));
		try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
		KeyPreview = true;

		options = AppOptions.Load();

		// ---- chrome
		header = new HeaderBar { Dock = DockStyle.Top, Height = S(76), Version = version };
		hazard = new HazardStrip { Dock = DockStyle.Top, Height = S(18) };
		footer = new FooterBar { Dock = DockStyle.Bottom, Height = S(28) };
		footer.AddCommand("OPEN settings.txt", () => Skin.Open(AppPaths.SettingsPath));
		footer.AddCommand("OPEN files\\", () => Skin.Open(AppPaths.FilesPath));
#if PUBLIC_BUILD
		footer.AddCommand("MOD FOLDER", () => Skin.Open(AppPaths.FileChangerRoot));
#else
		footer.AddCommand("FILE CHANGER FOLDER", () => Skin.Open(AppPaths.FileChangerRoot));
#endif
		footer.AddCommand("SETTINGS BACKUPS", () => { Directory.CreateDirectory(AppPaths.Data("settings_backups")); Skin.Open(AppPaths.Data("settings_backups")); });
		footer.AddCommand("LOGS", () => { Directory.CreateDirectory(AppPaths.Data("logs")); Skin.Open(AppPaths.Data("logs")); });
		footer.AddCommand("UNDO", Undo);
		footer.AddCommand("RELOAD", () => RefreshFromDisk(announce: true));
		footer.AddCommand("ABOUT", ShowAbout);

		// ---- library
		libraryCaption = new SectionCaption { Dock = DockStyle.Top, Height = S(30), Index = "[01]", Title = "MOD LIBRARY" };
		var searchRow = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = Skin.Panel, Padding = new Padding(S(8), S(6), S(8), S(4)) };
		search = new TextBox { PlaceholderText = "search titles, notes, paths, files ...", Dock = DockStyle.Fill };
		Skin.StyleInput(search);
		filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Right, Width = S(120) };
		filter.Items.AddRange(new[] { "ALL", "ENABLED", "DISABLED", "PARTIAL", "PROBLEMS", "NOTED" }.Select(Skin.L).ToArray<object>());
		filter.SelectedIndex = 0;
		Skin.StyleInput(filter);
		notesToggle = new Toggle { Text = "NOTES", Dock = DockStyle.Right, Width = S(78), Checked = ui.ShowNotes };
		var gap1 = new Panel { Dock = DockStyle.Right, Width = S(6), BackColor = Skin.Panel };
		var gap2 = new Panel { Dock = DockStyle.Right, Width = S(8), BackColor = Skin.Panel };
		searchRow.Controls.Add(search);
		searchRow.Controls.Add(gap1);
		searchRow.Controls.Add(filter);
		searchRow.Controls.Add(gap2);
		searchRow.Controls.Add(notesToggle);
		search.TextChanged += (_, _) => { searchTimer.Stop(); searchTimer.Start(); };
		searchTimer.Tick += (_, _) => { searchTimer.Stop(); RebuildTree(); };
		filter.SelectedIndexChanged += (_, _) => RebuildTree();
		notesToggle.CheckedChanged += (_, _) => { ui.ShowNotes = notesToggle.Checked; RebuildTree(); };

		tree = new ModTree { Dock = DockStyle.Fill };
		tree.AfterSelect += (_, _) => ShowSelection();
		tree.CheckClicked += OnTreeCheck;
		tree.NodeRightClicked += OnTreeRightClick;
		tree.NodeDropped += OnNodeDropped;
		tree.AfterExpand += (_, e) => { if (e.Node.Tag is ModCategory c && !ui.Expanded.Contains(c.Key)) ui.Expanded.Add(c.Key); };
		tree.AfterCollapse += (_, e) => { if (e.Node.Tag is ModCategory c) ui.Expanded.Remove(c.Key); };
		tree.KeyDown += (_, e) =>
		{
			if (e.KeyCode == Keys.F2) { RenameSelected(); e.Handled = true; }
			else if (e.KeyCode == Keys.N && e.Control) { EditNoteSelected(); e.Handled = true; }
			else if (e.KeyCode == Keys.L && e.Control) { ToggleLock(SelectedMod); e.Handled = true; }
		};

		var libBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(36), BackColor = Skin.Panel, Padding = new Padding(S(6), S(4), 0, 0) };
		libBar.Controls.Add(SmallButton("+ CATEGORY", Skin.Amber, NewCategory));
		Button importButton = null;
		importButton = SmallButton("+ IMPORT ▾", Skin.Amber, () =>
		{
			var m = NewMenu();
			m.Items.Add("FILES, .ZIP OR settings SNIPPET ...", null, (_, _) => ImportFromDialog());
			m.Items.Add("A MOD FOLDER ...", null, (_, _) => ImportFolderFromDialog());
			m.Show(importButton, new Point(0, importButton.Height));
		});
		libBar.Controls.Add(importButton);
		Button sortButton = null;
		sortButton = SmallButton("SORT A–Z ▾", Skin.Info, () =>
		{
			var m = NewMenu();
			m.Items.Add("EVERYTHING A–Z  (categories, and mods inside them)", null, (_, _) => SortAll(SettingsDocument.SortMode.Everything, "A–Z"));
			m.Items.Add("CATEGORIES A–Z  (mods keep their order)", null, (_, _) => SortAll(SettingsDocument.SortMode.Categories, "categories A–Z"));
			m.Items.Add("MODS A–Z INSIDE EACH CATEGORY", null, (_, _) => SortAll(SettingsDocument.SortMode.Mods, "mods A–Z"));
			m.Items.Add(new ToolStripSeparator());
			m.Items.Add("EVERYTHING Z–A", null, (_, _) => SortAll(SettingsDocument.SortMode.EverythingDescending, "Z–A"));
			m.Show(sortButton, new Point(0, sortButton.Height));
		});
		libBar.Controls.Add(sortButton);
		Button brokenButton = null;
		brokenButton = SmallButton("BROKEN ▾", Skin.Alert, () =>
		{
			var m = NewMenu();
			int n = Broken.Candidates(doc).Count;
			var move = new ToolStripMenuItem($"MOVE PROBLEM LINES TO BROKEN  ({n})") { Enabled = n > 0 };
			move.Click += (_, _) => MoveProblemsToBroken();
			m.Items.Add(move);
			m.Items.Add("RETURN FIXED LINES NOW", null, (_, _) => { ReloadDocument(false, null); ReturnFixedBroken(announceNone: true); });
			m.Items.Add(new ToolStripSeparator());
			m.Items.Add(new ToolStripMenuItem($"{Broken.Waiting} LINE(S) WAITING IN BROKEN  //  THEY RETURN BY THEMSELVES ONCE FIXED") { Enabled = false });
			m.Show(brokenButton, new Point(0, brokenButton.Height));
		});
		libBar.Controls.Add(brokenButton);
		libBar.Controls.Add(syncButton = SmallButton("SYNC ▾", Skin.On, () => ShowSyncMenu()));
		libBar.Controls.Add(SmallButton("±", Skin.Dim, () =>
		{
			bool anyOpen = tree.Nodes.Cast<TreeNode>().Any(x => x.IsExpanded);
			tree.BeginUpdate();
			if (anyOpen) tree.CollapseAll(); else tree.ExpandAll();
			tree.EndUpdate();
		}));
		libBar.Controls.Add(SmallButton("REFRESH", Skin.Dim, () => RefreshFromDisk(announce: true)));

		var library = new Panel { Dock = DockStyle.Fill, BackColor = Skin.Panel };
		library.Controls.Add(tree);
		library.Controls.Add(libBar);
		library.Controls.Add(searchRow);
		library.Controls.Add(libraryCaption);
		library.Resize += (_, _) => FitBar(libBar, S(36));

		// ---- selected
		selectedCaption = new SectionCaption { Dock = DockStyle.Top, Height = S(30), Index = "[03]", Title = "SELECTED", Accent = Skin.Info };
		card = new DetailCard { Dock = DockStyle.Top, Height = S(142) };
		card.NoteClicked += EditNoteSelected;
		modActions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(38), BackColor = Skin.Panel, Padding = new Padding(S(12), S(3), 0, 0) };
		lines = new LinesView { Dock = DockStyle.Fill, Doc = doc };
		lines.LineToggled += OnLineToggled;
		lines.DoubleClick += (_, _) => { if (lines.SelectedItem is SLine l && l.File.Length > 0) Skin.Reveal(Path.Combine(AppPaths.FilesPath, l.File.Replace('/', '\\'))); };
		var selected = new Panel { Dock = DockStyle.Fill, BackColor = Skin.Panel };
		selected.Controls.Add(lines);
		selected.Controls.Add(modActions);
		selected.Controls.Add(card);
		selected.Controls.Add(selectedCaption);
		selected.Resize += (_, _) => FitBar(modActions, S(38));

		// ---- console
		consoleCaption = new SectionCaption { Dock = DockStyle.Top, Height = S(30), Index = "[04]", Title = "CONSOLE", Accent = Skin.Dim };
		console = new LogConsole { Dock = DockStyle.Fill };
		console.LineLogged += (text, level) => footer.Log(text.Length > 10 ? text.Substring(10) : text, level switch { LogLevel.Error => Skin.Alert, LogLevel.Warning => Skin.Warn, _ => Skin.Dim });
		var consolePanel = new Panel { Dock = DockStyle.Fill, BackColor = Skin.Bg, Padding = new Padding(0, 0, 0, 0) };
		var consoleInner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(10), S(6), S(4), S(4)), BackColor = console.BackColor };
		consoleInner.Controls.Add(console);
		consolePanel.Controls.Add(consoleInner);
		consolePanel.Controls.Add(consoleCaption);

		// ---- patch deck
		deckCaption = new SectionCaption { Dock = DockStyle.Top, Height = S(30), Index = "[02]", Title = "PATCH DECK", Accent = Skin.On };
		var deck = BuildDeck();
		var deckPanel = new Panel { Dock = DockStyle.Top, Height = S(30) + deck.Height, BackColor = Skin.Panel };
		deck.Dock = DockStyle.Fill;
		deckPanel.Controls.Add(deck);
		deckPanel.Controls.Add(deckCaption);

		// ---- splits
		bodySplit = new SplitContainer { Dock = DockStyle.Fill, BackColor = Skin.Bg, SplitterWidth = S(6), FixedPanel = FixedPanel.Panel1 };
		var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(8)), BackColor = Skin.Bg };
		foreach (var c in new[] { libraryCaption, selectedCaption, consoleCaption, deckCaption }) c.Index = "";   // the tabs have the numbers
		BuildPages(body, library, selected, deckPanel, consolePanel);

		dropOverlay = new DropOverlay { Dock = DockStyle.Fill };
		header.Visible = hazard.Visible = Skin.Devkit;   // the plain themes drop the DEVKIT chrome

		Controls.Add(dropOverlay);
		Controls.Add(body);
		Controls.Add(footer);
		Controls.Add(hazard);
		Controls.Add(header);

		modMenu = BuildModMenu();
		catMenu = BuildCategoryMenu();

		logger = console;
		replacer = new FileReplacer(logger);
		InitPatching();
		SetUpDrop();
		ShowSelection();
	}

	static bool IsElevated()
	{
		try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
		catch { return false; }
	}

	Button SmallButton(string text, Color accent, Action click)
	{
		var b = new Button { Text = Skin.L(text), Font = Skin.Mono(7.75f, FontStyle.Bold), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Height = S(26), Margin = new Padding(0, 0, S(6), S(4)), Padding = new Padding(S(4), 0, S(4), 0) };
		Skin.StyleButton(b, accent);
		b.Click += (_, _) => click();
		return b;
	}

	// --shots: render only, nothing live (static: the constructor already needs it)
	public static bool ShotModeAll { get; set; }
	public bool ShotMode => ShotModeAll;

#if !PUBLIC_BUILD
	// expand a category and select a mod with notes so the screenshot shows the detail pane
	public void PrepareShot()
	{
		var cat = tree.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Tag is ModCategory c && c.Mods.Count(m => !m.IsNote) >= 3) ?? tree.Nodes.Cast<TreeNode>().FirstOrDefault();
		if (cat == null) return;
		cat.Expand();
		tree.SelectedNode = cat.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Tag is ModEntry { IsNote: false }) ?? cat;
		applyButton.Sub = "";
		progressBar.Maximum = 1; progressBar.Value = 1;
		progressBar.Caption = "MODS SWAPPED IN  0.06s";
		logger.Log("FAST SWAP: 57 modded archives swapped in in 0.06s.");
	}
#endif

	protected override void OnLoad(EventArgs e)
	{
		base.OnLoad(e);
		if (!ShotMode && ui.Bounds is { Length: 4 })
		{
			var r = new Rectangle(ui.Bounds[0], ui.Bounds[1], ui.Bounds[2], ui.Bounds[3]);
			if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r))) { StartPosition = FormStartPosition.Manual; Bounds = r; }
		}
		if (!ShotMode && (ui.Maximized || options.fullscreenOnStartup)) WindowState = FormWindowState.Maximized;
	}

	protected override void OnShown(EventArgs e)
	{
		base.OnShown(e);
		Skin.DarkChrome(Handle);

		bodySplit.Panel1MinSize = S(340);
		bodySplit.SplitterDistance = Math.Clamp(ui.LibraryWidth > 0 ? ui.LibraryWidth : S(560), S(340), Math.Max(S(340), bodySplit.Width - S(560)));

		logger.Log("SWTOR Mod Manager " + version + "  //  PM branch engine");
#if PUBLIC_BUILD
		logger.Log("Mod folder: " + AppPaths.FileChangerRoot);
#else
		logger.Log("File Changer folder: " + AppPaths.FileChangerRoot);
#endif
		if (!elevated) logger.Warning("Not running as administrator: the launcher runs elevated, so auto-click PLAY / login automation cannot reach it. Use the Release build (it asks for elevation).");

		foreach (string d in new[] { "backup", "files", "extracted" })
			if (!Directory.Exists(d)) Directory.CreateDirectory(d);

		ReloadDocument(false, null);
		NormalizeSlashesIfNeeded();
		RefreshIssues(promptForFixes: true);

		// Saving in an editor raises Changed, but copying a new settings.txt over the old one (Explorer,
		// most "save as" dialogs) raises Created or Renamed instead - all of them mean "read it again".
		watcher = new FileSystemWatcher(AppPaths.FileChangerRoot)
		{
			Filter = AppPaths.SettingsFile,
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
		};
		watcher.Changed += (_, _) => QueueSettingsReload();
		watcher.Created += (_, _) => QueueSettingsReload();
		watcher.Renamed += (_, ev) => { if (string.Equals(ev.Name, AppPaths.SettingsFile, StringComparison.OrdinalIgnoreCase)) QueueSettingsReload(); };
		watcher.Error += (_, _) => QueueSettingsReload();   // event buffer overflowed: just check
		watcher.EnableRaisingEvents = true;
		// backstop for anything the watcher misses: coming back to the window re-checks the file
		Activated += (_, _) => { if (ReadSettingsStamp() != settingsStamp) QueueSettingsReload(); };

		OnShownPatching();
		StartSync();

		// files\ changing can fix (or break) lines: refresh the missing-file marks and return fixed BROKEN lines
		try
		{
			filesWatcher = new FileSystemWatcher(AppPaths.FilesPath) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
			FileSystemEventHandler h = (_, _) => { try { BeginInvoke(new Action(() => { filesTimer.Stop(); filesTimer.Start(); })); } catch { } };
			filesWatcher.Created += h; filesWatcher.Deleted += h;
			filesWatcher.Renamed += (_, _) => h(null, null);
			filesWatcher.EnableRaisingEvents = true;
		}
		catch (Exception ex) { logger.Warning("Not watching files\\ for changes: " + ex.Message); }
		filesTimer.Tick += (_, _) =>
		{
			filesTimer.Stop();
			if (isBusy || makingSkies != null) { filesTimer.Start(); return; }
			doc.ScanFilesFolder();
			doc.Reparse();
			RebuildTree();
			ReturnFixedBroken();
		};
		ReturnFixedBroken();
		PagesShown();

		if (startupImports.Length > 0) BeginInvoke(new Action(() => Import(startupImports)));
	}

	// ---- document ---------------------------------------------------------------------------------

	enum Reload { Failed, Same, Changed }

	// Reads settings.txt again. Changed: another program has changed it. Failed: the list stays as it was.
	Reload ReloadDocument(bool announce, string message)
	{
		var before = doc.Raw;   // Load makes a new list and leaves this one alone
		try
		{
			bool outside = doc.Load();
			settingsStamp = ReadSettingsStamp();
			EnforceLocks();
			bool changed = outside && !doc.Raw.SequenceEqual(before);
			// an undo step is a whole list: one from before an outside change would write over that change
			if (changed && undo.Count > 0) { undo.Clear(); logger.Log("settings.txt changed outside the mod manager - undo history cleared."); }
			RebuildTree();
			if (announce && message != null) logger.Log(message);
			return changed ? Reload.Changed : Reload.Same;
		}
		catch (Exception ex)
		{
			logger.Error("settings.txt could not be read - keeping the current list: " + ex.Message);
			KeepTreeCurrent();
			return Reload.Failed;
		}
	}

	// A locked mod found switched off (settings.txt edited or replaced outside the manager) is switched
	// back on and saved straight away, so the next patch always includes it. In the same way a category
	// that stays last is put back to the end when another program has added one below it.
	void EnforceLocks()
	{
		var remembered = doc.RememberedLines;
		string broken = Broken.Serialize();
		var fixedTitles = doc.ReEnableLocked();
		var moved = doc.KeepLast();
		if (fixedTitles.Count == 0 && moved.Count == 0) return;
		try
		{
			if (watcher != null) watcher.EnableRaisingEvents = false;
			try { doc.Save(); settingsStamp = ReadSettingsStamp(); }
			finally { if (watcher != null) watcher.EnableRaisingEvents = true; }
			Broken.Save();
			if (fixedTitles.Count > 0) logger.Warning($"Locked mod(s) were switched off in settings.txt - switched back on: {string.Join(", ", fixedTitles)}");
			TellMovedUp(moved);
		}
		catch (Exception ex)
		{
			doc.RememberedLines = remembered;   // still off in the file, so still needed the next time
			Broken.Restore(broken);
			if (fixedTitles.Count > 0) logger.Warning("Locked mod(s) are switched off in settings.txt and could not be switched back on: " + ex.Message);
			if (moved.Count > 0) logger.Warning($"{string.Join(", ", moved)} could not be moved above {LastOnes()} in settings.txt: " + ex.Message);
		}
	}

	// the categories that come after all others, in words
	string LastOnes() => string.Join(", ", doc.Categories.Where(c => c.StaysLast).Select(c => c.DisplayName));

	void TellMovedUp(List<string> names)
	{
		if (names.Count > 0) logger.Log($"{LastOnes()} stays last in settings.txt. Moved above it, so that their mods win: {string.Join(", ", names)}");
	}

	// settings.txt as last read or written by us; a different stamp on disk means someone else changed it
	(DateTime Time, long Size) settingsStamp, pendingStamp;
	int reloadWaits;

	static (DateTime, long) ReadSettingsStamp()
	{
		try { var fi = new FileInfo(AppPaths.SettingsPath); return fi.Exists ? (fi.LastWriteTimeUtc, fi.Length) : default; }
		catch { return default; }
	}

	void QueueSettingsReload()
	{
		if (IsDisposed || !IsHandleCreated) return;
		try
		{
			BeginInvoke(new Action(() =>
			{
				pendingStamp = ReadSettingsStamp();
				reloadWaits = 0;
				settingsReloadTimer.Stop();
				settingsReloadTimer.Start();
			}));
		}
		catch { }
	}

	// REFRESH button, F5, footer RELOAD and outside changes: read settings.txt again, rescan files\,
	// re-check problems and BROKEN. Never creates settings.txt (a copy over it can leave it missing for a moment).
	void RefreshFromDisk(bool announce)
	{
		if (!File.Exists(AppPaths.SettingsPath))
		{
			logger.Warning("settings.txt is missing - keeping the current list. Put the file back, then press Refresh.");
			return;
		}
		var read = ReloadDocument(false, null);   // Load also rescans files\
		if (read == Reload.Failed) return;
		bool changed = read == Reload.Changed;
		RefreshIssues(false);
		ReturnFixedBroken();
		UpdateReadouts();
		int mods = doc.AllMods.Count(m => !m.IsNote);
		if (announce) logger.Log($"Refreshed: settings.txt re-read and files\\ rescanned - {mods} mods in {doc.Categories.Count} categories" + (changed ? "." : ", no changes."));
		else if (changed) logger.Log($"settings.txt changed on disk - reloaded ({mods} mods in {doc.Categories.Count} categories).");
	}

	readonly List<(List<string> Lines, string Broken, Dictionary<string, List<string>> Remembered, string What)> undo = new();

	enum EditResult { Saved, Nothing, Failed }

	// A change made from the UI: apply it in memory, write settings.txt, rebuild the view. Nothing: there was nothing to
	// change. Failed: it could not be saved, the user has been told, and everything beside the file is as it was too.
	// Without a box only the console tells, unless settings.txt is only half there now.
	EditResult Mutate(string description, Func<bool> change, bool recordUndo = true, bool box = true)
	{
		var snapshot = new List<string>(doc.Raw);
		string brokenSnapshot = Broken.Serialize();
		var remembered = doc.RememberedLines;
		List<string> relocked, movedUp;
		try
		{
			if (!change())
			{
				// nothing to save: put back anything the change touched in memory
				doc.RememberedLines = remembered;
				if (!doc.Raw.SequenceEqual(snapshot)) doc.ReplaceAll(snapshot);
				KeepTreeCurrent();
				return EditResult.Nothing;
			}
			// whatever the change was (category off, undo, moving lines to BROKEN), locked mods stay on
			relocked = doc.ReEnableLocked();
			movedUp = doc.KeepLast();   // (a list from SYNC or an undo; everything else keeps to it)
			if (watcher != null) watcher.EnableRaisingEvents = false;
			try { doc.Save(); settingsStamp = ReadSettingsStamp(); }
			finally { if (watcher != null) watcher.EnableRaisingEvents = true; }
		}
		catch (Exception ex)
		{
			Broken.Restore(brokenSnapshot);
			doc.RememberedLines = remembered;
			doc.ReplaceAll(snapshot);   // in case the file can't be read now either
			bool read = ReloadDocument(false, null) != Reload.Failed;
			if (ex is SettingsConflictException)
			{
				string text = ex.Message + (read ? " It has been reloaded - please try again." : " It can't be read right now - press Refresh, then try again.");
				logger.Warning(text);
				if (box) MessageBox.Show(this, text, Skin.Caption("settings.txt CHANGED"), MessageBoxButtons.OK, MessageBoxIcon.Information);
			}
			else
			{
				logger.Error("Could not update settings.txt: " + ex.Message);
				if (box || ex is SettingsHalfWrittenException) MessageBox.Show(this, (ex is SettingsHalfWrittenException ? "" : "settings.txt was not changed.\n\n") + ex.Message, Skin.Caption("WRITE FAILED"), MessageBoxButtons.OK, MessageBoxIcon.Error);
			}
			return EditResult.Failed;
		}
		Broken.Save();
		if (recordUndo)
		{
			undo.Add((snapshot, brokenSnapshot, remembered, description ?? "edit"));
			if (undo.Count > 40) undo.RemoveAt(0);
		}
		if (description != null) logger.Log(description);
		if (relocked.Count > 0) logger.Log("Locked, kept on: " + string.Join(", ", relocked));
		TellMovedUp(movedUp);
		RebuildTree();
		RefreshIssues(false);
		return EditResult.Saved;
	}

	void Undo()
	{
		if (isBusy) return;
		if (undo.Count == 0) { logger.Log("Nothing to undo."); return; }
		var (lines, brokenJson, remembered, what) = undo[^1];
		var result = Mutate("Undone: " + what, () =>
		{
			doc.ReplaceAll(lines);
			Broken.Restore(brokenJson);
			doc.RememberedLines = remembered;
			return true;
		}, recordUndo: false);
		// a step that could not be saved stays, or the next undo would take back two changes at once
		if (result == EditResult.Saved) undo.RemoveAt(undo.Count - 1);
	}

	// settings.txt can be read again while a window is open or during a drag. What the user picked is then an old object
	// that points at lines of something else, so it has to be found in the new list. Null if it isn't there any more.
	ModEntry StillThere(ModEntry mod) => doc.FindAgain(mod) ?? TellGone<ModEntry>(mod.DisplayTitle);
	ModCategory StillThere(ModCategory cat) => doc.FindAgain(cat) ?? TellGone<ModCategory>(cat.DisplayName);

	T TellGone<T>(string name) where T : class
	{
		string text = $"settings.txt was read again in the meantime, and \"{name}\" is gone or reads differently now. Nothing was changed.";
		logger.Warning(text);
		MessageBox.Show(this, text, Skin.Caption("settings.txt CHANGED"), MessageBoxButtons.OK, MessageBoxIcon.Information);
		return null;
	}

	// ---- reorganising ---------------------------------------------------------------------------------

	void OnNodeDropped(TreeNode src, TreeNode target, ModTree.DropPos pos)
	{
		if (isBusy) return;
		if (src.Tag is ModEntry mod)
		{
			if ((mod = StillThere(mod)) == null) return;
			if (target.Tag is ModCategory c)
			{
				if ((c = StillThere(c)) != null) MoveModTo(mod, c, int.MaxValue);
			}
			else if (target.Tag is ModEntry t && (t = StillThere(t)) != null)
				MoveModTo(mod, t.Category, t.Category.Mods.IndexOf(t) + (pos == ModTree.DropPos.After ? 1 : 0));
		}
		else if (src.Tag is ModCategory sc && target.Tag is ModCategory tc)
		{
			if ((sc = StillThere(sc)) == null || (tc = StillThere(tc)) == null) return;
			int index = doc.Categories.IndexOf(tc) + (pos == ModTree.DropPos.After ? 1 : 0);
			string where = pos == ModTree.DropPos.After ? "after " + tc.DisplayName : "before " + tc.DisplayName;
			if (sc.StaysLast != tc.StaysLast)
			{
				if (sc.StaysLast || pos == ModTree.DropPos.After) logger.Log($"{LastOnes()} stays last in settings.txt, so that the mods in all other categories win.");
				if (sc.StaysLast) return;
				where = "before " + doc.Categories.First(c => c.StaysLast).DisplayName;
			}
			var before = doc.Winners();
			string key = sc.Key;
			int winners = 0;
			var result = Mutate($"Category {sc.DisplayName} moved {where}", () =>
			{
				if (!doc.MoveCategory(key, index)) return false;
				winners = doc.WinnerChanges(before);
				tree.SelectedNode = null;
				ui.Selected = "C" + key;
				return true;
			});
			if (result == EditResult.Saved) WarnWinners(winners);
		}
	}

	void MoveModTo(ModEntry mod, ModCategory cat, int index)
	{
		string title = mod.Untitled ? SettingsDocument.CleanTitle(mod.DisplayTitle.Replace("·", "-")) : mod.Title;
		string display = mod.DisplayTitle, modKey = mod.Key, catKey = cat.Key, catName = cat.DisplayName;
		bool sameCat = mod.Category.Key == catKey, toTop = !sameCat && cat.StaysLast;
		if (toTop) index = 0;   // (the document does it as well)
		var before = doc.Winners();
		int winners = 0;
		var result = Mutate(sameCat ? $"Reordered \"{display}\" in {catName}" : toTop ? $"Moved \"{display}\" to the top of {catName}, so that it still wins" : $"Moved \"{display}\" to {catName}", () =>
		{
			if (!doc.MoveModTo(modKey, catKey, index)) return false;
			winners = doc.WinnerChanges(before);
			if (!ui.Expanded.Contains(catKey)) ui.Expanded.Add(catKey);
			var landed = doc.FindCategory(catKey)?.Mods;
			var pick = landed?.Where(m => m.Title == title).OrderBy(m => Math.Abs(landed.IndexOf(m) - Math.Min(index, landed.Count - 1))).FirstOrDefault();
			tree.SelectedNode = null;
			ui.Selected = pick == null ? "C" + catKey : "M" + pick.Key;
			return true;
		});
		if (result == EditResult.Saved) WarnWinners(winners);
	}

	void WarnWinners(int changed)
	{
		if (changed > 0)
			logger.Warning($"{changed} game path(s) are now replaced by a different line - the File Changer uses the first line it finds. Ctrl+Z undoes this.");
	}

	void SortAll(SettingsDocument.SortMode mode, string label)
	{
		if (isBusy) return;
		// tried out on a copy, so that the list and the tree stay as they are until the answer
		var trial = new SettingsDocument(doc.Path) { OnlyTrying = true };
		trial.ReplaceAll(doc.Raw);
		int moved = trial.Sort(mode, Broken.CategoryName);
		int changed = trial.WinnerChanges(doc.Winners());
		if (moved == 0) { logger.Log("Already in " + label + " order."); return; }
		string warn = changed > 0
			? $"\n\nHeads up: {changed} game path(s) are replaced by more than one line. The File Changer uses the FIRST line it finds, so after sorting a different line wins for those."
			: "\n\nNo game path changes which line wins.";
		string last = LastOnes() is { Length: > 0 } ones ? $"BROKEN and {ones} stay last" : "BROKEN stays last";
		if (MessageBox.Show(this, $"Sort settings.txt {label}?\n\n{moved} item(s) change position. TOP OF FILE stays first and {last}." + warn + "\n\nCtrl+Z undoes it.",
			    Skin.Caption("SORT"), MessageBoxButtons.YesNo, changed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes)
			return;
		Mutate($"Sorted settings.txt {label} ({moved} item(s) moved{(changed > 0 ? $", {changed} game path(s) now use a different line" : "")})",
			() => doc.Sort(mode, Broken.CategoryName) > 0);
	}

	// ---- BROKEN --------------------------------------------------------------------------------------

	void MoveProblemsToBroken()
	{
		if (isBusy) return;
		var lines = Broken.Candidates(doc);
		if (lines.Count == 0)
		{
			MessageBox.Show(this, "No problem lines found.\n\n(Counted: enabled lines whose file is missing from files\\, lines with no replacement file or no extension, and lines that failed in the last patch.)",
				Skin.Caption("BROKEN"), MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}
		int mods = lines.Select(l => l.Mod).Distinct().Count();
		var reasons = lines.GroupBy(Broken.Problem).Select(g => $"  {g.Count()} × {g.Key}");
		if (MessageBox.Show(this,
			    $"Move {lines.Count} problem line(s) from {mods} mod(s) into a category named BROKEN?\n\n{string.Join("\n", reasons)}\n\n" +
			    "Each line goes back to exactly where it was as soon as it is fixed: its file appears in files\\ or can be read again, its game path gets an extension, or (for patch failures) a later patch applies it.\n\nCtrl+Z undoes the move.",
			    Skin.Caption("MOVE TO BROKEN"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
			return;
		Mutate($"BROKEN: {lines.Count} problem line(s) from {mods} mod(s) parked in BROKEN", () =>
		{
			int n = Broken.MoveToBroken(doc);
			if (n == 0) return false;
			if (!ui.Expanded.Contains(Broken.CategoryName)) ui.Expanded.Add(Broken.CategoryName);
			tree.SelectedNode = null;
			ui.Selected = "C" + Broken.CategoryName;
			return true;
		});
	}

	bool returningBroken;

	// Called after every reload / files\ change / patch, and before a patch: anything fixed goes home on its own. False: settings.txt could not be saved.
	bool ReturnFixedBroken(bool announceNone = false, bool box = true)
	{
		if (returningBroken || isBusy) return true;
		if (Broken.State.Groups.Count == 0 && doc.FindCategory(Broken.CategoryName) == null)
		{
			if (announceNone) logger.Log("BROKEN is empty.");
			return true;
		}
		returningBroken = true;
		try
		{
			int returned = 0;
			var messages = new List<string>();
			var result = Mutate(null, () =>
			{
				var before = new List<string>(doc.Raw);
				returned = Broken.ReturnFixed(doc, messages);
				return returned > 0 || !doc.Raw.SequenceEqual(before);   // also: an emptied BROKEN category is removed
			}, box: box);
			if (result == EditResult.Failed) return false;
			Broken.Save();
			foreach (string m in messages) logger.Log(m);
			if (returned > 0) logger.Log($"BROKEN: {returned} fixed line(s) returned home, {Broken.Waiting} still waiting.");
			else if (announceNone && Broken.Held.Count == 0) logger.Log($"BROKEN: nothing fixed yet ({Broken.Waiting} line(s) waiting).");
			if (announceNone) foreach (string held in Broken.Held) logger.Log(held);
		}
		finally { returningBroken = false; }
		return true;
	}

	// ---- tree -----------------------------------------------------------------------------------------

	bool Matches(ModEntry m, string q, int mode)
	{
		if (m.IsNote && (!notesToggle.Checked || mode != 0)) return false;
		bool stateOk = mode switch
		{
			1 => m.State == ModState.On || m.State == ModState.Partial,
			2 => m.State == ModState.Off,
			3 => m.State == ModState.Partial,
			4 => m.Missing + m.Shadowed + m.Flagged > 0,
			5 => m.Note.Length > 0,
			_ => true,
		};
		if (!stateOk) return false;
		if (q.Length == 0) return true;
		if (m.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Note.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
		foreach (var d in m.Directives)
			if (d.Target.Contains(q, StringComparison.OrdinalIgnoreCase) || d.File.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
		return false;
	}

	SLine[] treeLines;   // the reading of the list the tree was built from
	string treeFilter;   // what was searched for then
	string linesOf;      // whose lines are shown

	// Every reading of the list makes new objects. A click on a row that holds an older one would change wrong lines.
	void KeepTreeCurrent()
	{
		if (treeLines != doc.Lines) RebuildTree();
	}

	void RebuildTree()
	{
		treeLines = doc.Lines;
		string q = search.Text.Trim();
		int mode = filter.SelectedIndex;
		bool filtering = q.Length > 0 || mode != 0;
		var rows = new List<(ModCategory Cat, List<ModEntry> Mods)>();
		foreach (var c in doc.Categories)
		{
			var mods = c.Mods.Where(m => Matches(m, q, mode)).ToList();
			bool catHit = q.Length > 0 && c.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase);
			if (filtering && mods.Count == 0 && !catHit) continue;
			if (catHit && mods.Count == 0) mods = c.Mods.Where(m => Matches(m, "", mode)).ToList();
			rows.Add((c, mods));
		}
		string built = $"{mode} {notesToggle.Checked} {q}";
		bool sameFilter = built == treeFilter, keepSelected = tree.SelectedNode != null;
		treeFilter = built;
		var selected = keepSelected ? PlaceOf(tree.SelectedNode) : (ui.Selected, 0);

		if (sameFilter && SameRows(rows))
		{
			// Mostly it is only a mod that was switched. The rows get the new objects and stay where they are.
			for (int i = 0; i < rows.Count; i++)
			{
				tree.Nodes[i].Tag = rows[i].Cat;
				for (int j = 0; j < rows[i].Mods.Count; j++) tree.Nodes[i].Nodes[j].Tag = rows[i].Mods[j];
			}
			if (!keepSelected && FindNode(selected) is { } sel) tree.SelectedNode = sel;
			tree.Invalidate();
		}
		else
		{
			// the rows in view: the first one that is still there afterwards goes to the top again
			var view = new List<(string, int)>();
			for (var n = tree.TopNode; n != null && view.Count <= tree.VisibleCount; n = n.NextVisibleNode) view.Add(PlaceOf(n));
			tree.BeginUpdate();
			try
			{
				tree.Nodes.Clear();
				foreach (var (c, mods) in rows)
				{
					var cn = new TreeNode(c.DisplayName) { Tag = c };
					foreach (var m in mods) cn.Nodes.Add(new TreeNode(m.DisplayTitle) { Tag = m });
					tree.Nodes.Add(cn);
					if (filtering || ui.Expanded.Contains(c.Key)) cn.Expand();
				}
			}
			finally { tree.EndUpdate(); }
			// Only now: Windows doesn't scroll the list between BeginUpdate and EndUpdate.
			var top = view.Select(FindNode).FirstOrDefault(n => n != null);
			if (top != null) tree.TopNode = top;
			if (FindNode(selected) is { } sel)
			{
				tree.SelectedNode = sel;   // (scrolls to it)
				if (top != null && keepSelected && sameFilter) tree.TopNode = top;
			}
		}

		int total = doc.AllMods.Count(m => !m.IsNote);
		int on = doc.AllMods.Count(m => m.State is ModState.On or ModState.Partial);
		libraryCaption.Info = $"//  {doc.Categories.Count} CATEGORIES  ·  {on} OF {total} MODS ON  ·  {doc.Lines.Count(l => l.Active)} ACTIVE LINES";
		libraryCaption.Invalidate();
		UpdateReadouts();
		ShowSelection();
	}

	bool SameRows(List<(ModCategory Cat, List<ModEntry> Mods)> rows)
	{
		if (tree.Nodes.Count != rows.Count) return false;
		for (int i = 0; i < rows.Count; i++)
		{
			var (cat, mods) = rows[i];
			var node = tree.Nodes[i];
			if (KeyOf(node) != "C" + cat.Key || node.Nodes.Count != mods.Count) return false;
			for (int j = 0; j < mods.Count; j++)
				if (KeyOf(node.Nodes[j]) != "M" + mods[j].Key || node.Nodes[j].Text != mods[j].DisplayTitle) return false;
		}
		return true;
	}

	static string KeyOf(TreeNode n) => n?.Tag switch { ModEntry m => "M" + m.Key, ModCategory c => "C" + c.Key, _ => null };
	string SelectedKey() => KeyOf(tree.SelectedNode);

	// two categories can have the same name, and then they have the same key: Nth says which of them it is
	(string Key, int Nth) PlaceOf(TreeNode n) => (KeyOf(n), NodesWith(KeyOf(n)).TakeWhile(x => x != n).Count());

	TreeNode FindNode((string Key, int Nth) place)
	{
		var same = NodesWith(place.Key).ToList();
		return same.Skip(place.Nth).FirstOrDefault() ?? same.FirstOrDefault();
	}

	IEnumerable<TreeNode> NodesWith(string key) => key == null ? Enumerable.Empty<TreeNode>() :
		tree.Nodes.Cast<TreeNode>().SelectMany(c => c.Nodes.Cast<TreeNode>().Prepend(c)).Where(n => KeyOf(n) == key);

	ModEntry SelectedMod => tree.SelectedNode?.Tag as ModEntry;
	ModCategory SelectedCategory => tree.SelectedNode?.Tag as ModCategory ?? SelectedMod?.Category;

	void ShowSelection()
	{
		var mod = SelectedMod;
		var cat = tree.SelectedNode?.Tag as ModCategory;
		ui.Selected = SelectedKey();
		card.Show(mod, cat);

		var (keepTop, keepLine) = linesOf == ui.Selected ? (lines.TopIndex, lines.SelectedIndex) : (0, -1);
		linesOf = ui.Selected;
		lines.BeginUpdate();
		lines.Items.Clear();
		if (mod != null)
		{
			var all = mod.Directives.Concat(mod.Extra).OrderBy(l => l.Index).ToArray();
			lines.Items.AddRange(all);
			selectedCaption.Info = $"//  {mod.Directives.Count} REPLACE LINE(S)  ·  CLICK A BOX TO TOGGLE ONE LINE  ·  DOUBLE-CLICK TO SHOW THE FILE";
		}
		else if (cat != null)
		{
			var bad = cat.RealMods.SelectMany(m => m.Directives).Where(d => d.Active && (d.FileMissing || d.ShadowedByOtherMod || d.Issue != null)).Take(5000).ToArray();
			lines.Items.AddRange(bad);
			selectedCaption.Info = bad.Length == 0 ? "//  NO PROBLEMS IN THIS CATEGORY" : $"//  {bad.Length} LINE(S) WITH PROBLEMS";
		}
		else selectedCaption.Info = "";
		lines.EndUpdate();
		if (keepLine < lines.Items.Count) lines.SelectedIndex = keepLine;
		if (lines.Items.Count > 0) lines.TopIndex = Math.Min(keepTop, lines.Items.Count - 1);
		selectedCaption.Invalidate();
		BuildModActions(mod, cat);
	}

	void BuildModActions(ModEntry mod, ModCategory cat)
	{
		modActions.SuspendLayout();
		foreach (Control c in modActions.Controls) c.Dispose();
		modActions.Controls.Clear();
		if (mod != null)
		{
			if (!mod.IsNote)
			{
				bool on = mod.State != ModState.Off;
				var toggleBtn = SmallButton(on ? "■ DISABLE MOD" : "▶ ENABLE MOD", on ? Skin.Dim : Skin.On, () => ToggleMod(mod));
				toggleBtn.Enabled = !mod.Locked;
				modActions.Controls.Add(toggleBtn);
				modActions.Controls.Add(SmallButton(mod.Locked ? "UNLOCK" : "LOCK", Skin.Amber, () => ToggleLock(mod)));
			}
			modActions.Controls.Add(SmallButton("RENAME", Skin.Amber, RenameSelected));
			modActions.Controls.Add(SmallButton(mod.Note.Length > 0 ? "EDIT NOTE" : "ADD NOTE", Skin.Info, EditNoteSelected));
			var move = SmallButton("MOVE TO ▾", Skin.Dim, () => { });
			move.Click += (_, _) => ShowMoveMenu(mod, move);
			modActions.Controls.Add(move);
			if (!mod.IsNote) modActions.Controls.Add(SmallButton("SHOW FILES", Skin.Dim, () => RevealFiles(mod)));
		}
		else if (cat != null)
		{
			modActions.Controls.Add(SmallButton("▶ ENABLE ALL", Skin.On, () => SetCategory(cat, true)));
			modActions.Controls.Add(SmallButton("■ DISABLE ALL", Skin.Dim, () => SetCategory(cat, false)));
			if (!cat.Implicit) modActions.Controls.Add(SmallButton("RENAME CATEGORY", Skin.Amber, RenameSelected));
			modActions.Controls.Add(SmallButton("+ CATEGORY", Skin.Dim, NewCategory));
		}
		modActions.ResumeLayout();
		FitBar(modActions, S(38));
	}

	// ---- toggling -----------------------------------------------------------------------------------

	void OnTreeCheck(TreeNode node)
	{
		if (node.Tag is ModEntry mod) ToggleMod(mod);
		else if (node.Tag is ModCategory cat) SetCategory(cat, ModTree.CategoryState(cat) != ModState.On);
	}

	void ToggleMod(ModEntry mod)
	{
		if (mod.IsNote) return;
		bool turnOn = mod.State == ModState.Off;
		if (!turnOn && mod.Locked) { TellLocked(mod, "switch it off"); return; }
		Switch($"{(turnOn ? "Enabled" : "Disabled")}: {mod.DisplayTitle}", turnOn, () => doc.SetModActive(mod, turnOn));
	}

	// lines that are parked in BROKEN go with their mod, and the console says so
	void Switch(string description, bool on, Func<int> change)
	{
		int parked = 0;
		var result = Mutate(description, () =>
		{
			int changed = change();
			parked = Broken.Followed;
			return changed > 0;
		});
		if (result == EditResult.Saved && parked > 0) logger.Log($"BROKEN: {parked} line(s) parked there are switched {(on ? "on" : "off")} with it.");
	}

	void TellLocked(ModEntry mod, string what)
	{
		logger.Log($"\"{mod.DisplayTitle}\" is locked - unlock it first to {what}.");
		MessageBox.Show(this, $"\"{mod.DisplayTitle}\" is locked, so it always stays on.\n\nTo {what}, unlock it first: right-click it and choose Unlock, or press Ctrl+L.",
			Skin.Caption("MOD LOCKED"), MessageBoxButtons.OK, MessageBoxIcon.Information);
	}

	void ToggleLock(ModEntry mod)
	{
		if (mod == null || mod.IsNote || isBusy) return;
		bool lockIt = !mod.Locked;
		string title = mod.DisplayTitle, key = mod.Key;
		Mutate(lockIt ? $"Locked (always on): {title}" : $"Unlocked: {title}", () =>
		{
			if (!doc.SetLocked(mod, lockIt)) return false;
			// the key of an untitled mod can change with its lines: keep it selected
			if (doc.FindMod(key) == null)
			{
				tree.SelectedNode = null;
				ui.Selected = doc.AllMods.FirstOrDefault(m => m.DisplayTitle == title) is { } again ? "M" + again.Key : null;
			}
			return true;
		});
	}

	void SetCategory(ModCategory cat, bool on)
	{
		int locked = on ? 0 : cat.RealMods.Count(m => m.Locked);
		Switch($"{(on ? "Enabled" : "Disabled")} every mod in {cat.DisplayName}" + (locked > 0 ? $" except {locked} locked mod(s)" : ""), on, () => doc.SetCategoryActive(cat, on));
	}

	void OnLineToggled(SLine line)
	{
		if (line.Active && line.Mod is { Locked: true } lm && lm.ActiveCount <= 1)
		{
			TellLocked(lm, "switch off its last line");
			return;
		}
		Mutate($"Line {line.Index + 1} {(line.Active ? "disabled" : "enabled")}: {line.Target}", () =>
		{
			if (doc.SetLineActive(line, !line.Active) == 0) return false;
			doc.Reparse();
			return true;
		});
	}

	// ---- rename / note -------------------------------------------------------------------------------

	void RenameSelected()
	{
		if (SelectedMod is ModEntry mod)
		{
			string current = mod.Untitled ? "" : mod.Title;
			string v = InputDialog.Ask(this, "RENAME", "RENAME MOD",
				mod.Untitled ? "This block has no title line yet - one will be added above it in settings.txt." : "Saved to settings.txt as the # line above the mod.",
				"TITLE", current);
			if (v == null) return;
			if (SettingsDocument.CleanTitle(v).Length == 0) { MessageBox.Show(this, "The title cannot be empty.", "RENAME", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
			if ((mod = StillThere(mod)) == null) return;
			string old = mod.DisplayTitle;
			string catKey = mod.Category.Key, oldTitle = mod.Title;
			Mutate($"Renamed \"{old}\" to \"{SettingsDocument.CleanTitle(v)}\"", () =>
			{
				doc.SetTitle(mod, v, mod.Note);
				if (!mod.Untitled) Broken.RenamedMod(catKey, oldTitle, SettingsDocument.CleanTitle(v), doc);
				SelectAfter(mod, v);
				return true;
			});
		}
		else if (tree.SelectedNode?.Tag is ModCategory cat && !cat.Implicit)
		{
			string v = InputDialog.Ask(this, "RENAME", "RENAME CATEGORY", "Saved to settings.txt; the dashes around the name are kept.", "CATEGORY", cat.Name);
			if (v == null || SettingsDocument.CleanTitle(v).Trim('-').Trim().Length == 0) return;
			if ((cat = StillThere(cat)) == null) return;
			string oldKey = cat.Key;
			string clean = SettingsDocument.CleanTitle(v).Trim('-').Trim();
			Mutate($"Category \"{cat.Name}\" renamed to \"{clean}\"", () =>
			{
				doc.RenameCategory(cat, v);
				Broken.RenamedCategory(oldKey, clean);
				if (ui.Expanded.Remove(oldKey)) ui.Expanded.Add(clean);
				ui.Selected = "C" + clean;
				tree.SelectedNode = null;
				return true;
			});
		}
	}

	// keep the renamed mod selected (its key changes with the title)
	void SelectAfter(ModEntry mod, string newTitle)
	{
		var fresh = doc.Categories.FirstOrDefault(c => c.Key == mod.Category.Key)?.Mods.FirstOrDefault(m => m.Title == SettingsDocument.CleanTitle(newTitle));
		tree.SelectedNode = null;
		ui.Selected = fresh == null ? null : "M" + fresh.Key;
	}

	void EditNoteSelected()
	{
		if (SelectedMod is not ModEntry mod) return;
		using var d = new InputDialog("NOTE", mod.Note.Length > 0 ? "EDIT NOTE" : "ADD A NOTE",
			"Extra detail about \"" + mod.DisplayTitle + "\". Saved after the title as  #TITLE : note  - shown here, not in the title. Leave empty to remove it.",
			("NOTE", mod.Note));
		if (d.ShowDialog(this) != DialogResult.OK) return;
		string note = SettingsDocument.CleanNote(d.Value());
		if (note == mod.Note || (mod = StillThere(mod)) == null) return;
		string title = mod.Untitled ? SettingsDocument.CleanTitle(mod.DisplayTitle.Replace("·", "-")) : mod.Title;
		Mutate(note.Length == 0 ? $"Note removed: {mod.DisplayTitle}" : $"Note saved: {mod.DisplayTitle}", () =>
		{
			doc.SetTitle(mod, title, note);
			SelectAfter(mod, title);
			return true;
		});
	}

	void NewCategory()
	{
		string place = LastOnes() is { Length: > 0 } ones ? $"above {ones}, which stays last," : "at the end of settings.txt";
		string v = InputDialog.Ask(this, "CATEGORY", "NEW CATEGORY", $"Added {place} as a  #-----NAME-----  header.", "NAME", "");
		if (v == null) return;
		string name = SettingsDocument.CleanTitle(v).Trim('-').Trim();
		if (name.Length == 0) return;
		if (doc.FindCategory(name) != null) { MessageBox.Show(this, "A category with that name already exists.", "NEW CATEGORY", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
		Mutate($"Category added: {name}", () => { doc.AddCategory(name); ui.Expanded.Add(name); ui.Selected = "C" + name; tree.SelectedNode = null; return true; });
	}

	// ---- menus -----------------------------------------------------------------------------------------

	ContextMenuStrip NewMenu()
	{
		var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), Font = Skin.Mono(8.5f), ShowImageMargin = false, BackColor = Skin.Panel };
		// after every Opening handler has set its texts; items tagged "data" (category names) are left alone
		m.Opened += (_, _) => Skin.ApplyLabels(m.Items);
		return m;
	}

	ContextMenuStrip BuildModMenu()
	{
		var m = NewMenu();
		var toggle = new ToolStripMenuItem("ENABLE");
		var lockItem = new ToolStripMenuItem("LOCK (ALWAYS ON)   CTRL+L");
		var rename = new ToolStripMenuItem("RENAME ...        F2");
		var note = new ToolStripMenuItem("ADD A NOTE ...    CTRL+N");
		var clearNote = new ToolStripMenuItem("REMOVE NOTE");
		var move = new ToolStripMenuItem("MOVE TO CATEGORY");
		var files = new ToolStripMenuItem("SHOW FILES");
		var copy = new ToolStripMenuItem("COPY TITLE");
		var export = new ToolStripMenuItem("EXPORT AS ZIP (TO SHARE) ...");
		var remove = new ToolStripMenuItem("REMOVE FROM settings.txt ...") { ForeColor = Skin.Alert };
		((ToolStripDropDownMenu)move.DropDown).ShowImageMargin = false;
		move.DropDown.Renderer = m.Renderer;

		toggle.Click += (_, _) => { if (SelectedMod is { } x) ToggleMod(x); };
		lockItem.Click += (_, _) => ToggleLock(SelectedMod);
		rename.Click += (_, _) => RenameSelected();
		note.Click += (_, _) => EditNoteSelected();
		clearNote.Click += (_, _) =>
		{
			if (SelectedMod is not { } x || x.Note.Length == 0) return;
			Mutate($"Note removed: {x.DisplayTitle}", () => { doc.SetTitle(x, x.Title, ""); SelectAfter(x, x.Title); return true; });
		};
		files.Click += (_, _) => { if (SelectedMod is { } x) RevealFiles(x); };
		copy.Click += (_, _) => { if (SelectedMod is { } x) Clipboard.SetText(x.DisplayTitle); };
		remove.Click += (_, _) => { if (SelectedMod is { } x) RemoveMod(x); };
		export.Click += (_, _) => { if (SelectedMod is { } x) ExportMod(x); };

		m.Items.AddRange(new ToolStripItem[] { toggle, lockItem, new ToolStripSeparator(), rename, note, clearNote, new ToolStripSeparator(), move, files, copy, export, new ToolStripSeparator(), remove });
		m.Opening += (_, _) =>
		{
			var x = SelectedMod;
			if (x == null) return;
			toggle.Visible = !x.IsNote;
			toggle.Text = x.State == ModState.Off ? "▶  ENABLE" : "■  DISABLE";
			toggle.Enabled = !x.Locked;
			lockItem.Visible = !x.IsNote;
			lockItem.Text = x.Locked ? "UNLOCK                 CTRL+L" : "LOCK (ALWAYS ON)   CTRL+L";
			remove.Enabled = !x.Locked;
			note.Text = x.Note.Length > 0 ? "EDIT NOTE ...     CTRL+N" : "ADD A NOTE ...    CTRL+N";
			clearNote.Visible = x.Note.Length > 0;
			files.Visible = !x.IsNote;
			export.Visible = !x.IsNote;
			move.DropDownItems.Clear();
			foreach (var c in doc.Categories.Where(c => c.Key != x.Category.Key))
			{
				string key = c.Key;
				var it = new ToolStripMenuItem(c.DisplayName) { Tag = "data" };
				it.Click += (_, _) => MoveMod(x, key);
				move.DropDownItems.Add(it);
			}
		};
		return m;
	}

	ContextMenuStrip BuildCategoryMenu()
	{
		var m = NewMenu();
		var on = new ToolStripMenuItem("▶  ENABLE ALL MODS");
		var off = new ToolStripMenuItem("■  DISABLE ALL MODS");
		var rename = new ToolStripMenuItem("RENAME CATEGORY ...   F2");
		var add = new ToolStripMenuItem("NEW CATEGORY ...");
		on.Click += (_, _) => { if (tree.SelectedNode?.Tag is ModCategory c) SetCategory(c, true); };
		off.Click += (_, _) => { if (tree.SelectedNode?.Tag is ModCategory c) SetCategory(c, false); };
		rename.Click += (_, _) => RenameSelected();
		add.Click += (_, _) => NewCategory();
		m.Items.AddRange(new ToolStripItem[] { on, off, new ToolStripSeparator(), rename, add });
		m.Opening += (_, _) => rename.Enabled = tree.SelectedNode?.Tag is ModCategory { Implicit: false };
		return m;
	}

	void OnTreeRightClick(TreeNode node)
	{
		var at = tree.PointToClient(Cursor.Position);
		if (node.Tag is ModEntry) modMenu.Show(tree, at);
		else catMenu.Show(tree, at);
	}

	void ShowMoveMenu(ModEntry mod, Control anchor)
	{
		var m = NewMenu();
		foreach (var c in doc.Categories.Where(c => c.Key != mod.Category.Key))
		{
			string key = c.Key;
			var it = new ToolStripMenuItem(c.DisplayName) { Tag = "data" };
			it.Click += (_, _) => MoveMod(mod, key);
			m.Items.Add(it);
		}
		m.Show(anchor, new Point(0, anchor.Height));
	}

	void MoveMod(ModEntry mod, string categoryKey)
	{
		var cat = doc.FindCategory(categoryKey);
		if (cat != null) MoveModTo(mod, cat, int.MaxValue);
	}

	void RemoveMod(ModEntry mod)
	{
		if (mod.Locked) { TellLocked(mod, "remove it"); return; }
		if (MessageBox.Show(this,
			    $"Remove \"{mod.DisplayTitle}\" from settings.txt?\n\n{mod.End - mod.Start} line(s) will be deleted from settings.txt. Files in files\\ are NOT touched, and a backup of settings.txt is kept (footer: SETTINGS BACKUPS).\n\nTo just turn it off, disable it instead.",
			    Skin.Caption("REMOVE MOD"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
			return;
		if ((mod = StillThere(mod)) == null) return;
		string title = mod.DisplayTitle;
		Mutate($"Removed from settings.txt: {title}", () => { doc.RemoveMod(mod); return true; });
	}

	void RevealFiles(ModEntry mod)
	{
		var first = mod.Directives.FirstOrDefault(d => d.File.Length > 0 && !d.FileMissing);
		if (first == null) { Skin.Open(AppPaths.FilesPath); return; }
		Skin.Reveal(Path.Combine(AppPaths.FilesPath, first.File.Replace('/', '\\')));
	}

	// ---- export -----------------------------------------------------------------------------------------

	bool exporting;

	// One mod -> a zip anyone can drop on their mod manager: settings.txt with only this mod's lines, plus
	// its files at the paths those lines use. Explorer opens on the zip when it's done.
	async void ExportMod(ModEntry mod)
	{
		if (mod.IsNote || exporting) return;
		var plan = ModExport.Plan(doc, mod);
		string caption = Skin.Caption("EXPORT MOD");
		if (plan.DirectiveCount == 0)
		{
			MessageBox.Show(this, $"Nothing to export for \"{plan.Title}\": none of its files were found in the files folder.\n\n" +
				string.Join("\n", plan.LeftOut.Take(8)), caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
			return;
		}
		if (plan.LeftOut.Count > 0 && MessageBox.Show(this,
			    $"{plan.LeftOut.Count} line(s) of \"{plan.Title}\" can't be exported and will be left out of the zip:\n\n" +
			    string.Join("\n", plan.LeftOut.Take(10)) + (plan.LeftOut.Count > 10 ? $"\n... and {plan.LeftOut.Count - 10} more" : "") +
			    $"\n\nExport the other {plan.DirectiveCount} line(s) anyway?",
			    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
			return;

		string startDir = ui.LastExportFolder;
		if (string.IsNullOrEmpty(startDir) || !Directory.Exists(startDir)) startDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
		string zipPath;
		using (var dlg = new SaveFileDialog
		{
			Title = "Export \"" + plan.Title + "\" as a zip",
			Filter = "Zip file (*.zip)|*.zip",
			DefaultExt = "zip",
			AddExtension = true,
			OverwritePrompt = true,
			InitialDirectory = startDir,
			FileName = ModExport.SafeFileName(plan.Title) + ".zip",
		})
		{
			if (dlg.ShowDialog(this) != DialogResult.OK) return;
			zipPath = dlg.FileName;
		}
		if (!zipPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zipPath += ".zip";
		// a zip inside files\ would sit among the mod files the File Changer reads
		string filesDir = Path.GetFullPath(AppPaths.FilesPath).TrimEnd('\\') + "\\";
		if (Path.GetFullPath(zipPath).StartsWith(filesDir, StringComparison.OrdinalIgnoreCase))
		{
			MessageBox.Show(this, "Please save the zip somewhere outside the files folder, for example on your Desktop.", caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}
		ui.LastExportFolder = Path.GetDirectoryName(zipPath);
		ui.Save();

		exporting = true;
		var oldCursor = Cursor;
		Cursor = Cursors.WaitCursor;
		logger.Log($"Exporting \"{plan.Title}\" ({plan.Files.Count} file(s)) ...");
		try
		{
			await System.Threading.Tasks.Task.Run(() => ModExport.Write(plan, zipPath));
			long size = new FileInfo(zipPath).Length;
			logger.Log($"Exported \"{plan.Title}\": {plan.DirectiveCount} line(s), {plan.Files.Count} file(s), {size / 1048576.0:0.0} MB -> {zipPath}");
			if (plan.LeftOut.Count > 0) logger.Log($"Export: {plan.LeftOut.Count} line(s) left out (file missing).", LogLevel.Warning);
			Skin.Reveal(zipPath);
		}
		catch (Exception ex)
		{
			logger.Log("Export failed: " + ex.Message, LogLevel.Error);
			MessageBox.Show(this, "The zip could not be created:\n\n" + ex.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
		finally
		{
			Cursor = oldCursor;
			exporting = false;
		}
	}

	// ---- import -----------------------------------------------------------------------------------------

	void ImportFromDialog()
	{
		using var dlg = new OpenFileDialog
		{
			Title = "Import mods: a settings.txt snippet, a .zip, or replacement files (you can also drop folders on the window)",
			Multiselect = true,
			Filter = "Mods (*.txt;*.zip;*.dds;*.gr2;*.fxspec;*.node;*.wem;*.mat;*.prt;*.bnk;*.acb;*.stb)|*.txt;*.zip;*.dds;*.gr2;*.fxspec;*.node;*.wem;*.mat;*.prt;*.bnk;*.acb;*.stb|All files|*.*",
		};
		if (dlg.ShowDialog(this) == DialogResult.OK) Import(dlg.FileNames);
	}

	void ImportFolderFromDialog()
	{
		using var dlg = new FolderBrowserDialog { Description = "Import a mod folder (ideally with its own settings.txt)", UseDescriptionForTitle = true };
		if (dlg.ShowDialog(this) == DialogResult.OK) Import(new[] { dlg.SelectedPath });
	}

	bool importing;

	void Import(string[] paths)
	{
		if (isBusy) { logger.Warning("Patching in progress - drop the mods again once it has finished."); return; }
		// a drop can still arrive while an import dialog is open (WM_DROPFILES reaches the main window)
		if (importing) { logger.Warning("Finish the import that is open first, then drop the next mods."); return; }
		importing = true;
		ShowPage(Page.Library);   // that is where they show up
		try { ImportCore(paths); }
		finally { importing = false; }
	}

	void ImportCore(string[] paths)
	{
		var problems = new List<string>();
		var packages = ModPackage.FromDrop(paths, problems);
		foreach (var p in problems) logger.Warning("Import: " + p);
		if (packages.Count == 0)
		{
			if (problems.Count > 0) MessageBox.Show(this, string.Join("\n", problems), Skin.Caption("IMPORT"), MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		int n = 0;
		foreach (var pkg in packages)
		{
			n++;
			try
			{
				ReloadDocument(false, null);
				string defaultCat = SelectedCategory?.Key is string k && !SelectedCategory.Implicit ? k : ui.LastImportCategory;
				using var dlg = new ImportDialog(pkg, doc, defaultCat, n, packages.Count);
				if (dlg.ShowDialog(this) != DialogResult.OK) { logger.Log("Import skipped: " + pkg.Name); continue; }
				DoImport(pkg, dlg);
			}
			catch (Exception ex)
			{
				logger.Error("Import " + pkg.Name + " failed: " + ex.Message);
				MessageBox.Show(this, "Import of " + pkg.Name + " failed.\n\n" + ex.Message, Skin.Caption("IMPORT"), MessageBoxButtons.OK, MessageBoxIcon.Error);
			}
			finally { pkg.Cleanup(); }
		}
	}

	void DoImport(ModPackage pkg, ImportDialog dlg)
	{
		string catName = SettingsDocument.CleanTitle(dlg.CategoryName).Trim('-').Trim();
		var cat = doc.Categories.FirstOrDefault(c => string.Equals(c.DisplayName, catName, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Name, catName, StringComparison.OrdinalIgnoreCase));

		// files first: if copying fails nothing has been written to settings.txt yet
		var groups = pkg.CopyFiles(dlg.AddEnabled, logger);
		if (groups.Count == 0) { logger.Warning("Import " + pkg.Name + ": nothing to add."); return; }
		doc.ScanFilesFolder();

		string catKey = cat?.Key ?? catName;
		var result = Mutate($"Imported \"{pkg.Name}\" into {cat?.DisplayName ?? catName}: {groups.Sum(g => g.Lines.Count)} line(s) in {groups.Count} mod(s)", () =>
		{
			if (cat == null) doc.AddCategory(catName);
			if (doc.FindCategory(catKey) == null) throw new InvalidOperationException("category not found after adding it");
			string Note(string title) => dlg.TitleEditable ? dlg.ModNote : pkg.Notes.TryGetValue(title, out var note) ? note : "";
			var last = doc.AddMods(catKey, groups.Select(g => (g.Title, Note(g.Title), g.Lines)).ToList());
			if (!ui.Expanded.Contains(catKey)) ui.Expanded.Add(catKey);
			tree.SelectedNode = null;
			ui.Selected = "M" + last.Key;
			return true;
		});
		if (result != EditResult.Saved) return;
		ui.LastImportCategory = catKey;
		if (dlg.KeepProjectCopy) pkg.KeepProjectCopy(logger);
	}

	// ---- drag & drop anywhere on the window -----------------------------------------------------------

	// An elevated window cannot be an OLE drop target for Explorer (different integrity level), so
	// elevated builds take the old WM_DROPFILES route instead, let through the message filter.
	void SetUpDrop()
	{
		if (ShotMode) return;
		dropOverlay.Detail = "folders with a settings.txt  ·  .zip  ·  settings snippets (.txt)  ·  loose .dds .gr2 .fxspec .node .wem ...\n\nnothing is copied or written until you confirm";
		if (elevated) return;
		void Hook(Control c)
		{
			c.AllowDrop = true;
			c.DragEnter += OnDragEnterAny;
			foreach (Control child in c.Controls) Hook(child);
			c.ControlAdded += (_, e) => Hook(e.Control);
		}
		Hook(this);
		dropOverlay.DragOver += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
		dropOverlay.DragLeave += (_, _) => dropOverlay.Visible = false;
		dropOverlay.DragDrop += (_, e) =>
		{
			dropOverlay.Visible = false;
			if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
				BeginInvoke(new Action(() => Import(paths)));   // let Explorer's drag loop finish first
		};
	}

	void OnDragEnterAny(object sender, DragEventArgs e)
	{
		if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true) { e.Effect = DragDropEffects.None; return; }
		e.Effect = DragDropEffects.Copy;
		if (!dropOverlay.Visible)
		{
			dropOverlay.Visible = true;
			dropOverlay.BringToFront();
		}
	}

	protected override void OnHandleCreated(EventArgs e)
	{
		base.OnHandleCreated(e);
		if (!elevated) return;
		const uint MSGFLT_ALLOW = 1;
		ChangeWindowMessageFilterEx(Handle, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
		ChangeWindowMessageFilterEx(Handle, 0x004A, MSGFLT_ALLOW, IntPtr.Zero);   // WM_COPYDATA
		ChangeWindowMessageFilterEx(Handle, 0x0049, MSGFLT_ALLOW, IntPtr.Zero);   // WM_COPYGLOBALDATA
		DragAcceptFiles(Handle, true);
	}

	// WinForms rewrites the extended style from CreateParams whenever it updates styles (maximise,
	// opacity, taskbar ...), which silently dropped the WS_EX_ACCEPTFILES that DragAcceptFiles set.
	// Declaring it here keeps it through every update and handle re-creation.
	protected override CreateParams CreateParams
	{
		get
		{
			var cp = base.CreateParams;
			if (elevated) cp.ExStyle |= 0x00000010;   // WS_EX_ACCEPTFILES
			TestStyle(cp);
			return cp;
		}
	}

	const int WM_DROPFILES = 0x0233;

	protected override void WndProc(ref Message m)
	{
		if (m.Msg == WM_DROPFILES)
		{
			IntPtr drop = m.WParam;
			var paths = new List<string>();
			try
			{
				uint count = DragQueryFile(drop, 0xFFFFFFFF, null, 0);
				for (uint i = 0; i < count; i++)
				{
					uint len = DragQueryFile(drop, i, null, 0);
					var sb = new System.Text.StringBuilder((int)len + 1);
					DragQueryFile(drop, i, sb, len + 1);
					paths.Add(sb.ToString());
				}
			}
			finally { DragFinish(drop); }
			if (paths.Count > 0) BeginInvoke(new Action(() => Import(paths.ToArray())));
			return;
		}
		base.WndProc(ref m);
	}

	[DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr changeInfo);
	[DllImport("shell32.dll")] static extern void DragAcceptFiles(IntPtr hwnd, bool accept);
	[DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFile(IntPtr hDrop, uint iFile, System.Text.StringBuilder lpszFile, uint cch);
	[DllImport("shell32.dll")] static extern void DragFinish(IntPtr hDrop);

	// ---- misc --------------------------------------------------------------------------------------------

	void UpdateReadouts()
	{
		string patch = isBusy ? "WORKING" : hasPatched ? "PATCHED" : "READY";
		header.Readouts = new[]
		{
			("LAUNCHER", launcherRunning ? "RUNNING" : "NOT RUNNING", launcherRunning ? Skin.On : Skin.Dim),
			("GAME", gameRunning ? "RUNNING" : "—", gameRunning ? Skin.On : Skin.Dim),
			("PATCH", patch, hasPatched ? Skin.On : isBusy ? Skin.Amber : Skin.Text),
			("AUTO", options.watchLauncher && options.autoPatchWhenReady ? "ON" : "OFF", options.watchLauncher && options.autoPatchWhenReady ? Skin.On : Skin.Dim),
			("MODS ON", doc.AllMods.Count(m => m.State is ModState.On or ModState.Partial) + " / " + doc.AllMods.Count(m => !m.IsNote), Skin.Text),
			("SWAP", swap == null ? "—" : !ui.FastSwap ? "OFF" : swap.State.ForceCheckNext ? "CHECK NEXT" : swap.Describe(), swap?.State.Live == "modded" ? Skin.Amber : swap?.HasCache == true ? Skin.On : Skin.Dim),
			("PROBLEMS", (doc.AllMods.Sum(m => m.Missing + m.Flagged)).ToString(), doc.AllMods.Sum(m => m.Missing + m.Flagged) > 0 ? Skin.Alert : Skin.On),
			("CHANGER", fileChangerOpen ? "OPEN! CLOSE IT" : "closed", fileChangerOpen ? Skin.Alert : Skin.Dim),
		};
		header.Invalidate();

		string readouts = null;
		if (!Skin.Devkit && deckCaption != null)
		{
			// plain themes have no header: the same readouts go on the patch deck's caption line
			int on = doc.AllMods.Count(m => m.State is ModState.On or ModState.Partial), all = doc.AllMods.Count(m => !m.IsNote);
			string swapText = swap == null || !ui.FastSwap ? "fast swap off" : swap.State.ForceCheckNext ? "full launcher check next" : "fast swap " + swap.Describe().ToLowerInvariant();
			readouts = deckCaption.Info = $"Launcher {(launcherRunning ? "running" : "not running")}  ·  game {(gameRunning ? "running" : "not running")}  ·  {swapText}  ·  {on} of {all} mods on"
			                   + (fileChangerOpen ? "  ·  close the File Changer to patch" : "");
			deckCaption.Invalidate();
		}
		UpdateTabs(readouts);
	}

	void ShowAbout()
	{
#if PUBLIC_BUILD
		MessageBox.Show(this,
			$"SWTOR Mod Manager {version.Split('-')[0]}\n\n" +
			"Organise, import and apply SWTOR File Changer mods, mod by mod.\n\n" +
			$"Mod folder:        {AppPaths.FileChangerRoot}\n" +
			$"Mod Manager data:  {AppPaths.DataDir}\n\n" +
			"settings.txt conventions:\n" +
			"  #-----NAME-----        category\n" +
			"  #TITLE : note          mod title, with an optional note\n" +
			"  replace ... / ;replace ...   on / off\n\n" +
			"Every change to settings.txt is checked against the file on disk first, and the first change each session backs it up to the data folder.",
			Skin.Caption("About"), MessageBoxButtons.OK, MessageBoxIcon.Information);
		return;
#endif
#pragma warning disable CS0162
		MessageBox.Show(this,
			$"SWTOR MOD MANAGER  —  build {version}\n\n" +
			"A mod-by-mod front end for the File Changer's settings.txt, running the PM branch patch engine " +
			"(copied from the deployed PM branch source; the File Changer itself is untouched).\n\n" +
			$"File Changer folder:  {AppPaths.FileChangerRoot}\n" +
			$"Mod manager data:     {AppPaths.DataDir}\n\n" +
			"settings.txt conventions:\n" +
			"  #-----NAME-----        category\n" +
			"  #TITLE : note          mod title, with an optional note\n" +
			"  replace ... / ;replace ...   on / off\n\n" +
			"Every write to settings.txt is checked against the file on disk first, and the first write each session backs it up to data\\settings_backups.\n\n" +
			"FOR INTERNAL USE ONLY.  NOT FOR PUBLIC RELEASE.",
			Skin.Caption("ABOUT"), MessageBoxButtons.OK, MessageBoxIcon.Information);
#pragma warning restore CS0162
	}

	protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
	{
		bool done = false;
		PageKeys(keyData, ref done);
		if (done) return true;
		if (keyData == Keys.F5) { RefreshFromDisk(announce: true); return true; }
		if (keyData == (Keys.Control | Keys.Z) && ActiveControl is not TextBoxBase && ActiveControl is not ComboBox)
		{
			Undo();
			return true;
		}
		return base.ProcessCmdKey(ref msg, keyData);
	}

	protected override void OnFormClosing(FormClosingEventArgs e)
	{
		if (isBusy)
		{
			e.Cancel = true;
			MessageBox.Show(this, "The tool is still working on your game files.\n\nClosing now would leave the archives half patched. Please wait for it to finish.",
				"Still working", MessageBoxButtons.OK, MessageBoxIcon.Warning);
			return;
		}
		bool wait = false;
		PagesClosing(e.CloseReason, ref wait);
		if (wait) { e.Cancel = true; return; }
		StopSync();
		ClosePatching();
		ui.Maximized = WindowState == FormWindowState.Maximized;
		var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
		ui.Bounds = new[] { b.X, b.Y, b.Width, b.Height };
		ui.Save();
		base.OnFormClosing(e);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { watcher?.Dispose(); filesWatcher?.Dispose(); filesTimer.Dispose(); searchTimer.Dispose(); }
		base.Dispose(disposing);
	}
}
