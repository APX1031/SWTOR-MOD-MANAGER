using System;
using System.Globalization;
using System.IO;

namespace FileChanger;

/// <summary>
/// Fastest patch run so far, in seconds (lower is better). Stored next to the exe as a single
/// number - broken or missing files just mean there is no best yet, never a crash.
/// </summary>
public static class PersonalBest
{
	private static readonly string FILE_NAME = ModManager.AppPaths.Data("personalbest.txt"); // MOD MANAGER: kept in the mod manager folder, seeded from the File Changer copy

	public static double? Load()
	{
		try
		{
			if (!File.Exists(FILE_NAME))
				return null;

			string text = File.ReadAllText(FILE_NAME).Trim();
			if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0)
				return seconds;
		}
		catch (Exception)
		{
			// a broken personal best file is never worth bothering the user about
		}
		return null;
	}

	public static void Save(double seconds)
	{
		try
		{
			File.WriteAllText(FILE_NAME, seconds.ToString("F2", CultureInfo.InvariantCulture));
		}
		catch (Exception)
		{
			// saving the best time is never worth crashing over
		}
	}
}
