using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Owner-drawn button. Two modes: given an asset prefix (e.g. "buttons/Btn_Options"), draws
/// the real Normal/Hover/Pressed/Disabled art at its native size for the 8 buttons the asset
/// pack covers; otherwise falls back to the procedural chamfered style (SciFiPaint) shared by
/// every other button in the app.
/// </summary>
public class SciFiButton : Button
{
	private readonly Bitmap normal, hover, pressed, disabledImage;
	private bool hovered;
	private bool isPressed;

	public SciFiButton() : this(null)
	{
	}

	public SciFiButton(string assetPrefix)
	{
		// deliberately no ControlStyles.OptimizedDoubleBuffer - see SciFiPaint.PaintBuffered
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw,
			true);

		FlatStyle = FlatStyle.Flat;
		FlatAppearance.BorderSize = 0;
		ForeColor = Theme.Foreground;

		if (assetPrefix != null)
		{
			normal = UIAssets.Get(assetPrefix + "_Normal");
			hover = UIAssets.Get(assetPrefix + "_Hover");
			pressed = UIAssets.Get(assetPrefix + "_Pressed");
			disabledImage = UIAssets.Get(assetPrefix + "_Disabled");

			if (normal != null)
				Size = normal.Size;
		}

		MouseEnter += (sender, e) => { hovered = true; Invalidate(); };
		MouseLeave += (sender, e) => { hovered = false; Invalidate(); };
		MouseDown += (sender, e) => { isPressed = true; Invalidate(); };
		MouseUp += (sender, e) => { isPressed = false; Invalidate(); };
		EnabledChanged += (sender, e) => Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		SciFiPaint.PaintBuffered(this, e.Graphics, g =>
		{
			// both the asset art and the procedural chamfered shape leave their four corner
			// triangles unpainted (transparent PNG corners; a chamfered GraphicsPath fill
			// simply never reaches the corners of its own bounding rectangle) - painting the
			// real background first means those corners show the correct hex tile instead of
			// whatever stale pixels happened to already be on screen there
			SciFiPaint.FillParentTile(this, g);

			if (normal != null)
			{
				Bitmap image = !Enabled ? disabledImage : isPressed ? pressed : hovered ? hover : normal;
				g.DrawImage(image ?? normal, new Rectangle(0, 0, Width, Height));
				return;
			}

			SciFiPaint.DrawButton(g, ClientRectangle, Text, Font, Enabled, hovered, isPressed);
		});
	}
}
