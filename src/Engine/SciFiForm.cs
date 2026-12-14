using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Base class for every window in the app. Owns the custom chrome: a tiled hex background,
/// a hand-painted title bar (emblem + title + close/minimize) in place of the OS one, and a
/// WM_NCHITTEST override so Windows still handles dragging, Aero Snap, double-click-to-maximize
/// and edge resizing itself even though the chrome is custom-painted.
///
/// Existing forms keep their original Designer coordinates unchanged: everything they used to
/// add straight to the Form now goes into <see cref="ContentPanel"/> instead, which sits just
/// below the title bar and is exactly the old ClientSize - only the Form's own ClientSize grows
/// by TITLE_BAR_HEIGHT to make room for it.
/// </summary>
public class SciFiForm : Form
{
	protected const int TITLE_BAR_HEIGHT = 36;

	/// <summary>Same value, visible to SciFiPaint.FillParentTile so it can match ContentPanel's tile phase.</summary>
	internal const int TitleBarHeight = TITLE_BAR_HEIGHT;
	private const int BUTTON_SIZE = 26;
	private const int RESIZE_MARGIN = 6;

	private readonly Bitmap hexTile = UIAssets.Get("panels/Main_UI_Background");
	private readonly Bitmap emblem = UIAssets.Get("icons/SWTOR_Emblem_Gold");

	private Rectangle closeButtonRect;
	private Rectangle maximizeButtonRect;
	private Rectangle minimizeButtonRect;
	private bool hoverClose;
	private bool hoverMaximize;
	private bool hoverMinimize;

	/// <summary>Everything a derived form adds goes here instead of directly on the Form.</summary>
	protected Panel ContentPanel { get; }

	public SciFiForm()
	{
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.OptimizedDoubleBuffer
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw,
			true);

		FormBorderStyle = FormBorderStyle.None;
		BackColor = Theme.Background;

		if (EmbeddedFonts.Loaded)
			Font = EmbeddedFonts.Get(EmbeddedFonts.BaseSize);

		// Dock+Padding rather than Anchor: an anchored panel captures its resize margins
		// relative to whatever its parent's size happens to be at the moment it's added,
		// which for a hand-built control tree (no designer to guarantee ordering) is a
		// default-sized (200x100) placeholder until ReserveTitleBar runs - every control
		// anchored inside it before that point would be stretched from that bogus baseline.
		// Dock.Fill recomputes against Padding-adjusted DisplayRectangle fresh on every
		// layout pass instead, so there is no "wrong size at Add-time" to capture.
		Padding = new Padding(0, TITLE_BAR_HEIGHT, 0, 0);
		ContentPanel = new Panel
		{
			Dock = DockStyle.Fill,
			BackColor = Theme.Background
		};
		DoubleBufferHelper.Enable(ContentPanel);
		// the panel's own BackColor fill happens first (erase background), then this draws
		// the hex tile over it - true Control transparency for a panel this size is unreliable
		// in WinForms, so it's simplest to just repaint the same tile rather than see through to it
		ContentPanel.Paint += (sender, e) =>
		{
			if (hexTile == null)
				return;
			using TextureBrush brush = new(hexTile, WrapMode.Tile);
			brush.TranslateTransform(0, -TITLE_BAR_HEIGHT);
			e.Graphics.FillRectangle(brush, ContentPanel.ClientRectangle);
		};
		Controls.Add(ContentPanel);

		MouseMove += OnChromeMouseMove;
		MouseDown += OnChromeMouseDown;
		MouseLeave += OnChromeMouseLeave;
	}

	// Windows 11 draws its own thin accent-coloured border around every top-level window,
	// FormBorderStyle.None included - it sits just outside the cyan border this class already
	// paints, and on a dark theme it reads as a stray white/light hairline around the whole
	// window. Asking DWM for a border colour that matches ours makes the two look like one.
	private const int DWMWA_BORDER_COLOR = 34;

	[DllImport("dwmapi.dll", PreserveSig = true)]
	private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

	protected override void OnHandleCreated(EventArgs e)
	{
		base.OnHandleCreated(e);

		Color border = Theme.Border;
		int colorRef = border.R | (border.G << 8) | (border.B << 16);
		try
		{
			DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
		}
		catch (Exception)
		{
			// older than Windows 11 - there's no stray border to begin with
		}
	}

	/// <summary>
	/// Widens ClientSize to make room for the title bar - call once, after setting the base
	/// ClientSize/MinimumSize and strictly before adding anything to ContentPanel. An Anchored
	/// child captures its resize margins against its parent's size at the moment it's parented -
	/// that happens immediately, regardless of SuspendLayout - so ContentPanel's Size is set
	/// directly here rather than left for the (deferred) Dock/Padding layout pass to resolve.
	/// Dock+Padding is what keeps it correctly sized on every resize after that.
	/// </summary>
	protected void ReserveTitleBar()
	{
		ClientSize = new Size(ClientSize.Width, ClientSize.Height + TITLE_BAR_HEIGHT);
		ContentPanel.Size = new Size(ClientSize.Width, ClientSize.Height - TITLE_BAR_HEIGHT);
		LayoutChromeButtons();
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
		LayoutChromeButtons();
		Invalidate();
	}

	private void LayoutChromeButtons()
	{
		int y = (TITLE_BAR_HEIGHT - BUTTON_SIZE) / 2;
		closeButtonRect = new Rectangle(ClientSize.Width - BUTTON_SIZE - 8, y, BUTTON_SIZE, BUTTON_SIZE);
		maximizeButtonRect = new Rectangle(closeButtonRect.Left - BUTTON_SIZE - 6, y, BUTTON_SIZE, BUTTON_SIZE);
		minimizeButtonRect = new Rectangle(maximizeButtonRect.Left - BUTTON_SIZE - 6, y, BUTTON_SIZE, BUTTON_SIZE);
	}

	// ---- painting ----

	protected override void OnPaint(PaintEventArgs e)
	{
		Graphics g = e.Graphics;

		if (hexTile != null)
		{
			using TextureBrush brush = new(hexTile, WrapMode.Tile);
			g.FillRectangle(brush, ClientRectangle);
		}
		else
		{
			using SolidBrush brush = new(Theme.Background);
			g.FillRectangle(brush, ClientRectangle);
		}

		Rectangle titleBar = new(0, 0, ClientSize.Width, TITLE_BAR_HEIGHT);
		using (SolidBrush fill = new(Theme.Surface))
			g.FillRectangle(fill, titleBar);
		using (Pen glow = new(Theme.BorderBright, 2f))
			g.DrawLine(glow, 0, TITLE_BAR_HEIGHT - 1, ClientSize.Width, TITLE_BAR_HEIGHT - 1);

		using (Pen border = new(Theme.Border))
			g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

		int textLeft = 12;
		if (emblem != null)
		{
			int size = TITLE_BAR_HEIGHT - 10;
			g.DrawImage(emblem, new Rectangle(10, (TITLE_BAR_HEIGHT - size) / 2, size, size));
			textLeft = 10 + size + 8;
		}

		using (Font titleFont = EmbeddedFonts.Get(EmbeddedFonts.BaseSize + 0.75f, FontStyle.Bold))
		{
			TextRenderer.DrawText(
				g,
				Text,
				titleFont,
				new Rectangle(textLeft, 0, minimizeButtonRect.Left - textLeft, TITLE_BAR_HEIGHT),
				Theme.Foreground,
				TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
		}

		DrawChromeButton(g, minimizeButtonRect, hoverMinimize, "_");
		DrawMaximizeButton(g, maximizeButtonRect, hoverMaximize);
		DrawChromeButton(g, closeButtonRect, hoverClose, "✕");
	}

	private void DrawChromeButton(Graphics g, Rectangle rect, bool hover, string glyph)
	{
		using (SolidBrush fill = new(hover ? Theme.BorderDim : Theme.ButtonFace))
			g.FillRectangle(fill, rect);
		using (Pen border = new(Theme.Border))
			g.DrawRectangle(border, rect);

		TextRenderer.DrawText(
			g,
			glyph,
			Font,
			rect,
			hover ? Theme.Foreground : Theme.Subtle,
			TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
	}

	/// <summary>
	/// Drawn as actual rectangles rather than a text glyph - the restore icon (two overlapping
	/// squares) isn't in the bundled SWEuro font's reliable range, and hand-drawn boxes match
	/// standard Windows chrome more closely anyway.
	/// </summary>
	private void DrawMaximizeButton(Graphics g, Rectangle rect, bool hover)
	{
		using (SolidBrush fill = new(hover ? Theme.BorderDim : Theme.ButtonFace))
			g.FillRectangle(fill, rect);
		using (Pen border = new(Theme.Border))
			g.DrawRectangle(border, rect);

		Color glyphColor = hover ? Theme.Foreground : Theme.Subtle;
		using Pen glyphPen = new(glyphColor);

		if (WindowState == FormWindowState.Maximized)
		{
			// two overlapping squares = restore
			Rectangle back = new(rect.Left + 9, rect.Top + 7, 9, 9);
			Rectangle front = new(rect.Left + 7, rect.Top + 9, 9, 9);
			using (SolidBrush eraseBrush = new(hover ? Theme.BorderDim : Theme.ButtonFace))
				g.FillRectangle(eraseBrush, back);
			g.DrawRectangle(glyphPen, back);
			using (SolidBrush eraseBrush = new(hover ? Theme.BorderDim : Theme.ButtonFace))
				g.FillRectangle(eraseBrush, front);
			g.DrawRectangle(glyphPen, front);
		}
		else
		{
			Rectangle square = new(rect.Left + (rect.Width - 11) / 2, rect.Top + (rect.Height - 11) / 2, 11, 11);
			g.DrawRectangle(glyphPen, square);
		}
	}

	// ---- chrome interaction ----

	private void OnChromeMouseMove(object sender, MouseEventArgs e)
	{
		bool overClose = closeButtonRect.Contains(e.Location);
		bool overMaximize = maximizeButtonRect.Contains(e.Location);
		bool overMinimize = minimizeButtonRect.Contains(e.Location);

		if (overClose != hoverClose || overMaximize != hoverMaximize || overMinimize != hoverMinimize)
		{
			hoverClose = overClose;
			hoverMaximize = overMaximize;
			hoverMinimize = overMinimize;
			Invalidate(new Rectangle(0, 0, ClientSize.Width, TITLE_BAR_HEIGHT));
		}
	}

	private void OnChromeMouseLeave(object sender, EventArgs e)
	{
		if (hoverClose || hoverMaximize || hoverMinimize)
		{
			hoverClose = false;
			hoverMaximize = false;
			hoverMinimize = false;
			Invalidate(new Rectangle(0, 0, ClientSize.Width, TITLE_BAR_HEIGHT));
		}
	}

	private void OnChromeMouseDown(object sender, MouseEventArgs e)
	{
		if (e.Button != MouseButtons.Left)
			return;

		if (closeButtonRect.Contains(e.Location))
		{
			Close();
			return;
		}

		if (maximizeButtonRect.Contains(e.Location))
		{
			WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
			return;
		}

		if (minimizeButtonRect.Contains(e.Location))
			WindowState = FormWindowState.Minimized;
	}

	// ---- native drag/resize via WM_NCHITTEST, so Windows keeps handling Aero Snap etc. ----

	private const int WM_NCHITTEST = 0x0084;
	private const int HTCLIENT = 1;
	private const int HTCAPTION = 2;
	private const int HTLEFT = 10;
	private const int HTRIGHT = 11;
	private const int HTTOP = 12;
	private const int HTTOPLEFT = 13;
	private const int HTTOPRIGHT = 14;
	private const int HTBOTTOM = 15;
	private const int HTBOTTOMLEFT = 16;
	private const int HTBOTTOMRIGHT = 17;

	protected override void WndProc(ref Message m)
	{
		if (m.Msg == WM_NCHITTEST)
		{
			base.WndProc(ref m);
			if ((int)m.Result != HTCLIENT)
				return;

			Point client = PointToClient(new Point(m.LParam.ToInt32() & 0xFFFF, (m.LParam.ToInt32() >> 16) & 0xFFFF));
			m.Result = (IntPtr)HitTest(client);
			return;
		}

		base.WndProc(ref m);
	}

	private int HitTest(Point p)
	{
		if (WindowState == FormWindowState.Normal)
		{
			bool left = p.X <= RESIZE_MARGIN;
			bool right = p.X >= ClientSize.Width - RESIZE_MARGIN;
			bool top = p.Y <= RESIZE_MARGIN;
			bool bottom = p.Y >= ClientSize.Height - RESIZE_MARGIN;

			if (top && left) return HTTOPLEFT;
			if (top && right) return HTTOPRIGHT;
			if (bottom && left) return HTBOTTOMLEFT;
			if (bottom && right) return HTBOTTOMRIGHT;
			if (left) return HTLEFT;
			if (right) return HTRIGHT;
			if (top) return HTTOP;
			if (bottom) return HTBOTTOM;
		}

		if (p.Y < TITLE_BAR_HEIGHT && !closeButtonRect.Contains(p) && !maximizeButtonRect.Contains(p) && !minimizeButtonRect.Contains(p))
			return HTCAPTION;

		return HTCLIENT;
	}
}
