using System;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Drop-in for MessageBox.Show that never plays the Windows sound tied to the icon
/// (MessageBoxIcon.Warning/Error/Information/Question all trigger one via MessageBeep, and
/// there is no flag on the real MessageBox to suppress it). Draws the same icon by hand and
/// returns the same DialogResult values, so call sites only need the type name changed.
/// </summary>
public class ClassicSilentMessageBox : Form
{
	private readonly Icon icon;

	private ClassicSilentMessageBox(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
	{
		Text = caption;
		FormBorderStyle = FormBorderStyle.FixedDialog;
		StartPosition = FormStartPosition.CenterParent;
		MinimizeBox = false;
		MaximizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(420, 160);
		MaximumSize = new Size(700, 2000);

		if (EmbeddedFonts.Loaded)
			Font = EmbeddedFonts.Get(EmbeddedFonts.BaseSize);

		this.icon = IconFor(icon);

		Label message = new()
		{
			Text = text,
			Location = new Point(this.icon == null ? 20 : 66, 20),
			Size = new Size(this.icon == null ? 380 : 334, 0),
			AutoSize = false,
			MaximumSize = new Size(600, 0)
		};

		// measure the wrapped text, then size the window (and re-flow the label) to fit it
		Size measured = TextRenderer.MeasureText(text, Font, new Size(message.Width, int.MaxValue), TextFormatFlags.WordBreak);
		message.Height = measured.Height + 8;

		int contentBottom = message.Bottom + 20;
		FlowLayoutPanel buttonBar = new()
		{
			Location = new Point(0, contentBottom),
			Size = new Size(ClientSize.Width, 46),
			FlowDirection = FlowDirection.RightToLeft,
			Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom
		};

		AddButtons(buttonBar, buttons);

		ClientSize = new Size(Math.Max(420, message.Right + 20), contentBottom + buttonBar.Height + 4);

		Controls.Add(message);
		Controls.Add(buttonBar);

		ClassicTheme.Apply(this);
		Shown += (sender, e) => ClassicTheme.ApplyTitleBar(this);
	}

	private void AddButtons(FlowLayoutPanel bar, MessageBoxButtons buttons)
	{
		switch (buttons)
		{
			case MessageBoxButtons.YesNo:
				AddButton(bar, "No", DialogResult.No, isDefault: false);
				AddButton(bar, "Yes", DialogResult.Yes, isDefault: true);
				break;
			case MessageBoxButtons.YesNoCancel:
				AddButton(bar, "Cancel", DialogResult.Cancel, isDefault: false);
				AddButton(bar, "No", DialogResult.No, isDefault: false);
				AddButton(bar, "Yes", DialogResult.Yes, isDefault: true);
				break;
			case MessageBoxButtons.OKCancel:
				AddButton(bar, "Cancel", DialogResult.Cancel, isDefault: false);
				AddButton(bar, "OK", DialogResult.OK, isDefault: true);
				break;
			default:
				AddButton(bar, "OK", DialogResult.OK, isDefault: true);
				break;
		}
	}

	private void AddButton(FlowLayoutPanel bar, string text, DialogResult result, bool isDefault)
	{
		Button button = new()
		{
			Text = text,
			DialogResult = result,
			Size = new Size(90, 30),
			Margin = new Padding(6, 8, 6, 0)
		};
		bar.Controls.Add(button);

		if (isDefault)
			AcceptButton = button;
		if (result == DialogResult.Cancel || result == DialogResult.No)
			CancelButton = button;
	}

	private static Icon IconFor(MessageBoxIcon icon)
	{
		switch (icon)
		{
			case MessageBoxIcon.Warning:
				return SystemIcons.Warning;
			case MessageBoxIcon.Error:
				return SystemIcons.Hand;
			case MessageBoxIcon.Information:
				return SystemIcons.Information;
			case MessageBoxIcon.Question:
				return SystemIcons.Question;
			default:
				return null;
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		if (icon != null)
			e.Graphics.DrawIcon(icon, new Rectangle(20, 20, 32, 32));
	}

	/// <summary>Same call shape as MessageBox.Show(owner, text, caption, buttons, icon) - no sound.</summary>
	public static DialogResult Show(IWin32Window owner, string text, string caption,
		MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
		MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
	{
		using ClassicSilentMessageBox box = new(text, caption, buttons, icon);

		// MessageBoxDefaultButton.Button2 means "default to the safer/cancel-ish choice",
		// which for YesNo is No - flip the accept/cancel buttons to match.
		if (defaultButton == MessageBoxDefaultButton.Button2 && box.CancelButton is Button cancel)
		{
			box.AcceptButton = cancel;
		}

		return owner is Form ownerForm ? box.ShowDialog(ownerForm) : box.ShowDialog();
	}
}
