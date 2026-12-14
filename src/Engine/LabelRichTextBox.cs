using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// A RichTextBox used purely to display multi-coloured, wrapping text (see lblPatchSummary) -
/// never actually edited. RichTextBox wraps a native Rich Edit control directly (it isn't an
/// owner-drawn UserControl), so ControlStyles.Selectable alone doesn't stop a mouse click from
/// reaching that native control and dropping a blinking caret in it - the click has to be
/// intercepted before it gets there.
/// </summary>
public class LabelRichTextBox : RichTextBox
{
	private const int WM_LBUTTONDOWN = 0x0201;
	private const int WM_LBUTTONDBLCLK = 0x0203;

	public LabelRichTextBox()
	{
		SetStyle(ControlStyles.Selectable, false);
		TabStop = false;
	}

	protected override void WndProc(ref Message m)
	{
		// A mouse click only takes focus (and drops a caret) because the native Rich
		// Edit control's own default handling of WM_LBUTTONDOWN calls SetFocus and
		// places the caret - swallowing the message here instead of forwarding it to
		// base.WndProc (which is what reaches that native handling) means neither ever
		// happens. Nothing here is ever meant to be clicked into, only read.
		if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
			return;

		base.WndProc(ref m);
	}
}
