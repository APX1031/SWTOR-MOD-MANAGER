using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Progress bar that can be recoloured for dark mode and can draw a caption
/// (elapsed time, percentage, final result) on top of the bar.
/// Drop-in for the stock ProgressBar: same Minimum / Maximum / Value, except
/// Value clamps instead of throwing.
/// </summary>
public class ThemedProgressBar : Control
{
	private int minimum;
	private int maximum = 100;
	private int current;
	private string caption = "";
	private Color? captionColor;

	public ThemedProgressBar()
	{
		// deliberately no ControlStyles.OptimizedDoubleBuffer - see SciFiPaint.PaintBuffered
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw,
			true);
		SetStyle(ControlStyles.Selectable, false);
	}

	[DefaultValue(0)]
	public int Minimum
	{
		get => minimum;
		set
		{
			minimum = value;
			if (maximum < minimum)
				maximum = minimum;
			Value = current;
			Invalidate();
		}
	}

	[DefaultValue(100)]
	public int Maximum
	{
		get => maximum;
		set
		{
			int clamped = Math.Max(value, minimum);
			if (clamped == maximum)
				return;

			maximum = clamped;
			Value = current;
			Invalidate();
		}
	}

	[DefaultValue(0)]
	[Browsable(true)]
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
	public int Value
	{
		get => current;
		set
		{
			int clamped = value;
			if (clamped < minimum)
				clamped = minimum;
			if (clamped > maximum)
				clamped = maximum;

			if (clamped == current)
				return;

			current = clamped;
			Invalidate();
		}
	}

	/// <summary>Text drawn centred over the bar. Empty for none.</summary>
	[DefaultValue("")]
	public string Caption
	{
		get => caption;
		set
		{
			string text = value ?? "";
			if (text == caption)
				return;

			caption = text;
			Invalidate();
		}
	}

	/// <summary>Colour for the caption text. Null falls back to Theme.ProgressText.</summary>
	[Browsable(false)]
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public Color? CaptionColor
	{
		get => captionColor;
		set
		{
			if (captionColor == value)
				return;

			captionColor = value;
			Invalidate();
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		SciFiPaint.PaintBuffered(this, e.Graphics, g =>
		{
			// the chamfered path fill never reaches the four corners of its own bounding
			// rectangle - fill the real background there first, see SciFiPaint.FillParentTile
			SciFiPaint.FillParentTile(this, g);

			Rectangle bounds = ClientRectangle;
			Color glow = captionColor ?? Theme.BorderBright;

			g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
			using (var path = SciFiPaint.ChamferedPath(bounds))
			using (SolidBrush track = new(Theme.ProgressTrack))
				g.FillPath(track, path);

			int span = maximum - minimum;
			if (span > 0 && current > minimum && bounds.Width > 2)
			{
				int width = (int)((long)(bounds.Width - 2) * (current - minimum) / span);
				if (width > 0)
				{
					Rectangle fillRect = new(bounds.X + 1, bounds.Y + 1, width, bounds.Height - 2);
					using System.Drawing.Region clip = new(SciFiPaint.ChamferedPath(bounds));
					Region previousClip = g.Clip;
					g.Clip = clip;
					using (SolidBrush fill = new(Color.FromArgb(90, glow)))
						g.FillRectangle(fill, fillRect);
					g.Clip = previousClip;
				}
			}

			using (var path = SciFiPaint.ChamferedPath(bounds))
			using (Pen border = new(glow, 2f))
				g.DrawPath(border, path);

			if (caption.Length > 0)
			{
				using SolidBrush textBrush = new(captionColor ?? Theme.ProgressText);
				SciFiPaint.DrawLabel(g, caption, Font, textBrush, bounds, StringAlignment.Center, StringAlignment.Center);
			}
		});
	}
}
