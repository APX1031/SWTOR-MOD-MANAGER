using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModManager;

// A message box in the mod manager's own look (Skin palette, display font, styled buttons, dark title bar)
// instead of the stock Windows one. Optional scrolling list for "these files / these mods" popups.
// Silent: no Windows sound, like the engine's SilentMessageBox.
sealed class SkinDialog : Form
{
	public readonly record struct Choice(string Text, DialogResult Result, Color Accent);

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	SkinDialog(string caption, string heading, Color accent, string body, IReadOnlyList<string> items, string footer, Choice[] choices)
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

		int w = S(660), x = S(22), y = S(14), inner = w - x * 2;

		// accent bar along the top, like the section captions
		var bar = new Panel { BackColor = accent, Location = new Point(0, 0), Size = new Size(w, S(3)) };
		Controls.Add(bar);
		y += S(4);

		var head = new Label { Text = heading, Font = Skin.DisplayFont(14f), ForeColor = accent, AutoSize = false, Location = new Point(x, y), Size = new Size(inner, S(30)) };
		Controls.Add(head);
		y += S(36);

		Label Para(string text, Color color)
		{
			var l = new Label { Tag = "data", Text = text, ForeColor = color, Font = Skin.Mono(9f), AutoSize = false, Location = new Point(x, y) };
			var size = TextRenderer.MeasureText(text, l.Font, new Size(inner, int.MaxValue), TextFormatFlags.WordBreak);
			l.Size = new Size(inner, size.Height + S(4));
			Controls.Add(l);
			y += l.Height + S(10);
			return l;
		}

		if (!string.IsNullOrEmpty(body)) Para(body, Skin.Text);

		if (items != null && items.Count > 0)
		{
			var list = new ListBox
			{
				Location = new Point(x, y),
				Width = inner,
				Height = S(Math.Clamp(items.Count, 3, 12) * 17 + 8),
				BorderStyle = BorderStyle.FixedSingle,
				BackColor = Skin.P.ConsoleBg,
				ForeColor = Skin.Text,
				Font = Skin.Code(9f),
				SelectionMode = SelectionMode.None,
				IntegralHeight = false,
				TabStop = false,
			};
			list.Items.AddRange(items.Cast<object>().ToArray());
			Controls.Add(list);
			HandleCreated += (_, _) => Skin.DarkScrollbars(list.Handle);
			y += list.Height + S(12);
		}

		if (!string.IsNullOrEmpty(footer)) Para(footer, Skin.Dim);

		// buttons, right-aligned, first choice is the default
		y += S(2);
		int bx = w - x;
		var buttons = new List<Button>();
		foreach (var c in Enumerable.Reverse(choices))
		{
			var b = new Button { Text = c.Text, DialogResult = c.Result, AutoSize = false };
			b.Size = new Size(Math.Max(S(110), TextRenderer.MeasureText(c.Text, Skin.Mono(9f, FontStyle.Bold)).Width + S(28)), S(30));
			Skin.StyleButton(b, c.Accent);
			bx -= b.Width;
			b.Location = new Point(bx, y);
			bx -= S(10);
			Controls.Add(b);
			buttons.Insert(0, b);
		}
		AcceptButton = buttons[0];
		CancelButton = buttons.FirstOrDefault(b => b.DialogResult == DialogResult.Cancel) ?? buttons[^1];
		ClientSize = new Size(w, y + S(30) + S(18));
		Skin.ApplyLabels(this);
	}

	protected override void OnShown(EventArgs e)
	{
		base.OnShown(e);
		Skin.DarkChrome(Handle);
		(AcceptButton as Control)?.Focus();
	}

	public static DialogResult Show(IWin32Window owner, string caption, string heading, Color accent, string body,
		IReadOnlyList<string> items, string footer, params Choice[] choices)
	{
		if (choices == null || choices.Length == 0) choices = new[] { new Choice("OK", DialogResult.OK, Skin.Accent) };
		using var d = new SkinDialog(caption, heading, accent, body, items, footer, choices);
		return owner == null ? d.ShowDialog() : d.ShowDialog(owner);
	}
}
