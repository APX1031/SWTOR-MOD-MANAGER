using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FileChanger;

namespace ModManager;

// The window as three tabs that each fill it. [01] MOD LIBRARY with SELECTED beside it, [02] PATCH DECK
// with the CONSOLE under it, [03] ENVIRONMENT (EnvironmentPage).
sealed partial class MainForm
{
	TabStrip tabs;
	Panel[] pages;
	EnvironmentPage environment;
	bool rollDue;          // the game has closed, and new skies are wanted after that
	bool closeAfterSkies;  // the window was closed while a sky was being made

	Page CurrentPage => (Page)tabs.Selected;

	void BuildPages(Panel body, Control library, Control selected, Control deck, Control consolePanel)
	{
		Panel NewPage() => new() { Dock = DockStyle.Fill, BackColor = Skin.Bg };
		bodySplit.Panel1.Controls.Add(library);
		bodySplit.Panel2.Controls.Add(selected);
		var first = NewPage();
		first.Controls.Add(bodySplit);

		var second = NewPage();
		second.Controls.Add(consolePanel);
		second.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(6), BackColor = Skin.Bg });
		second.Controls.Add(deck);

		environment = new EnvironmentPage { Dock = DockStyle.Fill };
		environment.Log = (text, level) => logger.Log(text, level);
		environment.Blocked = () => isBusy || patchStarting ? "The mod manager is working on the game files. New skies can be made after that." : null;
		environment.InList = PlanetsInList;
		environment.Apply = () => { ShowPage(Page.Deck); _ = OnApplyClicked(); };
		environment.MakingChanged += OnMakingChanged;
		var third = NewPage();
		third.Controls.Add(environment);

		pages = new[] { first, second, third };
		var holder = new Panel { Dock = DockStyle.Fill, BackColor = Skin.Bg };
		holder.Controls.AddRange(pages);   // (the first one is in front)
		tabs = new TabStrip { Dock = DockStyle.Top, Height = S(38), Titles = new[] { "MOD LIBRARY", "PATCH DECK", "ENVIRONMENT" } };
		tabs.Clicked += i => ShowPage((Page)i);
		body.Controls.Add(holder);
		body.Controls.Add(tabs);
		applyButton.Invalidated += (_, _) => environment.MirrorApply(applyButton.Text, applyButton.Sub, applyButton.Enabled);
		applyButton.EnabledChanged += (_, _) => environment.UpdateButtons();
	}

	// All three are visible until here, so that every control has its window: the console only writes with one
	partial void PagesShown()
	{
		// (the game folder is chosen on the patch deck, so a new user has to see that first)
		ShowPage(!IsGameFolder(installFolder) ? Page.Deck : Enum.IsDefined((Page)ui.Tab) ? (Page)ui.Tab : Page.Library);
		environment.MirrorApply(applyButton.Text, applyButton.Sub, applyButton.Enabled);
		if (!ShotMode && EnvironmentPage.WantsToRun()) environment.Open();
	}

	partial void ShowPage(Page page)
	{
		int now = (int)page;
		tabs.Selected = now;
		if (pages[now].Visible && pages.Count(p => p.Visible) == 1) return;
		pages[now].Visible = true;
		pages[now].BringToFront();
		for (int i = 0; i < pages.Length; i++) if (i != now) pages[i].Visible = false;
		ui.Tab = now;
		if (page == Page.Library) tree.Focus();
		else if (page == Page.Deck) console.ScrollToCaret();
		else environment.Open();
	}

	partial void UpdateTabs(string readouts)
	{
		if (tabs == null) return;
		if (readouts != null)   // (the plain themes have no header, so they go where they are always in view)
		{
			deckCaption.Info = "";
			tabs.Info = readouts;
		}
		tabs.Notes = new[]
		{
			syncNeeds != null && syncStop == null ? ("SYNC !", Skin.Warn) : default,
			fileChangerOpen ? ("LOCKED", Skin.Alert) : isBusy ? ("WORKING", Skin.Amber) : hasPatched ? ("PATCHED", Skin.On) : default,
			makingSkies != null ? (makingSkies.Replace("MAKING SKIES", "").Trim() is { Length: > 0 } n ? n : "...", Skin.Amber) : environment.Failed ? ("!", Skin.Alert) : default,
		};
		tabs.Invalidate();
	}

	partial void PageKeys(Keys keys, ref bool done)
	{
		if (tabs == null) return;
		int count = pages.Length;
		if (keys == (Keys.Control | Keys.Tab)) { ShowPage((Page)((tabs.Selected + 1) % count)); done = true; }
		else if (keys == (Keys.Control | Keys.Shift | Keys.Tab)) { ShowPage((Page)((tabs.Selected + count - 1) % count)); done = true; }
		else if (keys is (Keys.Control | Keys.D1) or (Keys.Control | Keys.D2) or (Keys.Control | Keys.D3)) { ShowPage((Page)((keys & Keys.KeyCode) - Keys.D1)); done = true; }
		// undo is for the mod list: not where it can't be seen
		else if (keys == (Keys.Control | Keys.Z) && CurrentPage != Page.Library && ActiveControl is not TextBoxBase) done = true;
	}

	// ---- skies and patches take turns ------------------------------------------------------------------------

	void OnMakingChanged()
	{
		bool turn = (makingSkies == null) != (environment.Making == null);
		makingSkies = environment.Making;
		UpdateChangeButtonState();
		if (turn) UpdateReadouts(); else UpdateTabs(null);
		if (makingSkies == null && closeAfterSkies) BeginInvoke(new Action(Close));
	}

	partial void LookAtEnvironment(bool gameClosedNow)
	{
		if (gameClosedNow && environment.State?.RngOnExit == true) rollDue = true;
		if (!rollDue || makingSkies != null || isBusy || patchStarting) return;
		if (gameRunning || environment.State?.RngOnExit != true) { rollDue = false; return; }
		if (environment.Make("rng", "SWTOR has closed")) rollDue = false;
	}

	// The planets that settings.txt has lines for, and whether any of them is on
	Dictionary<string, bool> PlanetsInList()
	{
		const string packs = "_Projects/DayNightWeather/Packs/";
		var found = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		foreach (var l in doc.Lines)
		{
			if (!l.IsDirective) continue;
			string file = l.File.Replace('\\', '/');
			if (!file.StartsWith(packs, StringComparison.OrdinalIgnoreCase)) continue;
			int end = file.IndexOf('/', packs.Length);
			if (end < 0) continue;
			string planet = file[packs.Length..end];
			found[planet] = found.GetValueOrDefault(planet) || l.Active;
		}
		return found;
	}

	// ---- closing ---------------------------------------------------------------------------------------------

	partial void PagesClosing(CloseReason why, ref bool wait)
	{
		if (makingSkies != null && !closeAfterSkies && why == CloseReason.UserClosing)
		{
			// half a sky must not stay behind. The second click closes at once: the generator still finishes that planet
			closeAfterSkies = wait = true;
			environment.StopMaking();
			ShowPage(Page.Environment);
			logger.Log("ENVIRONMENT: the planet that is being made is finished first, then the window closes.");
			return;
		}
		environment.Stop();
	}
}

// The three tabs over the window's content
sealed class TabStrip : MmControl
{
	public string[] Titles = Array.Empty<string>();
	public (string Text, Color Colour)[] Notes = Array.Empty<(string, Color)>();
	public string Info = "";
	public event Action<int> Clicked;
	int selected, hover = -1;
	readonly Font title = Skin.DisplayFont(12.5f), small = Skin.Mono(7.5f, FontStyle.Bold), infoFont = Skin.Mono(7.5f);

	public int Selected { get => selected; set { if (selected == value) return; selected = value; Invalidate(); } }

	public TabStrip() { BackColor = Skin.Bg; AccessibleRole = AccessibleRole.PageTabList; }

	static int Wide(string s, Font f) => TextRenderer.MeasureText(s, f, Size.Empty, TextFormatFlags.NoPadding).Width;
	int NumberWidth => Skin.Devkit ? S(34) : 0;
	string Note(int i) => i < Notes.Length && Notes[i].Text != null ? Skin.L(Notes[i].Text) : "";

	// the note's room is always kept for a short one, so that the tabs don't jump when it comes and goes
	Rectangle Tab(int n)
	{
		int x = 0;
		for (int i = 0; ; i++)
		{
			int w = S(16) + NumberWidth + Wide(Skin.L(Titles[i]), title) + S(12) + Math.Max(S(58), Wide(Note(i), small)) + S(8);
			if (i == n) return new Rectangle(x, 0, w, Height - S(6));
			x += w + S(4);
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Bg);
		int end = 0;
		for (int i = 0; i < Titles.Length; i++)
		{
			var r = Tab(i);
			bool on = i == selected, over = i == hover;
			using (var b = new SolidBrush(on ? Skin.Panel : over ? Skin.CardHover : Skin.Card)) g.FillRectangle(b, r);
			using (var p = new Pen(Skin.Border)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
			using (var b = new SolidBrush(on ? Skin.Accent : Skin.Border)) g.FillRectangle(b, r.X, r.Y, r.Width, S(3));
			Color c = on ? Skin.Devkit ? Skin.Accent : Skin.Text : over ? Skin.Text : Skin.Dim;
			int x = r.X + S(14);
			if (NumberWidth > 0) TextRenderer.DrawText(g, $"[0{i + 1}]", small, new Rectangle(x, S(3), NumberWidth, r.Height - S(3)), c, Line);
			x += NumberWidth;
			int w = Wide(Skin.L(Titles[i]), title);
			TextRenderer.DrawText(g, Skin.L(Titles[i]), title, new Rectangle(x, S(3), w + S(4), r.Height - S(3)), c, Line);
			if (Note(i).Length > 0) TextRenderer.DrawText(g, Note(i), small, new Rectangle(x + w + S(12), S(3), r.Right - x - w - S(14), r.Height - S(3)), Notes[i].Colour, Line);
			end = r.Right;
		}
		if (Info.Length > 0)
			TextRenderer.DrawText(g, Info, infoFont, new Rectangle(end + S(14), 0, Math.Max(0, Width - end - S(20)), Height - S(6)), Skin.Dim, Line | TextFormatFlags.Right);
	}

	int Under(Point p) => Enumerable.Range(0, Titles.Length).Where(i => Tab(i).Contains(p)).DefaultIfEmpty(-1).First();
	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		int now = Under(e.Location);
		if (now == hover) return;
		hover = now;
		Cursor = now >= 0 ? Cursors.Hand : Cursors.Default;
		Invalidate();
	}
	protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
	protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && Under(e.Location) is >= 0 and int i) Clicked?.Invoke(i); }

	protected override void Dispose(bool disposing)
	{
		if (disposing) { title.Dispose(); small.Dispose(); infoFont.Dispose(); }
		base.Dispose(disposing);
	}
}
