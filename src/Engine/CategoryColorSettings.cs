using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace FileChanger;

/// <summary>
/// User-customizable colours for the change list, layered on top of Theme's built-in
/// light/dark defaults. Two kinds of override:
///  - a fixed colour for one of the built-in kinds (Texture/Fx/Node/Material/Model/Other),
///    replacing the theme-adaptive default in both light and dark mode
///  - a fixed colour for an arbitrary extension the user adds themselves (e.g. ".bnk"),
///    which wins over the built-in kind colour entirely
/// Stored next to the exe as a small key=value text file, same pattern as AppOptions.
/// Purely cosmetic - never affects patching itself.
/// </summary>
public class CategoryColorSettings
{
	public static readonly string FILE_NAME = ModManager.AppPaths.Data("categorycolors.txt"); // MOD MANAGER: kept in the mod manager folder, seeded from the File Changer copy

	public Dictionary<FileCategory.Kind, Color> KindOverrides { get; } = new();
	public Dictionary<string, Color> ExtensionColors { get; } = new();

	/// <summary>Colour to actually paint a change list row with.</summary>
	public Color Resolve(FileCategory.Kind kind, string extension)
	{
		if (!string.IsNullOrEmpty(extension) && ExtensionColors.TryGetValue(extension.ToLowerInvariant(), out Color custom))
			return custom;

		if (KindOverrides.TryGetValue(kind, out Color overridden))
			return overridden;

		return Theme.CategoryColor(kind);
	}

	public static CategoryColorSettings Load()
	{
		CategoryColorSettings settings = new();
		try
		{
			if (!File.Exists(FILE_NAME))
				return settings;

			foreach (string line in File.ReadAllLines(FILE_NAME))
			{
				string trimmed = line.Trim();
				if (trimmed.Length == 0 || trimmed.StartsWith(";") || trimmed.StartsWith("#"))
					continue;

				int separator = trimmed.IndexOf('=');
				if (separator <= 0)
					continue;

				string key = trimmed.Substring(0, separator).Trim();
				string value = trimmed.Substring(separator + 1).Trim();

				if (!TryParseColor(value, out Color color))
					continue;

				if (key.StartsWith("."))
					settings.ExtensionColors[key.ToLowerInvariant()] = color;
				else if (Enum.TryParse(key, true, out FileCategory.Kind kind))
					settings.KindOverrides[kind] = color;
			}
		}
		catch (Exception)
		{
			// a broken colour file should never stop the tool from starting
		}
		return settings;
	}

	public void Save()
	{
		try
		{
			List<string> lines = new()
			{
				"; Custom colours for the change list. Purely cosmetic.",
				"; Built-in kinds: Texture, Fx, Node, Material, Model, Other",
				"; Custom extensions start with a dot, e.g. .bnk=FFAA00, and win over the kind colour.",
				""
			};

			foreach (var pair in KindOverrides)
				lines.Add(pair.Key + "=" + FormatColor(pair.Value));

			if (KindOverrides.Count > 0)
				lines.Add("");

			foreach (var pair in ExtensionColors)
				lines.Add(pair.Key + "=" + FormatColor(pair.Value));

			File.WriteAllLines(FILE_NAME, lines);
		}
		catch (Exception)
		{
			// saving colours is never worth crashing over
		}
	}

	private static string FormatColor(Color color)
	{
		return color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
	}

	private static bool TryParseColor(string hex, out Color color)
	{
		color = Color.Empty;
		hex = hex.TrimStart('#');

		if (hex.Length != 6)
			return false;

		if (!int.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int r)) return false;
		if (!int.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int g)) return false;
		if (!int.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int b)) return false;

		color = Color.FromArgb(r, g, b);
		return true;
	}
}
