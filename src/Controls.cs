using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using FileChanger;

namespace ModManager;

// Base for the owner-drawn controls: double buffered, DPI helper.
abstract class MmControl : Control
{
	protected MmControl()
	{
		SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
		         ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
	}

	protected int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);
	protected const TextFormatFlags Line = Skin.Line;
}

// ---- header ---------------------------------------------------------------------------------

sealed class HeaderBar : MmControl
{
	public string Version { get; set; } = "";
	public (string Label, string Value, Color Color)[] Readouts { get; set; } = Array.Empty<(string, string, Color)>();

	readonly Font logoFont = Skin.DisplayFont(24f);
	readonly Font markFont = Skin.Mono(12f, FontStyle.Bold);
	readonly Font subFont = Skin.Mono(8.25f);
	readonly Font readoutFont = Skin.Mono(7.5f);
	readonly Font readoutBold = Skin.Mono(7.5f, FontStyle.Bold);
	readonly Font stampFont = Skin.Mono(10f, FontStyle.Bold);
	readonly Font stampSmall = Skin.Mono(6.5f, FontStyle.Bold);
	readonly Image logo = Skin.LoadLogo();

	public HeaderBar() { BackColor = Skin.Bg; }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Bg);

		var mark = new Rectangle(S(16), S(12), S(52), S(52));
		using (var b = new SolidBrush(Skin.Amber)) g.FillRectangle(b, mark);
		Skin.HazardStripes(g, new Rectangle(mark.X, mark.Bottom - S(11), mark.Width, S(11)), S(6), 0);
		TextRenderer.DrawText(g, "MM", markFont, new Rectangle(mark.X, mark.Y, mark.Width, mark.Height - S(11)), Skin.Bg,
			TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

		int x = mark.Right + S(14);
		TextRenderer.DrawText(g, "SWTOR MOD MANAGER", logoFont, new Point(x - S(3), S(10)), Skin.Amber, TextFormatFlags.NoPadding);
		string sub = $"PM BRANCH ENGINE  //  BUILD {Version}  //  DEVKIT  //  FOR INTERNAL USE ONLY";
		TextRenderer.DrawText(g, sub, subFont, new Rectangle(x, S(48), S(600), S(16)), Skin.Dim, Line);

		int leftEnd = x + Math.Max(
			TextRenderer.MeasureText(g, "SWTOR MOD MANAGER", logoFont, Size.Empty, TextFormatFlags.NoPadding).Width,
			TextRenderer.MeasureText(g, sub, subFont, Size.Empty, TextFormatFlags.NoPadding).Width) + S(24);

		// readouts, then the stamp at the far right
		int stampW = S(230);
		int rx = Width - stampW - S(40) - S(300);
		if (logo != null)
		{
			int h = S(54), w = logo.Width * h / logo.Height;
			int room = rx - S(20) - leftEnd;
			if (room >= w)
			{
				g.InterpolationMode = InterpolationMode.HighQualityBicubic;
				g.DrawImage(logo, new Rectangle(leftEnd + (room - w) / 2, (Height - h) / 2, w, h));
			}
		}
		for (int i = 0; i < Readouts.Length; i++)
		{
			int col = i / 4, row = i % 4;
			int y = S(9) + row * S(15);
			int cx = rx + col * S(150);
			var (label, value, color) = Readouts[i];
			TextRenderer.DrawText(g, label, readoutFont, new Rectangle(cx, y, S(66), S(14)), Skin.Faint, Line);
			TextRenderer.DrawText(g, value, readoutBold, new Rectangle(cx + S(66), y, S(82), S(14)), color, Line);
		}

		var state = g.Save();
		g.SmoothingMode = SmoothingMode.AntiAlias;
		g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
		var stamp = new RectangleF(-stampW / 2f, -S(22), stampW, S(44));
		g.TranslateTransform(Width - stampW / 2f - S(24), Height / 2f);
		g.RotateTransform(-4f);
		using (var p = new Pen(Skin.Alert, S(2))) g.DrawRectangle(p, stamp.X, stamp.Y, stamp.Width, stamp.Height);
		using (var p = new Pen(Color.FromArgb(140, Skin.Alert), 1))
			g.DrawRectangle(p, stamp.X + S(4), stamp.Y + S(4), stamp.Width - S(8), stamp.Height - S(8));
		using (var b = new SolidBrush(Skin.Alert))
		using (var sf = new StringFormat { Alignment = StringAlignment.Center })
		{
			g.DrawString("NOT FOR PUBLIC RELEASE", stampFont, b, new RectangleF(stamp.X, stamp.Y + S(7), stamp.Width, S(18)), sf);
			g.DrawString("DEVKIT  ·  FOR INTERNAL USE ONLY", stampSmall, b, new RectangleF(stamp.X, stamp.Y + S(25), stamp.Width, S(14)), sf);
		}
		g.Restore(state);

		using (var p = new Pen(Skin.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			logo?.Dispose();
			foreach (var f in new[] { logoFont, markFont, subFont, readoutFont, readoutBold, stampFont, stampSmall }) f.Dispose();
		}
		base.Dispose(disposing);
	}
}

// ---- hazard tape with a crawling notice -------------------------------------------------------

sealed class HazardStrip : MmControl
{
	public string Notice { get; set; } = "MOD MANAGER   ///   DROP MODS ANYWHERE ON THIS WINDOW TO IMPORT   ///   RIGHT-CLICK A MOD TO RENAME OR ADD A NOTE   ///   ";
	float offset;
	readonly Font font = Skin.Mono(8f, FontStyle.Bold);
	readonly System.Windows.Forms.Timer timer = new() { Interval = 33 };
	int noticeWidth;
	string measured;

	public HazardStrip()
	{
		timer.Tick += (_, _) => { offset += DeviceDpi / 96f; Invalidate(); };
		timer.Start();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		int band = S(130);
		var mid = new Rectangle(band, 0, Width - band * 2, Height);
		using (var b = new SolidBrush(Color.FromArgb(8, 8, 8))) g.FillRectangle(b, ClientRectangle);
		if (measured != Notice)
		{
			noticeWidth = Math.Max(1, TextRenderer.MeasureText(g, Notice, font, Size.Empty, TextFormatFlags.NoPadding).Width);
			measured = Notice;
		}
		for (float x = mid.Left - offset % noticeWidth; x < mid.Right; x += noticeWidth)
			TextRenderer.DrawText(g, Notice, font, new Point((int)x, (Height - font.Height) / 2), Skin.Amber, TextFormatFlags.NoPadding);

		Skin.HazardStripes(g, new Rectangle(0, 0, band, Height), S(10), offset);
		Skin.HazardStripes(g, new Rectangle(Width - band, 0, band, Height), S(10), -offset);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { timer.Dispose(); font.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- footer: console line + text commands ----------------------------------------------------

sealed class FooterBar : MmControl
{
	readonly List<(string Text, Action Click)> commands = new();
	readonly List<Rectangle> rects = new();
	readonly Font font = Skin.Mono(8.25f);
	readonly Font cmdFont = Skin.Mono(8f, FontStyle.Bold);
	int hot = -1;
	string line = "";
	Color lineColor = Skin.Dim;

	public FooterBar() { BackColor = Skin.Bg; }

	public void AddCommand(string text, Action click) { commands.Add((text, click)); Invalidate(); }

	public void Log(string text, Color color)
	{
		line = text;
		lineColor = color;
		Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Bg);
		using (var p = new Pen(Skin.Border)) g.DrawLine(p, 0, 0, Width, 0);

		rects.Clear();
		int x = Width - S(12);
		for (int i = commands.Count - 1; i >= 0; i--)
		{
			string t = Skin.Devkit ? "[ " + commands[i].Text + " ]" : Skin.L(commands[i].Text);
			int w = TextRenderer.MeasureText(g, t, cmdFont, Size.Empty, TextFormatFlags.NoPadding).Width;
			x -= w;
			rects.Insert(0, new Rectangle(x, 0, w, Height));
			x -= S(10);
		}
		for (int i = 0; i < commands.Count; i++)
			TextRenderer.DrawText(g, Skin.Devkit ? "[ " + commands[i].Text + " ]" : Skin.L(commands[i].Text), cmdFont, rects[i], i == hot ? Skin.Amber : Skin.Dim, Line);

		int left = S(14);
		TextRenderer.DrawText(g, ">", font, new Rectangle(left, 0, S(12), Height), Skin.Amber, Line);
		TextRenderer.DrawText(g, line, font, new Rectangle(left + S(14), 0, x - left - S(24), Height), lineColor, Line);
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		int h = rects.FindIndex(r => r.Contains(e.Location));
		if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
	}

	protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); }

	protected override void OnMouseClick(MouseEventArgs e)
	{
		int h = rects.FindIndex(r => r.Contains(e.Location));
		if (h >= 0 && e.Button == MouseButtons.Left) commands[h].Click();
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { font.Dispose(); cmdFont.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- section caption: "[01] MOD LIBRARY  ·  205 MODS" -----------------------------------------

sealed class SectionCaption : MmControl
{
	public string Index { get; set; } = "";
	public string Title { get; set; } = "";
	public string Info { get; set; } = "";
	public Color Accent { get; set; } = Skin.Amber;
	readonly Font indexFont = Skin.Mono(7.5f, FontStyle.Bold);
	readonly Font titleFont = Skin.DisplayFont(13f);
	readonly Font infoFont = Skin.Mono(7.5f);

	public SectionCaption() { BackColor = Skin.Panel; }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Panel);
		if (!Skin.Devkit)
		{
			// plain: a quiet heading and its info line, no index or colour bar
			int px = S(12);
			string title = Skin.L(Title), info = Skin.L(Info);
			int ptw = TextRenderer.MeasureText(g, title, titleFont, Size.Empty, TextFormatFlags.NoPadding).Width;
			TextRenderer.DrawText(g, title, titleFont, new Rectangle(px, 0, ptw + S(4), Height), Skin.Text, Line);
			TextRenderer.DrawText(g, info, infoFont, new Rectangle(px + ptw + S(12), 0, Width - px - ptw - S(18), Height), Skin.Dim, Line);
			using (var pp = new Pen(Skin.Border)) g.DrawLine(pp, 0, Height - 1, Width, Height - 1);
			return;
		}
		using (var b = new SolidBrush(Accent)) g.FillRectangle(b, 0, 0, Width, S(3));
		int x = S(12);
		TextRenderer.DrawText(g, Index, indexFont, new Rectangle(x, S(3), S(40), Height - S(3)), Accent, Line);
		if (Index.Length == 0) x -= S(34);   // no number: the title starts where it would be
		int tw = TextRenderer.MeasureText(g, Title, titleFont, Size.Empty, TextFormatFlags.NoPadding).Width;
		TextRenderer.DrawText(g, Title, titleFont, new Rectangle(x + S(34), S(3), tw + S(4), Height - S(3)), Accent, Line);
		TextRenderer.DrawText(g, Info, infoFont, new Rectangle(x + S(44) + tw, S(3), Width - x - S(50) - tw, Height - S(3)), Skin.Dim, Line);
		using (var p = new Pen(Skin.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { indexFont.Dispose(); titleFont.Dispose(); infoFont.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- the mod tree ------------------------------------------------------------------------------

// Categories and mod titles only; the replace lines live in the detail pane. Owner-drawn with
// tri-state checkboxes: a category's box reflects its mods, a mod's box reflects its lines.
sealed class ModTree : TreeView
{
	public event Action<TreeNode> CheckClicked;
	public event Action<TreeNode> NodeRightClicked;
	public enum DropPos { Before, After, Into }
	public event Action<TreeNode, TreeNode, DropPos> NodeDropped;   // dragged, target, where

	// hold the button this long before moving to pick a row up; a quick swipe is ignored
	public const int HoldMs = 350;
	const string DragFormat = "ModManagerTreeNode";
	int pressTick;
	TreeNode dragNode, dropNode, markNode, hoverExpandNode;
	DropPos dropPos, markPos;
	int hoverSince, lastScroll;

	readonly Font catFont = Skin.Mono(8.75f, FontStyle.Bold);
	readonly Font modFont = Skin.Mono(8.75f);
	readonly Font smallFont = Skin.Mono(7f, FontStyle.Bold);
	TreeNode hot;
	const TextFormatFlags Line = Skin.Line;

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public ModTree()
	{
		DrawMode = TreeViewDrawMode.OwnerDrawAll;
		BorderStyle = BorderStyle.None;
		BackColor = Skin.Panel;
		ForeColor = Skin.Text;
		FullRowSelect = true;
		HideSelection = false;
		ShowLines = false;
		ShowPlusMinus = false;
		ShowRootLines = false;
		HotTracking = false;
		Font = modFont;
		ItemHeight = S(24);
		Indent = S(16);
		SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
	}

	// rows are drawn full width, so a horizontal scrollbar is never useful
	protected override CreateParams CreateParams
	{
		get { var cp = base.CreateParams; cp.Style |= 0x8000; return cp; }   // TVS_NOHSCROLL
	}

	protected override void OnHandleCreated(EventArgs e)
	{
		base.OnHandleCreated(e);
		Skin.DarkScrollbars(Handle);
		SendMessage(Handle, 0x1100 + 44, (IntPtr)0x0004, (IntPtr)0x0004);   // TVM_SETEXTENDEDSTYLE: TVS_EX_DOUBLEBUFFER
		ItemHeight = S(24);
	}

	[DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

	Rectangle Chevron(TreeNode n) => new(S(4), n.Bounds.Y, S(16), ItemHeight);
	Rectangle Box(TreeNode n)
	{
		int x = n.Level == 0 ? S(22) : S(34);
		int size = S(12);
		return new Rectangle(x, n.Bounds.Y + (ItemHeight - size) / 2, size, size);
	}

	public static ModState CategoryState(ModCategory c)
	{
		var mods = c.RealMods.ToList();
		if (mods.Count == 0) return ModState.Note;
		if (mods.All(m => m.State == ModState.On)) return ModState.On;
		if (mods.All(m => m.State == ModState.Off)) return ModState.Off;
		return ModState.Partial;
	}

	protected override void OnDrawNode(DrawTreeNodeEventArgs e)
	{
		if (e.Bounds.Height <= 0 || e.Node == null) return;
		var g = e.Graphics;
		var n = e.Node;
		var row = new Rectangle(0, e.Bounds.Y, ClientSize.Width, e.Bounds.Height);
		bool selected = n == SelectedNode;

		Color bg = selected ? Skin.Select : n == hot ? Skin.CardHover : n.Level == 0 ? Skin.Card : Skin.Panel;
		using (var b = new SolidBrush(bg)) g.FillRectangle(b, row);
		if (selected) using (var b = new SolidBrush(Skin.Amber)) g.FillRectangle(b, 0, row.Y, S(3), row.Height);
		if (n.Level == 0) using (var p = new Pen(Skin.Border)) g.DrawLine(p, 0, row.Bottom - 1, row.Right, row.Bottom - 1);

		int right = row.Right - S(8);

		if (n.Tag is ModCategory cat)
		{
			// chevron
			var ch = Chevron(n);
			TextRenderer.DrawText(g, n.IsExpanded ? "▾" : "▸", catFont, ch, Skin.Amber, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
			var st = CategoryState(cat);
			if (st != ModState.Note) DrawBox(g, Box(n), st);

			var mods = cat.RealMods.ToList();
			string count = mods.Count == 0 ? Skin.L("NOTES") : $"{mods.Count(m => m.State != ModState.Off)}/{mods.Count}";
			int cw = TextRenderer.MeasureText(g, count, smallFont, Size.Empty, TextFormatFlags.NoPadding).Width;
			TextRenderer.DrawText(g, count, smallFont, new Rectangle(right - cw, row.Y, cw, row.Height), Skin.Dim, Line);
			right -= cw + S(8);
			int problems = mods.Sum(m => m.Missing + m.Shadowed);
			if (problems > 0)
			{
				TextRenderer.DrawText(g, "▲", smallFont, new Rectangle(right - S(10), row.Y, S(10), row.Height), Skin.Warn, Line);
				right -= S(14);
			}
			int tx = Box(n).Right + S(8);
			TextRenderer.DrawText(g, cat.DisplayName, catFont, new Rectangle(tx, row.Y, right - tx, row.Height),
				cat.Implicit ? Skin.Dim : cat.Name == Broken.CategoryName ? Skin.Alert : Skin.P.CategoryText, Line);
		}
		else if (n.Tag is ModEntry mod)
		{
			var box = Box(n);
			Color text;
			if (mod.IsNote)
			{
				TextRenderer.DrawText(g, "¶", smallFont, box, Skin.Faint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
				text = Skin.Faint;
			}
			else
			{
				DrawBox(g, box, mod.State);
				text = mod.State == ModState.Off ? Skin.Dim : Skin.Text;
				if (mod.Untitled) text = mod.State == ModState.Off ? Skin.Faint : Skin.Devkit ? Color.FromArgb(170, 178, 190) : Skin.Dim;

				string count = $"{mod.ActiveCount}/{mod.Directives.Count}";
				int cw = TextRenderer.MeasureText(g, count, smallFont, Size.Empty, TextFormatFlags.NoPadding).Width;
				TextRenderer.DrawText(g, count, smallFont, new Rectangle(right - cw, row.Y, cw, row.Height), Skin.Faint, Line);
				right -= cw + S(8);
				if (mod.Missing > 0)
				{
					TextRenderer.DrawText(g, "●", smallFont, new Rectangle(right - S(10), row.Y, S(10), row.Height), Skin.Alert, Line);
					right -= S(13);
				}
				if (mod.Shadowed > 0)
				{
					TextRenderer.DrawText(g, "▲", smallFont, new Rectangle(right - S(10), row.Y, S(10), row.Height), Skin.Warn, Line);
					right -= S(13);
				}
				if (mod.Locked)
				{
					DrawPadlock(g, new Rectangle(right - S(10), row.Y + (row.Height - S(12)) / 2, S(10), S(12)), Skin.Amber);
					right -= S(15);
				}
			}
			if (mod.Note.Length > 0)
			{
				TextRenderer.DrawText(g, "✎", smallFont, new Rectangle(right - S(12), row.Y, S(12), row.Height), Skin.Info, Line);
				right -= S(16);
			}
			int tx = box.Right + S(8);
			TextRenderer.DrawText(g, mod.DisplayTitle, modFont, new Rectangle(tx, row.Y, right - tx, row.Height), text, Line);
		}

		// drag feedback
		if (n == dragNode)
		{
			using (var b = new SolidBrush(Color.FromArgb(200, Skin.Bg))) g.FillRectangle(b, row);
			using (var p = new Pen(Skin.Amber) { DashStyle = DashStyle.Dash }) g.DrawRectangle(p, S(1), row.Y, row.Width - S(3), row.Height - 1);
			TextRenderer.DrawText(g, Skin.L("↕  MOVING  //  DROP ON A ROW OR A CATEGORY"), smallFont, row, Skin.Amber, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
		}
		if (n == markNode)
		{
			using var b = new SolidBrush(Skin.Amber);
			if (markPos == DropPos.Into)
				using (var p = new Pen(Skin.Amber, S(2))) g.DrawRectangle(p, S(1), row.Y + S(1), row.Width - S(3), row.Height - S(3));
			else
			{
				int y = markPos == DropPos.Before ? row.Y : row.Bottom - S(3);
				int x = n.Level == 0 ? S(4) : S(30);
				g.FillRectangle(b, x, y, row.Width - x - S(6), S(3));
				g.FillRectangle(b, x, y - S(3), S(3), S(9));
			}
		}
	}

	// drawn rather than a font glyph: emoji padlocks don't render reliably in GDI text
	void DrawPadlock(Graphics g, Rectangle r, Color c)
	{
		var old = g.SmoothingMode;
		g.SmoothingMode = SmoothingMode.AntiAlias;
		int bodyH = r.Height * 6 / 11;
		var body = new Rectangle(r.X, r.Bottom - bodyH, r.Width, bodyH);
		using (var p = new Pen(c, Math.Max(1.5f, S(2) * 0.8f)))
		{
			int sw = r.Width * 6 / 10;
			g.DrawArc(p, r.X + (r.Width - sw) / 2f, r.Y + 0.5f, sw, (r.Height - bodyH) * 2f - 1, 180, 180);
			float legTop = r.Y + (r.Height - bodyH) - 0.5f;
			g.DrawLine(p, r.X + (r.Width - sw) / 2f, legTop, r.X + (r.Width - sw) / 2f, body.Y + 1);
			g.DrawLine(p, r.X + (r.Width + sw) / 2f, legTop, r.X + (r.Width + sw) / 2f, body.Y + 1);
		}
		using (var b = new SolidBrush(c)) g.FillRectangle(b, body);
		g.SmoothingMode = old;
	}

	void DrawBox(Graphics g, Rectangle r, ModState st)
	{
		Color c = st switch { ModState.On => Skin.On, ModState.Partial => Skin.Amber, _ => Skin.Faint };
		using (var b = new SolidBrush(Skin.Bg)) g.FillRectangle(b, r);
		using (var p = new Pen(c)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
		var inner = Rectangle.Inflate(r, -S(3), -S(3));
		if (st == ModState.On) using (var b = new SolidBrush(c)) g.FillRectangle(b, inner);
		else if (st == ModState.Partial) using (var b = new SolidBrush(c)) g.FillRectangle(b, inner.X, inner.Y + inner.Height / 2 - S(1), inner.Width, S(2) + 1);
	}

	// ---- hold-and-drag reordering ----------------------------------------------------------------

	protected override void WndProc(ref Message m)
	{
		if (m.Msg is 0x0201 or 0x0203)   // WM_LBUTTONDOWN, WM_LBUTTONDBLCLK
		{
			pressTick = Environment.TickCount;
			var p = At(m);
			if (GetNodeAt(p) is { } n && n.Tag is not ModEntry { IsNote: true } && Rectangle.Inflate(Box(n), S(3), S(3)).Contains(p)) { ClickBox(n); return; }
		}
		base.WndProc(ref m);
	}

	// where the mouse is in a mouse message
	public static Point At(Message m) => new(unchecked((short)m.LParam.ToInt64()), unchecked((short)(m.LParam.ToInt64() >> 16)));

	// A click on a box is only that. The list's own part of a click comes after the change, and would select whatever is under the mouse by then.
	void ClickBox(TreeNode n)
	{
		var top = TopNode;
		Focus();
		SelectedNode = n;
		TopNode = top;   // (selecting the half row at the bottom scrolls)
		CheckClicked?.Invoke(n);
	}

	protected override void OnItemDrag(ItemDragEventArgs e)
	{
		base.OnItemDrag(e);
		if (e.Button != MouseButtons.Left || e.Item is not TreeNode n) return;
		if (unchecked(Environment.TickCount - pressTick) < HoldMs) return;
		if (n.Tag is ModCategory { Implicit: true }) return;
		dragNode = n;
		SelectedNode = n;
		bool allow = AllowDrop;
		AllowDrop = true;    // only while dragging: elevated, a registered drop target would block Explorer drops
		Invalidate();
		try { DoDragDrop(new DataObject(DragFormat, n), DragDropEffects.Move); }
		finally
		{
			dragNode = null;
			SetDrop(null, DropPos.Into);
			AllowDrop = allow;
			Invalidate();
		}
	}

	(TreeNode node, DropPos pos)? Resolve(TreeNode src, Point p)
	{
		var t = GetNodeAt(p);
		if (t == null)
		{
			// below the last row
			var last = Nodes.Count > 0 ? Nodes[Nodes.Count - 1] : null;
			if (last == null) return null;
			return src.Tag is ModCategory ? (last, DropPos.After) : (last, DropPos.Into);
		}
		if (t == src) return null;
		bool upper = p.Y < t.Bounds.Y + ItemHeight / 2;
		if (src.Tag is ModEntry)
		{
			if (t.Tag is ModCategory) return (t, DropPos.Into);
			return (t, upper ? DropPos.Before : DropPos.After);
		}
		// a category: drops between categories
		var tc = t.Level == 0 ? t : t.Parent;
		if (tc == src) return null;
		if (tc.Tag is ModCategory { Implicit: true }) return (tc, DropPos.After);
		if (t.Level == 1) return (tc, DropPos.After);
		return (tc, upper ? DropPos.Before : DropPos.After);
	}

	void SetDrop(TreeNode node, DropPos pos)
	{
		// where the marker is drawn: after an expanded category means after its last child
		TreeNode mark = node;
		DropPos mpos = pos;
		if (node != null && pos == DropPos.After && node.Level == 0 && dragNode?.Tag is ModCategory && node.IsExpanded && node.Nodes.Count > 0)
			mark = node.Nodes[node.Nodes.Count - 1];
		if (mark == markNode && mpos == markPos && node == dropNode) return;
		var old = markNode;
		dropNode = node; dropPos = pos; markNode = mark; markPos = mpos;
		if (old != null) Invalidate(new Rectangle(0, old.Bounds.Y - S(4), ClientSize.Width, ItemHeight + S(8)));
		if (mark != null) Invalidate(new Rectangle(0, mark.Bounds.Y - S(4), ClientSize.Width, ItemHeight + S(8)));
	}

	protected override void OnDragEnter(DragEventArgs e)
	{
		base.OnDragEnter(e);
		if (e.Data?.GetDataPresent(DragFormat) == true) e.Effect = DragDropEffects.Move;
	}

	protected override void OnDragOver(DragEventArgs e)
	{
		base.OnDragOver(e);
		if (e.Data?.GetData(DragFormat) is not TreeNode src) return;
		var p = PointToClient(new Point(e.X, e.Y));

		// scroll near the edges
		int now = Environment.TickCount;
		if (unchecked(now - lastScroll) > 60)
		{
			if (p.Y < ItemHeight) { SendMessage(Handle, 0x0115, (IntPtr)0, IntPtr.Zero); lastScroll = now; }
			else if (p.Y > ClientSize.Height - ItemHeight) { SendMessage(Handle, 0x0115, (IntPtr)1, IntPtr.Zero); lastScroll = now; }
		}

		// open a collapsed category after hovering on it for a moment
		var over = GetNodeAt(p);
		if (over != hoverExpandNode) { hoverExpandNode = over; hoverSince = now; }
		else if (over != null && over.Level == 0 && !over.IsExpanded && src.Tag is ModEntry && unchecked(now - hoverSince) > 700) over.Expand();

		var target = Resolve(src, p);
		e.Effect = target == null ? DragDropEffects.None : DragDropEffects.Move;
		if (target == null) SetDrop(null, DropPos.Into);
		else SetDrop(target.Value.node, target.Value.pos);
	}

	protected override void OnDragLeave(EventArgs e)
	{
		base.OnDragLeave(e);
		SetDrop(null, DropPos.Into);
	}

	protected override void OnDragDrop(DragEventArgs e)
	{
		base.OnDragDrop(e);
		if (e.Data?.GetData(DragFormat) is not TreeNode src) return;
		var node = dropNode;
		var pos = dropPos;
		SetDrop(null, DropPos.Into);
		// applied after DoDragDrop returns: rebuilding the tree disposes the dragged node
		if (node != null) BeginInvoke(new Action(() => NodeDropped?.Invoke(src, node, pos)));
	}

	protected override void OnMouseDown(MouseEventArgs e)
	{
		var n = GetNodeAt(e.Location);
		if (n != null)
		{
			if (e.Button == MouseButtons.Left && n.Level == 0 && e.X < Box(n).Left)
			{
				if (n.IsExpanded) n.Collapse(); else n.Expand();
				return;
			}
			if (e.Button == MouseButtons.Right)
			{
				SelectedNode = n;
				NodeRightClicked?.Invoke(n);
				return;
			}
		}
		base.OnMouseDown(e);
	}

	protected override void OnNodeMouseDoubleClick(TreeNodeMouseClickEventArgs e)
	{
		// double-clicking a category row toggles it (TreeView does that itself), nothing on mods
		base.OnNodeMouseDoubleClick(e);
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		var n = GetNodeAt(e.Location);
		if (n != hot)
		{
			var old = hot;
			hot = n;
			if (old != null) Invalidate(new Rectangle(0, old.Bounds.Y, ClientSize.Width, ItemHeight));
			if (n != null) Invalidate(new Rectangle(0, n.Bounds.Y, ClientSize.Width, ItemHeight));
		}
		base.OnMouseMove(e);
	}

	protected override void OnMouseLeave(EventArgs e)
	{
		if (hot != null) { var old = hot; hot = null; Invalidate(new Rectangle(0, old.Bounds.Y, ClientSize.Width, ItemHeight)); }
		base.OnMouseLeave(e);
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		if (e.KeyCode == Keys.Space && SelectedNode != null && !(SelectedNode.Tag is ModEntry { IsNote: true }))
		{
			CheckClicked?.Invoke(SelectedNode);
			e.Handled = e.SuppressKeyPress = true;
			return;
		}
		if (e.KeyCode == Keys.Apps && SelectedNode != null)
		{
			NodeRightClicked?.Invoke(SelectedNode);
			e.Handled = true;
			return;
		}
		base.OnKeyDown(e);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { catFont.Dispose(); modFont.Dispose(); smallFont.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- the selected mod's lines ------------------------------------------------------------------

sealed class LinesView : ListBox
{
	public event Action<SLine> LineToggled;
	readonly Font font = Skin.Mono(8.25f);
	readonly Font chipFont = Skin.Mono(6.75f, FontStyle.Bold);
	public SettingsDocument Doc { get; set; }
	const TextFormatFlags Line = Skin.Line;

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public LinesView()
	{
		DrawMode = DrawMode.OwnerDrawFixed;
		BorderStyle = BorderStyle.None;
		BackColor = Skin.Panel;
		ForeColor = Skin.Text;
		IntegralHeight = false;
		Font = font;
		ItemHeight = 40;
		SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
	}

	protected override void OnHandleCreated(EventArgs e)
	{
		base.OnHandleCreated(e);
		Skin.DarkScrollbars(Handle);
		ItemHeight = S(38);
	}

	Rectangle Box(Rectangle row) => new(row.X + S(10), row.Y + S(7), S(12), S(12));

	protected override void OnDrawItem(DrawItemEventArgs e)
	{
		if (e.Index < 0 || e.Index >= Items.Count) return;
		var g = e.Graphics;
		var r = e.Bounds;
		var l = (SLine)Items[e.Index];
		bool sel = (e.State & DrawItemState.Selected) != 0;
		using (var b = new SolidBrush(sel ? Skin.CardHover : e.Index % 2 == 0 ? Skin.Panel : Skin.P.AltRow)) g.FillRectangle(b, r);

		int x = r.X + S(30);
		string lineNo = "L" + (l.Index + 1);

		if (!l.IsDirective)
		{
			// comments inside the block, shown for context
			TextRenderer.DrawText(g, lineNo, chipFont, new Rectangle(r.X + S(8), r.Y, S(60), S(20)), Skin.Faint, Line);
			TextRenderer.DrawText(g, l.Raw, font, new Rectangle(x + S(34), r.Y, r.Right - x - S(40), S(20)), Skin.Faint, Line);
			return;
		}

		var box = Box(r);
		Color c = l.Active ? Skin.On : Skin.Faint;
		using (var b = new SolidBrush(Skin.Bg)) g.FillRectangle(b, box);
		using (var p = new Pen(c)) g.DrawRectangle(p, box.X, box.Y, box.Width - 1, box.Height - 1);
		if (l.Active) using (var b = new SolidBrush(c)) g.FillRectangle(b, Rectangle.Inflate(box, -S(3), -S(3)));

		string verb = Skin.L(l.Verb switch { "replacenode" => "NODE", "replacehash" => "HASH", "replacewem" => "WEM", _ => "FILE" });
		Color vc = l.Verb switch { "replacenode" => Skin.Info, "replacehash" => Skin.Warn, "replacewem" => Skin.P.Wem, _ => Skin.Amber };
		var chip = new Rectangle(x, r.Y + S(5), S(38), S(16));
		using (var p = new Pen(l.Active ? vc : Skin.Faint)) g.DrawRectangle(p, chip);
		TextRenderer.DrawText(g, verb, chipFont, chip, l.Active ? vc : Skin.Faint, Line | TextFormatFlags.HorizontalCenter);

		int tx = chip.Right + S(8);
		TextRenderer.DrawText(g, l.Target, font, new Rectangle(tx, r.Y + S(3), r.Right - tx - S(8), S(18)), l.Active ? Skin.Text : Skin.Dim,
			TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

		// second row: file + status
		string status; Color sc;
		if (l.File.Length == 0) { status = "NO REPLACEMENT FILE ON THIS LINE"; sc = Skin.Alert; }
		else if (l.FileMissing) { status = "FILE MISSING FROM files\\"; sc = Skin.Alert; }
		else if (l.Active && l.ShadowedBy >= 0)
		{
			var winner = Doc?.Lines[l.ShadowedBy];
			string who = winner?.Mod == null ? "" : winner.Mod == l.Mod ? "  (same mod)" : "  (" + winner.Mod.DisplayTitle + ")";
			status = Skin.L($"IGNORED: L{l.ShadowedBy + 1} REPLACES THIS FIRST") + who;
			sc = Skin.Warn;
		}
		else if (l.Issue == SettingsIssueKind.MissingExtension) { status = "GAME PATH HAS NO EXTENSION"; sc = Skin.Alert; }
		else if (!l.Active) { status = "OFF"; sc = Skin.Faint; }
		else { status = "OK"; sc = Skin.On; }

		if (!status.Contains("(")) status = Skin.L(status);
		TextRenderer.DrawText(g, lineNo, chipFont, new Rectangle(r.X + S(6), r.Y + S(21), S(60), S(15)), Skin.Faint, Line);
		string file = "→ " + (l.File.Length > 0 ? l.File : "(none)");
		int sw = TextRenderer.MeasureText(g, status, chipFont, Size.Empty, TextFormatFlags.NoPadding).Width;
		TextRenderer.DrawText(g, file, font, new Rectangle(tx, r.Y + S(20), r.Right - tx - sw - S(20), S(16)), Skin.Dim, Line);
		TextRenderer.DrawText(g, status, chipFont, new Rectangle(r.Right - sw - S(10), r.Y + S(20), sw + S(4), S(16)), sc, Line);
	}

	protected override void WndProc(ref Message m)
	{
		if (m.Msg is 0x0201 or 0x0203)   // a click on a box is only that, as in the list of mods
		{
			var p = ModTree.At(m);
			int i = IndexFromPoint(p);
			if (i >= 0 && i < Items.Count && Items[i] is SLine { IsDirective: true } l && Rectangle.Inflate(Box(GetItemRectangle(i)), S(4), S(4)).Contains(p))
			{
				int top = TopIndex;
				Focus();
				SelectedIndex = i;
				TopIndex = top;
				LineToggled?.Invoke(l);
				return;
			}
		}
		base.WndProc(ref m);
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		if (e.KeyCode == Keys.Space && SelectedItem is SLine { IsDirective: true } l)
		{
			LineToggled?.Invoke(l);
			e.Handled = e.SuppressKeyPress = true;
			return;
		}
		base.OnKeyDown(e);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { font.Dispose(); chipFont.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- the big button ------------------------------------------------------------------------------

sealed class BigButton : MmControl
{
	public Color Accent { get; set; } = Skin.Amber;
	public string Sub { get; set; } = "";
	bool hover, down;
	readonly Font font = Skin.DisplayFont(15f);
	readonly Font subFont = Skin.Mono(7f, FontStyle.Bold);

	public BigButton() { Cursor = Cursors.Hand; }

	protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
	protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }
	protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
	protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
	protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
	protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Parent?.BackColor ?? Skin.Panel);
		if (!Skin.Devkit) { PaintPlain(g); return; }
		var r = new Rectangle(0, 0, Width - 1, Height - 1);
		Color c = Enabled ? Accent : Skin.Faint;
		bool filled = Enabled && (hover || down);
		using (var b = new SolidBrush(filled ? (down ? ControlPaint.Dark(c, 0.1f) : c) : Skin.Card)) g.FillRectangle(b, r);
		using (var p = new Pen(c, S(2))) g.DrawRectangle(p, S(1), S(1), Width - S(2) - 1, Height - S(2) - 1);
		// clipped corners
		g.SmoothingMode = SmoothingMode.AntiAlias;
		using (var b = new SolidBrush(c))
		{
			g.FillPolygon(b, new[] { new Point(Width - S(16), 0), new Point(Width, 0), new Point(Width, S(16)) });
			g.FillPolygon(b, new[] { new Point(0, Height - S(16)), new Point(0, Height), new Point(S(16), Height) });
		}
		g.SmoothingMode = SmoothingMode.None;
		Color tc = filled ? Skin.Bg : c;
		bool hasSub = Sub.Length > 0;
		var tr = new Rectangle(0, hasSub ? -S(7) : 0, Width, Height);
		TextRenderer.DrawText(g, Text, font, tr, tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
		if (hasSub)
			TextRenderer.DrawText(g, Sub, subFont, new Rectangle(0, Height / 2 + S(9), Width, S(14)), filled ? Skin.Bg : Skin.Dim,
				TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
	}

	// plain: a solid accent button, rounded, text and sub-line centred
	void PaintPlain(Graphics g)
	{
		g.SmoothingMode = SmoothingMode.AntiAlias;
		var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
		float rad = S(5);
		using var path = new GraphicsPath();
		path.AddArc(r.X, r.Y, rad * 2, rad * 2, 180, 90);
		path.AddArc(r.Right - rad * 2, r.Y, rad * 2, rad * 2, 270, 90);
		path.AddArc(r.Right - rad * 2, r.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
		path.AddArc(r.X, r.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
		path.CloseFigure();
		Color fill = !Enabled ? Skin.Card : down ? ControlPaint.Dark(Skin.P.AccentFill, 0.12f) : hover ? ControlPaint.Light(Skin.P.AccentFill, 0.12f) : Skin.P.AccentFill;
		using (var b = new SolidBrush(fill)) g.FillPath(b, path);
		if (!Enabled) using (var p = new Pen(Skin.Border)) g.DrawPath(p, path);
		g.SmoothingMode = SmoothingMode.None;
		Color tc = Enabled ? Skin.P.OnAccent : Skin.Faint;
		bool hasSub = Sub.Length > 0;
		TextRenderer.DrawText(g, Skin.L(Text), font, new Rectangle(0, hasSub ? -S(7) : 0, Width, Height), tc,
			TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
		if (hasSub)
		{
			Color sc = Enabled ? Color.FromArgb((tc.R * 3 + fill.R) / 4, (tc.G * 3 + fill.G) / 4, (tc.B * 3 + fill.B) / 4) : Skin.Faint;
			TextRenderer.DrawText(g, Skin.L(Sub), subFont, new Rectangle(0, Height / 2 + S(9), Width, S(14)), sc,
				TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { font.Dispose(); subFont.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- progress with a caption (the PM branch's elapsed timer lives on it) -----------------------

sealed class ProgressStrip : MmControl
{
	int value, maximum = 1;
	string caption = "";
	Color? captionColor;
	readonly Font font = Skin.Mono(8.5f, FontStyle.Bold);

	public int Value { get => value; set { this.value = Math.Clamp(value, 0, maximum); Invalidate(); } }
	public int Maximum { get => maximum; set { maximum = Math.Max(1, value); this.value = Math.Min(this.value, maximum); Invalidate(); } }
	public string Caption { get => caption; set { caption = value ?? ""; Invalidate(); } }
	public Color? CaptionColor { get => captionColor; set { captionColor = value; Invalidate(); } }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Skin.Bg);
		using (var p = new Pen(Skin.Border)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
		int w = (int)((Width - 4) * (value / (double)maximum));
		if (!Skin.Devkit)
		{
			// plain: a soft accent wash under readable text, no halo
			using (var t = new SolidBrush(Skin.Card)) g.FillRectangle(t, 1, 1, Width - 2, Height - 2);
			if (w > 0) using (var f = new SolidBrush(Color.FromArgb(Skin.P.Dark ? 70 : 55, Skin.Accent))) g.FillRectangle(f, 2, 2, w, Height - 4);
			TextRenderer.DrawText(g, Skin.L(caption), font, new Rectangle(0, 0, Width, Height), captionColor ?? Skin.Text,
				TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
			return;
		}
		if (w > 0)
		{
			var r = new Rectangle(2, 2, w, Height - 4);
			using var b = new LinearGradientBrush(r, Color.FromArgb(150, 104, 0), Skin.Amber, LinearGradientMode.Horizontal);
			g.FillRectangle(b, r);
		}
		Color tc = captionColor ?? Skin.Text;
		var text = new Rectangle(0, 0, Width, Height);
		// dark halo so the caption reads over the amber fill
		foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
			TextRenderer.DrawText(g, caption, font, new Rectangle(dx, dy, Width, Height), Skin.Bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
		TextRenderer.DrawText(g, caption, font, text, tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) font.Dispose();
		base.Dispose(disposing);
	}
}

// ---- toggle ------------------------------------------------------------------------------------

sealed class Toggle : MmControl
{
	bool on, hover;
	public event EventHandler CheckedChanged;
	readonly Font font = Skin.Mono(7.75f, FontStyle.Bold);

	public bool Checked
	{
		get => on;
		set { if (on != value) { on = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }
	}

	public Toggle() { Cursor = Cursors.Hand; Height = 22; }

	public override Size GetPreferredSize(Size proposed)
	{
		using var g = CreateGraphics();
		int w = TextRenderer.MeasureText(g, Text, font, Size.Empty, TextFormatFlags.NoPadding).Width;
		return new Size(w + S(34), S(22));
	}

	protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
	protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
	protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
	protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled) Checked = !Checked; base.OnMouseClick(e); }
	protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		g.Clear(Parent?.BackColor ?? Skin.Panel);
		// pill switch
		var track = new Rectangle(0, (Height - S(12)) / 2, S(24), S(12));
		Color c = !Enabled ? Skin.Faint : on ? Skin.On : hover ? Skin.Dim : Skin.Faint;
		using (var b = new SolidBrush(Skin.Bg)) g.FillRectangle(b, track);
		using (var p = new Pen(c)) g.DrawRectangle(p, track.X, track.Y, track.Width - 1, track.Height - 1);
		var knob = new Rectangle(on ? track.Right - S(10) : track.X + S(2), track.Y + S(2), S(8), track.Height - S(4));
		using (var b = new SolidBrush(c)) g.FillRectangle(b, knob);
		TextRenderer.DrawText(g, Skin.L(Text), font, new Rectangle(track.Right + S(8), 0, Width - track.Right - S(8), Height),
			!Enabled ? Skin.Faint : on ? Skin.Text : Skin.Dim, Line);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) font.Dispose();
		base.Dispose(disposing);
	}
}

// ---- the whole-window drop target ------------------------------------------------------------------

sealed class DropOverlay : MmControl
{
	readonly Font big = Skin.DisplayFont(26f);
	readonly Font small = Skin.Mono(9f, FontStyle.Bold);
	public string Detail { get; set; } = "";

	public DropOverlay() { BackColor = Skin.Bg; Visible = false; }

	protected override void OnPaint(PaintEventArgs e)
	{
		var g = e.Graphics;
		var r = Rectangle.Inflate(ClientRectangle, -S(24), -S(24));
		if (Skin.Devkit)
		{
			using (var b = new HatchBrush(HatchStyle.WideDownwardDiagonal, Color.FromArgb(22, 20, 10), Skin.Bg)) g.FillRectangle(b, ClientRectangle);
			using (var p = new Pen(Skin.Amber, S(3)) { DashStyle = DashStyle.Dash }) g.DrawRectangle(p, r);
			Skin.HazardStripes(g, new Rectangle(r.X, r.Y, r.Width, S(14)), S(10), 0);
			Skin.HazardStripes(g, new Rectangle(r.X, r.Bottom - S(14), r.Width, S(14)), S(10), 0);
		}
		else
		{
			g.Clear(Skin.Bg);
			using var p = new Pen(Skin.Accent, S(2)) { DashStyle = DashStyle.Dash };
			g.DrawRectangle(p, r);
		}
		var mid = new Rectangle(r.X, r.Y + r.Height / 2 - S(60), r.Width, S(60));
		TextRenderer.DrawText(g, Skin.L("DROP TO IMPORT MODS"), big, mid, Skin.Amber, TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
		TextRenderer.DrawText(g, Detail, small, new Rectangle(r.X, mid.Bottom + S(12), r.Width, S(60)), Skin.Dim,
			TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) { big.Dispose(); small.Dispose(); }
		base.Dispose(disposing);
	}
}

// ---- log console -----------------------------------------------------------------------------------

// The PM branch's TextBoxLogger, re-skinned: queued and flushed on a 100ms timer, one append per
// run of same-coloured lines, trimmed to 4000 lines past 6000. Appending per line from the patch
// loop starved the UI thread badly enough to look like a freeze - do not "simplify" this.
sealed class LogConsole : RichTextBox, ILogger
{
	const int MAX_LINES = 6000, TRIM_TO_LINES = 4000;
	readonly System.Windows.Forms.Timer flushTimer = new() { Interval = 100 };
	readonly List<(string text, LogLevel level)> pending = new();
	readonly object gate = new();
	public event Action<string, LogLevel> LineLogged;

	public LogConsole()
	{
		ReadOnly = true;
		BorderStyle = BorderStyle.None;
		BackColor = Skin.P.ConsoleBg;
		ForeColor = Skin.P.ConsoleText;
		Font = Skin.Code(8.25f);
		WordWrap = false;
		DetectUrls = false;
		flushTimer.Tick += (_, _) => Flush();
		flushTimer.Start();
	}

	protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Skin.DarkScrollbars(Handle); }

	public void Log(object message, LogLevel level = LogLevel.Info)
	{
		string text = message?.ToString() ?? "";
		lock (gate) pending.Add((DateTime.Now.ToString("HH:mm:ss") + "  " + text, level));
	}

	public void Error(object message) => Log(message, LogLevel.Error);
	public void Warning(object message) => Log(message, LogLevel.Warning);
	public void Debug(object message) { }

	public void Flush()
	{
		if (IsDisposed || !IsHandleCreated) return;
		if (InvokeRequired) { BeginInvoke(new Action(Flush)); return; }

		(string text, LogLevel level)[] entries;
		lock (gate)
		{
			if (pending.Count == 0) return;
			entries = pending.ToArray();
			pending.Clear();
		}
		WriteDailyLog(entries);

		int i = 0;
		while (i < entries.Length)
		{
			var level = entries[i].level;
			var sb = new StringBuilder();
			while (i < entries.Length && entries[i].level == level)
			{
				sb.Append(entries[i].text).Append(Environment.NewLine);
				LineLogged?.Invoke(entries[i].text, level);
				i++;
			}
			SelectionStart = TextLength;
			SelectionLength = 0;
			SelectionColor = level switch { LogLevel.Error => Skin.Alert, LogLevel.Warning => Skin.Warn, _ => ForeColor };
			AppendText(sb.ToString());
		}
		SelectionColor = ForeColor;

		int lastLine = GetLineFromCharIndex(TextLength);
		if (lastLine > MAX_LINES)
		{
			int cutTo = GetFirstCharIndexFromLine(lastLine - TRIM_TO_LINES);
			if (cutTo > 0) { Select(0, cutTo); SelectedText = ""; }
		}
		SelectionStart = TextLength;
		SelectionLength = 0;
		ScrollToCaret();
	}

	// ---- daily log file: data\logs\modmanager_YYYY-MM-DD.log, the last 14 days kept ----------

	const int KEEP_DAYS = 14;
	static string LogDir => AppPaths.Data("logs");
	bool logFailed, pruned;

	void WriteDailyLog((string text, LogLevel level)[] entries)
	{
		if (logFailed) return;
		try
		{
			Directory.CreateDirectory(LogDir);
			if (!pruned)
			{
				pruned = true;
				foreach (var f in new DirectoryInfo(LogDir).GetFiles("modmanager_*.log"))
					if (f.LastWriteTime < DateTime.Now.AddDays(-KEEP_DAYS)) try { f.Delete(); } catch { }
			}
			var sb = new StringBuilder();
			foreach (var (text, level) in entries)
				sb.Append(level switch { LogLevel.Error => "ERROR ", LogLevel.Warning => "WARN  ", _ => "      " }).Append(text).Append("\r\n");
			File.AppendAllText(Path.Combine(LogDir, "modmanager_" + DateTime.Now.ToString("yyyy-MM-dd") + ".log"), sb.ToString());
		}
		catch
		{
			logFailed = true;   // never let logging break the app; the console still has everything
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			// whatever is still queued (e.g. the last lines before closing) goes to the file too
			(string text, LogLevel level)[] rest;
			lock (gate) { rest = pending.ToArray(); pending.Clear(); }
			if (rest.Length > 0) WriteDailyLog(rest);
			flushTimer.Dispose();
		}
		base.Dispose(disposing);
	}
}
