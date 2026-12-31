using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FileChanger;

namespace ModManager;

// The window as three tabs that each fill it, or two of them side by side (SPLIT VIEW). [01] MOD LIBRARY with
// SELECTED beside it, [02] ENVIRONMENT (EnvironmentPage), [03] PATCH DECK with the CONSOLE under it.
sealed partial class MainForm
{
	// from left to right. (Page is also what ui_state.json keeps, so its numbers stay as they are)
	static readonly Page[] order = { Page.Library, Page.Environment, Page.Deck };

	TabStrip tabs;
	PageHolder holder;
	PageClicks clicks;
	Panel[] pages;                 // by Page
	Page other = Page.Deck;        // the tab before this one: in split view it is the other half
	(Page?, Page?) inView;         // left and right (or null)
	bool arrangingLibrary = true;  // (until the window is there)
	bool movedByHand;
	EnvironmentPage environment;
	bool rollDue;          // the game has closed, and new skies are wanted after that
	bool closeAfterSkies;  // the window was closed while a sky was being made

	Page CurrentPage => order[tabs.Selected];
	bool InView(Page p) => inView.Item1 == p || inView.Item2 == p;

	void BuildPages(Panel body, Control library, Control selected, Control deck, Control consolePanel)
	{
		Panel NewPage() => new() { BackColor = Skin.Bg };
		bodySplit.Panel1.Controls.Add(library);
		bodySplit.Panel2.Controls.Add(selected);
		var first = NewPage();
		first.Controls.Add(bodySplit);

		var second = NewPage();
		second.Controls.Add(consolePanel);
		second.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(6), BackColor = Skin.Bg });
		second.Controls.Add(deck);
		second.Resize += (_, _) => LayoutDeck(deckButtons);

		environment = new EnvironmentPage { Dock = DockStyle.Fill };
		environment.Log = (text, level) => logger.Log(text, level);
		environment.Blocked = () => isBusy || patchStarting ? "The mod manager is working on the game files. New skies can be made after that." : null;
		environment.InList = PlanetsInList;
		environment.Apply = () => { ShowPage(Page.Deck); _ = OnApplyClicked(); };
		environment.MakingChanged += OnMakingChanged;
		var third = NewPage();
		third.Controls.Add(environment);

		pages = new[] { first, second, third };
		holder = new PageHolder { Dock = DockStyle.Fill };
		holder.Controls.AddRange(pages);   // (the first one is in front)
		holder.Share = ui.SplitShare;
		holder.ShareChanged += v => ui.SplitShare = v;
		tabs = new TabStrip { Dock = DockStyle.Top, Height = S(38), Split = ui.Split,
			Titles = order.Select(p => p switch { Page.Library => "MOD LIBRARY", Page.Deck => "PATCH DECK", _ => "ENVIRONMENT" }).ToArray() };
		tabs.Clicked += i => ShowPage(order[i]);
		tabs.SplitClicked += () => SplitView(!tabs.Split);
		if (Enum.IsDefined((Page)ui.OtherTab)) other = (Page)ui.OtherTab;
		first.Resize += (_, _) => LayoutLibrary();
		bodySplit.SplitterMoving += (_, _) => movedByHand = true;
		bodySplit.SplitterMoved += (_, _) =>
		{
			if (!movedByHand || arrangingLibrary) return;
			movedByHand = false;
			if (bodySplit.Orientation == Orientation.Vertical) ui.LibraryWidth = bodySplit.SplitterDistance;
			else ui.LibraryShare = bodySplit.SplitterDistance / (double)Math.Max(1, bodySplit.Height);
		};
		// in split view, the half that was clicked in last is the one that stays when a third tab is opened
		clicks = new PageClicks(c =>
		{
			if (!tabs.Split) return;
			for (; c != null; c = c.Parent)
				if (Array.IndexOf(pages, c) is >= 0 and int i) { if ((Page)i != CurrentPage && InView((Page)i)) Use((Page)i); return; }
		});
		Application.AddMessageFilter(clicks);
		Disposed += (_, _) => Application.RemoveMessageFilter(clicks);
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
		arrangingLibrary = false;
		LayoutLibrary();
		environment.MirrorApply(applyButton.Text, applyButton.Sub, applyButton.Enabled);
		if (!ShotMode && EnvironmentPage.WantsToRun()) environment.Open();
	}

	// The page into view and in use. In split view the half that was used last stays, and the other one changes
	partial void ShowPage(Page page)
	{
		Use(page);
		(Page?, Page?) now = !tabs.Split ? (page, null)
			: Array.IndexOf(order, page) < Array.IndexOf(order, other) ? (page, other) : (other, page);   // like the tabs, from left to right
		if (now == inView) return;
		var before = inView;
		inView = now;
		holder.Show(pages[(int)now.Item1], now.Item2 is { } right ? pages[(int)right] : null);
		bool Fresh(Page p) => InView(p) && before.Item1 != p && before.Item2 != p;
		if (page == Page.Library && Fresh(page)) tree.Focus();
		if (Fresh(Page.Deck)) console.ScrollToCaret();
		if (Fresh(Page.Environment)) environment.Open();
	}

	void Use(Page page)
	{
		if (inView.Item1 != null && page != CurrentPage) other = CurrentPage;
		if (other == page) other = page == Page.Deck ? Page.Library : Page.Deck;
		tabs.Selected = Array.IndexOf(order, page);
		tabs.Second = tabs.Split ? Array.IndexOf(order, other) : -1;
		(ui.Tab, ui.OtherTab) = ((int)page, (int)other);
	}

	void SplitView(bool on)
	{
		ui.Split = tabs.Split = on;
		ShowPage(CurrentPage);
	}

	// SELECTED beside the mod list, or under it where the page is too narrow for both
	void LayoutLibrary()
	{
		int w = pages[(int)Page.Library].Width, h = pages[(int)Page.Library].Height;
		if (arrangingLibrary || w < S(200) || h < S(200)) return;   // (minimized)
		arrangingLibrary = true;
		try
		{
			bool under = w < S(900);
			if (under != (bodySplit.Orientation == Orientation.Horizontal))
			{
				bodySplit.Panel1MinSize = S(100);   // (first small enough for both ways)
				bodySplit.Orientation = under ? Orientation.Horizontal : Orientation.Vertical;
				bodySplit.FixedPanel = under ? FixedPanel.None : FixedPanel.Panel1;
			}
			bodySplit.SplitterDistance = under
				? Math.Clamp((int)(h * ui.LibraryShare), S(120), Math.Max(S(120), h - S(150)))
				: Math.Clamp(ui.LibraryWidth > 0 ? ui.LibraryWidth : S(560), S(340), Math.Max(S(340), w - S(560)));
			bodySplit.Panel1MinSize = under ? S(120) : S(340);
		}
		finally { arrangingLibrary = false; }
	}

	// A row of buttons that takes a second line when it needs one
	void FitBar(FlowLayoutPanel bar, int oneLine)
	{
		if (bar.Width < S(100)) return;
		int h = Math.Max(oneLine, bar.GetPreferredSize(new Size(bar.Width, 0)).Height);
		if (bar.Height != h) bar.Height = h;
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
			makingSkies != null ? (makingSkies.Replace("MAKING SKIES", "").Trim() is { Length: > 0 } n ? n : "...", Skin.Amber) : environment.Failed ? ("!", Skin.Alert) : default,
			fileChangerOpen ? ("LOCKED", Skin.Alert) : isBusy ? ("WORKING", Skin.Amber) : hasPatched ? ("PATCHED", Skin.On) : default,
		};
		tabs.Invalidate();
	}

	partial void PageKeys(Keys keys, ref bool done)
	{
		if (tabs == null) return;
		int count = order.Length;
		if (keys == (Keys.Control | Keys.Tab)) { ShowPage(order[(tabs.Selected + 1) % count]); done = true; }
		else if (keys == (Keys.Control | Keys.Shift | Keys.Tab)) { ShowPage(order[(tabs.Selected + count - 1) % count]); done = true; }
		else if (keys is (Keys.Control | Keys.D1) or (Keys.Control | Keys.D2) or (Keys.Control | Keys.D3)) { ShowPage(order[(keys & Keys.KeyCode) - Keys.D1]); done = true; }
		else if (keys == (Keys.Control | Keys.D4)) { SplitView(!tabs.Split); done = true; }
		// undo is for the mod list: not where it can't be seen
		else if (keys == (Keys.Control | Keys.Z) && !InView(Page.Library) && ActiveControl is not TextBoxBase) done = true;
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

// The three tabs over the window's content, and the switch for two of them side by side
sealed class TabStrip : MmControl
{
	public string[] Titles = Array.Empty<string>();
	public (string Text, Color Colour)[] Notes = Array.Empty<(string, Color)>();
	public string Info = "";
	public event Action<int> Clicked;
	public event Action SplitClicked;
	int selected, second = -1, hover = -1;
	bool split;
	readonly ToolTip tip = new() { InitialDelay = 400, AutoPopDelay = 15000 };
	readonly Font title = Skin.DisplayFont(12.5f), small = Skin.Mono(7.5f, FontStyle.Bold), infoFont = Skin.Mono(7.5f);

	public int Selected { get => selected; set { if (selected == value) return; selected = value; Invalidate(); } }

	public int Second { get => second; set { if (second == value) return; second = value; Invalidate(); } }   // the other half in split view, or -1
	public bool Split { get => split; set { if (split == value) return; split = value; Invalidate(); } }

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

	Rectangle SplitButton => new(Tab(Titles.Length - 1).Right + S(14), 0, S(46) + Wide(Skin.L("SPLIT VIEW"), small), Height - S(6));

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Bg);
		for (int i = 0; i < Titles.Length; i++)
		{
			var r = Tab(i);
			bool half = i == second, on = i == selected || half, over = i == hover;
			using (var b = new SolidBrush(on ? Skin.Panel : over ? Skin.CardHover : Skin.Card)) g.FillRectangle(b, r);
			using (var p = new Pen(Skin.Border)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
			using (var b = new SolidBrush(half ? Skin.Dim : on ? Skin.Accent : Skin.Border)) g.FillRectangle(b, r.X, r.Y, r.Width, S(3));
			Color c = half ? Skin.Text : on ? Skin.Devkit ? Skin.Accent : Skin.Text : over ? Skin.Text : Skin.Dim;
			int x = r.X + S(14);
			if (NumberWidth > 0) TextRenderer.DrawText(g, $"[0{i + 1}]", small, new Rectangle(x, S(3), NumberWidth, r.Height - S(3)), c, Line);
			x += NumberWidth;
			int w = Wide(Skin.L(Titles[i]), title);
			TextRenderer.DrawText(g, Skin.L(Titles[i]), title, new Rectangle(x, S(3), w + S(4), r.Height - S(3)), c, Line);
			if (Note(i).Length > 0) TextRenderer.DrawText(g, Note(i), small, new Rectangle(x + w + S(12), S(3), r.Right - x - w - S(14), r.Height - S(3)), Notes[i].Colour, Line);
		}
		// the switch: two halves, and its name
		var s = SplitButton;
		Color sc = split ? Skin.Accent : hover == Titles.Length ? Skin.Text : Skin.Dim;
		using (var b = new SolidBrush(split ? Skin.Panel : hover == Titles.Length ? Skin.CardHover : Skin.Card)) g.FillRectangle(b, s);
		using (var p = new Pen(split ? Skin.Accent : Skin.Border)) g.DrawRectangle(p, s.X, s.Y, s.Width - 1, s.Height - 1);
		var icon = new Rectangle(s.X + S(11), s.Y + (s.Height - S(12)) / 2, S(17), S(12));
		using (var p = new Pen(sc)) { g.DrawRectangle(p, icon); g.DrawLine(p, icon.X + icon.Width / 2, icon.Y, icon.X + icon.Width / 2, icon.Bottom); }
		if (split) using (var b = new SolidBrush(sc)) g.FillRectangle(b, icon.X, icon.Y, icon.Width / 2, icon.Height);
		TextRenderer.DrawText(g, Skin.L("SPLIT VIEW"), small, new Rectangle(icon.Right + S(8), s.Y, s.Right - icon.Right - S(8), s.Height), sc, Line);
		int end = s.Right;
		if (Info.Length > 0)
			TextRenderer.DrawText(g, Info, infoFont, new Rectangle(end + S(14), 0, Math.Max(0, Width - end - S(20)), Height - S(6)), Skin.Dim, Line | TextFormatFlags.Right);
	}

	int Under(Point p) => SplitButton.Contains(p) ? Titles.Length : Enumerable.Range(0, Titles.Length).Where(i => Tab(i).Contains(p)).DefaultIfEmpty(-1).First();
	internal Point TestMiddle(int i) { var r = i == Titles.Length ? SplitButton : Tab(i); return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		int now = Under(e.Location);
		if (now == hover) return;
		hover = now;
		Cursor = now >= 0 ? Cursors.Hand : Cursors.Default;
		tip.SetToolTip(this, now < 0 ? "" : now < Titles.Length ? "Ctrl+" + (now + 1)
			: split ? "Back to one tab (Ctrl+4)" : "Two tabs side by side (Ctrl+4).\nA click on the third tab opens it in the half that you aren't using.\nDrag the line between them to change the widths, double-click it for equal halves.");
		Invalidate();
	}
	protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
	protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left || Under(e.Location) is not (>= 0 and int i)) return; if (i == Titles.Length) SplitClicked?.Invoke(); else Clicked?.Invoke(i); }

	protected override void Dispose(bool disposing)
	{
		if (disposing) { title.Dispose(); small.Dispose(); infoFont.Dispose(); tip.Dispose(); }
		base.Dispose(disposing);
	}
}
