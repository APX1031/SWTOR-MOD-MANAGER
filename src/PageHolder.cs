using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModManager;

// What is under the tabs: one page that fills it, or two side by side (SPLIT VIEW) with a grip between them.
// The pages never change parent, so nothing in them is made again when the view changes.
sealed class PageHolder : Panel
{
	public Control LeftPage { get; private set; }
	public Control RightPage { get; private set; }   // null: LeftPage fills it
	public event Action<double> ShareChanged;    // let go of the grip
	double share = 0.5;                          // of the width, for the left one
	bool drag;
	int grab;

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);
	int Grip => S(6);

	public PageHolder() { BackColor = Skin.Bg; DoubleBuffered = true; }

	public double Share
	{
		get => share;
		set { share = double.IsFinite(value) ? Math.Clamp(value, 0.1, 0.9) : 0.5; Arrange(); }
	}

	public void Show(Control left, Control right)
	{
		(LeftPage, RightPage) = (left, right);
		SuspendLayout();
		Arrange();   // (first the sizes, then into view: a page isn't drawn in its old size)
		foreach (Control c in Controls.Cast<Control>().ToList()) if (c == left || c == right) c.Visible = true;
		foreach (Control c in Controls.Cast<Control>().ToList()) if (c != left && c != right) c.Visible = false;
		ResumeLayout(false);
		Invalidate();
	}

	// Where the left one ends. Neither gets narrower than its page can be, as long as the window has the room
	int Edge
	{
		get
		{
			int room = Width - Grip, least = Math.Min(S(500), room / 2);
			return Math.Clamp((int)Math.Round(room * share), least, Math.Max(least, room - least));
		}
	}

	void Arrange()
	{
		if (Width < S(50) || Height < S(20)) return;   // (minimized)
		if (LeftPage == null) { foreach (Control c in Controls) c.Bounds = ClientRectangle; return; }   // before the first Show
		if (RightPage == null) { LeftPage.Bounds = ClientRectangle; return; }
		int edge = Edge;
		LeftPage.SetBounds(0, 0, edge, Height);
		RightPage.SetBounds(edge + Grip, 0, Width - edge - Grip, Height);
	}

	protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Arrange(); }

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		if (RightPage == null) return;
		int x = Edge + Grip / 2, y = Height / 2;
		using var b = new SolidBrush(drag ? Skin.Accent : Skin.Dim);
		for (int i = -2; i <= 2; i++) e.Graphics.FillRectangle(b, x - S(1), y + i * S(7), S(2), S(3));
	}

	// (the grip is the only part of this panel that isn't under a page)
	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		Cursor = RightPage != null ? Cursors.VSplit : Cursors.Default;
		if (!drag) return;
		Share = (e.X - grab) / (double)Math.Max(1, Width - Grip);
		Invalidate();
		Update();
	}
	protected override void OnMouseDown(MouseEventArgs e)
	{
		base.OnMouseDown(e);
		if (e.Button != MouseButtons.Left || RightPage == null) return;
		if (e.Clicks == 2) { Share = 0.5; Invalidate(); ShareChanged?.Invoke(share); return; }
		drag = true;
		grab = e.X - Edge;
		Invalidate();
	}
	protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); End(); }
	protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) End(); }
	void End()
	{
		if (!drag) return;
		drag = false;
		share = Edge / (double)Math.Max(1, Width - Grip);   // where it stopped, not where the mouse went
		Invalidate();
		ShareChanged?.Invoke(share);
	}

	internal Point TestGrip => new(Edge + Grip / 2, S(20));
}

// Tells which page the mouse was pressed in. A click on something that takes no focus counts too
sealed class PageClicks : IMessageFilter
{
	readonly Action<Control> pressed;
	public PageClicks(Action<Control> pressed) => this.pressed = pressed;

	public bool PreFilterMessage(ref Message m)
	{
		if (m.Msg is 0x201 or 0x204 && Control.FromChildHandle(m.HWnd) is { } c) pressed(c);   // left, right
		return false;
	}
}
