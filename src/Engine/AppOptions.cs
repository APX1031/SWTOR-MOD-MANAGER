using System;
using System.Globalization;
using System.IO;

namespace FileChanger;

/// <summary>
/// Options for the file changer itself. Deliberately kept separate from settings.txt,
/// which is the list of files to replace.
/// Stored next to the exe as a small key=value text file.
/// </summary>
public class AppOptions
{
	public static readonly string FILE_NAME = ModManager.AppPaths.Data("changer_options.txt"); // MOD MANAGER: kept in the mod manager folder, seeded from the File Changer copy

	/// <summary>
	/// True for the new Sci-Fi skin, false for the original light/dark tool. Toggled from a
	/// button on either UI; the choice is remembered here so the app opens the same one next time.
	/// </summary>
	public bool useNewUI { get; set; } = true;

	/// <summary>Dark colour scheme - only meaningful for the classic UI, which has no skin art.</summary>
	public bool darkMode { get; set; } = true;

	/// <summary>Start maximised instead of at the designed default size.</summary>
	public bool fullscreenOnStartup { get; set; } = true;

	/// <summary>Base UI text size in points, applied to every window at startup.</summary>
	public double globalFontSize { get; set; } = 9.75;

	// ---- login automation (Open SWTOR Launcher) ----

	/// <summary>Saved accounts, each with its own username and DPAPI-protected password. See Dpapi.cs.</summary>
	public System.Collections.Generic.List<LoginProfile> loginProfiles { get; set; } = new();

	/// <summary>Name of the loginProfiles entry the main window's account dropdown currently has selected.</summary>
	public string activeLoginProfile { get; set; } = "";

	/// <summary>Seconds to wait after the launcher window is confirmed focused, before pasting.</summary>
	public double loginPasteDelaySeconds { get; set; } = 3.0;

	/// <summary>Refuse to paste credentials unless the launcher window is confirmed in the foreground.</summary>
	public bool loginAbortIfNotForeground { get; set; } = true;

	// ---- login-ready pixel trigger (same technique as the PLAY-button auto-patch trigger) ----
	// Samples the red "looking for available updates" banner strip - present (redness high)
	// while the launcher is still checking, gone (redness low, replaced by background art) once
	// the login form is actually usable. loginPasteDelaySeconds is kept as a fallback: if the
	// banner never goes away within the timeout, the paste goes ahead after that fixed delay
	// anyway rather than waiting forever.

	public double loginBannerSampleLeft { get; set; } = 0.3500;
	public double loginBannerSampleTop { get; set; } = 0.1850;
	public double loginBannerSampleRight { get; set; } = 0.8500;
	public double loginBannerSampleBottom { get; set; } = 0.2250;

	/// <summary>Banner is considered gone once redness (avg red minus max(green, blue)) drops to or below this.</summary>
	public double loginBannerRedness { get; set; } = 60;

	/// <summary>Reset the intro cinematic flag in the account .ini so it plays again on this launch.</summary>
	public bool loginAlwaysResetIntro { get; set; } = false;

	/// <summary>Path to the account .ini file (e.g. euroDSMtuner_Account.ini) that loginAlwaysResetIntro edits.</summary>
	public string loginAccountIniPath { get; set; } = "";

	/// <summary>Play a sound once the launcher window is matched.</summary>
	public bool loginAutoPlayMp3 { get; set; } = false;

	/// <summary>Path to the sound file loginAutoPlayMp3 plays.</summary>
	public string loginMp3Path { get; set; } = "";

	// ---- Loading Screen Handler (ported from the standalone SWTOR_CLSH tool) ----
	// folder-based random/specific selection, an explicit target path, and timed rotation.

	/// <summary>Master on/off for the whole feature - equivalent to the standalone tool's Start/Stop Service.</summary>
	public bool clshEnabled { get; set; } = false;

	/// <summary>Folder of JPGs to pick from when clshMode is "random".</summary>
	public string clshSourceFolder { get; set; } = "";

	/// <summary>"random" (pick from clshSourceFolder) or "single" (always use clshSingleFile).</summary>
	public string clshMode { get; set; } = "random";

	/// <summary>Specific JPG used when clshMode is "single".</summary>
	public string clshSingleFile { get; set; } = "";

	/// <summary>The game's LoadingScreen.jpg to overwrite.</summary>
	public string clshTargetFile { get; set; } = "";

	/// <summary>Periodically swap to another shuffled image from clshSourceFolder, independent of clshMode.</summary>
	public bool clshEnableRotation { get; set; } = false;

	/// <summary>Seconds between timed rotation swaps.</summary>
	public int clshRotationIntervalSeconds { get; set; } = 60;

	/// <summary>Run timed rotation only - skip the launcher.exe-start trigger entirely.</summary>
	public bool clshRotationOnly { get; set; } = false;

	/// <summary>Ask for confirmation when patching a second time in the same session.</summary>
	public bool warnOnRepatch { get; set; } = true;

	/// <summary>Play a Windows system sound once a patch run finishes.</summary>
	public bool playSoundOnPatchComplete { get; set; } = false;

	/// <summary>Focus launcher.exe and auto-click its PLAY button once a patch run finishes.</summary>
	public bool autoClickPlayAfterPatch { get; set; } = false;

	/// <summary>Scan settings.txt for game paths that are missing a file extension.</summary>
	public bool checkExtensions { get; set; } = true;

	/// <summary>
	/// Only allow patching while the SWTOR launcher is running, and reset the tool
	/// once the launcher hands over to the game.
	/// </summary>
	public bool watchLauncher { get; set; } = true;

	/// <summary>
	/// Patch automatically as soon as the launcher's PLAY button turns ready (reads the
	/// arrow's colour, the same check the WIP overlay uses, but headless).
	/// </summary>
	public bool autoPatchWhenReady { get; set; } = true;

	/// <summary>Rewrite backslashes in settings.txt as forward slashes on load.</summary>
	public bool fixSlashes { get; set; } = true;

	/// <summary>Change list shows only replace/replacehash/replacenode lines, hiding comments and blanks.</summary>
	public bool legacyView { get; set; }

	/// <summary>Keep a copy of each archive before it's patched, so Restore backup can undo it. On by default.</summary>
	public bool createBackup { get; set; } = true;

	// --- WIP features, off by default: the floating overlay and the audio-chime trigger
	// duplicate what autoPatchWhenReady now does headlessly, and neither has been confirmed
	// reliable against the real launcher. ---

	/// <summary>
	/// Watch the launcher's audio output and patch automatically when it plays the sound
	/// that means the PLAY button is ready, then hand focus back to the launcher.
	/// </summary>
	public bool autoPatchOnLauncherSound { get; set; }

	/// <summary>Float an "Apply Mods" button over the launcher's PLAY button.</summary>
	public bool showLauncherOverlay { get; set; }

	// Where the PLAY button sits inside the launcher window, and which strip of it to
	// sample, both as fractions of the window. Measured from the launcher at its normal
	// size; they are here so the overlay can be nudged without a rebuild.
	public double overlayLeft { get; set; } = 0.7586;
	public double overlayTop { get; set; } = 0.8438;
	public double overlayRight { get; set; } = 0.9450;
	public double overlayBottom { get; set; } = 0.9219;

	public double playSampleLeft { get; set; } = 0.9550;
	public double playSampleTop { get; set; } = 0.8650;
	public double playSampleRight { get; set; } = 0.9790;
	public double playSampleBottom { get; set; } = 0.9000;

	/// <summary>Brightness at which the PLAY arrow counts as lit. Dark is ~143, gold ~215.</summary>
	public double playReadyLuma { get; set; } = 180;

	public static AppOptions Load()
	{
		AppOptions options = new();
		try
		{
			if (!File.Exists(FILE_NAME))
				return options;

			foreach (string line in File.ReadAllLines(FILE_NAME))
			{
				string trimmed = line.Trim();
				if (trimmed.Length == 0 || trimmed.StartsWith(";") || trimmed.StartsWith("#"))
					continue;

				int separator = trimmed.IndexOf('=');
				if (separator <= 0)
					continue;

				string key = trimmed.Substring(0, separator).Trim().ToLowerInvariant();
				string value = trimmed.Substring(separator + 1).Trim();

				switch (key)
				{
					case "usenewui":
						options.useNewUI = ParseBool(value, true);
						break;
					case "darkmode":
						options.darkMode = ParseBool(value, true);
						break;
					case "fullscreenonstartup":
						options.fullscreenOnStartup = ParseBool(value, true);
						break;
					case "globalfontsize":
						options.globalFontSize = ParseDouble(value, options.globalFontSize);
						break;
					case "loginprofile":
						{
							// Name|Username|ProtectedPassword - '|' is never produced by base64
							// (the password half), and a name containing '|' has it stripped on
							// save, so a naive split is safe here
							string[] parts = value.Split('|');
							if (parts.Length >= 1 && parts[0].Length > 0)
							{
								options.loginProfiles.Add(new LoginProfile
								{
									name = parts[0],
									username = parts.Length > 1 ? parts[1] : "",
									passwordProtected = parts.Length > 2 ? parts[2] : ""
								});
							}
						}
						break;
					case "activeloginprofile":
						options.activeLoginProfile = value;
						break;
					case "loginpastedelayseconds":
						options.loginPasteDelaySeconds = ParseDouble(value, options.loginPasteDelaySeconds);
						break;
					case "loginabortifnotforeground":
						options.loginAbortIfNotForeground = ParseBool(value, true);
						break;
					case "loginbannersampleleft":
						options.loginBannerSampleLeft = ParseDouble(value, options.loginBannerSampleLeft);
						break;
					case "loginbannersampletop":
						options.loginBannerSampleTop = ParseDouble(value, options.loginBannerSampleTop);
						break;
					case "loginbannersampleright":
						options.loginBannerSampleRight = ParseDouble(value, options.loginBannerSampleRight);
						break;
					case "loginbannersamplebottom":
						options.loginBannerSampleBottom = ParseDouble(value, options.loginBannerSampleBottom);
						break;
					case "loginbannerredness":
						options.loginBannerRedness = ParseDouble(value, options.loginBannerRedness);
						break;
					case "loginalwaysresetintro":
						options.loginAlwaysResetIntro = ParseBool(value, false);
						break;
					case "loginaccountinipath":
						options.loginAccountIniPath = value;
						break;
					case "loginautoplaymp3":
						options.loginAutoPlayMp3 = ParseBool(value, false);
						break;
					case "loginmp3path":
						options.loginMp3Path = value;
						break;
					case "clshenabled":
						options.clshEnabled = ParseBool(value, false);
						break;
					case "clshsourcefolder":
						options.clshSourceFolder = value;
						break;
					case "clshmode":
						options.clshMode = value;
						break;
					case "clshsinglefile":
						options.clshSingleFile = value;
						break;
					case "clshtargetfile":
						options.clshTargetFile = value;
						break;
					case "clshenablerotation":
						options.clshEnableRotation = ParseBool(value, false);
						break;
					case "clshrotationintervalseconds":
						options.clshRotationIntervalSeconds = (int)ParseDouble(value, options.clshRotationIntervalSeconds);
						break;
					case "clshrotationonly":
						options.clshRotationOnly = ParseBool(value, false);
						break;
					case "warnonrepatch":
						options.warnOnRepatch = ParseBool(value, true);
						break;
					case "playsoundonpatchcomplete":
						options.playSoundOnPatchComplete = ParseBool(value, false);
						break;
					case "autoclickplayafterpatch":
						options.autoClickPlayAfterPatch = ParseBool(value, false);
						break;
					case "checkextensions":
						options.checkExtensions = ParseBool(value, true);
						break;
					case "watchlauncher":
						options.watchLauncher = ParseBool(value, true);
						break;
					case "autopatchwhenready":
						options.autoPatchWhenReady = ParseBool(value, true);
						break;
					case "autopatchonlaunchersound":
						options.autoPatchOnLauncherSound = ParseBool(value, false);
						break;
					case "fixslashes":
						options.fixSlashes = ParseBool(value, true);
						break;
					case "legacyview":
						options.legacyView = ParseBool(value, false);
						break;
					case "createbackup":
						options.createBackup = ParseBool(value, true);
						break;
					case "showlauncheroverlay":
						options.showLauncherOverlay = ParseBool(value, false);
						break;
					case "overlayleft":
						options.overlayLeft = ParseDouble(value, options.overlayLeft);
						break;
					case "overlaytop":
						options.overlayTop = ParseDouble(value, options.overlayTop);
						break;
					case "overlayright":
						options.overlayRight = ParseDouble(value, options.overlayRight);
						break;
					case "overlaybottom":
						options.overlayBottom = ParseDouble(value, options.overlayBottom);
						break;
					case "playsampleleft":
						options.playSampleLeft = ParseDouble(value, options.playSampleLeft);
						break;
					case "playsampletop":
						options.playSampleTop = ParseDouble(value, options.playSampleTop);
						break;
					case "playsampleright":
						options.playSampleRight = ParseDouble(value, options.playSampleRight);
						break;
					case "playsamplebottom":
						options.playSampleBottom = ParseDouble(value, options.playSampleBottom);
						break;
					case "playreadyluma":
						options.playReadyLuma = ParseDouble(value, options.playReadyLuma);
						break;
				}
			}
		}
		catch (Exception)
		{
			// a broken options file should never stop the tool from starting
		}
		return options;
	}

	public void Save()
	{
		try
		{
			System.Collections.Generic.List<string> lines = new()
			{
				"; Options for the SWTOR File Changer itself.",
				"; This is NOT the change list - that is still settings.txt",
				"",
				"; New Sci-Fi skin (true) or the classic light/dark tool (false)",
				"useNewUI=" + (useNewUI ? "true" : "false"),
				"",
				"; Dark colour scheme - classic UI only",
				"darkMode=" + (darkMode ? "true" : "false"),
				"",
				"; Start maximised instead of at the designed default size",
				"fullscreenOnStartup=" + (fullscreenOnStartup ? "true" : "false"),
				"",
				"; Base UI text size in points, applied to every window",
				"globalFontSize=" + Num(globalFontSize),
				"",
				"; Login automation - pastes credentials into the launcher after Open SWTOR Launcher.",
				"; Each saved account is one line: name|username|DPAPI-protected password - the",
				"; password is encrypted for this Windows account, never stored in plain text.",
			};

			foreach (LoginProfile profile in loginProfiles)
				lines.Add("loginProfile=" + profile.name.Replace("|", "") + "|" + profile.username + "|" + profile.passwordProtected);

			lines.Add("activeLoginProfile=" + activeLoginProfile);
			lines.Add("loginPasteDelaySeconds=" + Num(loginPasteDelaySeconds));
			lines.Add("loginAbortIfNotForeground=" + (loginAbortIfNotForeground ? "true" : "false"));
			lines.Add("loginAlwaysResetIntro=" + (loginAlwaysResetIntro ? "true" : "false"));
			lines.Add("loginAccountIniPath=" + loginAccountIniPath);
			lines.Add("loginAutoPlayMp3=" + (loginAutoPlayMp3 ? "true" : "false"));
			lines.Add("loginMp3Path=" + loginMp3Path);
			lines.Add("");

			lines.Add("; Loading Screen Handler - ported from the standalone SWTOR_CLSH tool.");
			lines.Add("clshEnabled=" + (clshEnabled ? "true" : "false"));
			lines.Add("clshSourceFolder=" + clshSourceFolder);
			lines.Add("clshMode=" + clshMode);
			lines.Add("clshSingleFile=" + clshSingleFile);
			lines.Add("clshTargetFile=" + clshTargetFile);
			lines.Add("clshEnableRotation=" + (clshEnableRotation ? "true" : "false"));
			lines.Add("clshRotationIntervalSeconds=" + clshRotationIntervalSeconds);
			lines.Add("clshRotationOnly=" + (clshRotationOnly ? "true" : "false"));
			lines.Add("");

			lines.Add("; Login-ready pixel trigger - same technique as the PLAY-button auto-patch trigger.");
			lines.Add("; Samples the red update banner (present while checking, gone once ready).");
			lines.Add("loginBannerSampleLeft=" + Num(loginBannerSampleLeft));
			lines.Add("loginBannerSampleTop=" + Num(loginBannerSampleTop));
			lines.Add("loginBannerSampleRight=" + Num(loginBannerSampleRight));
			lines.Add("loginBannerSampleBottom=" + Num(loginBannerSampleBottom));
			lines.Add("loginBannerRedness=" + Num(loginBannerRedness));
			lines.Add("");

			lines.AddRange(new[]
			{
				"; Ask for confirmation before patching a second time in the same session",
				"warnOnRepatch=" + (warnOnRepatch ? "true" : "false"),
				"",
				"; Play a Windows system sound once a patch run finishes",
				"playSoundOnPatchComplete=" + (playSoundOnPatchComplete ? "true" : "false"),
				"",
				"; Focus launcher.exe and auto-click its PLAY button once a patch run finishes",
				"autoClickPlayAfterPatch=" + (autoClickPlayAfterPatch ? "true" : "false"),
				"",
				"; Scan settings.txt for entries that are missing a file extension",
				"checkExtensions=" + (checkExtensions ? "true" : "false"),
				"",
				"; Lock the patch button unless the SWTOR launcher is running",
				"watchLauncher=" + (watchLauncher ? "true" : "false"),
				"",
				"; Patch automatically once the launcher's PLAY button turns ready",
				"autoPatchWhenReady=" + (autoPatchWhenReady ? "true" : "false"),
				"",
				"; Rewrite any \\ in settings.txt as / when it is loaded",
				"fixSlashes=" + (fixSlashes ? "true" : "false"),
				"",
				"; Change list shows only replace/replacehash/replacenode lines, hiding comments/blanks",
				"legacyView=" + (legacyView ? "true" : "false"),
				"",
				"; Keep a copy of each archive before it's patched",
				"createBackup=" + (createBackup ? "true" : "false"),
				"",
				"; --- WIP features tab, off by default and not confirmed reliable ---",
				"",
				"; Patch automatically when the launcher plays its ready sound, then focus the launcher",
				"autoPatchOnLauncherSound=" + (autoPatchOnLauncherSound ? "true" : "false"),
				"",
				"; Float an Apply Mods button over the launcher's PLAY button",
				"showLauncherOverlay=" + (showLauncherOverlay ? "true" : "false"),
				"",
				"; Where the PLAY button is inside the launcher window, as fractions of it.",
				"; Nudge these if the overlay does not line up on your setup.",
				"overlayLeft=" + Num(overlayLeft),
				"overlayTop=" + Num(overlayTop),
				"overlayRight=" + Num(overlayRight),
				"overlayBottom=" + Num(overlayBottom),
				"",
				"; Strip of the PLAY arrow that is sampled to see if it has lit up.",
				"; It must stay clear of the overlay above, or it reads the overlay instead.",
				"playSampleLeft=" + Num(playSampleLeft),
				"playSampleTop=" + Num(playSampleTop),
				"playSampleRight=" + Num(playSampleRight),
				"playSampleBottom=" + Num(playSampleBottom),
				"",
				"; Brightness at which PLAY counts as lit (dark is about 143, gold about 215)",
				"playReadyLuma=" + Num(playReadyLuma)
			});

			File.WriteAllLines(FILE_NAME, lines);
		}
		catch (Exception)
		{
			// saving options is never worth crashing over
		}
	}

	private static string Num(double value)
	{
		return value.ToString("0.####", CultureInfo.InvariantCulture);
	}

	private static double ParseDouble(string value, double fallback)
	{
		if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
			return parsed;
		return fallback;
	}

	private static bool ParseBool(string value, bool fallback)
	{
		switch (value.ToLowerInvariant())
		{
			case "true":
			case "1":
			case "yes":
			case "on":
				return true;
			case "false":
			case "0":
			case "no":
			case "off":
				return false;
			default:
				return fallback;
		}
	}
}

/// <summary>One saved SWTOR account: a display name plus the credentials login automation pastes.</summary>
public class LoginProfile
{
	public string name { get; set; } = "";
	public string username { get; set; } = "";

	/// <summary>DPAPI-protected (CurrentUser scope) password, never stored in plain text. See Dpapi.cs.</summary>
	public string passwordProtected { get; set; } = "";

	public override string ToString()
	{
		return name;
	}
}
