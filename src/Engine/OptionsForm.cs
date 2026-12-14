using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualBasic;

namespace FileChanger;

/// <summary>
/// Settings menu for the file changer itself. Three tabs: "Options" (safe, on-by-default
/// behaviour), "Color Coding" (customizes the change list's file-type colours), and
/// "WIP Features" (currently empty, reserved for whatever experimental toggle comes next).
/// </summary>
public class OptionsForm : SciFiForm
{
	private readonly AppOptions options;
	private readonly CategoryColorSettings categoryColors;
	private readonly Func<bool> isBusy;

	/// <summary>
	/// Set when the "Switch to classic UI" link is clicked instead of doing the switch itself -
	/// this dialog is nested inside the main window's own modal ShowDialog call, and closing
	/// the owner window from in there is exactly the kind of thing that behaves unpredictably.
	/// The caller checks this after ShowDialog returns and does the actual switch from its own,
	/// no-longer-nested context.
	/// </summary>
	public bool SwitchUiRequested { get; private set; }

	// MOD MANAGER: an Appearance tab listing the mod manager's themes. Filled in by the host before
	// the dialog opens; ChosenTheme is the pick when OK is pressed. The classic/new UI switch belongs
	// to the File Changer and is hidden.
	public static System.Collections.Generic.List<(string Id, string Name, string Description)> ThemeChoices { get; } = new();
	public static string CurrentTheme { get; set; } = "";
	public static bool HideUiSwitch { get; set; }
	public string ChosenTheme { get; private set; }
	private readonly System.Collections.Generic.List<(SciFiRadioButton Radio, string Id)> themeRadios = new();

	private readonly SciFiCheckBox chkWarnRepatch;
	private readonly SciFiCheckBox chkPlaySoundOnPatchComplete;
	private readonly SciFiCheckBox chkCheckExtensions;
	private readonly SciFiCheckBox chkWatchLauncher;
	private readonly SciFiCheckBox chkAutoPatchWhenReady;
	private readonly SciFiCheckBox chkFixSlashes;
	private readonly SciFiCheckBox chkCreateBackup;
	private readonly SciFiCheckBox chkFullscreenOnStartup;
	private readonly NumericUpDown numFontSize;

	private readonly FlowLayoutPanel customColorList;
	private readonly TextBox txtCustomExtension;

	private readonly ListBox lstLoginProfiles;
	private readonly TextBox txtLoginUsername;
	private readonly TextBox txtLoginPassword;
	private readonly List<LoginProfile> workingProfiles;
	private LoginProfile selectedProfile;
	private readonly NumericUpDown numLoginPasteDelay;
	private readonly SciFiCheckBox chkLoginAbortIfNotForeground;
	private readonly SciFiCheckBox chkLoginAlwaysResetIntro;
	private readonly TextBox txtLoginAccountIni;
	private readonly SciFiCheckBox chkLoginAutoPlayMp3;
	private readonly TextBox txtLoginMp3;

	private readonly SciFiCheckBox chkClshEnabled;
	private readonly TextBox txtClshSourceFolder;
	private readonly RadioButton radioClshRandom;
	private readonly RadioButton radioClshSingle;
	private readonly TextBox txtClshSingleFile;
	private readonly SciFiButton btnClshBrowseSingleFile;
	private readonly SciFiCheckBox chkClshEnableRotation;
	private readonly NumericUpDown numClshRotationInterval;
	private readonly SciFiCheckBox chkClshRotationOnly;
	private readonly TextBox txtClshTargetFile;

	public OptionsForm(AppOptions options, CategoryColorSettings categoryColors, Func<bool> isBusy)
	{
		this.options = options;
		this.categoryColors = categoryColors;
		this.isBusy = isBusy;

		Text = "Options";
		StartPosition = FormStartPosition.CenterParent;
		MinimizeBox = false;
		ShowInTaskbar = false;

		// 90% of the working screen area - enough room for the Loading Screen tab's rows
		// without the dialog outgrowing the actual monitor.
		Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
		ClientSize = new Size((int)(workArea.Width * 0.9), (int)(workArea.Height * 0.9));
		ReserveTitleBar();

		ToolTip toolTip = new();

		TabControl tabs = new()
		{
			Location = new Point(12, 12),
			Size = new Size(596, 596),
			DrawMode = TabDrawMode.OwnerDrawFixed,
			ItemSize = new Size(120, 28)
		};
		tabs.DrawItem += Tabs_DrawItem;
		DoubleBufferHelper.Enable(tabs);

		TabPage optionsTab = new() { Text = "Options", BackColor = Theme.Background };
		TabPage loginTab = new() { Text = "Login", BackColor = Theme.Background };
		TabPage loadingScreenTab = new() { Text = "Loading Screen", BackColor = Theme.Background };
		TabPage colorTab = new() { Text = "Color Coding", BackColor = Theme.Background };
		TabPage wipTab = new() { Text = "WIP Features", BackColor = Theme.Background };
		DoubleBufferHelper.Enable(optionsTab);
		DoubleBufferHelper.Enable(loginTab);
		DoubleBufferHelper.Enable(loadingScreenTab);
		DoubleBufferHelper.Enable(colorTab);
		DoubleBufferHelper.Enable(wipTab);
		tabs.TabPages.Add(optionsTab);
		tabs.TabPages.Add(loginTab);
		tabs.TabPages.Add(loadingScreenTab);
		tabs.TabPages.Add(colorTab);
		tabs.TabPages.Add(wipTab);

		// --- Appearance tab (MOD MANAGER) ---
		if (ThemeChoices.Count > 0)
		{
			TabPage appearanceTab = new() { Text = "Appearance", BackColor = Theme.Background };
			DoubleBufferHelper.Enable(appearanceTab);
			tabs.TabPages.Insert(0, appearanceTab);
			int ty = 16;
			appearanceTab.Controls.Add(new Label
			{
				Text = "Theme - applied when the mod manager restarts (it offers to restart for you).",
				AutoSize = true,
				Location = new Point(12, ty),
				ForeColor = Theme.Subtle
			});
			ty += 34;
			foreach (var (id, name, description) in ThemeChoices)
			{
				SciFiRadioButton radio = new() { Text = name, Location = new Point(12, ty) };
				appearanceTab.Controls.Add(radio);
				radio.Size = radio.GetPreferredSize(Size.Empty);
				appearanceTab.Controls.Add(new Label
				{
					Text = description,
					AutoSize = true,
					Location = new Point(44, ty + radio.Height + 2),
					ForeColor = Theme.Subtle
				});
				themeRadios.Add((radio, id));
				ty += radio.Height + 34;
			}
			foreach (var (radio, id) in themeRadios)
				if (id == CurrentTheme) radio.Checked = true;
			if (!themeRadios.Exists(t => t.Radio.Checked) && themeRadios.Count > 0) themeRadios[0].Radio.Checked = true;
		}

		// --- Options tab ---

		chkWarnRepatch = new SciFiCheckBox
		{
			Text = "Warn before patching again in the same session",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.warnOnRepatch
		};
		chkCheckExtensions = new SciFiCheckBox
		{
			Text = "Scan settings.txt for entries missing a file extension or replacement file",
			AutoSize = true,
			Location = new Point(12, 44),
			Checked = options.checkExtensions
		};
		chkCreateBackup = new SciFiCheckBox
		{
			Text = "Create a backup before patching",
			AutoSize = true,
			Location = new Point(12, 72),
			Checked = options.createBackup
		};
		chkWatchLauncher = new SciFiCheckBox
		{
			Text = "Only allow patching while the SWTOR launcher is running",
			AutoSize = true,
			Location = new Point(12, 100),
			Checked = options.watchLauncher
		};
		Label lblWatchHint = new()
		{
			Text = "Reloads settings.txt when the launcher opens, and resets everything once the "
				+ "launcher hands over to the game.",
			AutoSize = false,
			Location = new Point(30, 124),
			Size = new Size(490, 32),
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};

		chkAutoPatchWhenReady = new SciFiCheckBox
		{
			Text = "Patch automatically once the launcher's PLAY button turns ready",
			AutoSize = true,
			Location = new Point(12, 164),
			Checked = options.autoPatchWhenReady
		};
		Label lblAutoPatchHint = new()
		{
			Text = "Reads the colour of the PLAY arrow in the background - no floating button, no "
				+ "sound needed. Needs the launcher watch above to be on and the launcher window "
				+ "in front so it can actually see the button.",
			AutoSize = false,
			Location = new Point(30, 188),
			Size = new Size(490, 34),
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};

		chkFixSlashes = new SciFiCheckBox
		{
			Text = "Replace \\ with / in settings.txt automatically",
			AutoSize = true,
			Location = new Point(12, 228),
			Checked = options.fixSlashes
		};
		chkFullscreenOnStartup = new SciFiCheckBox
		{
			Text = "Open maximised on startup",
			AutoSize = true,
			Location = new Point(12, 256),
			Checked = options.fullscreenOnStartup
		};
		chkPlaySoundOnPatchComplete = new SciFiCheckBox
		{
			Text = "Play a chime when patching finishes",
			AutoSize = true,
			Location = new Point(12, 284),
			Checked = options.playSoundOnPatchComplete
		};

		Label lblFontSize = new()
		{
			Text = "Text size",
			AutoSize = true,
			Location = new Point(12, 284),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		numFontSize = new NumericUpDown
		{
			Location = new Point(90, 281),
			Size = new Size(60, 23),
			DecimalPlaces = 2,
			Increment = 0.25M,
			Minimum = 7.5M,
			Maximum = 16M,
			Value = (decimal)Math.Clamp(options.globalFontSize, 7.5, 16.0),
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		Label lblFontSizeHint = new()
		{
			Text = "Applies to every window the next time the tool is started.",
			AutoSize = true,
			Location = new Point(160, 284),
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};

		// the Locations above are just placeholders - the bundled SWEuro face measures taller
		// than a typical UI font, so a fixed pixel gap between rows either overlapped or left
		// a gap depending on guesswork. Chaining each row off the real, measured .Bottom of the
		// one before it removes the guesswork entirely, regardless of what font ends up loaded.
		chkWarnRepatch.Top = 16;
		chkCheckExtensions.Top = chkWarnRepatch.Bottom + 8;
		chkCreateBackup.Top = chkCheckExtensions.Bottom + 8;
		chkWatchLauncher.Top = chkCreateBackup.Bottom + 8;
		lblWatchHint.Top = chkWatchLauncher.Bottom + 4;
		chkAutoPatchWhenReady.Top = lblWatchHint.Bottom + 12;
		lblAutoPatchHint.Top = chkAutoPatchWhenReady.Bottom + 4;
		chkFixSlashes.Top = lblAutoPatchHint.Bottom + 12;
		chkFullscreenOnStartup.Top = chkFixSlashes.Bottom + 8;
		chkPlaySoundOnPatchComplete.Top = chkFullscreenOnStartup.Bottom + 8;
		lblFontSize.Top = chkPlaySoundOnPatchComplete.Bottom + 12;
		numFontSize.Top = lblFontSize.Top - 3;
		lblFontSizeHint.Top = lblFontSize.Top + (lblFontSize.Height - lblFontSizeHint.Height) / 2;

		optionsTab.Controls.Add(chkWarnRepatch);
		optionsTab.Controls.Add(chkCheckExtensions);
		optionsTab.Controls.Add(chkCreateBackup);
		optionsTab.Controls.Add(chkWatchLauncher);
		optionsTab.Controls.Add(lblWatchHint);
		optionsTab.Controls.Add(chkAutoPatchWhenReady);
		optionsTab.Controls.Add(lblAutoPatchHint);
		optionsTab.Controls.Add(chkFixSlashes);
		optionsTab.Controls.Add(chkFullscreenOnStartup);
		optionsTab.Controls.Add(chkPlaySoundOnPatchComplete);
		optionsTab.Controls.Add(lblFontSize);
		optionsTab.Controls.Add(numFontSize);
		optionsTab.Controls.Add(lblFontSizeHint);

		// --- Login tab ---
		// Ports the credential-paste half of the old "SWTOR Startup Suite" tool: pick or add an
		// account below, and Open SWTOR Launcher will wait for the launcher window, focus it,
		// paste that account's credentials, and press Enter - see LoginAutomation.cs. The main
		// window has its own dropdown (next to Open SWTOR Launcher) for picking which saved
		// account to use; this tab is where accounts get added, edited, and removed.
		//
		// Everything below is added to loginScroll, an AutoScroll panel filling the tab, rather
		// than the tab directly - this content has grown past the tab's fixed height before
		// (the loading screen row at the bottom ended up unreachable, with no way to scroll to
		// it), and a scrollable container means that can't happen again regardless of how tall
		// the content ends up being.
		Panel loginScroll = new() { Dock = DockStyle.Fill, AutoScroll = true };
		DoubleBufferHelper.Enable(loginScroll);
		loginTab.Controls.Add(loginScroll);

		workingProfiles = new List<LoginProfile>();
		foreach (LoginProfile saved in options.loginProfiles)
			workingProfiles.Add(new LoginProfile { name = saved.name, username = saved.username, passwordProtected = saved.passwordProtected });

		Label lblAccounts = new()
		{
			Text = "Saved accounts",
			AutoSize = true,
			Location = new Point(12, 16),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		lstLoginProfiles = new ListBox
		{
			Location = new Point(12, 40),
			Size = new Size(200, 90),
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		SciFiButton btnAddProfile = new() { Text = "Add", Location = new Point(220, 40), Size = new Size(90, 26) };
		SciFiButton btnRenameProfile = new() { Text = "Rename", Location = new Point(220, 70), Size = new Size(90, 26) };
		SciFiButton btnRemoveProfile = new() { Text = "Remove", Location = new Point(220, 100), Size = new Size(90, 26) };

		Label lblLoginUsername = new()
		{
			Text = "Username",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtLoginUsername = new TextBox
		{
			Location = new Point(130, 15),
			Size = new Size(300, 23),
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};

		Label lblLoginPassword = new()
		{
			Text = "Password",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtLoginPassword = new TextBox
		{
			Location = new Point(130, 15),
			Size = new Size(300, 23),
			UseSystemPasswordChar = true,
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};

		// explicit, obvious save for the two fields above - switching accounts or clicking the
		// dialog's own OK also saves them, but this gives an immediate, unambiguous confirmation
		// rather than relying on either of those being clear enough on their own. Its own
		// full-width row below the password field, rather than squeezed into the row's right
		// side - that placement kept landing right under the AutoScroll panel's vertical
		// scrollbar and getting clipped no matter how much margin it was given.
		SciFiButton btnSaveCredentials = new()
		{
			Text = "SAVE CREDENTIALS",
			Size = new Size(300, 50),
			Font = new Font(Font.FontFamily, Font.Size + 2, FontStyle.Bold)
		};
		btnSaveCredentials.Click += (sender, e) =>
		{
			if (selectedProfile == null)
			{
				SilentMessageBox.Show(this, "Select or add an account first.", "No account selected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			SaveFieldsToSelectedProfile();
			SilentMessageBox.Show(this, "Credentials saved for \"" + selectedProfile.name + "\".", "Saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
		};

		// screenshot/streaming safety: masks the username the same way the password field
		// already is. Purely a display toggle for this dialog - not saved, and doesn't touch
		// what's actually stored or pasted.
		SciFiCheckBox chkDemoMode = new()
		{
			Text = "DEMO MODE (also mask username)",
			AutoSize = true,
			Location = new Point(12, 16)
		};
		chkDemoMode.CheckedChanged += (sender, e) => { txtLoginUsername.UseSystemPasswordChar = chkDemoMode.Checked; };

		lstLoginProfiles.Items.AddRange(workingProfiles.ToArray());
		lstLoginProfiles.SelectedIndexChanged += (sender, e) =>
		{
			SaveFieldsToSelectedProfile();
			selectedProfile = lstLoginProfiles.SelectedItem as LoginProfile;
			LoadSelectedProfileToFields();
		};

		btnAddProfile.Click += (sender, e) =>
		{
			SaveFieldsToSelectedProfile();
			string name = (Interaction.InputBox("Account name (e.g. Main, Alt):", "New account", "") ?? "").Trim();
			if (name.Length == 0)
				return;

			LoginProfile profile = new() { name = name };
			workingProfiles.Add(profile);
			lstLoginProfiles.Items.Add(profile);
			lstLoginProfiles.SelectedItem = profile;
		};
		btnRenameProfile.Click += (sender, e) =>
		{
			if (selectedProfile == null)
				return;
			string name = (Interaction.InputBox("Account name:", "Rename account", selectedProfile.name) ?? "").Trim();
			if (name.Length == 0)
				return;

			selectedProfile.name = name;
			int index = lstLoginProfiles.SelectedIndex;
			lstLoginProfiles.Items[index] = selectedProfile;
		};
		btnRemoveProfile.Click += (sender, e) =>
		{
			if (selectedProfile == null)
				return;
			DialogResult confirm = SilentMessageBox.Show(
				this,
				"Remove the saved account \"" + selectedProfile.name + "\"?",
				"Remove account",
				MessageBoxButtons.YesNo,
				MessageBoxIcon.Warning);
			if (confirm != DialogResult.Yes)
				return;

			workingProfiles.Remove(selectedProfile);
			lstLoginProfiles.Items.Remove(selectedProfile);
			selectedProfile = null;
			LoadSelectedProfileToFields();
		};

		if (workingProfiles.Count > 0)
		{
			LoginProfile active = workingProfiles.Find(p => p.name == options.activeLoginProfile) ?? workingProfiles[0];
			lstLoginProfiles.SelectedItem = active;
		}
		else
		{
			LoadSelectedProfileToFields();
		}

		// stacked (label above, field below) rather than side by side - a control's Font isn't
		// actually resolved to the real theme font until it's parented (an unparented control's
		// AutoSize measures against Control.DefaultFont instead), so chaining a sibling's
		// position off this label's freshly-constructed .Right measured too narrow and the two
		// ended up overlapping once the real (wider) font took over at paint time. Stacking
		// instead of chaining horizontally sidesteps the whole class of bug.
		Label lblPasteDelay = new()
		{
			Text = "Paste delay (seconds)",
			AutoSize = true,
			Location = new Point(12, 0),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		numLoginPasteDelay = new NumericUpDown
		{
			Location = new Point(12, 22),
			Size = new Size(70, 23),
			DecimalPlaces = 1,
			Increment = 0.5M,
			Minimum = 0M,
			Maximum = 30M,
			Value = (decimal)Math.Clamp(options.loginPasteDelaySeconds, 0.0, 30.0),
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};

		chkLoginAbortIfNotForeground = new SciFiCheckBox
		{
			Text = "Abort if the launcher window isn't confirmed in the foreground",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.loginAbortIfNotForeground
		};

		Label lblLaunchExtras = new()
		{
			Text = "Launch extras",
			AutoSize = true,
			Location = new Point(12, 16),
			Font = new Font(Font, FontStyle.Bold),
			ForeColor = Theme.Accent,
			BackColor = Color.Transparent
		};

		chkLoginAlwaysResetIntro = new SciFiCheckBox
		{
			Text = "Reset intro cinematic flag on launch",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.loginAlwaysResetIntro
		};
		Label lblAccountIni = new()
		{
			Text = "Account .ini",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtLoginAccountIni = new TextBox
		{
			Location = new Point(130, 15),
			Size = new Size(300, 23),
			Text = options.loginAccountIniPath,
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		SciFiButton btnBrowseAccountIni = new()
		{
			Text = "Browse",
			Location = new Point(440, 14),
			Size = new Size(90, 26)
		};
		btnBrowseAccountIni.Click += (sender, e) =>
		{
			using OpenFileDialog dialog = new() { Filter = "Account .ini|*.ini|All files|*.*" };
			if (dialog.ShowDialog(this) == DialogResult.OK)
				txtLoginAccountIni.Text = dialog.FileName;
		};

		chkLoginAutoPlayMp3 = new SciFiCheckBox
		{
			Text = "Play a sound when the launcher starts",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.loginAutoPlayMp3
		};
		Label lblMp3 = new()
		{
			Text = "Sound file",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtLoginMp3 = new TextBox
		{
			Location = new Point(130, 15),
			Size = new Size(300, 23),
			Text = options.loginMp3Path,
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		SciFiButton btnBrowseMp3 = new()
		{
			Text = "Browse",
			Location = new Point(440, 14),
			Size = new Size(90, 26)
		};
		btnBrowseMp3.Click += (sender, e) =>
		{
			using OpenFileDialog dialog = new() { Filter = "Sound files|*.mp3;*.wav|All files|*.*" };
			if (dialog.ShowDialog(this) == DialogResult.OK)
				txtLoginMp3.Text = dialog.FileName;
		};

		Panel loginUsernameRow = new() { Size = new Size(540, 40) };
		loginUsernameRow.Controls.Add(lblLoginUsername);
		loginUsernameRow.Controls.Add(txtLoginUsername);
		Panel loginPasswordRow = new() { Size = new Size(540, 40) };
		loginPasswordRow.Controls.Add(lblLoginPassword);
		loginPasswordRow.Controls.Add(txtLoginPassword);
		Panel loginPasteDelayRow = new() { Size = new Size(540, 50) };
		loginPasteDelayRow.Controls.Add(lblPasteDelay);
		loginPasteDelayRow.Controls.Add(numLoginPasteDelay);
		Panel accountIniRow = new() { Size = new Size(540, 40) };
		accountIniRow.Controls.Add(lblAccountIni);
		accountIniRow.Controls.Add(txtLoginAccountIni);
		accountIniRow.Controls.Add(btnBrowseAccountIni);
		Panel mp3Row = new() { Size = new Size(540, 40) };
		mp3Row.Controls.Add(lblMp3);
		mp3Row.Controls.Add(txtLoginMp3);
		mp3Row.Controls.Add(btnBrowseMp3);
		loginUsernameRow.Top = lstLoginProfiles.Bottom + 12;
		loginPasswordRow.Top = loginUsernameRow.Bottom + 4;
		btnSaveCredentials.Location = new Point(12, loginPasswordRow.Bottom + 12);
		chkDemoMode.Top = btnSaveCredentials.Bottom + 12;
		loginPasteDelayRow.Top = chkDemoMode.Bottom + 12;
		chkLoginAbortIfNotForeground.Top = loginPasteDelayRow.Bottom + 4;
		lblLaunchExtras.Top = chkLoginAbortIfNotForeground.Bottom + 20;
		chkLoginAlwaysResetIntro.Top = lblLaunchExtras.Bottom + 12;
		accountIniRow.Top = chkLoginAlwaysResetIntro.Bottom + 4;
		chkLoginAutoPlayMp3.Top = accountIniRow.Bottom + 12;
		mp3Row.Top = chkLoginAutoPlayMp3.Bottom + 4;

		loginScroll.Controls.Add(lblAccounts);
		loginScroll.Controls.Add(lstLoginProfiles);
		loginScroll.Controls.Add(btnAddProfile);
		loginScroll.Controls.Add(btnRenameProfile);
		loginScroll.Controls.Add(btnRemoveProfile);
		loginScroll.Controls.Add(loginUsernameRow);
		loginScroll.Controls.Add(loginPasswordRow);
		loginScroll.Controls.Add(btnSaveCredentials);
		loginScroll.Controls.Add(chkDemoMode);
		loginScroll.Controls.Add(loginPasteDelayRow);
		loginScroll.Controls.Add(chkLoginAbortIfNotForeground);
		loginScroll.Controls.Add(lblLaunchExtras);
		loginScroll.Controls.Add(chkLoginAlwaysResetIntro);
		loginScroll.Controls.Add(accountIniRow);
		loginScroll.Controls.Add(chkLoginAutoPlayMp3);
		loginScroll.Controls.Add(mp3Row);

		toolTip.SetToolTip(lstLoginProfiles, "Saved accounts. Pick the active one from the dropdown next to Open SWTOR Launcher on the main window.");
		toolTip.SetToolTip(btnAddProfile, "Add a new saved account.");
		toolTip.SetToolTip(btnRenameProfile, "Rename the selected account.");
		toolTip.SetToolTip(btnRemoveProfile, "Remove the selected account.");
		toolTip.SetToolTip(txtLoginUsername, "Account name pasted into the launcher's username field.");
		toolTip.SetToolTip(txtLoginPassword, "Stored encrypted for this Windows account (DPAPI) - never saved in plain text.");
		toolTip.SetToolTip(chkDemoMode, "Hides the username on screen too, for screenshots or streaming. Display only - doesn't change what's saved or pasted.");
		toolTip.SetToolTip(numLoginPasteDelay, "How long to wait after the launcher window is focused, before pasting.");
		toolTip.SetToolTip(chkLoginAbortIfNotForeground, "Safety check: refuses to paste credentials into whatever window happens to be focused if the launcher can't be confirmed.");
		toolTip.SetToolTip(chkLoginAlwaysResetIntro, "Edits the account .ini so the boot cinematic plays again on this launch.");
		toolTip.SetToolTip(txtLoginAccountIni, "The SWTOR account .ini file this tool edits when resetting the intro flag.");
		toolTip.SetToolTip(chkLoginAutoPlayMp3, "Plays the chosen sound file once the launcher window is matched.");
		toolTip.SetToolTip(txtLoginMp3, "Sound file played when the launcher starts.");

		// --- Loading Screen tab (ported from the standalone SWTOR_CLSH tool) ---

		Panel clshScroll = new() { Dock = DockStyle.Fill, AutoScroll = true };
		DoubleBufferHelper.Enable(clshScroll);
		loadingScreenTab.Controls.Add(clshScroll);

		// generous width now that the dialog itself is screen-relative, rather than the 540px
		// rows the older, small-dialog-era tabs use
		int clshRowWidth = Math.Max(540, ClientSize.Width - 80);

		chkClshEnabled = new SciFiCheckBox
		{
			Text = "Enable custom loading screen handling",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.clshEnabled
		};

		Label lblClshIntro = new()
		{
			Text = "Swaps in a custom LoadingScreen.jpg when launcher.exe starts, on a timer, or both.",
			AutoSize = true,
			Location = new Point(12, 16),
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};

		Label lblClshSourceFolder = new()
		{
			Text = "Source JPG folder",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtClshSourceFolder = new TextBox
		{
			Location = new Point(240, 15),
			Size = new Size(clshRowWidth - 240 - 220, 23),
			Text = options.clshSourceFolder,
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		SciFiButton btnClshBrowseSourceFolder = new()
		{
			Text = "Browse",
			Location = new Point(txtClshSourceFolder.Right + 10, 14),
			Size = new Size(90, 26)
		};
		btnClshBrowseSourceFolder.Click += (sender, e) =>
		{
			using FolderBrowserDialog dialog = new() { Description = "Select a folder of JPG loading screens" };
			if (dialog.ShowDialog(this) == DialogResult.OK)
				txtClshSourceFolder.Text = dialog.SelectedPath;
		};

		radioClshRandom = new RadioButton
		{
			Text = "Random image from the source folder when launcher.exe starts",
			AutoSize = true,
			Location = new Point(12, 16),
			ForeColor = Theme.Foreground,
			Checked = options.clshMode != "single"
		};
		radioClshSingle = new RadioButton
		{
			Text = "Use a specific JPG when launcher.exe starts",
			AutoSize = true,
			Location = new Point(12, 16),
			ForeColor = Theme.Foreground,
			Checked = options.clshMode == "single"
		};

		Label lblClshSingleFile = new()
		{
			Text = "Specific JPG",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtClshSingleFile = new TextBox
		{
			Location = new Point(240, 15),
			Size = new Size(clshRowWidth - 240 - 220, 23),
			Text = options.clshSingleFile,
			Enabled = radioClshSingle.Checked,
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		btnClshBrowseSingleFile = new SciFiButton
		{
			Text = "Browse",
			Location = new Point(txtClshSingleFile.Right + 10, 14),
			Size = new Size(90, 26),
			Enabled = radioClshSingle.Checked
		};
		btnClshBrowseSingleFile.Click += (sender, e) =>
		{
			using OpenFileDialog dialog = new() { Filter = "JPG files|*.jpg;*.jpeg|All files|*.*" };
			if (dialog.ShowDialog(this) == DialogResult.OK)
				txtClshSingleFile.Text = dialog.FileName;
		};

		void UpdateClshModeState()
		{
			txtClshSingleFile.Enabled = radioClshSingle.Checked;
			btnClshBrowseSingleFile.Enabled = radioClshSingle.Checked;
		}
		radioClshRandom.CheckedChanged += (sender, e) => UpdateClshModeState();
		radioClshSingle.CheckedChanged += (sender, e) => UpdateClshModeState();

		chkClshEnableRotation = new SciFiCheckBox
		{
			Text = "Enable timed rotation of LoadingScreen.jpg",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.clshEnableRotation
		};
		Label lblClshInterval = new()
		{
			Text = "Interval (seconds)",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		numClshRotationInterval = new NumericUpDown
		{
			Location = new Point(240, 15),
			Size = new Size(80, 23),
			Minimum = 1,
			Maximum = 86400,
			Value = Math.Clamp(options.clshRotationIntervalSeconds, 1, 86400),
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};

		chkClshRotationOnly = new SciFiCheckBox
		{
			Text = "Rotation only - skip the launcher.exe-start trigger entirely",
			AutoSize = true,
			Location = new Point(12, 16),
			Checked = options.clshRotationOnly
		};

		Label lblClshTargetFile = new()
		{
			Text = "Target LoadingScreen.jpg",
			AutoSize = true,
			Location = new Point(12, 18),
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};
		txtClshTargetFile = new TextBox
		{
			Location = new Point(240, 15),
			Size = new Size(clshRowWidth - 240 - 220, 23),
			Text = options.clshTargetFile,
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		SciFiButton btnClshBrowseTargetFile = new()
		{
			Text = "Browse",
			Location = new Point(txtClshTargetFile.Right + 10, 14),
			Size = new Size(90, 26)
		};
		btnClshBrowseTargetFile.Click += (sender, e) =>
		{
			using OpenFileDialog dialog = new() { Filter = "JPG files|*.jpg;*.jpeg|All files|*.*" };
			if (dialog.ShowDialog(this) == DialogResult.OK)
				txtClshTargetFile.Text = dialog.FileName;
		};

		SciFiButton btnClshTestNow = new()
		{
			Text = "Test Now",
			Size = new Size(120, 40)
		};
		btnClshTestNow.Click += (sender, e) =>
		{
			AppOptions testOptions = new()
			{
				clshMode = radioClshSingle.Checked ? "single" : "random",
				clshSourceFolder = txtClshSourceFolder.Text,
				clshSingleFile = txtClshSingleFile.Text,
				clshTargetFile = txtClshTargetFile.Text
			};

			string image = testOptions.clshMode == "single"
				? testOptions.clshSingleFile
				: (Directory.Exists(testOptions.clshSourceFolder)
					? Directory.GetFiles(testOptions.clshSourceFolder, "*.jpg")
						.Concat(Directory.GetFiles(testOptions.clshSourceFolder, "*.jpeg"))
						.FirstOrDefault()
					: null);

			if (LoadingScreenHandler.Apply(testOptions, image, new NullLogger()))
				SilentMessageBox.Show(this, "LoadingScreen.jpg has been updated using the current settings.", "Test complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
			else
				SilentMessageBox.Show(this, "Failed to update LoadingScreen.jpg - check the source folder/file and target path.", "Test failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
		};

		Panel clshSourceFolderRow = new() { Size = new Size(clshRowWidth, 40) };
		clshSourceFolderRow.Controls.Add(lblClshSourceFolder);
		clshSourceFolderRow.Controls.Add(txtClshSourceFolder);
		clshSourceFolderRow.Controls.Add(btnClshBrowseSourceFolder);
		Panel clshSingleFileRow = new() { Size = new Size(clshRowWidth, 40) };
		clshSingleFileRow.Controls.Add(lblClshSingleFile);
		clshSingleFileRow.Controls.Add(txtClshSingleFile);
		clshSingleFileRow.Controls.Add(btnClshBrowseSingleFile);
		Panel clshIntervalRow = new() { Size = new Size(clshRowWidth, 40) };
		clshIntervalRow.Controls.Add(lblClshInterval);
		clshIntervalRow.Controls.Add(numClshRotationInterval);
		Panel clshTargetFileRow = new() { Size = new Size(clshRowWidth, 40) };
		clshTargetFileRow.Controls.Add(lblClshTargetFile);
		clshTargetFileRow.Controls.Add(txtClshTargetFile);
		clshTargetFileRow.Controls.Add(btnClshBrowseTargetFile);

		lblClshIntro.Top = chkClshEnabled.Bottom + 8;
		clshSourceFolderRow.Top = lblClshIntro.Bottom + 12;
		radioClshRandom.Top = clshSourceFolderRow.Bottom + 12;
		radioClshSingle.Top = radioClshRandom.Bottom + 8;
		clshSingleFileRow.Top = radioClshSingle.Bottom + 4;
		chkClshEnableRotation.Top = clshSingleFileRow.Bottom + 16;
		clshIntervalRow.Top = chkClshEnableRotation.Bottom + 8;
		chkClshRotationOnly.Top = clshIntervalRow.Bottom + 8;
		clshTargetFileRow.Top = chkClshRotationOnly.Bottom + 20;
		btnClshTestNow.Location = new Point(12, clshTargetFileRow.Bottom + 16);

		clshScroll.Controls.Add(chkClshEnabled);
		clshScroll.Controls.Add(lblClshIntro);
		clshScroll.Controls.Add(clshSourceFolderRow);
		clshScroll.Controls.Add(radioClshRandom);
		clshScroll.Controls.Add(radioClshSingle);
		clshScroll.Controls.Add(clshSingleFileRow);
		clshScroll.Controls.Add(chkClshEnableRotation);
		clshScroll.Controls.Add(clshIntervalRow);
		clshScroll.Controls.Add(chkClshRotationOnly);
		clshScroll.Controls.Add(clshTargetFileRow);
		clshScroll.Controls.Add(btnClshTestNow);

		toolTip.SetToolTip(chkClshEnabled, "Master on/off for this whole feature.");
		toolTip.SetToolTip(txtClshSourceFolder, "Folder of JPG images to pick from in random mode, or for timed rotation.");
		toolTip.SetToolTip(txtClshSingleFile, "Always use this exact JPG when the launcher starts.");
		toolTip.SetToolTip(numClshRotationInterval, "How often to swap to another shuffled image from the source folder.");
		toolTip.SetToolTip(chkClshRotationOnly, "Ignores launcher.exe entirely - only the timed rotation runs.");
		toolTip.SetToolTip(txtClshTargetFile, "The game's LoadingScreen.jpg to overwrite - typically in swtor/retailclient/LoadingScreens.");
		toolTip.SetToolTip(btnClshTestNow, "Applies the loading screen right now using the settings above, without waiting for the launcher or a timer.");

		// --- Color Coding tab ---

		Label lblBuiltIn = new()
		{
			Text = "Built-in file types",
			AutoSize = true,
			Location = new Point(12, 12),
			Font = new Font(Font, FontStyle.Bold),
			ForeColor = Theme.Accent,
			BackColor = Color.Transparent
		};

		Panel builtInPanel = new()
		{
			Location = new Point(12, 36),
			Size = new Size(510, 184)
		};
		DoubleBufferHelper.Enable(builtInPanel);
		int y = 0;
		foreach (FileCategory.Kind kind in new[]
		{
			FileCategory.Kind.Texture, FileCategory.Kind.Fx, FileCategory.Kind.Node,
			FileCategory.Kind.Material, FileCategory.Kind.Model, FileCategory.Kind.Other
		})
		{
			builtInPanel.Controls.Add(BuildKindRow(kind, y, toolTip));
			y += 30;
		}

		Label lblCustom = new()
		{
			Text = "Custom extensions",
			AutoSize = true,
			Location = new Point(12, 232),
			Font = new Font(Font, FontStyle.Bold),
			ForeColor = Theme.Accent,
			BackColor = Color.Transparent
		};
		Label lblCustomHint = new()
		{
			Text = "Wins over the built-in colour above for that extension, e.g. .bnk or .rul",
			AutoSize = true,
			Location = new Point(12, 254),
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};

		customColorList = new FlowLayoutPanel
		{
			Location = new Point(12, 278),
			Size = new Size(510, 100),
			FlowDirection = FlowDirection.TopDown,
			WrapContents = false,
			AutoScroll = true,
			BorderStyle = BorderStyle.FixedSingle,
			BackColor = Theme.Surface
		};
		DoubleBufferHelper.Enable(customColorList);
		RefreshCustomColorList(toolTip);

		txtCustomExtension = new TextBox
		{
			Location = new Point(12, 390),
			Width = 100,
			MaxLength = 24,
			PlaceholderText = ".bnk",
			BackColor = Theme.Surface,
			ForeColor = Theme.Foreground,
			BorderStyle = BorderStyle.FixedSingle
		};
		SciFiButton btnAddCustom = new()
		{
			Text = "Pick colour && add",
			Location = new Point(120, 388),
			Size = new Size(140, 28)
		};
		btnAddCustom.Click += (sender, e) => AddCustomExtension(toolTip);
		toolTip.SetToolTip(txtCustomExtension, "A file extension, including the dot, e.g. .bnk");
		toolTip.SetToolTip(btnAddCustom, "Pick a colour for this extension and add it to the list above.");

		colorTab.Controls.Add(lblBuiltIn);
		colorTab.Controls.Add(builtInPanel);
		colorTab.Controls.Add(lblCustom);
		colorTab.Controls.Add(lblCustomHint);
		colorTab.Controls.Add(customColorList);
		colorTab.Controls.Add(txtCustomExtension);
		colorTab.Controls.Add(btnAddCustom);

		// --- WIP Features tab (nothing here right now) ---

		Label lblWipEmpty = new()
		{
			Text = "No experimental features right now.",
			AutoSize = true,
			Location = new Point(12, 16),
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};
		wipTab.Controls.Add(lblWipEmpty);

		SciFiButton btnOk = new()
		{
			Text = "OK",
			Location = new Point(412, 618),
			Size = new Size(90, 30)
		};
		SciFiButton btnCancel = new()
		{
			Text = "Cancel",
			Location = new Point(510, 618),
			Size = new Size(90, 30),
			DialogResult = DialogResult.Cancel
		};
		btnOk.Click += BtnOk_Click;

		LinkLabel linkSwitchUi = new()
		{
			AutoSize = true,
			Location = new Point(12, 626),
			Text = "Switch to classic UI",
			LinkColor = Theme.Subtle
		};
		linkSwitchUi.LinkClicked += (sender, e) =>
		{
			if (isBusy())
			{
				SilentMessageBox.Show(this, "Can't switch UI while a run is in progress.", "Busy",
					MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			SwitchUiRequested = true;
			DialogResult = DialogResult.Cancel;
			Close();
		};
		toolTip.SetToolTip(linkSwitchUi, "Closes this and the main window, then reopens the original light/dark tool instead. Your choice is remembered.");

		toolTip.SetToolTip(chkWarnRepatch, "Ask for confirmation before patching a second time in the same session.");
		toolTip.SetToolTip(chkPlaySoundOnPatchComplete, "Plays a Windows system sound once a patch run finishes.");
		toolTip.SetToolTip(chkCheckExtensions, "Flags settings.txt lines that can never match anything, so they don't fail silently.");
		toolTip.SetToolTip(chkCreateBackup, "Keeps a copy of each archive before it's patched, so Restore backup can undo it.");
		toolTip.SetToolTip(chkWatchLauncher, "Keeps the tool in step with the SWTOR launcher instead of patching at any time.");
		toolTip.SetToolTip(chkAutoPatchWhenReady, "Patches the moment the launcher's PLAY button lights up, no button press needed.");
		toolTip.SetToolTip(chkFixSlashes, "Windows-style backslashes never match anything in the archives - this straightens them out.");
		toolTip.SetToolTip(chkFullscreenOnStartup, "Starts the window maximised instead of at its designed default size.");
		toolTip.SetToolTip(numFontSize, "Base text size in points for every window. Takes effect the next time the tool is started.");
		toolTip.SetToolTip(btnOk, "Save these options and close.");
		toolTip.SetToolTip(btnCancel, "Discard any changes made on this screen.");

		// Everything above was authored against the dialog's old fixed 620x660 design size -
		// stretch the tab control to fill the real (now screen-relative) ClientSize, and pin the
		// bottom row to its actual edges instead of the old hardcoded coordinates.
		// btnOk/btnCancel/tabs are children of ContentPanel, not the Form - ContentPanel's own
		// height is ClientSize.Height minus the reserved title bar, so positioning against the
		// full ClientSize.Height (as if these lived directly on the Form) puts them below
		// ContentPanel's actual bottom edge, clipped almost entirely out of view.
		tabs.Size = new Size(ContentPanel.Width - 24, ContentPanel.Height - 64);
		btnCancel.Location = new Point(ContentPanel.Width - 20 - btnCancel.Width, ContentPanel.Height - 42);
		btnOk.Location = new Point(btnCancel.Left - 8 - btnOk.Width, btnCancel.Top);
		linkSwitchUi.Location = new Point(12, btnOk.Top + 8);

		ContentPanel.Controls.Add(tabs);
		ContentPanel.Controls.Add(btnOk);
		ContentPanel.Controls.Add(btnCancel);
		ContentPanel.Controls.Add(linkSwitchUi);
		linkSwitchUi.Visible = !HideUiSwitch;   // MOD MANAGER

		AcceptButton = btnOk;
		CancelButton = btnCancel;
	}

	private void Tabs_DrawItem(object sender, DrawItemEventArgs e)
	{
		TabControl tabs = (TabControl)sender;
		TabPage page = tabs.TabPages[e.Index];
		bool selected = e.Index == tabs.SelectedIndex;

		using (SolidBrush fill = new(selected ? Theme.Surface : Theme.ButtonFace))
			e.Graphics.FillRectangle(fill, e.Bounds);
		using (Pen border = new(selected ? Theme.BorderBright : Theme.Border))
			e.Graphics.DrawRectangle(border, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);

		TextRenderer.DrawText(
			e.Graphics,
			page.Text,
			tabs.Font,
			e.Bounds,
			selected ? Theme.Accent : Theme.Subtle,
			TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
	}

	private Control BuildKindRow(FileCategory.Kind kind, int y, ToolTip toolTip)
	{
		Panel row = new() { Location = new Point(0, y), Size = new Size(510, 28) };

		Label label = new()
		{
			Text = kind.ToString(),
			AutoSize = true,
			Location = new Point(0, 6),
			Width = 100,
			ForeColor = Theme.Foreground,
			BackColor = Color.Transparent
		};

		// a plain flat-colour Button here, deliberately not a SciFiButton - its whole job
		// is to show the actual chosen colour as a swatch, not the app's button skin
		Button swatch = new()
		{
			Location = new Point(110, 0),
			Size = new Size(60, 24),
			BackColor = categoryColors.Resolve(kind, null),
			FlatStyle = FlatStyle.Flat
		};
		SciFiButton reset = new()
		{
			Text = "Default",
			Location = new Point(180, 0),
			Size = new Size(70, 24)
		};

		swatch.Click += (sender, e) =>
		{
			using ColorDialog dialog = new() { Color = swatch.BackColor, FullOpen = true };
			if (dialog.ShowDialog(this) != DialogResult.OK)
				return;

			categoryColors.KindOverrides[kind] = dialog.Color;
			swatch.BackColor = dialog.Color;
		};
		reset.Click += (sender, e) =>
		{
			categoryColors.KindOverrides.Remove(kind);
			swatch.BackColor = categoryColors.Resolve(kind, null);
		};

		toolTip.SetToolTip(swatch, "Click to pick a colour for " + kind + " entries.");
		toolTip.SetToolTip(reset, "Back to the built-in " + kind + " colour.");

		row.Controls.Add(label);
		row.Controls.Add(swatch);
		row.Controls.Add(reset);
		return row;
	}

	private void RefreshCustomColorList(ToolTip toolTip)
	{
		customColorList.Controls.Clear();

		List<string> extensions = new(categoryColors.ExtensionColors.Keys);
		extensions.Sort(StringComparer.OrdinalIgnoreCase);

		foreach (string extension in extensions)
		{
			Color color = categoryColors.ExtensionColors[extension];

			Panel row = new() { Size = new Size(486, 30), Margin = new Padding(4, 2, 4, 2), BackColor = Color.Transparent };

			Label label = new() { Text = extension, AutoSize = true, Location = new Point(0, 7), Width = 120, ForeColor = Theme.Foreground, BackColor = Color.Transparent };
			Button swatch = new() { Location = new Point(130, 3), Size = new Size(60, 22), BackColor = color, FlatStyle = FlatStyle.Flat };
			SciFiButton remove = new() { Text = "Remove", Location = new Point(200, 2), Size = new Size(70, 24) };

			swatch.Click += (sender, e) =>
			{
				using ColorDialog dialog = new() { Color = swatch.BackColor, FullOpen = true };
				if (dialog.ShowDialog(this) != DialogResult.OK)
					return;

				categoryColors.ExtensionColors[extension] = dialog.Color;
				swatch.BackColor = dialog.Color;
			};
			remove.Click += (sender, e) =>
			{
				categoryColors.ExtensionColors.Remove(extension);
				RefreshCustomColorList(toolTip);
			};

			row.Controls.Add(label);
			row.Controls.Add(swatch);
			row.Controls.Add(remove);
			customColorList.Controls.Add(row);
		}

		if (extensions.Count == 0)
		{
			customColorList.Controls.Add(new Label
			{
				Text = "No custom extensions yet.",
				AutoSize = true,
				Margin = new Padding(6),
				ForeColor = Theme.Subtle,
				BackColor = Color.Transparent
			});
		}
	}

	private void AddCustomExtension(ToolTip toolTip)
	{
		string extension = txtCustomExtension.Text.Trim().ToLowerInvariant();
		if (extension.Length == 0)
			return;
		if (!extension.StartsWith("."))
			extension = "." + extension;

		using ColorDialog dialog = new() { FullOpen = true };
		if (dialog.ShowDialog(this) != DialogResult.OK)
			return;

		categoryColors.ExtensionColors[extension] = dialog.Color;
		txtCustomExtension.Text = "";
		RefreshCustomColorList(toolTip);
	}

	private void SaveFieldsToSelectedProfile()
	{
		if (selectedProfile == null)
			return;
		selectedProfile.username = txtLoginUsername.Text;
		selectedProfile.passwordProtected = Dpapi.Protect(txtLoginPassword.Text);
	}

	private void LoadSelectedProfileToFields()
	{
		bool hasSelection = selectedProfile != null;
		txtLoginUsername.Enabled = hasSelection;
		txtLoginPassword.Enabled = hasSelection;
		txtLoginUsername.Text = selectedProfile?.username ?? "";
		txtLoginPassword.Text = hasSelection ? Dpapi.Unprotect(selectedProfile.passwordProtected) : "";
	}

	private void BtnOk_Click(object sender, EventArgs e)
	{
		ChosenTheme = themeRadios.Find(t => t.Radio.Checked).Id;   // MOD MANAGER
		options.warnOnRepatch = chkWarnRepatch.Checked;
		options.playSoundOnPatchComplete = chkPlaySoundOnPatchComplete.Checked;
		options.checkExtensions = chkCheckExtensions.Checked;
		options.createBackup = chkCreateBackup.Checked;
		options.watchLauncher = chkWatchLauncher.Checked;
		options.autoPatchWhenReady = chkAutoPatchWhenReady.Checked;
		options.fixSlashes = chkFixSlashes.Checked;
		options.fullscreenOnStartup = chkFullscreenOnStartup.Checked;
		options.globalFontSize = (double)numFontSize.Value;

		SaveFieldsToSelectedProfile();
		options.loginProfiles = workingProfiles;
		options.loginPasteDelaySeconds = (double)numLoginPasteDelay.Value;
		options.loginAbortIfNotForeground = chkLoginAbortIfNotForeground.Checked;
		options.loginAlwaysResetIntro = chkLoginAlwaysResetIntro.Checked;
		options.loginAccountIniPath = txtLoginAccountIni.Text;
		options.loginAutoPlayMp3 = chkLoginAutoPlayMp3.Checked;
		options.loginMp3Path = txtLoginMp3.Text;

		options.clshEnabled = chkClshEnabled.Checked;
		options.clshSourceFolder = txtClshSourceFolder.Text;
		options.clshMode = radioClshSingle.Checked ? "single" : "random";
		options.clshSingleFile = txtClshSingleFile.Text;
		options.clshTargetFile = txtClshTargetFile.Text;
		options.clshEnableRotation = chkClshEnableRotation.Checked;
		options.clshRotationIntervalSeconds = (int)numClshRotationInterval.Value;
		options.clshRotationOnly = chkClshRotationOnly.Checked;

		DialogResult = DialogResult.OK;
		Close();
	}
}
