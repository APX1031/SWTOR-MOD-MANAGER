using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Ports the credential-paste half of the old Python "SWTOR Startup Suite" tool: once the
/// launcher window can be confirmed focused, wait the configured delay, then paste the selected
/// account's username/password and press Enter. Also carries the smaller launch-time extras
/// that rode along with it: resetting the intro-cinematic flag, playing a sound, and keeping a
/// custom loading screen image in place while the launcher/game are running.
/// </summary>
public static class LoginAutomation
{
	/// <summary>
	/// Waits for the launcher window, focuses it, pastes the given account's credentials, then
	/// presses Enter. Must be called from the UI thread (it uses the Clipboard and SendKeys,
	/// both of which require an STA thread with a message pump) and awaited without
	/// ConfigureAwait(false), so every continuation lands back on that thread. Does nothing if
	/// no account is selected or it has no username/password saved.
	///
	/// This runs the window-wait -> foreground -> ready -> paste sequence exactly once and never
	/// retries it: retrying means re-finding "the launcher window" and re-checking "is it ready"
	/// from scratch, but pressing Enter can hand the user off to a different screen entirely (a
	/// security key prompt, for one) - a "retry" at that point pastes this account's credentials
	/// into whatever that next screen happens to be. Clipboard flakiness is still retried, but
	/// only inside PasteText, which stays on the one field it was asked to fill and never
	/// re-navigates.
	/// </summary>
	public static async Task RunAsync(AppOptions options, LoginProfile profile, Func<IntPtr> findLauncherWindow, ILogger logger, CancellationToken cancellationToken = default)
	{
		if (profile == null)
			return;

		string username = profile.username;
		string password = Dpapi.Unprotect(profile.passwordProtected);

		if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
			return;

		pasteCounter = 0;
		logger.Log("Login automation: starting for account \"" + profile.name + "\".");

		if (cancellationToken.IsCancellationRequested)
			return;

		IntPtr hwnd = await WaitForLauncherWindowAsync(findLauncherWindow, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(true);
		if (hwnd == IntPtr.Zero)
		{
			logger.Warning("Login automation: launcher window never appeared - giving up.");
			return;
		}

		bool confirmed = ForceForeground(hwnd) && IsForegroundWindow(hwnd);
		if (!confirmed)
		{
			if (options.loginAbortIfNotForeground)
			{
				logger.Warning("Login automation: launcher window could not be confirmed in the foreground - "
					+ "not pasting credentials. Turn off \"Abort if not in foreground\" in Options to paste anyway.");
				return;
			}

			logger.Warning("Login automation: launcher window not confirmed in the foreground; pasting anyway (safety disabled).");
		}

		bool stillOpen = await WaitForLoginFormReadyAsync(options, hwnd, logger, cancellationToken).ConfigureAwait(true);

		if (cancellationToken.IsCancellationRequested || !stillOpen)
			return;

		bool ok = await PerformPasteAsync(username, password, logger).ConfigureAwait(true);
		logger.Log(ok
			? "Login automation: credentials pasted."
			: "Login automation: paste did not complete - not retrying (retrying risks pasting into whatever screen comes next). Submit manually.");

		// Ends here, period - no further keystrokes of any kind once Enter has been sent.
	}

	private static async Task<IntPtr> WaitForLauncherWindowAsync(Func<IntPtr> findLauncherWindow, TimeSpan timeout, CancellationToken cancellationToken)
	{
		DateTime deadline = DateTime.UtcNow + timeout;
		while (DateTime.UtcNow < deadline)
		{
			if (cancellationToken.IsCancellationRequested)
				return IntPtr.Zero;

			IntPtr hwnd = findLauncherWindow();
			if (hwnd != IntPtr.Zero)
				return hwnd;

			await Task.Delay(250, cancellationToken).ConfigureAwait(true);
		}

		return IntPtr.Zero;
	}

	private const int LoginReadyPollMs = 300;
	private const int LoginReadyTimeoutMs = 60000;

	/// <summary>
	/// Waits for the launcher's red "looking for available updates" banner to disappear before
	/// pasting - the same pixel-sampling technique the PLAY-button auto-patch trigger uses, just
	/// watching a different spot. A fixed delay alone can fire too early if the launcher's
	/// update check happens to run long, pasting into a form that then gets reset. The
	/// configured paste delay still applies on top of the trigger (as a settle buffer once the
	/// banner is gone, and as the fallback wait if it never goes away within the timeout) rather
	/// than being replaced by it.
	/// </summary>
	/// <summary>Returns false if the launcher window closed before the form was confirmed ready - the caller must not paste in that case.</summary>
	private static async Task<bool> WaitForLoginFormReadyAsync(AppOptions options, IntPtr hwnd, ILogger logger, CancellationToken cancellationToken)
	{
		if (!TryGetWindowBounds(hwnd, out Rectangle window))
		{
			if (options.loginPasteDelaySeconds > 0)
				await Task.Delay(TimeSpan.FromSeconds(options.loginPasteDelaySeconds), cancellationToken).ConfigureAwait(true);
			return true;
		}

		DateTime deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(LoginReadyTimeoutMs);
		bool? lastReady = null;

		while (DateTime.UtcNow < deadline)
		{
			if (cancellationToken.IsCancellationRequested)
				return false;

			if (!IsWindow(hwnd))
			{
				logger.Log("Login automation: launcher window closed - stopping, nothing to paste into.");
				return false;
			}

			// Sampling only ever reads whatever screen pixels sit at the launcher's captured
			// bounds - if focus moved to a different window that happens to overlap that same
			// spot, a low-redness reading there says nothing about the actual launcher, so it
			// can't count as "ready" unless the launcher is still the one actually in front.
			bool focused = IsForegroundWindow(hwnd);
			double redness = -1;
			bool ready = focused && IsLoginBannerGone(window, options, out redness);
			if (ready != lastReady)
			{
				lastReady = ready;
				logger.Log("Login automation: update banner is " + (ready ? "gone - form ready." : focused ? "still showing." : "launcher not focused - ignoring this spot.")
					+ " Redness " + redness.ToString("F0") + ", needs <= " + options.loginBannerRedness.ToString("F0") + ".");
			}

			if (ready)
			{
				// A single "gone" reading can be a momentary flicker (a repaint mid-transition
				// briefly not showing the banner) rather than the form genuinely being ready -
				// confirm it's still gone after a pause before trusting it.
				await Task.Delay(1000, cancellationToken).ConfigureAwait(true);
				if (cancellationToken.IsCancellationRequested)
					return false;

				if (!IsWindow(hwnd))
				{
					logger.Log("Login automation: launcher window closed - stopping, nothing to paste into.");
					return false;
				}

				bool stillReady = IsForegroundWindow(hwnd) && IsLoginBannerGone(window, options, out double confirmRedness);
				if (!stillReady)
				{
					logger.Log("Login automation: no longer ready when re-checked - still watching.");
					lastReady = false;
					continue;
				}

				if (options.loginPasteDelaySeconds > 0)
					await Task.Delay(TimeSpan.FromSeconds(options.loginPasteDelaySeconds), cancellationToken).ConfigureAwait(true);
				return IsWindow(hwnd) && IsForegroundWindow(hwnd);
			}

			await Task.Delay(LoginReadyPollMs, cancellationToken).ConfigureAwait(true);
		}

		if (!IsWindow(hwnd))
		{
			logger.Log("Login automation: launcher window closed - stopping, nothing to paste into.");
			return false;
		}

		if (!IsForegroundWindow(hwnd))
		{
			logger.Warning("Login automation: launcher never came back into focus - not pasting.");
			return false;
		}

		logger.Warning("Login automation: gave up waiting for the login form to become ready after "
			+ (LoginReadyTimeoutMs / 1000) + "s - pasting anyway.");
		if (options.loginPasteDelaySeconds > 0)
			await Task.Delay(TimeSpan.FromSeconds(options.loginPasteDelaySeconds), cancellationToken).ConfigureAwait(true);
		return IsWindow(hwnd) && IsForegroundWindow(hwnd);
	}

	/// <summary>
	/// The update banner is a fairly uniform dark red/maroon bar - "redness" here is how much
	/// the sampled strip's average red channel outweighs green and blue. High while the banner
	/// is showing, low once it is replaced by the login form's background art.
	/// </summary>
	private static bool IsLoginBannerGone(Rectangle window, AppOptions options, out double redness)
	{
		redness = 0;

		Rectangle sample = RelativeRect(window,
			options.loginBannerSampleLeft, options.loginBannerSampleTop, options.loginBannerSampleRight, options.loginBannerSampleBottom);

		if (sample.Width < 2 || sample.Height < 2)
			return false;

		try
		{
			using Bitmap bitmap = new(sample.Width, sample.Height);
			using (Graphics graphics = Graphics.FromImage(bitmap))
				graphics.CopyFromScreen(sample.Left, sample.Top, 0, 0, sample.Size);

			long totalR = 0, totalG = 0, totalB = 0;
			int count = 0;

			for (int y = 0; y < bitmap.Height; y += 2)
			{
				for (int x = 0; x < bitmap.Width; x += 2)
				{
					Color pixel = bitmap.GetPixel(x, y);
					totalR += pixel.R;
					totalG += pixel.G;
					totalB += pixel.B;
					count++;
				}
			}

			if (count == 0)
				return false;

			double avgR = (double)totalR / count;
			double avgG = (double)totalG / count;
			double avgB = (double)totalB / count;
			redness = avgR - Math.Max(avgG, avgB);

			return redness <= options.loginBannerRedness;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>Slices a sub rectangle out of the launcher window using relative fractions.</summary>
	private static Rectangle RelativeRect(Rectangle window, double left, double top, double right, double bottom)
	{
		int x = window.Left + (int)Math.Round(window.Width * left);
		int y = window.Top + (int)Math.Round(window.Height * top);
		int w = (int)Math.Round(window.Width * (right - left));
		int h = (int)Math.Round(window.Height * (bottom - top));

		return new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
	}

	/// <summary>
	/// Visible frame of a window. GetWindowRect includes the invisible resize border on
	/// current Windows, so the DWM frame is used when it is available.
	/// </summary>
	private static bool TryGetWindowBounds(IntPtr handle, out Rectangle bounds)
	{
		bounds = Rectangle.Empty;

		try
		{
			if (DwmGetWindowAttribute(handle, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0
				&& frame.Right > frame.Left && frame.Bottom > frame.Top)
			{
				bounds = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
				return true;
			}

			if (GetWindowRect(handle, out RECT window) && window.Right > window.Left)
			{
				bounds = Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom);
				return true;
			}
		}
		catch (Exception)
		{
		}

		return false;
	}

	private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

	[StructLayout(LayoutKind.Sequential)]
	private struct RECT
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	[DllImport("dwmapi.dll")]
	private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

	[DllImport("user32.dll")]
	private static extern bool IsWindow(IntPtr hWnd);

	private static async Task<bool> PerformPasteAsync(string username, string password, ILogger logger)
	{
		bool enterSent = false;
		try
		{
			logger.Log("Login automation: pasting username and password.");

			// Select-all before each paste so a field that already has text in it (a browser
			// autofill suggestion, or a leftover value from a prior attempt) gets fully replaced
			// instead of the new text being inserted alongside whatever was already there.
			SendKeys.SendWait("^a");
			if (!PasteText(username, clearAfter: false, logger))
				return false;
			SendKeys.SendWait("{TAB}");
			await Task.Delay(150).ConfigureAwait(true);
			SendKeys.SendWait("^a");
			if (!PasteText(password, clearAfter: true, logger))
				return false;

			// No Tab here - the sequence is username, Tab, password, Enter, period. Tabbing
			// again would move focus into the (optional) Security Key field on this same form,
			// which is exactly what was triggering the launcher's own autofill to populate it
			// with a leftover value from a different account before Enter got sent.
			await Task.Delay(150).ConfigureAwait(true);
			SendKeys.SendWait("{ENTER}");
			enterSent = true;
			logger.Log("Login automation: Enter pressed.");

			return true;
		}
		catch (Exception exception)
		{
			// If Enter already went out, the credentials were submitted - whatever threw came
			// after that (e.g. a logging call), and returning false here would send the retry
			// loop back in to paste again into whatever screen shows up next (a security key
			// prompt, for one), overwriting it with this attempt's credentials. Once submitted,
			// this run is done no matter what.
			if (enterSent)
			{
				logger.Log("Login automation: credentials were already submitted before this error - not retrying. " + exception.Message);
				return true;
			}

			logger.Warning("Login automation: paste failed - " + exception.Message);
			return false;
		}
	}

	/// <summary>
	/// The clipboard is shared, global, and frequently locked by other applications - Clipboard
	/// .SetText can appear to succeed while the clipboard still holds the previous contents, in
	/// which case Ctrl+V silently pastes the wrong thing. Reading it back is the only way to
	/// know it actually took.
	/// </summary>
	// Reset to 0 at the start of every RunAsync call - counts actual Ctrl+V keystrokes sent
	// this run, so the log can prove exactly how many paste actions happened (2 expected:
	// username, then password) regardless of what triggered them.
	private static int pasteCounter;

	private static bool PasteText(string text, bool clearAfter, ILogger logger)
	{
		if (string.IsNullOrEmpty(text))
			return false;

		for (int attempt = 1; attempt <= 3; attempt++)
		{
			try
			{
				Clipboard.SetText(text);
				Thread.Sleep(60);
				if (Clipboard.GetText() == text)
				{
					SendKeys.SendWait("^v");
					logger.Log("Login automation: Ctrl+V paste #" + (++pasteCounter) + " sent (" + text.Length + " chars).");
					Thread.Sleep(100);
					if (clearAfter)
						ClearClipboard();
					return true;
				}

				logger.Warning("Login automation: clipboard verification failed (attempt " + attempt + "/3).");
			}
			catch (Exception)
			{
				logger.Warning("Login automation: clipboard error (attempt " + attempt + "/3), retrying.");
			}

			Thread.Sleep(250);
		}

		logger.Warning("Login automation: clipboard unusable after 3 attempts.");
		return false;
	}

	private static void ClearClipboard()
	{
		try
		{
			Clipboard.Clear();
		}
		catch (Exception)
		{
		}
	}

	/// <summary>
	/// Sets the intro-cinematic-seen flag in the account .ini back to 0, so the boot cinematic
	/// plays again on this launch instead of being skipped.
	/// </summary>
	public static void ResetIntroFlag(string accountIniPath, ILogger logger)
	{
		if (string.IsNullOrWhiteSpace(accountIniPath))
		{
			logger.Log("Intro reset skipped: no account .ini path set in Options.");
			return;
		}

		if (!File.Exists(accountIniPath))
		{
			logger.Warning("Intro reset skipped: account .ini not found at " + accountIniPath);
			return;
		}

		try
		{
			string[] lines = File.ReadAllLines(accountIniPath);
			bool updated = false;

			for (int i = 0; i < lines.Length; i++)
			{
				if (lines[i].TrimStart().StartsWith("Movies_SeenBootFlowMovies", StringComparison.OrdinalIgnoreCase))
				{
					lines[i] = "Movies_SeenBootFlowMovies = 0";
					updated = true;
					break;
				}
			}

			if (!updated)
			{
				Array.Resize(ref lines, lines.Length + 1);
				lines[^1] = "Movies_SeenBootFlowMovies = 0";
			}

			File.WriteAllLines(accountIniPath, lines);
			logger.Log("Intro cinematic flag reset - it will play again this launch.");
		}
		catch (Exception exception)
		{
			logger.Warning("Could not reset the intro flag: " + exception.Message);
		}
	}

	/// <summary>Plays a sound file via the legacy MCI API - no extra package needed for MP3 playback.</summary>
	public static void PlaySound(string path, ILogger logger)
	{
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
		{
			logger.Warning("Login automation: sound file not found: " + path);
			return;
		}

		try
		{
			MciSendString("close swtorLoginAlert", null, 0, IntPtr.Zero);
			MciSendString("open \"" + path + "\" type mpegvideo alias swtorLoginAlert", null, 0, IntPtr.Zero);
			MciSendString("play swtorLoginAlert", null, 0, IntPtr.Zero);
		}
		catch (Exception exception)
		{
			logger.Warning("Login automation: could not play sound - " + exception.Message);
		}
	}

	// ---- window focus (AttachThreadInput trick for SetForegroundWindow's focus lock) ----

	private static bool ForceForeground(IntPtr hwnd)
	{
		try
		{
			if (hwnd == IntPtr.Zero)
				return false;

			const int SW_RESTORE = 9;

			if (IsIconic(hwnd))
				ShowWindow(hwnd, SW_RESTORE);

			BringWindowToTop(hwnd);
			SetForegroundWindow(hwnd);
			Thread.Sleep(100);
			if (IsForegroundWindow(hwnd))
				return true;

			// SetForegroundWindow is refused when the calling process isn't already the
			// foreground process - exactly our situation, since the launcher took focus when
			// it started. Sharing the foreground thread's input queue lifts that restriction.
			IntPtr foreground = GetForegroundWindow();
			if (foreground == IntPtr.Zero)
				return false;

			uint foregroundThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
			uint targetThread = GetWindowThreadProcessId(hwnd, IntPtr.Zero);
			uint currentThread = GetCurrentThreadId();

			bool attachedForeground = foregroundThread != currentThread && AttachThreadInput(currentThread, foregroundThread, true);
			bool attachedTarget = targetThread != foregroundThread && targetThread != currentThread && AttachThreadInput(currentThread, targetThread, true);
			try
			{
				ShowWindow(hwnd, SW_RESTORE);
				BringWindowToTop(hwnd);
				SetForegroundWindow(hwnd);
				SetActiveWindow(hwnd);
				SetFocus(hwnd);
				Thread.Sleep(100);
			}
			finally
			{
				if (attachedForeground)
					AttachThreadInput(currentThread, foregroundThread, false);
				if (attachedTarget)
					AttachThreadInput(currentThread, targetThread, false);
			}

			return IsForegroundWindow(hwnd);
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool IsForegroundWindow(IntPtr hwnd)
	{
		return hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;
	}

	[DllImport("user32.dll")]
	private static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

	[DllImport("user32.dll")]
	private static extern bool IsIconic(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern bool BringWindowToTop(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern bool SetActiveWindow(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern IntPtr SetFocus(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

	[DllImport("kernel32.dll")]
	private static extern uint GetCurrentThreadId();

	[DllImport("user32.dll")]
	private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

	[DllImport("winmm.dll", CharSet = CharSet.Auto)]
	private static extern int MciSendString(string command, StringBuilder buffer, int bufferSize, IntPtr hwndCallback);
}
