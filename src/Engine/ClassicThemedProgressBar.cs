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
public class ClassicThemedProgressBar : Control
{
	private int minimum;
	private int maximum = 100;
	private int current;
	private string caption = "";
	private Color? captionColor;

	public ClassicThemedProgressBar()
	{
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.OptimizedDoubleBuffer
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
			maximum = Math.Max(value, minimum);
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

	/// <summary>Colour for the caption text. Null falls back to ClassicTheme.ProgressText.</summary>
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
		Rectangle bounds = ClientRectangle;

		using (SolidBrush track = new(ClassicTheme.ProgressTrack))
			e.Graphics.FillRectangle(track, bounds);

		int span = maximum - minimum;
		if (span > 0 && current > minimum && bounds.Width > 2)
		{
			int width = (int)((long)(bounds.Width - 2) * (current - minimum) / span);
			if (width > 0)
			{
				using SolidBrush fill = new(ClassicTheme.ProgressFill);
				e.Graphics.FillRectangle(fill, new Rectangle(bounds.X + 1, bounds.Y + 1, width, bounds.Height - 2));
			}
		}

		using (Pen border = new(ClassicTheme.Border))
			e.Graphics.DrawRectangle(border, new Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1));

		if (caption.Length > 0)
		{
			TextRenderer.DrawText(
				e.Graphics,
				caption,
				Font,
				bounds,
				captionColor ?? ClassicTheme.ProgressText,
				TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
		}
	}
}
