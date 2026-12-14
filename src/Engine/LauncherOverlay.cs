using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.ComponentModel;

namespace FileChanger;

/// <summary>
/// Borderless click-through-free panel that floats over the launcher's PLAY button.
/// It never takes activation, so clicking it leaves the launcher as the foreground window.
/// </summary>
public class LauncherOverlay : Form
{
	public enum OverlayState
	{
		/// <summary>PLAY is still dark, the launcher is not finished.</summary>
		Waiting,

		/// <summary>PLAY has gone gold, the mods can be applied.</summary>
		Ready,

		/// <summary>Patching, showing a progress bar.</summary>
		Working
	}

	private const int WS_EX_TOOLWINDOW = 0x00000080;
	private const int WS_EX_NOACTIVATE = 0x08000000;

	private OverlayState state = OverlayState.Waiting;
	private int progressValue;
	private int progressMaximum = 100;
	private string caption = "";
	private bool hovered;
	private Font plateFont;
	private Font hintFont;

	public event EventHandler ApplyClicked;
	public event EventHandler DismissRequested;

	public LauncherOverlay()
	{
		FormBorderStyle = FormBorderStyle.None;
		ShowInTaskbar = false;
		TopMost = true;
		StartPosition = FormStartPosition.Manual;
		Enabled = true;

		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.OptimizedDoubleBuffer
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw,
			true);
	}

	/// <summary>Stops the overlay stealing focus from the launcher when it is shown.</summary>
	protected override bool ShowWithoutActivation => true;

	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams parameters = base.CreateParams;
			parameters.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
			return parameters;
		}
	}

	[Browsable(false)]
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public OverlayState State
	{
		get => state;
		set
		{
			if (state == value)
				return;

			state = value;
			hovered = false;
			Invalidate();
		}
	}

	[Browsable(false)]
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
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

	public void SetProgress(int value, int maximum)
	{
		progressMaximum = Math.Max(1, maximum);
		progressValue = Math.Min(Math.Max(value, 0), progressMaximum);
		Invalidate();
	}

	public void BeginWork()
	{
		progressValue = 0;
		progressMaximum = 100;
		caption = "PATCHING";
		State = OverlayState.Working;
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
		RebuildFonts();
	}

	private void RebuildFonts()
	{
		plateFont?.Dispose();
		hintFont?.Dispose();

		float size = Math.Max(8f, Height * 0.22f);
		plateFont = EmbeddedFonts.Get(size, FontStyle.Bold);
		hintFont = EmbeddedFonts.Get(Math.Max(6f, size * 0.5f));
	}

	protected override void OnMouseEnter(EventArgs e)
	{
		base.OnMouseEnter(e);
		if (state == OverlayState.Ready)
		{
			hovered = true;
			Invalidate();
		}
	}

	protected override void OnMouseLeave(EventArgs e)
	{
		base.OnMouseLeave(e);
		if (hovered)
		{
			hovered = false;
			Invalidate();
		}
	}

	protected override void OnMouseDown(MouseEventArgs e)
	{
		base.OnMouseDown(e);

		if (e.Button == MouseButtons.Right)
		{
			DismissRequested?.Invoke(this, EventArgs.Empty);
			return;
		}

		if (e.Button == MouseButtons.Left && state == OverlayState.Ready)
			ApplyClicked?.Invoke(this, EventArgs.Empty);
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		if (plateFont == null)
			RebuildFonts();

		Rectangle bounds = ClientRectangle;
		e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

		Color top;
		Color bottom;
		Color textColor;
		string text;

		switch (state)
		{
			case OverlayState.Ready:
				top = hovered ? Color.FromArgb(120, 220, 130) : Color.FromArgb(86, 186, 96);
				bottom = hovered ? Color.FromArgb(64, 168, 78) : Color.FromArgb(42, 132, 56);
				textColor = Color.FromArgb(16, 32, 18);
				text = "APPLY MODS";
				break;

			case OverlayState.Working:
				top = Color.FromArgb(46, 46, 46);
				bottom = Color.FromArgb(28, 28, 28);
				textColor = Color.FromArgb(238, 238, 238);
				text = caption.Length > 0 ? caption : "PATCHING";
				break;

			default:
				top = Color.FromArgb(72, 66, 44);
				bottom = Color.FromArgb(52, 47, 32);
				textColor = Color.FromArgb(150, 144, 122);
				text = "APPLY MODS";
				break;
		}

		using (LinearGradientBrush plate = new(bounds, top, bottom, LinearGradientMode.Vertical))
			e.Graphics.FillRectangle(plate, bounds);

		if (state == OverlayState.Working && progressMaximum > 0)
		{
			int width = (int)((long)bounds.Width * progressValue / progressMaximum);
			if (width > 0)
			{
				using SolidBrush fill = new(Color.FromArgb(60, 150, 70));
				e.Graphics.FillRectangle(fill, new Rectangle(0, 0, width, bounds.Height));
			}
		}

		using (Pen border = new(state == OverlayState.Ready ? Color.FromArgb(180, 240, 190) : Color.FromArgb(96, 92, 76), 2f))
			e.Graphics.DrawRectangle(border, new Rectangle(1, 1, bounds.Width - 2, bounds.Height - 2));

		TextRenderer.DrawText(
			e.Graphics,
			text,
			plateFont,
			bounds,
			textColor,
			TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

		if (state != OverlayState.Working)
		{
			Rectangle hintArea = new(0, bounds.Height - (bounds.Height / 4) - 2, bounds.Width - 6, bounds.Height / 4);
			TextRenderer.DrawText(
				e.Graphics,
				"right click to hide",
				hintFont,
				hintArea,
				Color.FromArgb(150, textColor),
				TextFormatFlags.Right | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			plateFont?.Dispose();
			hintFont?.Dispose();
		}
		base.Dispose(disposing);
	}
}
