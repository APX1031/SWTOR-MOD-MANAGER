using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModManager;

// Small dark prompt: one or more single-line fields (rename, add note, new category, ...).
sealed class InputDialog : Form
{
	readonly List<TextBox> boxes = new();

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public InputDialog(string caption, string heading, string hint, params (string Label, string Value)[] fields)
	{
		Text = Skin.Caption(caption);
		AutoScaleMode = AutoScaleMode.Dpi;
		BackColor = Skin.Bg;
		ForeColor = Skin.Text;
		Font = Skin.Mono(9f);
		FormBorderStyle = FormBorderStyle.FixedDialog;
		MinimizeBox = MaximizeBox = false;
		ShowInTaskbar = false;
		StartPosition = FormStartPosition.CenterParent;
		KeyPreview = true;

		int w = S(620), x = S(20), y = S(16);

		var head = new Label { Text = heading, Font = Skin.DisplayFont(14f), ForeColor = Skin.Amber, AutoSize = false, Location = new Point(x, y), Size = new Size(w - x * 2, S(30)) };
		Controls.Add(head);
		y += S(34);
		if (!string.IsNullOrEmpty(hint))
		{
			var h = new Label { Tag = "data", Text = hint, ForeColor = Skin.Dim, Font = Skin.Mono(8f), AutoSize = false, Location = new Point(x, y), Size = new Size(w - x * 2, S(34)) };
			Controls.Add(h);
			y += S(38);
		}

		foreach (var (label, value) in fields)
		{
			Controls.Add(new Label { Text = label, ForeColor = Skin.Dim, Font = Skin.Mono(7.5f, FontStyle.Bold), AutoSize = false, Location = new Point(x, y), Size = new Size(w - x * 2, S(16)) });
			y += S(18);
			var tb = new TextBox { Text = value ?? "", Location = new Point(x, y), Width = w - x * 2 };
			Skin.StyleInput(tb);
			Controls.Add(tb);
			boxes.Add(tb);
			y += tb.Height + S(12);
		}

		var ok = new Button { Text = "SAVE", DialogResult = DialogResult.OK, Size = new Size(S(110), S(30)) };
		var cancel = new Button { Text = "CANCEL", DialogResult = DialogResult.Cancel, Size = new Size(S(110), S(30)) };
		Skin.StyleButton(ok, Skin.Amber);
		Skin.StyleButton(cancel, Skin.Dim);
		y += S(4);
		cancel.Location = new Point(w - x - cancel.Width, y);
		ok.Location = new Point(cancel.Left - S(10) - ok.Width, y);
		Controls.Add(ok);
		Controls.Add(cancel);
		AcceptButton = ok;
		CancelButton = cancel;
		ClientSize = new Size(w, y + ok.Height + S(18));
		Skin.ApplyLabels(this);
	}

	public string Value(int i = 0) => boxes[i].Text;

	protected override void OnShown(EventArgs e)
	{
		base.OnShown(e);
		Skin.DarkChrome(Handle);
		if (boxes.Count > 0) { boxes[0].Focus(); boxes[0].SelectAll(); }
	}

	public static string Ask(IWin32Window owner, string caption, string heading, string hint, string label, string value)
	{
		using var d = new InputDialog(caption, heading, hint, (label, value));
		return d.ShowDialog(owner) == DialogResult.OK ? d.Value() : null;
	}
}
