using System.Drawing;

namespace FileChanger;

/// <summary>
/// The app's one fixed visual identity (the Sci-Fi/SWTOR skin from the NEW UI asset pack) -
/// replaces the old light/dark Theme. Colours are translated from
/// Resources/UI/specs/claude_code_instructions.json's palette. Kept as the same kind of flat
/// static colour table the old Theme was, so callers that already read Theme.Foreground,
/// Theme.CategoryColor(kind), etc. only need the type name swapped, not their logic.
/// </summary>
public static class Theme
{
	// --- base surfaces ---
	public static Color Background => Color.FromArgb(10, 20, 30);      // background_primary #0a141e
	public static Color Surface => Color.FromArgb(8, 16, 24);          // background_panel, opaque
	public static Color ButtonFace => Color.FromArgb(14, 26, 36);

	// --- borders ---
	public static Color BorderBright => Color.FromArgb(0, 210, 255);   // border_cyan_bright
	public static Color BorderDim => Color.FromArgb(0, 140, 180);      // border_cyan_dim
	public static Color Border => Color.FromArgb(29, 68, 92);          // border_cyan_dark

	// --- text ---
	public static Color Foreground => Color.FromArgb(230, 248, 255);   // text_cyan_glow
	public static Color Subtle => Color.FromArgb(127, 209, 235);       // text_body_cyan

	// --- accent ---
	public static Color Accent => Color.FromArgb(245, 197, 66);        // accent_gold

	// --- progress / status bar ---
	public static Color ProgressTrack => Surface;
	public static Color ProgressFill => Color.FromArgb(0, 140, 180);
	public static Color ProgressText => Foreground;

	// Solid, high-contrast red - deliberately not a subtle tint, so a broken (or, once a patch
	// run has completed, actually-failed) line is unmissable. Kept off the normal category
	// palette below so nothing non-broken can be confused with it.
	public static Color FlaggedRow => Color.FromArgb(138, 20, 26);     // banner_error_fill, blended over Background
	public static Color FlaggedText => Color.White;

	public static Color StatusReady => Color.FromArgb(255, 120, 90);
	public static Color StatusPatched => Color.FromArgb(56, 217, 169); // text_console_log
	public static Color StatusWarning => Accent;
	public static Color StatusError => Color.FromArgb(255, 77, 77);    // text_console_patch_error

	public static Color LogWarning => Accent;
	public static Color LogError => StatusError;

	/// <summary>Row tint for the change list, grouped by file kind. Purely cosmetic.</summary>
	public static Color CategoryColor(FileCategory.Kind kind)
	{
		switch (kind)
		{
			case FileCategory.Kind.Texture:
				return BorderBright;
			case FileCategory.Kind.Fx:
				return Color.FromArgb(196, 150, 240);
			case FileCategory.Kind.Node:
				return StatusPatched;
			case FileCategory.Kind.Material:
				return Accent;
			case FileCategory.Kind.Model:
				return Subtle;
			default:
				return Foreground;
		}
	}
}
