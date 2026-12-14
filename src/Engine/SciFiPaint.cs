using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Shared procedural drawing for the parts of the Sci-Fi skin that have no matching art -
/// everything except the 8 buttons the asset pack actually covers. Reproduces
/// Terminal_Panel_Frame.png's look (flat dark fill, cyan border, top corners chamfered,
/// bottom corners square) as a GraphicsPath so it scales cleanly to any control size instead
/// of stretching a raster image.
/// </summary>
public static class SciFiPaint
{
	public const int Chamfer = 8;

	// GenericTypographic (cloned, not the shared static instance - that one must never be
	// mutated or disposed) so single-line label text always measures and draws with the same
	// GDI+ metrics. Mixing TextRenderer.MeasureText (GDI) for sizing with Graphics.DrawString
	// (GDI+) for drawing measures narrower than it draws, so the control ends up sized too
	// small for its own text - StringFormat then silently word-wraps to fit, which is what
	// turned one-line labels like "Legacy view (hide comments)" into clipped multi-line text.
	// NoWrap is set as a hard backstop against that regardless.
	private static readonly StringFormat labelFormat = new(StringFormat.GenericTypographic)
	{
		FormatFlags = StringFormatFlags.NoWrap
	};

	/// <summary>Measures single-line label text with the exact metrics DrawLabel will use to draw it.</summary>
	public static SizeF MeasureLabel(string text, Font font)
	{
		using Graphics g = Graphics.FromHwnd(IntPtr.Zero);
		return g.MeasureString(text, font, PointF.Empty, labelFormat);
	}

	/// <summary>Draws single-line label text with the exact metrics MeasureLabel used to size it.</summary>
	public static void DrawLabel(Graphics g, string text, Font font, Brush brush, RectangleF rect,
		StringAlignment horizontal = StringAlignment.Near, StringAlignment vertical = StringAlignment.Center)
	{
		using StringFormat format = new(labelFormat) { Alignment = horizontal, LineAlignment = vertical };
		g.DrawString(text, font, brush, rect, format);
	}

	/// <summary>
	/// Paints a control into its own private bitmap, then blits that in one shot, instead of
	/// relying on ControlStyles.OptimizedDoubleBuffer. That style draws through .NET's shared
	/// BufferedGraphicsContext pool - fine for one control on its own, but a form with many
	/// small owner-drawn siblings (radio buttons, checkboxes, buttons all repainting as the
	/// mouse crosses them) can end up with one control's paint pass reusing a buffer another
	/// control's paint pass hasn't finished with yet, which is what showed up as a control
	/// stuck showing a stale/"lit" appearance until some unrelated control forced a fresh
	/// repaint. A bitmap owned outright by this one call can't collide with anything else.
	/// </summary>
	public static void PaintBuffered(Control control, Graphics target, Action<Graphics> draw)
	{
		int width = Math.Max(1, control.Width);
		int height = Math.Max(1, control.Height);

		using Bitmap buffer = new(width, height);
		using (Graphics g = Graphics.FromImage(buffer))
		{
			g.CompositingQuality = CompositingQuality.HighQuality;
			g.PixelOffsetMode = PixelOffsetMode.HighQuality;
			// ClearType text (TextRenderer.DrawText's default) renders its RGB subpixel
			// fringes assuming it's writing straight to the screen - drawn onto an offscreen
			// bitmap instead, those fringe pixels get the wrong alpha and show up as small
			// stray coloured ticks once the bitmap is composited onto the real screen. Grid-fit
			// greyscale antialiasing (via Graphics.DrawString, not TextRenderer) only touches
			// luminance/alpha, which survives that composite correctly.
			g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
			draw(g);
		}

		target.DrawImageUnscaled(buffer, 0, 0);
	}

	public static GraphicsPath ChamferedPath(Rectangle rect, int chamfer = Chamfer)
	{
		GraphicsPath path = new();
		int x = rect.X, y = rect.Y, w = rect.Width - 1, h = rect.Height - 1;

		path.AddLine(x + chamfer, y, x + w - chamfer, y);        // top edge
		path.AddLine(x + w - chamfer, y, x + w, y + chamfer);    // top-right chamfer
		path.AddLine(x + w, y + chamfer, x + w, y + h);          // right edge
		path.AddLine(x + w, y + h, x, y + h);                    // bottom edge
		path.AddLine(x, y + h, x, y + chamfer);                  // left edge
		path.AddLine(x, y + chamfer, x + chamfer, y);            // top-left chamfer
		path.CloseFigure();
		return path;
	}

	/// <summary>
	/// Fills a control's own local rectangle with the same hex tile its parent paints, phase-
	/// aligned by the control's Location so the pattern lines up seamlessly - used as the base
	/// layer under anything (button art, a chamfered shape) that has transparent or anti-
	/// aliased edges and would otherwise reveal whatever stale pixels are already on screen.
	/// </summary>
	public static void FillParentTile(Control control, Graphics g)
	{
		Bitmap hexTile = UIAssets.Get("panels/Main_UI_Background");
		if (hexTile != null)
		{
			using TextureBrush brush = new(hexTile, WrapMode.Tile);
			// ContentPanel itself renders the tile shifted by -TitleBarHeight to line up with
			// the form's own copy above the title bar - matching that same shift here (on top
			// of this control's own offset within ContentPanel) is what keeps the pattern from
			// seaming at the boundary between a control and the panel behind it
			brush.TranslateTransform(-control.Left, -control.Top - SciFiForm.TitleBarHeight);
			g.FillRectangle(brush, 0, 0, control.Width, control.Height);
		}
		else
		{
			using SolidBrush back = new(Theme.Background);
			g.FillRectangle(back, 0, 0, control.Width, control.Height);
		}
	}

	/// <summary>The frame used for panels wrapping the change list, the log, and dialog group areas.</summary>
	public static void DrawPanel(Graphics g, Rectangle rect, bool glow = false)
	{
		g.SmoothingMode = SmoothingMode.AntiAlias;
		using GraphicsPath path = ChamferedPath(rect);

		using (SolidBrush fill = new(Theme.Surface))
			g.FillPath(fill, path);

		using Pen border = new(glow ? Theme.BorderBright : Theme.Border, glow ? 2f : 1f);
		g.DrawPath(border, path);
	}

	/// <summary>The procedural button style used everywhere the asset pack has no art for.</summary>
	public static void DrawButton(Graphics g, Rectangle rect, string text, Font font, bool enabled, bool hovered, bool pressed)
	{
		g.SmoothingMode = SmoothingMode.AntiAlias;
		Rectangle bounds = new(rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
		using GraphicsPath path = ChamferedPath(bounds, Chamfer / 2);

		Color fill = !enabled ? Theme.Surface : pressed ? Theme.BorderDim : hovered ? Theme.ButtonFace : Theme.Surface;
		using (SolidBrush brush = new(fill))
			g.FillPath(brush, path);

		using (Pen border = new(!enabled ? Theme.Border : hovered ? Theme.BorderBright : Theme.BorderDim))
			g.DrawPath(border, path);

		Color textColor = enabled ? (hovered ? Theme.Accent : Theme.Foreground) : Theme.Subtle;
		using (SolidBrush textBrush = new(textColor))
			DrawLabel(g, text, font, textBrush, rect, StringAlignment.Center, StringAlignment.Center);
	}
}
