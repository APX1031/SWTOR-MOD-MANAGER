using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ModManager;

// SYNC in the window: the button and its menu, the questions, and when it runs by itself. The work is done by ModSync.
//
// Getting and sending run in the background, and mods can be applied meanwhile. Only putting new files into files\ and the list into settings.txt
// blocks the window, for a moment, and never while the launcher or the game is open.
sealed partial class MainForm
{
	sealed class SyncSettings
	{
		public string Id { get; set; }
		public string Machine { get; set; }      // whose id it is: data\ may have been copied to another PC
		public string Folder { get; set; }
		public bool Auto { get; set; } = true;   // once it has been done by hand
		public DateTime? Last { get; set; }
		public string With { get; set; }
	}

	const string SYNC_FOLDER = "SWTOR MOD SYNC";
	const long ASK_ABOVE = 3L << 30;
	static string SyncData => AppPaths.Data("sync");
	static string SyncFile_ => Path.Combine(SyncData, "pc.json");

	SyncSettings sync = new();
	Button syncButton;
	CancellationTokenSource syncStop;
	readonly System.Windows.Forms.Timer syncTimer = new() { Interval = 15000 }, syncShow = new() { Interval = 300 };
	(string What, long Done, long Total) syncProgress;
	string syncNeeds;                                // why it waits for the user (null: it doesn't)
	string syncSaid;                                 // the last thing it said by itself, not to say it again every few minutes
	long syncNext, syncLook;                         // when it looks at everything again, and when at what the other PCs have sent (TickCount64)
	(DateTime Time, long Size) syncedStamp;          // settings.txt at the last sync

	void StartSync()
	{
		if (ShotMode) return;
		try { sync = File.Exists(SyncFile_) ? JsonSerializer.Deserialize<SyncSettings>(File.ReadAllText(SyncFile_)) ?? new() : new(); } catch { sync = new(); }
		string machine = MachineMark();
		if (sync.Id == null || sync.Machine != machine)
		{
			// a copy of another PC's folder would write under its name there, and take its notes for its own
			if (sync.Id != null && Directory.Exists(SyncData))
				try { Directory.Move(SyncData, SyncData + "_other_pc_" + DateTime.Now.ToString("yyyyMMdd_HHmmss")); } catch (Exception ex) { logger.Warning("SYNC: " + ex.Message); }
			sync = new() { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(), Machine = machine };
		}
		syncShow.Tick += (_, _) => ShowSyncProgress();
		syncTimer.Tick += (_, _) => _ = SyncByItselfAsync();
		syncNext = Environment.TickCount64;
		syncTimer.Start();
	}

	static string MachineMark()
	{
		string id = "";
		try { id = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", "") as string ?? ""; } catch { }
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + "|" + Environment.MachineName)))[..16];
	}

	void SaveSync()
	{
		try { Directory.CreateDirectory(SyncData); File.WriteAllText(SyncFile_, JsonSerializer.Serialize(sync, new JsonSerializerOptions { WriteIndented = true })); }
		catch (Exception ex) { logger.Warning("SYNC: its settings could not be saved: " + ex.Message); }
	}

	void StopSync()
	{
		syncTimer.Stop();
		syncShow.Stop();
		syncStop?.Cancel();   // it goes on from there the next time
	}

	ModSync NewSync() => new(AppPaths.FilesPath, SyncData, sync.Folder, sync.Id,
		Environment.MachineName, version.Split('-')[0]) { Tell = (what, done, total) => syncProgress = (what, done, total) };

	// ---- the button ------------------------------------------------------------------------------------

	void ShowSyncMenu()
	{
		var m = NewMenu();
		void Add(string text, Action a, bool on = true) => m.Items.Add(new ToolStripMenuItem(text, null, (_, _) => a()) { Enabled = on });
		if (syncStop == null) Add("SYNC NOW", () => _ = SyncAsync(byItself: false), !isBusy);
		else Add("STOP  (it goes on from there the next time)", () => syncStop?.Cancel());
		var auto = new ToolStripMenuItem((sync.Auto ? "✓ " : "   ") + "SYNC BY ITSELF", null, (_, _) =>
		{
			sync.Auto = !sync.Auto;
			SaveSync();
			logger.Log(sync.Auto ? "SYNC by itself is on: it gets and sends changes while the Mod Manager is open and the game isn't." : "SYNC by itself is off. SYNC NOW still works.");
		}) { Enabled = sync.Folder != null };
		m.Items.Add(auto);
		m.Items.Add(new ToolStripSeparator());
		Add("CHOOSE THE SYNC FOLDER ...", () => ChooseSyncFolder(), syncStop == null);
		Add("OPEN THE SYNC FOLDER", () => Skin.Open(sync.Folder), sync.Folder != null && Directory.Exists(sync.Folder));
		string replaced = Path.Combine(SyncData, "replaced");
		Add("OPEN REPLACED FILES", () => Skin.Open(replaced), Directory.Exists(replaced));
		m.Items.Add(new ToolStripSeparator());
		string state = syncNeeds ?? (sync.Folder == null ? "Not set up yet: press SYNC NOW" : sync.Last == null ? "Not synced yet"
			: $"Last sync {sync.Last:MMM d, h:mm tt}" + (sync.With == null ? ", no other PC yet" : " with " + sync.With));
		m.Items.Add(new ToolStripMenuItem(state) { Enabled = false, Tag = "data" });
		m.Show(syncButton, new System.Drawing.Point(0, syncButton.Height));
	}

	void ShowSyncProgress()
	{
		var (what, done, total) = syncProgress;
		string text = syncStop != null ? total > 0 ? $"SYNC {Math.Clamp(done * 100 / total, 0, 100)}% ▾" : "SYNC ... ▾" : syncNeeds != null ? "SYNC ! ▾" : "SYNC ▾";
		if (syncButton.Text != Skin.L(text)) syncButton.Text = Skin.L(text);
		syncButton.ForeColor = syncNeeds != null && syncStop == null ? Skin.Warn : Skin.On;
	}

	// ---- the folder ------------------------------------------------------------------------------------

	static string FindGoogleDrive()
	{
		foreach (var d in DriveInfo.GetDrives())
			try { if (d.IsReady && d.VolumeLabel == "Google Drive" && Directory.Exists(Path.Combine(d.Name, "My Drive"))) return Path.Combine(d.Name, "My Drive"); } catch { }
		string mirrored = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "My Drive");
		return Directory.Exists(mirrored) ? mirrored : null;
	}

	bool ChooseSyncFolder()
	{
		string google = FindGoogleDrive(), folder = null;
		var choice = google != null
			? SkinDialog.Show(this, "SYNC", "WHERE SHOULD YOUR PCs MEET?", Skin.On,
				$"SYNC keeps the mods on your PCs the same through a folder that all of them can reach. This PC has Google Drive, so that would be:\n\n  {Path.Combine(google, SYNC_FOLDER)}\n\n" +
				"Use the same folder on your other PC. The first time, everything that your mods use is sent there. After that, only what has changed.", null,
				"A folder on your home network or a USB disk works too. It's quicker the first time, but only while both PCs can reach it.",
				new SkinDialog.Choice("USE GOOGLE DRIVE", DialogResult.Yes, Skin.On), new SkinDialog.Choice("ANOTHER FOLDER", DialogResult.No, Skin.Amber), new SkinDialog.Choice("CANCEL", DialogResult.Cancel, Skin.Dim))
			: SkinDialog.Show(this, "SYNC", "WHERE SHOULD YOUR PCs MEET?", Skin.On,
				"SYNC keeps the mods on your PCs the same through a folder that all of them can reach: one that a cloud drive keeps in sync, a shared folder on your home network, or a USB disk.\n\n" +
				"Use the same folder on your other PC. The first time, everything that your mods use is sent there. After that, only what has changed.", null,
				"It makes a folder called " + SYNC_FOLDER + " in the one you choose.",
				new SkinDialog.Choice("CHOOSE A FOLDER", DialogResult.No, Skin.On), new SkinDialog.Choice("CANCEL", DialogResult.Cancel, Skin.Dim));
		if (choice == DialogResult.Yes) folder = google;
		else if (choice == DialogResult.No)
		{
			using var dlg = new FolderBrowserDialog { Description = "A folder that all of your PCs can reach", UseDescriptionForTitle = true };
			if (dlg.ShowDialog(this) != DialogResult.OK) return false;
			folder = dlg.SelectedPath;
		}
		if (folder == null) return false;
		if (!string.Equals(Path.GetFileName(folder.TrimEnd('\\')), SYNC_FOLDER, StringComparison.OrdinalIgnoreCase)) folder = Path.Combine(folder, SYNC_FOLDER);
		if (Inside(folder, AppPaths.FileChangerRoot) || Inside(folder, installFolder))
		{
			MessageBox.Show(this, "That folder is inside the game folder or the mod manager's own folder. Please choose one outside of them.", Skin.Caption("SYNC"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
			return false;
		}
		try { Directory.CreateDirectory(folder); }
		catch (Exception ex)
		{
			MessageBox.Show(this, "That folder can't be used: " + ex.Message, Skin.Caption("SYNC"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
			return false;
		}
		sync.Folder = folder;
		SaveSync();
		logger.Log("SYNC folder: " + folder);
		return true;

		static bool Inside(string path, string of) => !string.IsNullOrEmpty(of) && (Path.GetFullPath(path).TrimEnd('\\') + "\\").StartsWith(Path.GetFullPath(of).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
	}

	// ---- one sync ----------------------------------------------------------------------------------------

	async Task SyncByItselfAsync()
	{
		if (!sync.Auto || sync.Folder == null || sync.Last == null || syncStop != null || isBusy || patchStarting || makingSkies != null || !IsWindowEnabled(Handle)) return;
		var stamp = ReadSettingsStamp();
		bool changed = stamp != syncedStamp && DateTime.UtcNow - stamp.Item1 > TimeSpan.FromSeconds(90);   // (let the user finish first)
		if (Environment.TickCount64 < syncNext)
		{
			if (syncNeeds != null) return;
			if (!changed)
			{
				if (Environment.TickCount64 < syncLook) return;
				syncLook = Environment.TickCount64 + 60000;
				var engine = NewSync();
				try { if ((await Task.Run(engine.News)).Count == 0) return; } catch { return; }
				if (IsDisposed || syncStop != null || isBusy || patchStarting || makingSkies != null) return;
			}
		}
		syncNext = Environment.TickCount64 + 10 * 60000;
		await SyncAsync(byItself: true);
	}

	async Task<bool> GameOrLauncherOpenAsync()
	{
		string folder = installFolder;
		return await Task.Run(() => IsProcessRunning(LAUNCHER_PROCESS, folder) || IsGameRunning(folder));
	}

	async Task SyncAsync(bool byItself)
	{
		if (syncStop != null) return;
		if (!byItself && sync.Folder == null && !ChooseSyncFolder()) return;
		var stopper = syncStop = new CancellationTokenSource();
		var stop = stopper.Token;
		syncProgress = default;
		syncShow.Start();
		try
		{
			string above = Path.GetDirectoryName(sync.Folder);
			if (!await Task.Run(() => Directory.Exists(sync.Folder) || above != null && Directory.Exists(above)))
				throw new SyncWaits($"{sync.Folder} can't be reached right now. " + (sync.Folder.Contains("My Drive") ? "Is Google Drive running?" : "Is it connected?"));
			if (!byItself) logger.Log("SYNC: looking for changes ...");
			for (int attempt = 1; !await SyncOnceAsync(byItself, stop); attempt++)
				if (attempt == 3) throw new SyncWaits("The mod list keeps changing right now.");
			syncNeeds = syncSaid = null;
		}
		catch (Exception ex) when (IsDisposed || Disposing) { _ = ex; }
		catch (OperationCanceledException) { if (!byItself) logger.Log("SYNC stopped. The next one goes on from there."); }
		catch (Exception ex)
		{
			while (ex is AggregateException { InnerException: { } inner }) ex = inner;
			if (ex is OperationCanceledException) logger.Log("SYNC stopped. The next one goes on from there.");
			else
			{
				if (ex is SyncWaits) syncNext = Environment.TickCount64 + 2 * 60000;
				else if (ex is SyncStop) syncNeeds = ex.Message;
				if (!byItself || syncSaid != ex.Message)
				{
					if (ex is SyncStop) logger.Warning("SYNC: " + ex.Message); else logger.Error("SYNC failed: " + ex.Message);
				}
				syncSaid = ex.Message;
			}
		}
		finally
		{
			syncStop = null;
			stopper.Dispose();
			syncShow.Stop();
			if (!IsDisposed && !Disposing) ShowSyncProgress();
		}
	}

	// False: something has changed in the meantime, so it has to start again
	async Task<bool> SyncOnceAsync(bool byItself, CancellationToken stop)
	{
		if (!isBusy && ReloadDocument(false, null) == Reload.Failed) throw new SyncWaits("settings.txt can't be read right now.");
		var engine = NewSync();
		var (raw, state, remembered) = (new List<string>(doc.Raw), Broken.Serialize(), doc.RememberedLines);
		var list = await Task.Run(() => Broken.HomeList(doc.Path, raw, state), stop);
		var plan = await Task.Run(() => engine.Prepare(list, remembered, byItself ? null : q => (SyncAnswer)Invoke(() => AskSync(q)), stop), stop);
		string with = string.Join(", ", plan.Peers.Select(p => p.Name));

		if (plan.Takes.Count > 0 || plan.ListChanges)
		{
			bool told = false;
			while (isBusy || patchStarting || makingSkies != null || guardInFlight || SwapOutPending || !IsWindowEnabled(Handle) || await GameOrLauncherOpenAsync())
			{
				if (!told) logger.Log($"SYNC: new mods from {with} are ready. They go in once the game and the launcher are closed.");
				told = true;
				syncProgress = default;
				await Task.Delay(2000, stop);
			}
			// from here to the end of PutInList nothing else gets a turn, except while the files go in, and then the window is busy
			if (ReloadDocument(false, null) == Reload.Failed) throw new SyncWaits("settings.txt can't be read right now.");
			if (!doc.Raw.SequenceEqual(raw) || Broken.Serialize() != state) return false;
			(int Files, int Kept) put;
			SetBusy(true);
			try { put = await Task.Run(() => engine.Place(plan)); }
			finally { SetBusy(false); }
			var before = ModsNow();
			if (plan.ListChanges && !PutInList(plan, with, byItself)) return false;
			doc.ScanFilesFolder();
			doc.Reparse();
			RebuildTree();
			RefreshIssues(false);
			ReturnFixedBroken(box: false);
			UpdateReadouts();
			TellSynced(with, before, put, plan);
		}
		engine.Done(plan);

		// now the other way
		(raw, state, remembered) = (new List<string>(doc.Raw), Broken.Serialize(), doc.RememberedLines);
		var stamp = settingsStamp;
		list = await Task.Run(() => Broken.HomeList(doc.Path, raw, state), stop);
		var (count, bytes) = await Task.Run(() => engine.ToSend(list, stop), stop);
		if (bytes > ASK_ABOVE)
		{
			if (byItself) throw new SyncAsks($"{Big(bytes)} of mods are waiting to be sent. Press SYNC NOW to send them.");
			if (SkinDialog.Show(this, "SYNC", "SEND YOUR MODS TO THE SYNC FOLDER?", Skin.On,
				    $"Your mods use {count:N0} files that aren't in the sync folder yet: {Big(bytes)}, and usually a bit more than half of that once they are packed.\n\n" +
				    "It runs in the background, and you can stop it any time. The next SYNC goes on from there.", null,
				    ModSync.IsGoogleDrive(sync.Folder) ? "Your Google storage needs room for it. Google Drive keeps the packed files on this PC until they are uploaded, which can take hours. Leave the PC on until it's done." : "",
				    new SkinDialog.Choice("SEND", DialogResult.Yes, Skin.On), new SkinDialog.Choice("NOT NOW", DialogResult.Cancel, Skin.Dim)) != DialogResult.Yes) throw new OperationCanceledException();
		}
		if (count > 0 && !byItself) logger.Log($"SYNC: sending {count:N0} file(s), {Big(bytes)} ...");
		var sent = await Task.Run(() => engine.Send(list, remembered, plan.Overruled, stop), stop);
		if (sent.Files > 0) logger.Log($"SYNC: {sent.Files:N0} file(s) sent, {Big(sent.Bytes)}.");

		syncedStamp = stamp;
		sync.Last = DateTime.Now;
		sync.With = with.Length > 0 ? with : null;
		SaveSync();
		if (!byItself) logger.Log(plan.Peers.Count == 0
			? "SYNC: your mods are in the sync folder. On your other PC, open the Mod Manager, press SYNC and use the same folder." + (ModSync.IsGoogleDrive(sync.Folder) ? " Give Google Drive time to upload them first." : "")
			: $"SYNC: this PC and {with} have the same mods" + (sent.Files > 0 || plan.ListChanges ? $", once {with} has synced too." : "."));
		return true;
	}

	static string Big(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1 << 20 ? $"{bytes >> 20} MB" : $"{Math.Max(1, bytes >> 10)} KB";

	bool PutInList(SyncPlan plan, string with, bool byItself)
	{
		try { doc.BackupNow(); } catch (Exception ex) { throw new SyncStop("settings.txt could not be backed up, so it was not changed: " + ex.Message); }
		return Mutate($"SYNC: the mod list from {with} is in", () =>
		{
			doc.ScanFilesFolder();   // the new files are there already
			var parked = Broken.TakeAllOut();
			doc.ReplaceAll(plan.List);
			doc.RememberedLines = plan.Remembered;
			if (parked.Count > 0) Broken.ParkAgain(doc, parked);   // those that are still broken here
			return true;
		}, box: !byItself) == EditResult.Saved;
	}

	// category and title -> on, off, partly on, and its lines
	Dictionary<string, (ModState State, string Lines)> ModsNow() => ModsOf(doc);

	static Dictionary<string, (ModState State, string Lines)> ModsOf(SettingsDocument of) =>
		of.AllMods.Where(m => !m.IsNote && m.Category.Key != Broken.CategoryName).GroupBy(m => m.DisplayTitle)
			.ToDictionary(g => g.Key, g => (g.First().State, string.Join("\n", g.SelectMany(m => m.Directives).Select(l => l.Raw))));

	static Dictionary<string, (ModState State, string Lines)> ModsOf(List<string> list)
	{
		var trial = new SettingsDocument(AppPaths.SettingsPath) { OnlyTrying = true, WithoutFiles = true };
		trial.ReplaceAll(list);
		return ModsOf(trial);
	}

	void TellSynced(string with, Dictionary<string, (ModState State, string Lines)> before, (int Files, int Kept) put, SyncPlan plan)
	{
		var now = ModsNow();
		void Tell(string what, List<string> mods)
		{
			if (mods.Count > 0) logger.Log($"SYNC: {what}: {string.Join(", ", mods.Take(8))}" + (mods.Count > 8 ? $" and {mods.Count - 8} more" : ""));
		}
		Tell("new", now.Keys.Where(k => !before.ContainsKey(k)).ToList());
		Tell("gone", before.Keys.Where(k => !now.ContainsKey(k)).ToList());
		Tell("changed", now.Where(m => before.TryGetValue(m.Key, out var was) && was != m.Value).Select(m => m.Key).ToList());
		if (put.Files > 0) logger.Log($"SYNC: {put.Files:N0} file(s) from {with} are in.");
		if (put.Kept > 0) logger.Log($"SYNC: {put.Kept:N0} of them were different on this PC too. Its own versions are kept in data\\sync\\replaced (SYNC, OPEN REPLACED FILES).");
		if (plan.Merged) logger.Log("SYNC: both PCs had changed the list, and it has the changes of both now.");
		logger.Log("SYNC: press APPLY MODS to get this into the game.");
	}

	// ---- the questions -----------------------------------------------------------------------------------------

	SyncAnswer AskSync(SyncQuestion q)
	{
		string body, footer;
		List<string> items;
		if (q.First)
		{
			var (mine, theirs) = (ModsOf(q.Mine), ModsOf(q.Theirs));
			static int On(Dictionary<string, (ModState State, string Lines)> m) => m.Values.Count(v => v.State != ModState.Off);
			body = $"This is the first sync with {q.Peer}, and its mod list is different from the one here.\n\n" +
			       $"  This PC:  {mine.Count} mods, {On(mine)} on\n  {q.Peer}:  {theirs.Count} mods, {On(theirs)} on  ({q.Made.ToLocalTime():MMM d, h:mm tt})\n\n" +
			       "Both PCs get the list that you choose, and its version of every file that is different.";
			items = mine.Keys.Where(k => !theirs.ContainsKey(k)).Select(k => "only on this PC:  " + k)
				.Concat(theirs.Keys.Where(k => !mine.ContainsKey(k)).Select(k => $"only on {q.Peer}:  " + k))
				.Concat(mine.Where(m => theirs.TryGetValue(m.Key, out var t) && t != m.Value).Select(m => "different:  " + m.Key)).ToList();
			footer = "The other list is saved in data\\settings_backups. Files that get replaced are kept in data\\sync\\replaced, on the PC that had them. No mod file is deleted.";
		}
		else
		{
			body = $"Since the last sync, this was changed here and on {q.Peer}. Which version should both PCs have?\n\nEverything else that changed on either PC stays.";
			items = q.Clashes;
			footer = "The other list is saved in data\\settings_backups.";
		}
		var answer = SkinDialog.Show(this, "SYNC", q.First ? "WHICH MODS SHOULD BOTH PCs HAVE?" : "CHANGED ON BOTH PCs", Skin.Warn, body, items, footer,
			new SkinDialog.Choice("THIS PC'S", DialogResult.Yes, Skin.On), new SkinDialog.Choice("THE OTHER PC'S", DialogResult.No, Skin.Amber), new SkinDialog.Choice("CANCEL", DialogResult.Cancel, Skin.Dim)) switch
		{
			DialogResult.Yes => SyncAnswer.Mine,
			DialogResult.No => SyncAnswer.Theirs,
			_ => SyncAnswer.Cancel,
		};
		if (answer != SyncAnswer.Cancel)
		{
			string copy = Path.Combine(AppPaths.Data("settings_backups"), $"from {q.Peer} {DateTime.Now:yyyy-MM-dd HHmmss}.txt");   // (this PC's own list is backed up before it is changed)
			Directory.CreateDirectory(Path.GetDirectoryName(copy));
			File.WriteAllText(copy, string.Join("\r\n", q.Theirs) + "\r\n");
		}
		return answer;
	}
}
