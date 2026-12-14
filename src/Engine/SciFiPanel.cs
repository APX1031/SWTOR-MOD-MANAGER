using System.ComponentModel;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Chamfered-corner, cyan-bordered panel frame (SciFiPaint.DrawPanel) - wraps the change
/// list, the log, and group areas inside dialogs so they read as part of the same skin.
/// </summary>
public class SciFiPanel : Panel
{
	[Browsable(false)]
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public bool Glow { get; set; }

	public SciFiPanel()
	{
		// deliberately no ControlStyles.OptimizedDoubleBuffer - see SciFiPaint.PaintBuffered
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw,
			true);

		BackColor = Theme.Surface;
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		SciFiPaint.PaintBuffered(this, e.Graphics, g =>
		{
			// DrawPanel's chamfered fill never reaches the four corners of its own bounding
			// rectangle - fill the real background there first, see SciFiPaint.FillParentTile
			SciFiPaint.FillParentTile(this, g);
			SciFiPaint.DrawPanel(g, ClientRectangle, Glow);
		});
	}
}
