using System;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>What this tool is, and who built it.</summary>
public class AboutForm : SciFiForm
{
	public AboutForm()
	{
		Text = "About";
		StartPosition = FormStartPosition.CenterParent;
		MinimizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(480, 380);
		ReserveTitleBar();

		Label title = new()
		{
			Text = "SWTOR File Changer - PM Branch",
			AutoSize = true,
			Location = new Point(20, 18),
			Font = new Font(Font, FontStyle.Bold),
			ForeColor = Theme.Accent,
			BackColor = Color.Transparent
		};

		LabelRichTextBox text = new()
		{
			Location = new Point(20, 50),
			Size = new Size(440, 280),
			ReadOnly = true,
			BorderStyle = BorderStyle.None,
			BackColor = Theme.Background,
			ForeColor = Theme.Subtle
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

		SciFiButton btnClose = new()
		{
			Text = "Close",
			DialogResult = DialogResult.OK,
			Location = new Point(378, 338),
			Size = new Size(90, 30)
		};

		ToolTip toolTip = new();
		toolTip.SetToolTip(btnClose, "Closes this window.");

		ContentPanel.Controls.Add(title);
		ContentPanel.Controls.Add(text);
		ContentPanel.Controls.Add(btnClose);

		AcceptButton = btnClose;
		CancelButton = btnClose;
	}
}
