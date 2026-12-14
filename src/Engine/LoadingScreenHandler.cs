using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileChanger;

/// <summary>
/// Ported from the standalone SWTOR_CLSH tool: swaps in a custom LoadingScreen.jpg either when
/// launcher.exe starts (picking a random JPG from a folder, or always the same specific file),
/// on a timed rotation independent of that, or both together. "Rotation-only" skips the
/// launcher-start trigger entirely, matching the standalone tool's override.
/// </summary>
public class LoadingScreenHandler
{
	private readonly Random random = new();
	private bool previousLauncherRunning;
	private List<string> rotationList = new();
	private int rotationIndex;
	private DateTime nextRotationUtc = DateTime.MinValue;
	private bool warnedNoJpgs;   // MOD MANAGER

	/// <summary>Call once per second or so, alongside whatever else already polls launcher/game state.</summary>
	public void Tick(AppOptions options, bool launcherRunning, ILogger logger)
	{
		if (!options.clshEnabled)
		{
			previousLauncherRunning = false;
			rotationList.Clear();
			nextRotationUtc = DateTime.MinValue;
			return;
		}

		if (!options.clshRotationOnly)
		{
			if (launcherRunning && !previousLauncherRunning)
			{
				logger.Log("Loading screen handler: launcher.exe detected - applying configured loading screen.");
				if (Apply(options, SelectImage(options), logger))
					logger.Log("Loading screen handler: loading screen updated for this launcher session.");
				else
					logger.Warning("Loading screen handler: failed to update the loading screen.");
			}

			previousLauncherRunning = launcherRunning;
		}

		if (!options.clshEnableRotation)
		{
			nextRotationUtc = DateTime.MinValue;
			return;
		}

		if (nextRotationUtc == DateTime.MinValue)
			nextRotationUtc = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(1, options.clshRotationIntervalSeconds));

		if (DateTime.UtcNow < nextRotationUtc)
			return;

		nextRotationUtc = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(1, options.clshRotationIntervalSeconds));

		if (rotationList.Count == 0 && !InitRotationList(options))
		{
			// MOD MANAGER: say it once, not every rotation interval
			if (!warnedNoJpgs) logger.Warning("Loading screen handler: timed rotation halted - no valid JPGs available. Pick a folder of JPGs in Options > Loading Screen, or turn the feature off there.");
			warnedNoJpgs = true;
			return;
		}
		warnedNoJpgs = false;

		string image = rotationList[rotationIndex];
		rotationIndex = (rotationIndex + 1) % rotationList.Count;

		logger.Log("Loading screen handler: timed rotation - updating loading screen.");
		Apply(options, image, logger);
	}

	private bool InitRotationList(AppOptions options)
	{
		List<string> candidates = FindJpgs(options.clshSourceFolder);
		if (candidates.Count == 0)
			return false;

		for (int i = candidates.Count - 1; i > 0; i--)
		{
			int j = random.Next(i + 1);
			(candidates[i], candidates[j]) = (candidates[j], candidates[i]);
		}

		rotationList = candidates;
		rotationIndex = 0;
		return true;
	}

	private string SelectImage(AppOptions options)
	{
		if (options.clshMode == "single")
			return options.clshSingleFile;

		List<string> candidates = FindJpgs(options.clshSourceFolder);
		return candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
	}

	private static List<string> FindJpgs(string folder)
	{
		if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
			return new List<string>();

		return Directory.GetFiles(folder, "*.jpg")
			.Concat(Directory.GetFiles(folder, "*.jpeg"))
			.ToList();
	}

	/// <summary>Also used directly by the Options dialog's "Test Now" button.</summary>
	public static bool Apply(AppOptions options, string imagePath, ILogger logger)
	{
		if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
		{
			logger.Warning("Loading screen handler: no valid image selected.");
			return false;
		}

		string target = options.clshTargetFile;
		string targetDir = string.IsNullOrWhiteSpace(target) ? null : Path.GetDirectoryName(target);
		if (targetDir == null || !Directory.Exists(targetDir))
		{
			logger.Warning("Loading screen handler: target directory does not exist.");
			return false;
		}

		try
		{
			File.Copy(imagePath, target, true);
			return true;
		}
		catch (Exception exception)
		{
			logger.Warning("Loading screen handler: could not update the loading screen - " + exception.Message);
			return false;
		}
	}
}
