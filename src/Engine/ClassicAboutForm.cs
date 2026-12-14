using System;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>What this tool is, and who built it.</summary>
public class ClassicAboutForm : Form
{
	public ClassicAboutForm()
	{
		Text = "About";
		StartPosition = FormStartPosition.CenterParent;
		FormBorderStyle = FormBorderStyle.FixedDialog;
		MinimizeBox = false;
		MaximizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(480, 380);

		if (EmbeddedFonts.Loaded)
			Font = EmbeddedFonts.Get(EmbeddedFonts.BaseSize);

		Label title = new()
		{
			Text = "SWTOR File Changer - PM Branch",
			AutoSize = true,
			Location = new Point(20, 18),
			Font = new Font(Font, FontStyle.Bold)
		};

		RichTextBox text = new()
		{
			Location = new Point(20, 50),
			Size = new Size(440, 280),
			ReadOnly = true,
			BorderStyle = BorderStyle.None
		};
		text.Text =
			"A tool that patches SWTOR's asset archives (.tor files), replacing textures, FX, " +
			"nodes and other game files with ones you supply, based on a list of entries in " +
			"settings.txt." + Environment.NewLine + Environment.NewLine +

			"Full credits to:" + Environment.NewLine + Environment.NewLine +
			"Original 1.0 by SWTOR fan" + Environment.NewLine +
			"Decompiled and updated for 64-bit by hackbackwards" + Environment.NewLine +
			"GFX support by fyonlecg" + Environment.NewLine +
			"Refactor and .NET migration by Randomno" + Environment.NewLine +
			"PM Upgrade by Phil McKrakin";

		Button btnClose = new()
		{
			Text = "Close",
			DialogResult = DialogResult.OK,
			Location = new Point(378, 338),
			Size = new Size(90, 30)
		};

		ToolTip toolTip = new();
		toolTip.SetToolTip(btnClose, "Closes this window.");

		Controls.Add(title);
		Controls.Add(text);
		Controls.Add(btnClose);

		AcceptButton = btnClose;
		CancelButton = btnClose;

		ClassicTheme.Apply(this);
		title.ForeColor = ClassicTheme.Foreground;
		Shown += (sender, e) => ClassicTheme.ApplyTitleBar(this);
	}
}
