using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModManager;

// The top of the right-hand pane: what is selected, its state, its note.
sealed class DetailCard : MmControl
{
	public ModEntry Mod { get; private set; }
	public ModCategory Category { get; private set; }
	public event Action NoteClicked;

	readonly Font titleFont = Skin.DisplayFont(15f);
	readonly Font chipFont = Skin.Mono(7f, FontStyle.Bold);
	readonly Font noteFont = Skin.Mono(8.75f);
	readonly Font metaFont = Skin.Mono(7.75f);
	Rectangle noteRect;
	bool noteHover;

	public DetailCard() { BackColor = Skin.Panel; }

	public void Show(ModEntry mod, ModCategory cat)
	{
		Mod = mod;
		Category = cat ?? mod?.Category;
		Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Panel);
		int x = S(16), y = S(10), w = Width - S(32);
		noteRect = Rectangle.Empty;

		if (Mod == null && Category == null)
		{
			TextRenderer.DrawText(g, Skin.L("SELECT A MOD IN THE LIBRARY"), titleFont, new Rectangle(x, y, w, S(30)), Skin.Faint, Line);
			TextRenderer.DrawText(g, "Click a box to turn a mod on or off.  Right-click to rename, add a note, or move it.  Drop mod folders, zips or files anywhere on this window to import them.",
				metaFont, new Rectangle(x, y + S(36), w, S(40)), Skin.Dim, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
			return;
		}

		// chips row
		int cx = x;
		void Chip(string text, Color c, bool data = false)
		{
			if (!data) text = Skin.L(text);
			int cw = TextRenderer.MeasureText(g, text, chipFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(12);
			var r = new Rectangle(cx, y, cw, S(17));
			using (var p = new Pen(c)) g.DrawRectangle(p, r);
			TextRenderer.DrawText(g, text, chipFont, r, c, Line | TextFormatFlags.HorizontalCenter);
			cx += cw + S(6);
		}

		if (Mod != null)
		{
			Chip(Category.DisplayName, Skin.Amber, data: true);
			switch (Mod.State)
			{
				case ModState.On: Chip("ENABLED", Skin.On); break;
				case ModState.Off: Chip("DISABLED", Skin.Faint); break;
				case ModState.Partial: Chip($"PARTIAL  {Mod.ActiveCount}/{Mod.Directives.Count}", Skin.Amber); break;
				default: Chip("NOTE", Skin.Info); break;
			}
			if (Mod.Locked) Chip("LOCKED  //  ALWAYS ON", Skin.Amber);
			if (Mod.Untitled) Chip("UNTITLED", Skin.Dim);
			if (Mod.Missing > 0) Chip($"{Mod.Missing} MISSING FILE{(Mod.Missing == 1 ? "" : "S")}", Skin.Alert);
			if (Mod.Shadowed > 0) Chip($"{Mod.Shadowed} OVERRIDDEN BY EARLIER LINES", Skin.Warn);

			y += S(24);
			TextRenderer.DrawText(g, Mod.DisplayTitle, titleFont, new Rectangle(x - S(2), y, w, S(30)), Mod.State == ModState.Off ? Skin.Dim : Skin.Text, Line);
			y += S(34);

			// note: click to edit
			noteRect = new Rectangle(x, y, w, S(40));
			bool has = Mod.Note.Length > 0;
			using (var b = new SolidBrush(noteHover ? Skin.CardHover : Skin.Card)) g.FillRectangle(b, noteRect);
			using (var b = new SolidBrush(has ? Skin.Info : Skin.Faint)) g.FillRectangle(b, noteRect.X, noteRect.Y, S(3), noteRect.Height);
			string noteText = has ? "✎  " + Mod.Note : Skin.L("✎  NO NOTE  //  CLICK TO ADD ONE");
			TextRenderer.DrawText(g, noteText, noteFont, Rectangle.Inflate(noteRect, -S(10), -S(4)), has ? Skin.Text : Skin.Faint,
				TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
			y = noteRect.Bottom + S(6);

			string extra = Mod.Extra.Count > 0 ? $"  //  {Mod.Extra.Count} comment line(s)" : "";
			string meta = $"settings.txt lines {Mod.Start + 1}–{Mod.End}  //  {Mod.Directives.Count} replace line(s), {Mod.ActiveCount} on{extra}";
			TextRenderer.DrawText(g, meta, metaFont, new Rectangle(x, y, w, S(16)), Skin.Faint, Line);
		}
		else
		{
			var mods = Category.RealMods.ToList();
			Chip("CATEGORY", Skin.Amber);
			if (Category.StaysLast) Chip("STAYS LAST", Skin.Info);
			Chip($"{mods.Count(m => m.State != ModState.Off)} OF {mods.Count} ON", Skin.On);
			int miss = mods.Sum(m => m.Missing), shadow = mods.Sum(m => m.Shadowed);
			if (miss > 0) Chip($"{miss} MISSING FILES", Skin.Alert);
			if (shadow > 0) Chip($"{shadow} OVERRIDDEN LINES", Skin.Warn);
			y += S(24);
			TextRenderer.DrawText(g, Category.DisplayName, titleFont, new Rectangle(x - S(2), y, w, S(30)), Skin.Devkit ? Skin.Amber : Skin.Text, Line);
			y += S(36);
			string meta = Category.Implicit
				? "Lines above the first category header in settings.txt."
				: $"Header on settings.txt line {Category.HeaderIndex + 1}  //  {Category.Mods.Count(m => m.IsNote)} note(s)  //  {mods.Sum(m => m.Directives.Count)} replace line(s)";
			TextRenderer.DrawText(g, meta, metaFont, new Rectangle(x, y, w, S(16)), Skin.Dim, Line);
			y += S(22);
			if (Category.StaysLast)
			{
				TextRenderer.DrawText(g, "Every other category comes before this one, also a new one, so the mods there win.", metaFont, new Rectangle(x, y, w, S(16)), Skin.Dim, Line);
				y += S(22);
			}
			TextRenderer.DrawText(g, "Below: the replace lines of every mod in this category that has a problem.", metaFont, new Rectangle(x, y, w, S(16)), Skin.Faint, Line);
		}
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		bool h = noteRect.Contains(e.Location);
		if (h != noteHover) { noteHover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(noteRect); }
		base.OnMouseMove(e);
	}

	protected override void OnMouseLeave(EventArgs e)
	{
		if (noteHover) { noteHover = false; Cursor = Cursors.Default; Invalidate(noteRect); }
		base.OnMouseLeave(e);
	}

	protected override void OnMouseClick(MouseEventArgs e)
	{
		if (e.Button == MouseButtons.Left && noteRect.Contains(e.Location)) NoteClicked?.Invoke();
		base.OnMouseClick(e);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { titleFont.Dispose(); chipFont.Dispose(); noteFont.Dispose(); metaFont.Dispose(); }
		base.Dispose(disposing);
	}
}

// "853 mods applied (...)" in green, ", 8 errors - see lines ..." in red
sealed class SummaryLine : MmControl
{
	readonly List<(string Text, Color Color)> runs = new();
	readonly Font font = Skin.Mono(8f, FontStyle.Bold);

	public SummaryLine() { BackColor = Skin.Panel; }

	public void Clear() { runs.Clear(); Invalidate(); }
	public void Add(string text, Color color) { runs.Add((text, color)); Invalidate(); }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Parent?.BackColor ?? Skin.Panel);
		int x = 0;
		foreach (var (text, color) in runs)
		{
			int w = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding).Width;
			TextRenderer.DrawText(g, text, font, new Rectangle(x, 0, Math.Max(0, Width - x), Height), color, Line);
			x += w;
			if (x >= Width) break;
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) font.Dispose();
		base.Dispose(disposing);
	}
}
