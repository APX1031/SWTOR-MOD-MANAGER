using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Windows.Forms;
using FileChanger;

namespace ModManager;

// The ENVIRONMENT tab: time of day and weather per planet, for the Day/Night & Weather mod in
// files\_Projects\DayNightWeather. The same settings and the same files as that mod's own panel (panel.py), so the two
// always show the same. The skies are made by the mod's own generator, see EnvironmentBridge.
sealed class EnvironmentPage : Panel
{
	// from the main window
	public Func<string> Blocked;                        // why no sky can be made right now, or null
	public Func<Dictionary<string, bool>> InList;       // the planets that have lines in the mod list, and whether any of them is on
	public Action Apply;
	public Action<string, LogLevel> Log;
	public event Action MakingChanged;

	// "MAKING SKIES  3 / 37" while the generator writes, else null
	public string Making { get; private set; }
	public SkyState State { get; private set; }
	public bool Failed { get; private set; }

	readonly EnvironmentBridge bridge;
	readonly SectionCaption caption;
	readonly Panel top, message;
	readonly BigButton rng, generate, reset, apply;
	readonly ProgressStrip progress;
	readonly Label told, messageTitle, messageText;
	readonly ComboBox mode;
	readonly Slider speed, brightness, colour;
	readonly Toggle auto, onExit, fortress;
	readonly Label allLabel;
	readonly Button allSlots, allWeathers, auroraDefault, panelWindow, retry, stop;
	readonly PlanetHeader head;
	readonly PlanetList list;
	bool filling, dueRefused, saying;
	string asked;                                       // the scripts that the question on the page is about (EnvironmentBridge.Scripts)
	readonly ToolTip modeTip = new() { AutoPopDelay = 20000 };
	DateTime began;
	readonly System.Windows.Forms.Timer clock = new() { Interval = 500 };
	int made, total;
	string making;

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public EnvironmentPage()
	{
		BackColor = Skin.Panel;
		DoubleBuffered = true;
		bridge = new EnvironmentBridge(this, OnBridge);
		caption = new SectionCaption { Dock = DockStyle.Top, Height = S(30), Title = "ENVIRONMENT", Accent = Skin.Info };

		top = new Panel { Dock = DockStyle.Top, Height = S(166), BackColor = Skin.Panel };
		rng = new BigButton { Text = "RNG", Sub = "ROLL NEW SKIES", Accent = Skin.Amber };
		rng.Click += (_, _) => Make("rng");
		generate = new BigButton { Text = "GENERATE", Accent = Skin.Info };
		generate.Click += (_, _) => Make("generate");
		reset = new BigButton { Text = "RESET", Sub = "ALL TO AUTO", Accent = Skin.Dim };
		reset.Click += (_, _) => Make("reset");
		apply = new BigButton { Text = "APPLY MODS", Accent = Skin.On };
		apply.Click += (_, _) => { if (apply.Enabled) Apply?.Invoke(); };
		progress = new ProgressStrip();
		told = new Label { AutoSize = false, AutoEllipsis = true, ForeColor = Skin.Dim, Font = Skin.Mono(8.25f), UseMnemonic = false };
		stop = Small("STOP", Skin.Warn, () => { bridge.Send(new() { ["cmd"] = "stop" }); stop.Enabled = false; });
		stop.Visible = false;

		mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
		Skin.StyleInput(mode);
		mode.SelectedIndexChanged += (_, _) => { if (mode.SelectedIndex >= 0) Option("mode", State?.Modes[mode.SelectedIndex].Key); };
		speed = new Slider { Text = "SPEED", Minimum = 1, Maximum = 24, Step = 1, Shown = v => "×" + v.ToString("0") };
		speed.Changed += v => Option("speed", (int)v);
		auto = new Toggle { Text = "AUTO-GENERATE" };
		auto.CheckedChanged += (_, _) => Option("auto_generate", auto.Checked);
		onExit = new Toggle { Text = "RNG WHEN SWTOR CLOSES" };
		onExit.CheckedChanged += (_, _) => Option("rng_on_exit", onExit.Checked);
		fortress = new Toggle { Text = "STAR FORTRESS IN THE SKY" };
		fortress.CheckedChanged += (_, _) => Option("star_fortress", fortress.Checked);

		allLabel = new Label { AutoSize = true, Text = Skin.L("ALL UNLOCKED PLANETS:"), ForeColor = Skin.Dim, Font = Skin.Mono(7.75f, FontStyle.Bold) };
		allSlots = Small("TIME OF DAY ▾", Skin.Amber, () => Choose(allSlots, State?.AllSlots, null, false, v => All("slot", v)));
		allWeathers = Small("WEATHER ▾", Skin.Amber, () => Choose(allWeathers, State?.AllWeathers, null, false, v => All("weather", v)));
		brightness = new Slider { Text = "AURORA BRIGHTNESS", Minimum = 0.3, Maximum = 2.5, Step = 0.05, Shown = v => v.ToString("0.00") };
		brightness.Changed += v => Option("brightness", v);
		colour = new Slider { Text = "COLOUR", Minimum = 0, Maximum = 2, Step = 0.05, Shown = v => v.ToString("0.00") };
		colour.Changed += v => Option("saturation", v);
		auroraDefault = Small("DEFAULT", Skin.Dim, () => { Option("brightness", 1.0); Option("saturation", 1.0); });
		panelWindow = Small("OPEN THE MOD'S OWN PANEL", Skin.Dim, OpenPanelWindow);
		top.Controls.AddRange(new Control[] { rng, generate, reset, progress, told, stop, apply, mode, speed, auto, onExit, fortress, allLabel, allSlots, allWeathers, brightness, colour, auroraDefault, panelWindow });
		Resize += (_, _) => LayoutTop();   // (not top.Resize: a height that is set in the middle of this page's layout is left out)
		top.VisibleChanged += (_, _) => { if (top.Visible) LayoutTop(); };   // on a hidden tab SPEED and STOP count as hidden

		head = new PlanetHeader { Dock = DockStyle.Top, Height = S(24) };
		list = new PlanetList { Dock = DockStyle.Fill };
		list.Resize += (_, _) => { head.Right = list.ClientSize.Width; head.Invalidate(); list.Invalidate(); };   // (a narrow list has fewer columns)
		list.Clicked += OnCell;

		message = new Panel { Dock = DockStyle.Fill, BackColor = Skin.Panel };
		messageTitle = new Label { AutoSize = false, Font = Skin.DisplayFont(15f), ForeColor = Skin.Info, UseMnemonic = false };
		messageText = new Label { AutoSize = false, Font = Skin.Mono(9.5f), ForeColor = Skin.Text, UseMnemonic = false };
		retry = Small("TRY AGAIN", Skin.On, () => { if (asked != null) EnvironmentBridge.Allow(asked); Open(); });
		message.Controls.AddRange(new Control[] { messageTitle, messageText, retry });
		message.Resize += (_, _) => LayoutMessage();

		Controls.Add(list);
		Controls.Add(head);
		Controls.Add(top);
		Controls.Add(message);
		Controls.Add(caption);
		clock.Tick += (_, _) => ShowProgress();
		Say("STARTING", "Loading the planets ...", false);
	}

	Button Small(string text, Color accent, Action click)
	{
		var b = new Button { Text = Skin.L(text), Font = Skin.Mono(7.75f, FontStyle.Bold), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(4), 0, S(4), 0) };
		Skin.StyleButton(b, accent);
		b.Click += (_, _) => click();
		return b;
	}

	void LayoutTop()
	{
		int pad = S(12), w = top.Width;
		if (w < S(1040)) { LayoutTopNarrow(pad, w); return; }
		if (top.Height != S(166)) top.Height = S(166);
		rng.SetBounds(pad, S(10), S(140), S(66));
		generate.SetBounds(rng.Right + S(8), S(10), S(190), S(66));
		reset.SetBounds(generate.Right + S(8), S(10), S(130), S(66));
		apply.SetBounds(w - pad - S(230), S(10), S(230), S(66));
		int x = reset.Right + S(14), room = Math.Max(S(120), apply.Left - S(14) - x);
		progress.SetBounds(x, S(10), room - (stop.Visible ? stop.Width + S(6) : 0), S(26));
		stop.Location = new Point(x + room - stop.Width, S(10));
		told.SetBounds(x, S(40), room, S(36));

		int y = S(90);
		mode.SetBounds(pad, y, S(240), mode.Height);
		x = mode.Right + S(14);
		if (speed.Visible) { speed.SetBounds(x, y - S(1), S(170), S(26)); x = speed.Right + S(14); }
		foreach (var t in new[] { auto, onExit, fortress })
		{
			t.Size = t.GetPreferredSize(Size.Empty);
			t.Location = new Point(x, y + S(1));
			x = t.Right + S(16);
		}
		y = S(128);
		allLabel.Location = new Point(pad, y + S(6));
		allSlots.Location = new Point(allLabel.Right + S(6), y);
		allWeathers.Location = new Point(allSlots.Right + S(6), y);
		brightness.SetBounds(allWeathers.Right + S(22), y, S(230), S(26));
		colour.SetBounds(brightness.Right + S(10), y, S(170), S(26));
		auroraDefault.Location = new Point(colour.Right + S(6), y);
		panelWindow.Location = new Point(w - pad - panelWindow.Width, y);
	}

	// Half of the window (split view): the big buttons share one line, the rest takes as many as it needs
	void LayoutTopNarrow(int pad, int w)
	{
		int x = pad, y = S(10), end = w - pad, room = end - pad - S(8) * 3;
		foreach (var (b, part) in new[] { (rng, 140), (generate, 190), (reset, 130), (apply, 230) })
		{
			int wide = b == apply ? end - x : room * part / 690;
			b.SetBounds(x, y, wide, S(66));
			x += wide + S(8);
		}
		progress.SetBounds(pad, S(84), end - pad - (stop.Visible ? stop.Width + S(6) : 0), S(26));
		stop.Location = new Point(end - stop.Width, S(84));
		told.SetBounds(pad, S(114), end - pad, S(18));

		(x, y) = (pad, S(138));
		void Next(Control c, int width, int height, int down, int gap)
		{
			if (x > pad && x + width > end) { x = pad; y += S(32); }
			c.SetBounds(x, y + down, width, height);
			x += width + gap;
		}
		// (a little less for the list of modes, if everything fits on one line then)
		int others = new[] { auto, onExit, fortress }.Sum(t => t.GetPreferredSize(Size.Empty).Width + S(16)) - S(16) + (speed.Visible ? S(184) : 0);
		int left = end - pad - S(14) - others;
		Next(mode, Math.Min(left >= S(170) ? Math.Min(left, S(240)) : S(240), end - pad), mode.Height, 0, S(14));
		if (speed.Visible) Next(speed, S(170), S(26), -S(1), S(14));
		foreach (var t in new[] { auto, onExit, fortress })
		{
			var size = t.GetPreferredSize(Size.Empty);
			Next(t, size.Width, size.Height, S(1), S(16));
		}
		(x, y) = (pad, y + S(34));
		Next(allLabel, allLabel.Width, allLabel.Height, S(6), S(6));
		Next(allSlots, allSlots.Width, allSlots.Height, 0, S(6));
		Next(allWeathers, allWeathers.Width, allWeathers.Height, 0, S(22));
		Next(brightness, S(230), S(26), 0, S(10));
		Next(colour, S(170), S(26), 0, S(6));
		Next(auroraDefault, auroraDefault.Width, auroraDefault.Height, 0, S(14));
		Next(panelWindow, panelWindow.Width, panelWindow.Height, 0, 0);
		int tall = y + S(38);
		if (top.Height != tall) top.Height = tall;
	}

	void LayoutMessage()
	{
		int x = S(24), w = Math.Min(S(900), Math.Max(S(200), message.Width - x * 2));
		messageTitle.SetBounds(x, S(24), w, S(30));
		messageText.SetBounds(x, S(62), w, TextRenderer.MeasureText(messageText.Text, messageText.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height + S(10));
		retry.Location = new Point(x, messageText.Bottom + S(6));
	}

	// ---- starting ----------------------------------------------------------------------------------------

	public void Open()
	{
		if (bridge.Running) return;
		asked = null;
		if (!EnvironmentBridge.Installed)
		{
#if PUBLIC_BUILD
			Say("THE WEATHER MOD ISN'T INSTALLED",
				"This tab gives the planets a time of day and weather. It does that with the Day/Night & Weather mod, which is a separate mod in beta and doesn't come with the mod manager.\n\n" +
				"If you have it: its installer asks for your File Changer folder. Choose this one:\n" + AppPaths.FileChangerRoot +
				"\n\nSync only brings the finished skies from your other PC, not the mod itself.", true);
#else
			Say("THE DAY/NIGHT & WEATHER MOD ISN'T ON THIS PC",
				"This tab runs its generator, and that belongs here:\n" + EnvironmentBridge.Folder +
				"\n\nSYNC only brings the finished skies of the other PC, not the generator. To make skies here too, copy that folder from the other PC.", true);
#endif
			return;
		}
		if (!EnvironmentBridge.Allowed(out string scripts, out bool changed))
		{
			// (the public build only)
			if (!Visible) Log?.Invoke("ENVIRONMENT: the weather mod's scripts are new or have changed. Open the ENVIRONMENT tab to allow them.", LogLevel.Warning);
			asked = scripts;
			Say(scripts == null ? "THE WEATHER MOD CAN'T BE READ" : "START THE WEATHER MOD?",
				(scripts == null ? "Another program is using its files, or they can't be opened:\n" + EnvironmentBridge.Folder
				: (changed ? "The scripts of the Day/Night & Weather mod have changed since you last allowed them, for example because you installed a newer version." : "This tab runs the scripts of the Day/Night & Weather mod.") +
				" They are in:\n" + EnvironmentBridge.Folder + "\n\nThey aren't part of the mod manager, but they run with the same administrator rights. Only start them if you got the mod from its developer." +
				(changed ? "" : "\n\nIt only asks again if they change.")), true, scripts == null ? "TRY AGAIN" : "START");
			return;
		}
		Say("STARTING", "Loading the planets ...", false);
		bridge.Start();
	}

	// Opens the tab by itself at the start of the program only if it has something to do there
	public static bool WantsToRun()
	{
		try
		{
			if (!EnvironmentBridge.Installed) return false;
			using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(EnvironmentBridge.Folder, "panel_settings.json")));
			return new[] { "auto_generate", "rng_on_exit" }.Any(k => d.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
	}

	public void Stop() { clock.Stop(); bridge.Stop(); }
	public void StopMaking() => bridge.Send(new() { ["cmd"] = "stop" });

	void Say(string title, string text, bool again, string button = "TRY AGAIN")
	{
		retry.Text = Skin.L(button);
		messageTitle.Text = Skin.L(title);
		messageText.Text = text;
		retry.Visible = again;
		top.Visible = head.Visible = list.Visible = false;
		message.Visible = saying = true;
		LayoutMessage();
	}

	protected override void OnVisibleChanged(EventArgs e)
	{
		base.OnVisibleChanged(e);
		if (Visible) LayoutTop();   // (what is shown or not doesn't count while the tab is hidden)
		Watch();
	}

	// nobody looks: then nothing has to be worked out every few seconds
	void Watch() { if (bridge.Ready) bridge.Send(new() { ["cmd"] = "watch", ["value"] = Visible || State?.AutoGenerate == true }); }

	void OnBridge(string what, JsonElement e)
	{
		if (IsDisposed) return;
		switch (what)
		{
			case "state":
				Take(e.Deserialize<SkyState>(EnvironmentBridge.Json));
				break;
			case "ready":
				Log?.Invoke("ENVIRONMENT: the sky generator runs with Python " + e.GetProperty("python").GetString() + "  //  " + e.GetProperty("exe").GetString(), LogLevel.Info);
				Watch();
				break;
			case "log":
				Log?.Invoke("ENVIRONMENT: " + e.GetProperty("text").GetString(), e.GetProperty("level").GetString() switch { "error" => LogLevel.Error, "warning" => LogLevel.Warning, _ => LogLevel.Info });
				break;
			case "due":
				if (Making == null && Blocked?.Invoke() == null) Make("generate", "auto-generate: the skies have changed");
				break;
			case "start":
				(made, total) = (0, e.GetProperty("total").GetInt32());
				int all = e.GetProperty("all").GetInt32();
				if (total > 0) Log?.Invoke($"ENVIRONMENT: making {total} of {all} skies" + (Reason(e) is string r ? $" ({r})" : "") + (total < all ? ", the others haven't changed" : ""), LogLevel.Info);
				SetMaking(total == 0 ? "MAKING SKIES" : $"MAKING SKIES  0 / {total}");
				break;
			case "progress":
				made = e.GetProperty("done").GetInt32();
				making = e.GetProperty("planet").GetString();
				SetMaking($"MAKING SKIES  {made} / {total}");
				break;
			case "done":
				Done(e);
				break;
			case "nopython":
				string lacks = e.GetProperty("missing").GetString();
				Say(lacks == null ? "PYTHON ISN'T INSTALLED" : "A PYTHON PACKAGE IS MISSING",
					(lacks == null ? "The sky generator is written in Python. Install Python 3 from python.org (with \"Add python.exe to PATH\"), then run this in a terminal:"
						: $"The sky generator needs the package {lacks}. Run this in a terminal:") + "\n\n    python -m pip install numpy pillow\n\nThen press TRY AGAIN.", true);
				SetMaking(null);
				break;
			case "fatal":
			case "ended":
				string why = what == "fatal" ? e.GetProperty("text").GetString() : bridge.LastErrors(3);
				Log?.Invoke("ENVIRONMENT: the sky generator has stopped: " + why, LogLevel.Error);
				Say("THE SKY GENERATOR HAS STOPPED", (why.Length > 0 ? why : "It gave no reason.") + "\n\nThe skies that were finished are fine. TRY AGAIN starts it again.", true);
				SetMaking(null);
				break;
		}
	}

	static string Reason(JsonElement e) => e.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;

	// ---- what it shows -----------------------------------------------------------------------------------

	void Take(SkyState s)
	{
		if (s.Seq < bridge.Sent) return;   // from before the last click: the next one has that in it
		bool watch = State?.AutoGenerate != s.AutoGenerate;
		State = s;
		filling = true;
		try
		{
			if (mode.Items.Count != s.Modes.Count) { mode.Items.Clear(); mode.Items.AddRange(s.Modes.Select(m => (object)m.Name.Split(" (")[0]).ToArray()); }
			if (!mode.DroppedDown) mode.SelectedIndex = s.Modes.FindIndex(m => m.Key == s.Mode);
			modeTip.SetToolTip(mode, "What planets on auto show:\n" + string.Join("\n", s.Modes.Select(m => (m.Key == s.Mode ? "✓ " : "    ") + m.Name)));
			speed.Visible = s.Mode == "canon_fast";
			speed.Value = s.Speed;
			auto.Checked = s.AutoGenerate;
			onExit.Checked = s.RngOnExit;
			fortress.Checked = s.StarFortress;
			brightness.Value = s.Brightness;
			colour.Value = s.Saturation;
		}
		finally { filling = false; }
		list.Show(s, InList?.Invoke() ?? new());
		if (saying) { message.Visible = saying = false; top.Visible = head.Visible = list.Visible = true; }
		LayoutTop();
		ShowCaption();
		UpdateButtons();
		if (watch) Watch();
	}

	void ShowCaption()
	{
		var p = State.Planets;
		BigInteger now = 1;
		foreach (var x in p) now *= Math.Max(1, x.Combos);
		caption.Info = $"//  {p.Count} PLANETS  ·  {p.Count(x => x.Locked)} LOCKED  ·  {p.Count(x => !x.On)} OFF  ·  {Short(now)} DIFFERENT GALAXIES"
			+ (State.Mode == "canon_fast" ? $"  ·  A Tatooine DAY = {State.DayHours / Math.Max(1, State.Speed):0.0} HOURS" : "");
		caption.Invalidate();
	}

	static string Short(BigInteger n)
	{
		string s = n.ToString();
		return s.Length <= 9 ? n.ToString("N0") : $"{s[0]}.{s[1]} × 10^{s.Length - 1}";
	}

	// Also called when a patch starts or ends, see the main window
	public void UpdateButtons()
	{
		bool idle = Making == null && Blocked?.Invoke() == null;
		rng.Enabled = generate.Enabled = reset.Enabled = idle;
		int changed = State?.Planets.Count(p => p.Stale) ?? 0;
		bool aurora = State?.AuroraStale == true;
		string sub = Making != null ? "WORKING" : changed == 0 ? aurora ? "AURORA CHANGED" : "NOTHING NEW: MAKES ALL" : changed == 1 ? "1 PLANET CHANGED" : $"{changed} PLANETS CHANGED";
		if (generate.Sub != sub) { generate.Sub = sub; generate.Invalidate(); }
		if (Making == null && !Failed && progress.Value == 0)
		{
			progress.Caption = State == null ? "" : changed == 0 ? aurora ? "AURORA LOOK TO MAKE" : "ALL SKIES ARE MADE" : changed == 1 ? "1 SKY TO MAKE" : changed + " SKIES TO MAKE";
			told.Text = Blocked?.Invoke() ?? (changed == 0 && !aurora ? "APPLY MODS puts them into the game." : "GENERATE makes what has changed. Then APPLY MODS puts it into the game.");
		}
	}

	// the patch deck's button, as it is right now
	public void MirrorApply(string text, string sub, bool enabled)
	{
		if (apply.Text == text && apply.Sub == sub && apply.Enabled == enabled) return;
		(apply.Text, apply.Sub, apply.Enabled) = (text, sub, enabled);
		apply.Invalidate();
	}

	// ---- making skies ------------------------------------------------------------------------------------

	// False: it can't start now
	public bool Make(string what, string reason = null)
	{
		if (!bridge.Ready || Making != null) return false;
		if (!EnvironmentBridge.Allowed(out _, out _))   // the mod's scripts have changed since it started
		{
			bridge.Stop();
			Open();
			return false;
		}
		if (Blocked?.Invoke() is string why)
		{
			if (reason == null) told.Text = why;
			return false;
		}
		(began, made, total, making, Failed) = (DateTime.Now, 0, 1, null, false);
		stop.Enabled = true;
		SetMaking("MAKING SKIES");   // from here on no patch starts, also before the generator answers
		var c = new Dictionary<string, object> { ["cmd"] = "start", ["what"] = what };
		if (reason != null) c["reason"] = reason;
		bridge.Send(c);
		return true;
	}

	void SetMaking(string text)
	{
		if (Making == text) return;
		bool turn = (Making == null) != (text == null);
		Making = text;
		if (turn)
		{
			clock.Enabled = text != null;
			stop.Visible = text != null;
			LayoutTop();
		}
		ShowProgress();
		UpdateButtons();
		MakingChanged?.Invoke();
	}

	void ShowProgress()
	{
		if (Making == null) return;
		progress.CaptionColor = null;
		progress.Maximum = Math.Max(1, total);
		progress.Value = made;
		progress.Caption = $"{Making}  ·  {(DateTime.Now - began):m\\:ss}";
		told.Text = making == null ? "" : NicePlanet(making) + (stop.Enabled ? " ..." : " is finished first, then it stops.");
	}

	void Done(JsonElement e)
	{
		if (e.TryGetProperty("refused", out var refused))
		{
			string why = refused.GetString();
			bool byItself = Reason(e) != null;
			if (!byItself || !dueRefused) Log?.Invoke("ENVIRONMENT: " + why, LogLevel.Warning);   // auto-generate asks every few seconds
			dueRefused = byItself;
			Failed = true;
			(progress.Value, progress.Caption, progress.CaptionColor) = (0, "NOT STARTED", Skin.Warn);
			SetMaking(null);
			told.Text = why;
			return;
		}
		dueRefused = false;
		int count = e.GetProperty("made").GetInt32();
		var failed = e.GetProperty("failed").EnumerateArray().Select(x => NicePlanet(x.GetString())).ToList();
		bool stopped = e.GetProperty("stopped").GetBoolean();
		var took = TimeSpan.FromSeconds(e.GetProperty("seconds").GetDouble());
		string skies = total == 0 ? "AURORA LOOK" : count == 1 ? "1 SKY" : count + " SKIES";   // (total 0: only the file that all planets share)
		Failed = failed.Count > 0;
		progress.Maximum = Math.Max(1, total);
		progress.Value = stopped ? count : progress.Maximum;
		progress.CaptionColor = Failed ? Skin.Alert : null;
		progress.Caption = (Failed ? total == 0 ? skies + " FAILED" : $"{failed.Count} FAILED, {skies} MADE" : stopped ? $"STOPPED, {skies} MADE" : $"{skies} MADE") + $"  ·  {took:m\\:ss}";
		SetMaking(null);
		told.Text = Failed ? "Failed: " + string.Join(", ", failed) + ". The console on the PATCH DECK tab says why. They keep the sky they had."
			: (stopped ? "The rest keep the sky they had. " : "") + "APPLY MODS puts them into the game.";
		if (total == 0 && !e.GetProperty("aurora").GetBoolean())
		{
			// RNG can roll what a planet has already
			progress.Caption = "NOTHING HAS CHANGED";
			told.Text = "Every planet has the sky that it should have.";
			Log?.Invoke("ENVIRONMENT: no sky has changed, so none was made.", LogLevel.Info);
			return;
		}
		if (total == 0) { if (!Failed) Log?.Invoke("ENVIRONMENT: press APPLY MODS to put it into the game.", LogLevel.Info); return; }
		Log?.Invoke($"ENVIRONMENT: {(stopped ? "stopped, " : "")}{count} of {total} skies made in {took:m\\:ss}" + (Failed ? ", failed: " + string.Join(", ", failed) : "") + ". Press APPLY MODS to put them into the game.",
			Failed ? LogLevel.Warning : LogLevel.Info);
	}

	// ---- edits -------------------------------------------------------------------------------------------

	void Edited()
	{
		if (Making != null || Failed) return;
		progress.Value = 0;   // "37 skies made" was about the skies from before
		progress.CaptionColor = null;
	}

	void Option(string name, object value)
	{
		if (filling || State == null || value == null) return;
		Edited();
		bridge.Edit(new() { ["cmd"] = "option", ["name"] = name, ["value"] = value });
	}

	void All(string field, string value)
	{
		Edited();
		bridge.Edit(new() { ["cmd"] = "all", ["field"] = field, ["value"] = value });
	}

	void Set(SkyPlanet p, string field, object value)
	{
		Edited();
		// it shows at once, so that the next click counts from there. The answer has the final word
		if (field == "on") p.On = (bool)value;
		else if (field == "locked") p.Locked = (bool)value;
		else if (field == "status") p.Status = (string)value;
		else if (field == "slot") p.Slot = (string)value is { Length: > 0 } slot ? slot : null;
		else if (field == "weather") p.Weather = (string)value is { Length: > 0 } weather ? weather : null;
		list.Invalidate();
		bridge.Edit(new() { ["cmd"] = "set", ["planet"] = p.Key, ["field"] = field, ["value"] = value });
	}

	void OnCell(SkyPlanet p, PlanetColumn column, Rectangle at)
	{
		switch (column)
		{
			case PlanetColumn.Status: Choose(list, State.Statuses, p.Status, true, v => Set(p, "status", v), at); break;
			case PlanetColumn.On: Set(p, "on", !p.On); break;
			case PlanetColumn.Lock: Set(p, "locked", !p.Locked); break;
			case PlanetColumn.Slot when !p.Locked: Choose(list, p.Slots, p.Slot ?? "", false, v => Set(p, "slot", v), at); break;
			case PlanetColumn.Weather when !p.Locked: Choose(list, p.Weathers, p.Weather ?? "", false, v => Set(p, "weather", v), at); break;
			case PlanetColumn.Odds:
				using (var d = new OddsDialog(NicePlanet(p.Key), p.OddsDefault, p.Odds))
					if (d.ShowDialog(FindForm()) == DialogResult.OK) Set(p, "odds", d.Odds);
				break;
		}
	}

	// A menu with the values, and AUTO at the top unless the value has to be one of them. current: null = nothing is marked
	void Choose(Control below, string[] values, string current, bool oneOf, Action<string> chosen, Rectangle? at = null)
	{
		if (values == null) return;
		var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), Font = Skin.Mono(8.5f), ShowImageMargin = false, BackColor = Skin.Panel };
		void Add(string text, string value, bool marked) => m.Items.Add(new ToolStripMenuItem((marked ? "✓ " : "   ") + text, null, (_, _) => chosen(value)) { Tag = "data" });
		if (!oneOf) { Add("Auto", null, current == ""); m.Items.Add(new ToolStripSeparator()); }
		foreach (string v in values) Add(Nice(v), v, current == v);
		m.Closed += (_, _) => { TestMenu = null; BeginInvoke(new Action(m.Dispose)); };   // (its click still has to get through)
		TestMenu = m;
		var r = at ?? below.ClientRectangle;
		if (!MainForm.ShotModeAll) m.Show(below, new Point(r.X, r.Bottom));   // (a test only presses its items)
	}

	void OpenPanelWindow()
	{
		string exe = Path.Combine(EnvironmentBridge.Folder, "DayNightPanel.exe");
		if (File.Exists(exe)) Skin.Open(exe);
		else Log?.Invoke("ENVIRONMENT: DayNightPanel.exe isn't in " + EnvironmentBridge.Folder, LogLevel.Warning);
	}

	// "nar_shaddaa" -> "Nar Shaddaa" (planets), "early_night" -> "Early night"
	public static string Nice(string key) => key switch
	{
		null => "Auto",
		"oem" => "OEM (as in the game)",
		_ when key.Length > 0 => char.ToUpperInvariant(key[0]) + key[1..].Replace('_', ' '),
		_ => key,
	};

	public static string NicePlanet(string key) => key == "cz198" ? "CZ-198" : string.Join(" ", key.Split('_').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

	// for --envtest
	internal PlanetList TestList => list;
	internal bool Answered => State == null || State.Seq >= bridge.Sent;
	internal Slider TestBrightness => brightness;
	internal string TestMessage => saying ? messageTitle.Text + " | " + messageText.Text : null;
	internal bool Settled => State != null && !saying || retry.Visible;
	internal EnvironmentBridge TestBridge => bridge;
	internal Control TestGenerate => generate;
	internal ContextMenuStrip TestMenu { get; private set; }
	internal string TestSaid => progress.Caption + " | " + told.Text;
	internal void TestEdit(string planet, string field, object value) => Set(State.Planets.First(p => p.Key == planet), field, value);
	internal void TestOption(string name, object value) => Option(name, value);

	protected override void Dispose(bool disposing)
	{
		if (disposing) { clock.Dispose(); modeTip.Dispose(); bridge.Stop(); }
		base.Dispose(disposing);
	}
}

// ---- the planets -----------------------------------------------------------------------------------

enum PlanetColumn { Name, Status, On, Lock, Slot, Weather, Odds, Combos, Now }

static class PlanetColumns
{
	static readonly int[] widths = { 132, 104, 40, 46, 120, 122, 62, 128 }, tight = { 108, 0, 36, 42, 104, 104, 0, 0 };
	public static readonly string[] Titles = { "PLANET", "STATUS", "ON", "LOCK", "TIME OF DAY", "WEATHER", "ODDS", "COMBOS", "SHOWING NOW" };
	const int NowNeeds = 190;

	// The widths for a list this wide (at 100%). In split view the least needed columns give way to the last one
	static int[] For(int wide)
	{
		var now = (int[])widths.Clone();
		foreach (var c in new[] { PlanetColumn.Combos, PlanetColumn.Status, PlanetColumn.Odds })
		{
			if (now.Sum() + NowNeeds + 16 <= wide) return now;
			now[(int)c] = 0;
		}
		return now.Sum() + NowNeeds + 16 <= wide ? now : tight;
	}

	// what is over goes to the last column
	public static Rectangle At(PlanetColumn c, Rectangle row, Func<int, int> s)
	{
		var wide = For(row.Width * 100 / s(100));
		int x = row.X + s(10);
		for (int i = 0; i < (int)c; i++) x += s(wide[i]);
		return new Rectangle(x, row.Y, c == PlanetColumn.Now ? Math.Max(0, row.Right - x - s(6)) : Math.Max(0, s(wide[(int)c]) - s(6)), row.Height);
	}
}

sealed class PlanetHeader : MmControl
{
	public new int Right;   // where the list's rows end (its scroll bar is not under a column)
	readonly Font font = Skin.Mono(7.25f, FontStyle.Bold);
	readonly ToolTip tip = new() { InitialDelay = 300, AutoPopDelay = 20000 };
	int over = -1;
	Rectangle Row => new(0, 0, Right > 0 ? Right : Width, Height);
	static readonly string[] tips =
	{
		"", "Your own note on how far the planet is. It changes nothing in the game.",
		"Off: the planet gets the game's own sky.",
		"Locked: keeps its time of day and weather. RNG, RESET and ALL UNLOCKED PLANETS leave it alone.\nLocking a planet on auto keeps what it shows now.",
		"Auto: from the choice above the list.", "Auto: by chance, with the odds. Only weather that the planet has at that time of day.",
		"How often each weather comes up on auto and with RNG.", "Skies that the planet can show now, and different whole days.",
		"What the settings ask for right now. NOT MADE YET: GENERATE still has to make it.",
	};

	protected override void OnPaint(PaintEventArgs e)
	{
		e.Graphics.Clear(Skin.Bg);
		var row = Row;
		for (int i = 0; i < PlanetColumns.Titles.Length; i++)
			TextRenderer.DrawText(e.Graphics, Skin.L(PlanetColumns.Titles[i]), font, PlanetColumns.At((PlanetColumn)i, row, S), Skin.Dim, Line);
		using var p = new Pen(Skin.Border);
		e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		int now = Array.FindIndex(Enum.GetValues<PlanetColumn>(), c => PlanetColumns.At(c, Row, S).Contains(e.Location));
		if (now == over) return;
		over = now;
		tip.SetToolTip(this, now < 0 ? "" : tips[now]);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { font.Dispose(); tip.Dispose(); }
		base.Dispose(disposing);
	}
}

sealed class PlanetList : ListBox
{
	public event Action<SkyPlanet, PlanetColumn, Rectangle> Clicked;
	readonly Font font = Skin.Mono(8.75f), bold = Skin.Mono(8.75f, FontStyle.Bold), chip = Skin.Mono(6.75f, FontStyle.Bold);
	const TextFormatFlags Line = Skin.Line | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping;   // (it is drawn into a buffer first)
	(int Row, PlanetColumn Column) hover = (-1, 0);
	readonly List<string> drawn = new();       // what each row shows: only the ones that change are painted again
	Dictionary<string, bool> inList = new();
	List<SkyPlanet> rows = new();
	BufferedGraphics buffer;

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public PlanetList()
	{
		DrawMode = DrawMode.OwnerDrawFixed;
		BorderStyle = BorderStyle.None;
		BackColor = Skin.Panel;
		ForeColor = Skin.Text;
		IntegralHeight = false;
		Font = font;
		SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
	}

	protected override void OnHandleCreated(EventArgs e)
	{
		base.OnHandleCreated(e);
		Skin.DarkScrollbars(Handle);
		ItemHeight = S(25);
	}

	public void Show(SkyState s, Dictionary<string, bool> lines)
	{
		inList = lines;
		var now = s.Planets.Select(p => JsonSerializer.Serialize(p, EnvironmentBridge.Json) + (lines.TryGetValue(p.Key, out bool on) ? on : null)).ToList();
		rows = s.Planets;
		if (Items.Count != rows.Count)
		{
			BeginUpdate();
			Items.Clear();
			Items.AddRange(rows.Select(p => (object)p.Key).ToArray());   // (only for typing a letter: it is drawn from rows)
			EndUpdate();
		}
		else
			for (int i = 0; i < now.Count; i++)
				if (now[i] != drawn[i]) Invalidate(GetItemRectangle(i));
		drawn.Clear();
		drawn.AddRange(now);
	}

	static Color StatusColour(string s) => s switch { "completed" => Skin.On, "testing" => Skin.Info, "wip" => Skin.Warn, _ => Skin.Faint };

	protected override void OnDrawItem(DrawItemEventArgs e)
	{
		if (e.Index < 0 || e.Index >= Items.Count || e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return;
		var r = e.Bounds;
		var p = rows[e.Index];
		buffer?.Dispose();
		buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, r);
		var g = buffer.Graphics;
		bool sel = (e.State & DrawItemState.Selected) != 0;
		using (var b = new SolidBrush(sel ? Skin.CardHover : e.Index % 2 == 0 ? Skin.Panel : Skin.P.AltRow)) g.FillRectangle(b, r);
		Rectangle At(PlanetColumn c) => PlanetColumns.At(c, r, S);
		void Text(string t, Font f, Rectangle at, Color c) { if (at.Width > 0) TextRenderer.DrawText(g, t, f, at, c, Line); }
		bool Hover(PlanetColumn c) => hover == (e.Index, c);
		void Box(PlanetColumn c, bool on, Color colour)
		{
			var at = At(c);
			var box = new Rectangle(at.X + S(2), r.Y + (r.Height - S(13)) / 2, S(13), S(13));
			Color line = on ? colour : Hover(c) ? Skin.Dim : Skin.Faint;
			using (var b = new SolidBrush(Skin.Bg)) g.FillRectangle(b, box);
			using (var pen = new Pen(line)) g.DrawRectangle(pen, box.X, box.Y, box.Width - 1, box.Height - 1);
			if (on) using (var b = new SolidBrush(colour)) g.FillRectangle(b, Rectangle.Inflate(box, -S(3), -S(3)));
		}
		void Pick(PlanetColumn c, string t, Color colour, bool can)
		{
			var at = At(c);
			if (can && Hover(c)) using (var pen = new Pen(Skin.Faint)) g.DrawRectangle(pen, at.X - S(4), at.Y + S(2), at.Width - 1, at.Height - S(5));
			Text(t, font, new Rectangle(at.X, at.Y, at.Width - S(16), at.Height), colour);
			if (can) Text("▾", font, new Rectangle(at.Right - S(16), at.Y, S(12), at.Height), Hover(c) ? Skin.Text : Skin.Faint);
		}

		Color main = p.On ? Skin.Text : Skin.Faint;
		Text(EnvironmentPage.NicePlanet(p.Key), bold, At(PlanetColumn.Name), p.On ? Skin.P.CategoryText : Skin.Faint);
		var st = At(PlanetColumn.Status);
		if (st.Width > 0) using (var b = new SolidBrush(StatusColour(p.Status))) g.FillRectangle(b, st.X, r.Y + (r.Height - S(6)) / 2, S(6), S(6));
		if (Hover(PlanetColumn.Status)) using (var pen = new Pen(Skin.Faint)) g.DrawRectangle(pen, st.X - S(4), st.Y + S(2), st.Width - 1, st.Height - S(5));
		Text(p.Status == "wip" ? "WIP" : EnvironmentPage.Nice(p.Status), font, new Rectangle(st.X + S(12), st.Y, st.Width - S(12), st.Height), Skin.Dim);
		Box(PlanetColumn.On, p.On, Skin.On);
		Box(PlanetColumn.Lock, p.Locked, Skin.Amber);
		Color pick = !p.On || p.Locked ? Skin.Faint : Skin.Text;
		Pick(PlanetColumn.Slot, EnvironmentPage.Nice(p.Slot), p.Slot == null && p.On ? Skin.Dim : pick, !p.Locked);
		Pick(PlanetColumn.Weather, p.Weather == "oem" ? "OEM" : EnvironmentPage.Nice(p.Weather), p.Weather == null && p.On ? Skin.Dim : pick, !p.Locked);
		var odds = At(PlanetColumn.Odds);
		Text(Skin.L(p.Odds != null ? "CUSTOM" : "ODDS"), chip, odds, Hover(PlanetColumn.Odds) ? Skin.Text : p.Odds != null ? Skin.Amber : Skin.Dim);
		Text($"{p.Combos} · {p.Days:N0}/day", font, At(PlanetColumn.Combos), Skin.Faint);

		// on the right: what is still to do, or why the game won't show it
		var now = At(PlanetColumn.Now);
		string mark = null;
		Color colour = Skin.Warn;
		if (p.Error.Length > 0) { mark = "CAN'T BE READ"; colour = Skin.Alert; }
		else if (inList.TryGetValue(p.Key, out bool any)) mark = !any ? "OFF IN THE MOD LIBRARY" : p.Stale ? "NOT MADE YET" : null;
		else mark = "NOT IN THE MOD LIBRARY";
		if (mark == "NOT MADE YET") colour = Skin.Info;
		if (mark != null)
		{
			mark = Skin.L(mark);
			int w = TextRenderer.MeasureText(g, mark, chip, Size.Empty, TextFormatFlags.NoPadding).Width;
			w = Math.Min(w + S(4), now.Width);
			Text(mark, chip, new Rectangle(now.Right - w, now.Y, w, now.Height), colour);
			now.Width -= w + S(8);
			if (now.Width < S(50)) now.Width = 0;   // (no room for more than that)
		}
		string shows = p.Error.Length > 0 ? p.Error : p.Now == null ? "The game's own sky"
			: $"{EnvironmentPage.Nice(p.Now[0])} · {(p.Now[1] == "oem" ? "OEM" : EnvironmentPage.Nice(p.Now[1]))}";
		// the sky's clock only where there is room for it
		if (p.Now != null && p.Error.Length == 0 && TextRenderer.MeasureText(g, shows + " · " + p.Clock, font, Size.Empty, TextFormatFlags.NoPadding).Width <= now.Width) shows += " · " + p.Clock;
		Text(shows, font, now, p.Error.Length > 0 ? Skin.Alert : main);
		buffer.Render(e.Graphics);
	}

	(int, PlanetColumn) Under(Point at)
	{
		int i = IndexFromPoint(at);
		if (i < 0 || i >= Items.Count || !GetItemRectangle(i).Contains(at)) return (-1, 0);
		foreach (var c in Enum.GetValues<PlanetColumn>())
			if (PlanetColumns.At(c, GetItemRectangle(i), S).Contains(at)) return (i, c);
		return (i, PlanetColumn.Name);
	}

	void Hover((int Row, PlanetColumn Column) now)
	{
		if (now == hover) return;
		var before = hover;
		hover = now;
		foreach (int i in new[] { before.Row, now.Row }.Distinct())
			if (i >= 0 && i < Items.Count) Invalidate(GetItemRectangle(i));
		bool can = now.Row >= 0 && now.Column is not (PlanetColumn.Name or PlanetColumn.Combos or PlanetColumn.Now)
			&& !(rows[now.Row].Locked && now.Column is (PlanetColumn.Slot or PlanetColumn.Weather));
		Cursor = can ? Cursors.Hand : Cursors.Default;
	}

	protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Hover(Under(e.Location)); }
	protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hover((-1, 0)); }

	protected override void OnMouseDown(MouseEventArgs e)
	{
		base.OnMouseDown(e);
		var (i, c) = Under(e.Location);
		if (i >= 0 && e.Button == MouseButtons.Left) Press(i, c);
	}

	public void Press(int row, PlanetColumn c)
	{
		var at = PlanetColumns.At(c, GetItemRectangle(row), S);
		Clicked?.Invoke(rows[row], c, new Rectangle(at.X - S(4), at.Y, at.Width, at.Height));
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		PlanetColumn? c = e.Modifiers != Keys.None || SelectedIndex < 0 ? null : e.KeyCode switch
		{
			Keys.Space => PlanetColumn.On, Keys.L => PlanetColumn.Lock, Keys.T => PlanetColumn.Slot, Keys.W => PlanetColumn.Weather, Keys.O => PlanetColumn.Odds, _ => null,
		};
		if (c != null) { Press(SelectedIndex, c.Value); e.Handled = e.SuppressKeyPress = true; return; }
		base.OnKeyDown(e);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { font.Dispose(); bold.Dispose(); chip.Dispose(); buffer?.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- a slider ----------------------------------------------------------------------------------------

// Name, track, value. Changed comes when the mouse lets go (or on a wheel or arrow step), not at every point on the way.
sealed class Slider : MmControl
{
	public event Action<double> Changed, Moving;
	public double Minimum, Maximum = 1, Step = 0.05;
	public Func<double, string> Shown = v => v.ToString("0.##");
	double value;
	bool drag;
	readonly Font font = Skin.Mono(7.75f, FontStyle.Bold);

	public double Value
	{
		get => value;
		set { if (!drag && this.value != value) { this.value = value; Invalidate(); } }
	}

	public void Force(double v) { value = v; Invalidate(); }   // also while it is being dragged

	public Slider() { Cursor = Cursors.Hand; SetStyle(ControlStyles.Selectable, true); TabStop = true; }

	internal Rectangle TestTrack => Track;
	Rectangle Track
	{
		get
		{
			int left = Text.Length == 0 ? S(6) : TextRenderer.MeasureText(Skin.L(Text), font, Size.Empty, TextFormatFlags.NoPadding).Width + S(12);
			return new Rectangle(left, Height / 2 - S(2), Math.Max(S(20), Width - left - S(42)), S(4));
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Parent?.BackColor ?? Skin.Panel);
		var t = Track;
		Color c = !Enabled ? Skin.Faint : Focused || drag ? Skin.Text : Skin.Amber;
		TextRenderer.DrawText(g, Skin.L(Text), font, new Rectangle(0, 0, t.X, Height), Skin.Dim, Line);
		int x = t.X + (int)Math.Round((Math.Clamp(value, Minimum, Maximum) - Minimum) / (Maximum - Minimum) * t.Width);
		using (var b = new SolidBrush(Skin.Border)) g.FillRectangle(b, t);
		using (var b = new SolidBrush(c))
		{
			g.FillRectangle(b, t.X, t.Y, x - t.X, t.Height);
			g.FillRectangle(b, x - S(3), Height / 2 - S(7), S(6), S(14));
		}
		TextRenderer.DrawText(g, Shown(value), font, new Rectangle(t.Right + S(8), 0, S(36), Height), Enabled ? Skin.Text : Skin.Faint, Line);
	}

	void MoveTo(double v)
	{
		v = Math.Round(Math.Clamp(Minimum + Math.Round((v - Minimum) / Step) * Step, Minimum, Maximum), 2);
		if (v == value) return;
		value = v;
		Invalidate();
		Moving?.Invoke(v);
	}

	void At(int x) { var t = Track; MoveTo(Minimum + (x - t.X) / (double)t.Width * (Maximum - Minimum)); }

	double from;
	protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); from = value; drag = true; At(e.X); }
	protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) At(e.X); }
	protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); End(); }
	protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) End(); }
	void End() { if (!drag) return; drag = false; Invalidate(); if (value != from) Changed?.Invoke(value); }

	void Nudge(int steps) { double was = value; MoveTo(value + steps * Step); if (value != was) Changed?.Invoke(value); }
	protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (Focused && !drag) Nudge(Math.Sign(e.Delta)); }
	protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
	protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Left or Keys.Right) { Nudge(e.KeyCode == Keys.Left ? -1 : 1); e.Handled = true; } }
	protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
	protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
	protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

	protected override void Dispose(bool disposing)
	{
		if (disposing) font.Dispose();
		base.Dispose(disposing);
	}
}

// ---- weather odds --------------------------------------------------------------------------------------

// The chance of each weather in percent, always 100 together: moving one moves the others in proportion, except the
// ones that are held. (The same rules as in the mod's own panel.)
sealed class OddsDialog : Form
{
	readonly string[] names;
	readonly Slider[] sliders;
	readonly Toggle[] held;
	public Dictionary<string, int> Odds { get; private set; }   // null = back to the default

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public OddsDialog(string planet, Dictionary<string, double> normal, Dictionary<string, double> odds)
	{
		Text = Skin.Caption("WEATHER ODDS");
		AutoScaleMode = AutoScaleMode.Dpi;
		BackColor = Skin.Bg;
		ForeColor = Skin.Text;
		Font = Skin.Mono(9f);
		FormBorderStyle = FormBorderStyle.FixedDialog;
		MinimizeBox = MaximizeBox = ShowInTaskbar = false;
		StartPosition = FormStartPosition.CenterParent;
		names = normal.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
		var start = ToPercent(names.Select(n => odds != null && odds.TryGetValue(n, out double v) ? v : normal[n]).ToArray(), 100);

		int w = S(600), x = S(20), y = S(16);
		Controls.Add(new Panel { BackColor = Skin.Info, Bounds = new Rectangle(0, 0, w, S(3)) });
		Controls.Add(new Label { Text = planet, Tag = "data", Font = Skin.DisplayFont(14f), ForeColor = Skin.Info, Bounds = new Rectangle(x, y, w - x * 2, S(28)), UseMnemonic = false });
		y += S(32);
		Controls.Add(new Label { Text = "How often each weather comes up, in percent. Each time of day only uses the weather that it has.", Tag = "data", ForeColor = Skin.Dim, Bounds = new Rectangle(x, y, w - x * 2, S(38)) });
		y += S(44);
		sliders = new Slider[names.Length];
		held = new Toggle[names.Length];
		for (int i = 0; i < names.Length; i++)
		{
			int n = i;
			Controls.Add(new Label { Text = EnvironmentPage.Nice(names[i]), Tag = "data", Bounds = new Rectangle(x, y, S(170), S(26)), TextAlign = ContentAlignment.MiddleLeft });
			sliders[i] = new Slider { Minimum = 0, Maximum = 100, Step = 1, Shown = v => v.ToString("0") + "%", Bounds = new Rectangle(x + S(170), y, S(220), S(26)), Value = start[i] };
			sliders[i].Moving += _ => Rebalance(n);
			held[i] = new Toggle { Text = "HOLD", Bounds = new Rectangle(x + S(400), y + S(2), S(70), S(22)) };
			Controls.Add(new Label { Text = "default " + normal[names[i]].ToString("0") + "%", Tag = "data", ForeColor = Skin.Faint, Bounds = new Rectangle(x + S(476), y, S(100), S(26)), TextAlign = ContentAlignment.MiddleLeft });
			Controls.Add(sliders[i]);
			Controls.Add(held[i]);
			y += S(30);
		}
		y += S(12);
		int right = w - x;
		void Add(string text, Color accent, Action click)
		{
			var b = new Button { Text = text, Size = new Size(S(120), S(30)) };
			Skin.StyleButton(b, accent);
			b.Location = new Point(right -= b.Width, y);
			right -= S(10);
			b.Click += (_, _) => click();
			Controls.Add(b);
			if (text == "SAVE") AcceptButton = b;
			if (text == "CANCEL") CancelButton = b;
		}
		Add("CANCEL", Skin.Dim, () => DialogResult = DialogResult.Cancel);
		Add("DEFAULT", Skin.Amber, () => { Odds = null; DialogResult = DialogResult.OK; });
		Add("SAVE", Skin.On, () => { Odds = Now(); DialogResult = DialogResult.OK; });
		ClientSize = new Size(w, y + S(48));
		Skin.ApplyLabels(this);
	}

	Dictionary<string, int> Now() => names.Select((n, i) => (n, (int)sliders[i].Value)).ToDictionary(p => p.n, p => p.Item2);

	void Rebalance(int moved)
	{
		var values = Balance(sliders.Select(s => (int)s.Value).ToArray(), held.Select(h => h.Checked).ToArray(), moved);
		for (int i = 0; i < values.Length; i++) sliders[i].Force(values[i]);
	}

	public static int[] Balance(int[] v, bool[] hold, int moved)
	{
		var free = Enumerable.Range(0, v.Length).Where(i => i != moved && !hold[i]).ToArray();
		int room = 100 - Enumerable.Range(0, v.Length).Where(i => i != moved && hold[i]).Sum(i => v[i]);
		var now = (int[])v.Clone();
		now[moved] = free.Length == 0 ? room : Math.Clamp(v[moved], 0, room);   // everything else is held: it takes what is left
		var rest = ToPercent(free.Select(i => (double)v[i]).ToArray(), room - now[moved]);
		for (int i = 0; i < free.Length; i++) now[free[i]] = rest[i];
		return now;
	}

	// Whole numbers in proportion to the weights that add up to the total
	public static int[] ToPercent(double[] weights, int total)
	{
		double sum = weights.Sum(w => Math.Max(0, w));
		var exact = weights.Select(w => sum > 0 ? Math.Max(0, w) / sum * total : (double)total / weights.Length).ToArray();
		var whole = exact.Select(v => (int)v).ToArray();
		foreach (int i in Enumerable.Range(0, whole.Length).OrderByDescending(i => exact[i] - whole[i]).Take(total - whole.Sum())) whole[i]++;
		return whole;
	}

	protected override void OnShown(EventArgs e) { base.OnShown(e); Skin.DarkChrome(Handle); }
}
