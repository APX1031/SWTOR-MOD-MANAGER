using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ModManager;

// A panel that paints an animated golden glow around one of its child controls (OPEN LAUNCHER).
// The glow lives in the panel's own pixels just outside the child, so the child itself is untouched:
// a slow pulse that drifts between amber and pale gold.
// A disabled target gets a faint, still glow.
sealed class GlowPanel : Panel
{
	public Control Target { get; set; }
	readonly System.Windows.Forms.Timer timer = new() { Interval = 33 };
	readonly Stopwatch clock = Stopwatch.StartNew();

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);
	int Reach => S(18);

	public GlowPanel()
	{
		DoubleBuffered = true;
		SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
		timer.Tick += (_, _) =>
		{
			if (Target != null && Target.Visible && !IsDisposed)
				Invalidate(Rectangle.Inflate(Target.Bounds, Reach + S(4), Reach + S(4)), false);
		};
		timer.Start();
	}

	static Color Lerp(Color a, Color b, float t) =>
		Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

	static GraphicsPath Round(RectangleF r, float radius)
	{
		var p = new GraphicsPath();
		float d = Math.Max(1f, radius * 2);
		p.AddArc(r.X, r.Y, d, d, 180, 90);
		p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
		p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
		p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
		p.CloseFigure();
		return p;
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		if (Target == null || !Target.Visible) return;
		var g = e.Graphics;
		g.SmoothingMode = SmoothingMode.AntiAlias;
		double t = clock.Elapsed.TotalSeconds;
		var r = Target.Bounds;
		bool on = Target.Enabled;

		float pulse = on ? (float)(0.6 + 0.4 * Math.Sin(t * 0.72)) : 0.22f;
		// DEVKIT: amber drifting to pale gold. Plain themes: the theme's glow colour drifting to a lighter shade.
		Color baseGlow = Skin.P.Glow;
		Color light = Skin.Devkit ? Color.FromArgb(255, 228, 130) : ControlPaint.Light(baseGlow, 0.6f);
		Color gold = on
			? Lerp(Skin.Devkit ? Color.FromArgb(255, 170, 0) : baseGlow, light, (float)(0.5 + 0.5 * Math.Sin(t * 0.39)))
			: Skin.Devkit ? Color.FromArgb(150, 110, 20) : Skin.Faint;

		// soft halo: concentric rounded outlines, strongest next to the button
		int layers = Reach;
		for (int i = layers; i >= 1; i--)
		{
			float f = 1f - (i - 1f) / layers;
			int a = (int)(pulse * 210 * f * f);
			if (a <= 0) continue;
			using var path = Round(RectangleF.Inflate(r, i - 0.5f, i - 0.5f), S(3) + i);
			using var p = new Pen(Color.FromArgb(a, gold), 2f);
			g.DrawPath(p, path);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) timer.Dispose();
		base.Dispose(disposing);
	}
}
