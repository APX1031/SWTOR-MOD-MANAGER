using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Owner-drawn radio button using Radio_Active/Inactive.png plus themed label text. A plain
/// Control rather than a RadioButton subclass - see SciFiCheckBox for why: ButtonBase's own
/// internal AutoSize handling kept fighting an explicitly-set Size, which is what was making
/// this row render clipped, wrapped, or with a control missing entirely. Exclusivity within a
/// group (only one sibling checked at a time) is reimplemented directly below since a bare
/// Control doesn't provide RadioButton's built-in version of it.
/// </summary>
public class SciFiRadioButton : Control
{
	// matches Radio_Active.png/Radio_Inactive.png's actual 24x24 size - drawing at anything
	// else forces a non-uniform GDI+ resample of a thin circular ring that made it look like
	// a lopsided/half-filled dial instead of a clean circle
	private const int GlyphSize = 24;

	private bool isChecked;

	public event EventHandler CheckedChanged;

	[DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
	public bool Checked
	{
		get => isChecked;
		set
		{
			if (isChecked == value)
				return;

			if (value && Parent != null)
			{
				// only one sibling in the same parent can be checked at a time, exactly like
				// the framework's own RadioButton grouping (by container, not an explicit group)
				foreach (Control sibling in Parent.Controls)
				{
					if (sibling is SciFiRadioButton other && other != this)
						other.Checked = false;
				}
			}

			isChecked = value;
			Invalidate();
			CheckedChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public SciFiRadioButton()
	{
		// deliberately no ControlStyles.OptimizedDoubleBuffer - see SciFiPaint.PaintBuffered
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw
			| ControlStyles.Selectable,
			true);

		ForeColor = Theme.Foreground;

		// only used as a fallback fill if the hex tile asset fails to load - see
		// SciFiPaint.FillParentTile, which is what actually paints behind this control normally
		BackColor = Theme.Background;

		TabStop = true;
		Cursor = Cursors.Hand;
		Size = GetPreferredSize(Size.Empty);
	}

	public override Size GetPreferredSize(Size proposedSize)
	{
		SizeF textSize = SciFiPaint.MeasureLabel(Text, Font);
		return new Size(
			GlyphSize + 6 + (int)Math.Ceiling(textSize.Width) + 2,
			Math.Max(GlyphSize, (int)Math.Ceiling(textSize.Height)));
	}

	protected override void OnClick(EventArgs e)
	{
		base.OnClick(e);
		if (!Checked)
			Checked = true;
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		SciFiPaint.PaintBuffered(this, e.Graphics, g =>
		{
			SciFiPaint.FillParentTile(this, g);

			Bitmap icon = UIAssets.Get(Checked ? "icons/Radio_Active" : "icons/Radio_Inactive");
			int y = (Height - GlyphSize) / 2;

			if (icon != null)
			{
				g.DrawImage(icon, new Rectangle(0, y, GlyphSize, GlyphSize));
			}
			else
			{
				g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
				using SolidBrush fill = new(Checked ? Theme.Accent : Theme.Surface);
				g.FillEllipse(fill, 0, y, GlyphSize, GlyphSize);
				using Pen border = new(Theme.Border);
				g.DrawEllipse(border, 0, y, GlyphSize - 1, GlyphSize - 1);
			}

			using (SolidBrush textBrush = new(Enabled ? Theme.Foreground : Theme.Subtle))
				SciFiPaint.DrawLabel(g, Text, Font, textBrush, new Rectangle(GlyphSize + 6, 0, Width - GlyphSize - 6, Height));
		});
	}
}
