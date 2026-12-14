using System;
using System.Collections.Generic;

namespace FileChanger;

public enum SettingsIssueKind
{
	/// <summary>Game path has no file extension, e.g. ends in "thermite_mortar" not "thermite_mortar.fxspec".</summary>
	MissingExtension,

	/// <summary>Line names a verb (replace/replacehash/replacenode) but has no 3rd token (the replacement filename).</summary>
	MissingReplacement,

	/// <summary>Looked fine going in, but the last patch run actually failed to apply it.</summary>
	PatchFailed
}

/// <summary>
/// One settings.txt line that looks wrong, e.g.
///   replace /resources/.../thermite_mortar_gtae_expanding thermite_mortar_gtae_expanding.fxspec
/// where the game path has lost its file extension.
/// </summary>
public class SettingsIssue
{
	public SettingsIssueKind kind { get; set; } = SettingsIssueKind.MissingExtension;

	/// <summary>Zero based index of the line inside settings.txt.</summary>
	public int lineIndex { get; set; }

	/// <summary>The line exactly as it appears in the file.</summary>
	public string rawLine { get; set; } = "";

	/// <summary>Second token: the path inside the game archives.</summary>
	public string gamePath { get; set; } = "";

	/// <summary>Third token: the replacement file inside the files folder. Empty for MissingReplacement.</summary>
	public string replacementFile { get; set; } = "";

	/// <summary>Extension picked in the fix dialog, set just before the file is rewritten.</summary>
	public string chosenExtension { get; set; } = "";

	/// <summary>Human friendly (1 based) line number.</summary>
	public int lineNumber => lineIndex + 1;
}

/// <summary>
/// Checks settings.txt entries for game paths that are missing their file extension,
/// and rewrites those lines once the user has confirmed the extension to add.
/// </summary>
public static class SettingsValidator
{
	/// <summary>
	/// True when the game path already ends in an extension.
	/// Uses the same rules as the replacer, so .tiny.dds / .lod.gr2 etc. are handled.
	/// </summary>
	public static bool HasExtension(string gamePath)
	{
		if (string.IsNullOrWhiteSpace(gamePath))
			return false;
		return Helpers.GetFullExtension(gamePath).Length > 0;
	}

	/// <summary>
	/// The extension the game path most likely needs, taken from the replacement file
	/// on the same line (that one virtually always keeps its extension).
	/// </summary>
	public static string SuggestExtension(string replacementFile)
	{
		if (string.IsNullOrWhiteSpace(replacementFile))
			return "";
		return Helpers.GetFullExtension(replacementFile);
	}

	/// <summary>Trims whitespace and makes sure the extension starts with a dot.</summary>
	public static string Normalize(string extension)
	{
		if (string.IsNullOrWhiteSpace(extension))
			return "";
		string trimmed = extension.Trim();
		if (!trimmed.StartsWith("."))
			trimmed = "." + trimmed;
		return trimmed;
	}

	/// <summary>
	/// Returns the line with the extension appended to the game path.
	/// Everything else on the line (spacing, casing, trailing comments) is left alone.
	/// </summary>
	public static string ApplyExtension(string rawLine, string gamePath, string extension)
	{
		string normalized = Normalize(extension);
		if (normalized.Length == 0 || string.IsNullOrEmpty(gamePath))
			return rawLine;

		int start = rawLine.IndexOf(gamePath, StringComparison.Ordinal);
		if (start < 0)
			return rawLine;

		int end = start + gamePath.Length;
		return rawLine.Substring(0, end) + normalized + rawLine.Substring(end);
	}

	/// <summary>True for blank lines and comments, which are left completely alone.</summary>
	public static bool IsCommentOrBlank(string line)
	{
		if (line == null)
			return true;

		string trimmed = line.TrimStart();
		return trimmed.Length == 0 || trimmed.StartsWith(";") || trimmed.StartsWith("#");
	}

	/// <summary>
	/// Rewrites any backslashes as forward slashes. Game paths inside the archives always
	/// use forward slashes, so a Windows style path copied into settings.txt never matches.
	/// Comments are skipped so notes containing Windows paths survive untouched.
	/// </summary>
	/// <returns>Number of lines that changed.</returns>
	public static int NormalizeSlashes(string[] lines)
	{
		if (lines == null)
			return 0;

		int changed = 0;
		for (int index = 0; index < lines.Length; index++)
		{
			string line = lines[index];
			if (IsCommentOrBlank(line) || line.IndexOf('\\') < 0)
				continue;

			lines[index] = line.Replace('\\', '/');
			changed++;
		}

		return changed;
	}

	/// <summary>
	/// True when the line names a known verb but has no 3rd token - a replacement filename
	/// was never given, so the line can never do anything. e.g.
	///   replace /resources/art/fx/fxspec/mtx/weapon_tuning/mtx_wt_lvd_dark_saber.fxspec
	/// with nothing after the game path.
	/// </summary>
	public static bool IsMissingReplacement(string[] tokens)
	{
		if (tokens == null || tokens.Length == 0)
			return false;

		string verb = tokens[0].ToLowerInvariant();
		if (verb != "replace" && verb != "replacehash" && verb != "replacenode" && verb != "replacewem")
			return false;

		if (tokens.Length < 3)
			return true;

		return string.IsNullOrWhiteSpace(tokens[2]);
	}

	/// <summary>Short one line summary used for the log.</summary>
	public static string Describe(SettingsIssue issue)
	{
		if (issue.kind == SettingsIssueKind.MissingReplacement)
			return "Line " + issue.lineNumber + ": \"" + issue.gamePath + "\" has no replacement filename";

		string suggestion = SuggestExtension(issue.replacementFile);
		string suggestionText = suggestion.Length > 0
			? " (looks like it should be \"" + suggestion + "\")"
			: "";
		return "Line " + issue.lineNumber + ": \"" + issue.gamePath + "\" has no file extension" + suggestionText;
	}

	/// <summary>Convenience helper for tests / non GUI callers.</summary>
	public static List<SettingsIssue> Scan(string[] lines)
	{
		List<SettingsIssue> issues = new();
		if (lines == null)
			return issues;

		for (int index = 0; index < lines.Length; index++)
		{
			string[] tokens = lines[index].Split(' ');
			if (tokens.Length < 3)
				continue;
			if (!tokens[0].Equals("replace", StringComparison.OrdinalIgnoreCase))
				continue;
			if (HasExtension(tokens[1]))
				continue;

			issues.Add(new SettingsIssue
			{
				lineIndex = index,
				rawLine = lines[index],
				gamePath = tokens[1],
				replacementFile = tokens[2]
			});
		}
		return issues;
	}
}
