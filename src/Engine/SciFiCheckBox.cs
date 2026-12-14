using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Owner-drawn checkbox using Checkbox_Checked/Unchecked.png plus themed label text. A plain
/// Control rather than a CheckBox subclass - CheckBox/ButtonBase has its own internal AutoSize
/// handling that kept silently re-asserting a stale computed Size whenever this class's Size
/// was set explicitly (even with AutoSize off), which is what was causing rows built from these
/// controls to intermittently render clipped, wrapped, or with a control missing entirely. A
/// bare Control has none of that machinery to fight with.
/// </summary>
public class SciFiCheckBox : Control
{
	private const int GlyphSize = 22;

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
			isChecked = value;
			Invalidate();
			CheckedChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public SciFiCheckBox()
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
		Checked = !Checked;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.KeyCode == Keys.Space)
		{
			Checked = !Checked;
			e.Handled = true;
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		SciFiPaint.PaintBuffered(this, e.Graphics, g =>
		{
			SciFiPaint.FillParentTile(this, g);

			Bitmap icon = UIAssets.Get(Checked ? "icons/Checkbox_Checked" : "icons/Checkbox_Unchecked");
			int y = (Height - GlyphSize) / 2;

			if (icon != null)
			{
				g.DrawImage(icon, new Rectangle(0, y, GlyphSize, GlyphSize));
			}
			else
			{
				using SolidBrush fill = new(Checked ? Theme.Accent : Theme.Surface);
				g.FillRectangle(fill, 0, y, GlyphSize, GlyphSize);
				using Pen border = new(Theme.Border);
				g.DrawRectangle(border, 0, y, GlyphSize - 1, GlyphSize - 1);
			}

			using (SolidBrush textBrush = new(Enabled ? Theme.Foreground : Theme.Subtle))
				SciFiPaint.DrawLabel(g, Text, Font, textBrush, new Rectangle(GlyphSize + 6, 0, Width - GlyphSize - 6, Height));
		});
	}
}
