using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// settings.txt formatting reference, plus the legacy archive-maintenance buttons (Restore
/// backup, Extract file, Extract node) that used to live on the main window. Their click
/// handlers still live on ClassicGUI - this form's buttons are wired straight to them.
/// </summary>
public class ClassicHelpForm : Form
{
	private const string JEDIPEDIA_URL = "https://swtor.jedipedia.net/reader";

	public ClassicHelpForm(EventHandler onRestoreBackup, EventHandler onExtractFile, EventHandler onExtractNode)
	{
		Text = "Help";
		StartPosition = FormStartPosition.CenterParent;
		FormBorderStyle = FormBorderStyle.Sizable;
		MinimizeBox = false;
		MaximizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(720, 580);
		MinimumSize = new Size(560, 420);

		if (EmbeddedFonts.Loaded)
			Font = EmbeddedFonts.Get(EmbeddedFonts.BaseSize);

		RichTextBox text = new()
		{
			Dock = DockStyle.Fill,
			ReadOnly = true,
			BorderStyle = BorderStyle.None,
			Margin = new Padding(12)
		};
		text.Text =
			"settings.txt line formats" + Environment.NewLine +
			"==========================" + Environment.NewLine + Environment.NewLine +

			"replace /resources/art/fx/fxspec/mtx/weapon_tuning/ORIGINAL_FILE.fxspec REPLACEMENT_FILE.fxspec" + Environment.NewLine +
			"- FXSPEC files can be found in SWTOR_MAIN_ART_FX_1.TOR" + Environment.NewLine + Environment.NewLine +

			"replacenode ORIGINAL_NODE_PATH REPLACEMENT_NODE_FILE.node" + Environment.NewLine +
			"- Only the replacement file needs .node at the end, do not add it to the source node." + Environment.NewLine +
			"- Replacement nodes can be downloaded with Jedipedia's File Reader using SWTOR_main_global_1.tor" + Environment.NewLine +
			"  and the NODES tab. Node names can be found in entries via the Database browser." + Environment.NewLine + Environment.NewLine +

			"replacewem WEM_ID REPLACEMENT_FILE.wem" + Environment.NewLine +
			"replacewem WEM_ID OTHER_GAME_WEM_ID" + Environment.NewLine +
			"- Swaps a sound effect by its Wwise WEM id (the number RingingBloom shows for each WEM)." + Environment.NewLine +
			"- The sound bank does not need to be named: every bank holding that id is patched, and" + Environment.NewLine +
			"  streamed sounds (/resources/bnk2/streamed/ID.wem) are handled too." + Environment.NewLine +
			"- Use another bare id as the replacement to swap one game sound for another, no file needed." + Environment.NewLine +
			"- Extract file accepts a WEM id to save that sound into the extracted folder." + Environment.NewLine + Environment.NewLine +

			"General notes" + Environment.NewLine +
			"=============" + Environment.NewLine +
			"- Lines starting with ; or # are comments and are never patched - use them to disable an entry." + Environment.NewLine +
			"- Every \"replace\" line needs a game path AND a replacement filename. A line with only the game " + Environment.NewLine +
			"  path and nothing after it can never do anything, and is flagged in the change list." + Environment.NewLine +
			"- Replacement files belong in the \"files\" folder next to the exe." + Environment.NewLine + Environment.NewLine +

			"Buttons below (legacy)" + Environment.NewLine +
			"=======================" + Environment.NewLine +
			"Restore backup, Extract file and Extract node are legacy features - they've been phased " + Environment.NewLine +
			"out in favour of the Jedipedia Reader linked below, which does the same job with a proper " + Environment.NewLine +
			"browser. They're kept here for anyone who still wants them." + Environment.NewLine + Environment.NewLine +
			"Restore backup   - copies every backed-up archive back over the patched ones, undoing a patch run." + Environment.NewLine +
			"Extract file     - pulls one file out of the game archives by its in-game path, for inspection." + Environment.NewLine +
			"Extract node     - pulls one node out of the bucket files by its node path, for inspection.";

		LinkLabel jedipediaLink = new()
		{
			Dock = DockStyle.Top,
			Height = 30,
			Padding = new Padding(12, 6, 12, 0),
			Text = "Jedipedia Reader - browse and extract game files: " + JEDIPEDIA_URL,
			LinkArea = new LinkArea(0, int.MaxValue)
		};
		jedipediaLink.LinkClicked += (sender, e) =>
		{
			try
			{
				Process.Start(new ProcessStartInfo(JEDIPEDIA_URL) { UseShellExecute = true });
			}
			catch (Exception)
			{
				// nothing sensible to do if the user's system can't open a browser
			}
		};

		// Legacy buttons on the left, Close on the right - keeps the one button someone
		// always wants (Close) away from the three nobody needs unless they go looking.
		// Plain absolute positioning here rather than a FlowLayoutPanel: an AutoSize
		// FlowLayoutPanel docked Left/Right measures itself against a stale (often zero)
		// width on its first layout pass and wraps its contents vertically instead of
		// flowing them side by side - exactly the bug this replaced.
		Panel buttonBar = new()
		{
			Dock = DockStyle.Bottom,
			Height = 46
		};

		Button btnClose = new()
		{
			Text = "Close",
			DialogResult = DialogResult.OK,
			Anchor = AnchorStyles.Top | AnchorStyles.Right,
			// buttonBar (Dock = Bottom) ends up exactly ClientSize.Width wide, which is
			// already known at this point in the constructor - the Anchor then keeps this
			// margin from the right edge as the window resizes
			Location = new Point(ClientSize.Width - 90 - 12, 8),
			Size = new Size(90, 30)
		};

		Button btnRestoreBackup = new()
		{
			Text = "Restore backup",
			Location = new Point(12, 8),
			Size = new Size(124, 30)
		};
		Button btnExtractFile = new()
		{
			Text = "Extract file",
			Location = new Point(142, 8),
			Size = new Size(92, 30)
		};
		Button btnExtractNode = new()
		{
			Text = "Extract node",
			Location = new Point(240, 8),
			Size = new Size(104, 30)
		};

		btnRestoreBackup.Click += onRestoreBackup;
		btnExtractFile.Click += onExtractFile;
		btnExtractNode.Click += onExtractNode;

		ToolTip toolTip = new();
		toolTip.SetToolTip(btnRestoreBackup, "Legacy: copies every backed-up archive back over the patched ones, undoing a patch run.");
		toolTip.SetToolTip(btnExtractFile, "Legacy: pulls one file out of the game archives by its in-game path.");
		toolTip.SetToolTip(btnExtractNode, "Legacy: pulls one node out of the bucket files by its node path.");
		toolTip.SetToolTip(btnClose, "Closes this window.");
		toolTip.SetToolTip(jedipediaLink, "Opens the Jedipedia Reader in your browser.");

		buttonBar.Controls.Add(btnRestoreBackup);
		buttonBar.Controls.Add(btnExtractFile);
		buttonBar.Controls.Add(btnExtractNode);
		buttonBar.Controls.Add(btnClose);

		// docked controls are laid out from the end of the collection backwards,
		// so the Fill control has to be added first
		Controls.Add(text);
		Controls.Add(buttonBar);
		Controls.Add(jedipediaLink);

		AcceptButton = btnClose;
		CancelButton = btnClose;

		ClassicTheme.Apply(this);
		jedipediaLink.LinkColor = ClassicTheme.Accent;

		// the title bar can only be themed once the window actually has a handle
		Shown += (sender, e) => ClassicTheme.ApplyTitleBar(this);
	}
}
