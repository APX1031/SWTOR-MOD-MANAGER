using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Fixes for the login errors players run into most often. Fully editable - the user can add
/// their own issues and fixes, saved to a text file next to the exe so it survives updates.
/// The Reset button lives here (rather than the main window) since fixing a login error is
/// usually the reason someone would need it.
/// </summary>
public class ClassicLoginTroubleshooterForm : Form
{
	private static readonly string FILE_NAME = ModManager.AppPaths.Data("troubleshooter_notes.txt"); // MOD MANAGER: kept in the mod manager folder, seeded from the File Changer copy
	private const string COMMUNITY_URL = "https://discord.com/channels/751218867258392696/1540570139764850718";

	private static readonly string DefaultNotes =
		"Error 964 (RepositorySync_error_StallTimeout)" + Environment.NewLine +
		"===============================================" + Environment.NewLine +
		"Switch to the PTS server, let it patch if it needs to, then switch back to Live, " +
		"let it re-patch, and proceed." + Environment.NewLine + Environment.NewLine +

		"Login Service Unavailable" + Environment.NewLine +
		"==========================" + Environment.NewLine +
		"Toggle your VPN off (ProtonVPN is recommended if you don't already have one), " +
		"hit the Reset button below, and try again." + Environment.NewLine + Environment.NewLine +

		"(Add your own issues and fixes below - this is saved to " + FILE_NAME + " next to the exe.)";

	private readonly NotesTextBox text;

	public ClassicLoginTroubleshooterForm(EventHandler onReset)
	{
		Text = "Login Troubleshooter";
		StartPosition = FormStartPosition.CenterParent;
		FormBorderStyle = FormBorderStyle.Sizable;
		MinimizeBox = false;
		MaximizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(640, 480);
		MinimumSize = new Size(480, 360);

		if (EmbeddedFonts.Loaded)
			Font = EmbeddedFonts.Get(EmbeddedFonts.BaseSize);

		Label info = new()
		{
			Dock = DockStyle.Top,
			Height = 34,
			Padding = new Padding(12, 10, 12, 0),
			Text = "Editable - your changes are saved to " + FILE_NAME + " and kept for next time."
		};

		text = new NotesTextBox
		{
			Dock = DockStyle.Fill,
			BorderStyle = BorderStyle.FixedSingle,
			Margin = new Padding(12),
			Text = LoadNotes()
		};

		LinkLabel communityLink = new()
		{
			Dock = DockStyle.Top,
			Height = 36,
			Padding = new Padding(12, 8, 12, 0),
			Text = "Found a fix of your own? Share your issue and solution with the community here.",
			LinkArea = new LinkArea(0, int.MaxValue)
		};
		communityLink.LinkClicked += (sender, e) =>
		{
			try
			{
				Process.Start(new ProcessStartInfo(COMMUNITY_URL) { UseShellExecute = true });
			}
			catch (Exception)
			{
				// nothing sensible to do if the user's system can't open a browser
			}
		};

		Button btnClose = new()
		{
			Text = "Close",
			DialogResult = DialogResult.OK,
			Size = new Size(90, 30),
			Margin = new Padding(6, 0, 0, 0)
		};
		Button btnSave = new()
		{
			Text = "Save notes",
			Size = new Size(100, 30),
			Margin = new Padding(6, 0, 0, 0)
		};
		Button btnReset = new()
		{
			Text = "Reset",
			Size = new Size(90, 30),
			Margin = new Padding(6, 0, 0, 0)
		};

		btnSave.Click += (sender, e) => SaveNotes();
		btnReset.Click += onReset;

		FlowLayoutPanel buttonBar = new()
		{
			Dock = DockStyle.Bottom,
			Height = 48,
			FlowDirection = FlowDirection.RightToLeft,
			Padding = new Padding(12, 9, 12, 9)
		};
		buttonBar.Controls.Add(btnClose);
		buttonBar.Controls.Add(btnSave);

		// Reset is a separate, deliberately unrelated action - kept apart from Close/Save
		// so it can't be clicked by accident while dismissing the dialog
		FlowLayoutPanel resetBar = new()
		{
			Dock = DockStyle.Bottom,
			Height = 40,
			FlowDirection = FlowDirection.LeftToRight,
			Padding = new Padding(12, 0, 12, 0)
		};
		resetBar.Controls.Add(btnReset);

		ToolTip toolTip = new();
		toolTip.SetToolTip(btnSave, "Saves your notes to " + FILE_NAME + ".");
		toolTip.SetToolTip(btnReset, "Manually clears the \"already patched\" state, the same reset that normally happens when the game starts.");
		toolTip.SetToolTip(btnClose, "Closes this window.");
		toolTip.SetToolTip(communityLink, "Opens the community Discord channel in your browser.");

		// docked controls are laid out from the end of the collection backwards,
		// so the Fill control has to be added first
		Controls.Add(text);
		Controls.Add(buttonBar);
		Controls.Add(resetBar);
		Controls.Add(communityLink);
		Controls.Add(info);

		AcceptButton = btnClose;
		CancelButton = btnClose;

		ClassicTheme.Apply(this);
		communityLink.LinkColor = ClassicTheme.Accent;

		// the title bar can only be themed once the window actually has a handle
		Shown += (sender, e) => ClassicTheme.ApplyTitleBar(this);
		FormClosing += (sender, e) => SaveNotes();
	}

	private static string LoadNotes()
	{
		try
		{
			if (File.Exists(FILE_NAME))
				return File.ReadAllText(FILE_NAME);
		}
		catch (Exception)
		{
			// fall through to the built-in defaults
		}
		return DefaultNotes;
	}

	private void SaveNotes()
	{
		try
		{
			File.WriteAllText(FILE_NAME, text.Text);
		}
		catch (Exception)
		{
			// saving notes is never worth crashing over
		}
	}
}
