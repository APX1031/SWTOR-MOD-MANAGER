using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Light / dark palette and a walker that repaints an existing control tree.
/// Kept as plain colours rather than a visual style so the whole app can flip at runtime.
/// </summary>
public static class ClassicTheme
{
	public static bool dark;

	public static Color Background => dark ? Color.FromArgb(32, 32, 32) : SystemColors.Control;
	public static Color Surface => dark ? Color.FromArgb(24, 24, 24) : SystemColors.Window;
	public static Color Foreground => dark ? Color.FromArgb(232, 232, 232) : SystemColors.ControlText;
	public static Color Subtle => dark ? Color.FromArgb(150, 150, 150) : SystemColors.GrayText;
	public static Color Border => dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(173, 173, 173);
	public static Color ButtonFace => dark ? Color.FromArgb(56, 56, 56) : SystemColors.Control;
	public static Color Accent => dark ? Color.FromArgb(38, 110, 170) : Color.FromArgb(0, 120, 215);

	public static Color ProgressTrack => dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(230, 230, 230);
	public static Color ProgressFill => dark ? Color.FromArgb(46, 125, 50) : Color.FromArgb(124, 208, 124);
	public static Color ProgressText => dark ? Color.FromArgb(232, 232, 232) : Color.FromArgb(32, 32, 32);

	// Solid red with white text, the same in both themes - deliberately not a subtle tint,
	// so a broken (or, once a patch run has completed, actually-failed) line is unmissable.
	// Kept off the normal category palette so nothing non-broken can be confused with it.
	public static Color FlaggedRow => Color.FromArgb(196, 24, 24);
	public static Color FlaggedText => Color.White;

	public static Color StatusReady => dark ? Color.FromArgb(255, 120, 120) : Color.FromArgb(196, 0, 0);
	public static Color StatusPatched => dark ? Color.FromArgb(96, 220, 128) : Color.FromArgb(0, 140, 40);
	public static Color StatusWarning => dark ? Color.FromArgb(255, 186, 90) : Color.FromArgb(190, 110, 0);
	public static Color StatusError => FlaggedText;

	public static Color LogWarning => dark ? Color.FromArgb(255, 186, 90) : Color.DarkOrange;
	public static Color LogError => dark ? Color.FromArgb(255, 120, 120) : Color.Red;

	/// <summary>Row tint for the change list, grouped by file kind. Purely cosmetic.</summary>
	public static Color CategoryColor(FileCategory.Kind kind)
	{
		switch (kind)
		{
			case FileCategory.Kind.Texture:
				return dark ? Color.FromArgb(120, 170, 255) : Color.FromArgb(30, 90, 180);
			case FileCategory.Kind.Fx:
				return dark ? Color.FromArgb(220, 150, 255) : Color.FromArgb(130, 40, 170);
			case FileCategory.Kind.Node:
				return dark ? Color.FromArgb(140, 220, 160) : Color.FromArgb(20, 120, 60);
			case FileCategory.Kind.Material:
				// yellow, not orange - orange reads too close to a flagged/broken row
				return dark ? Color.FromArgb(225, 210, 90) : Color.FromArgb(140, 120, 0);
			case FileCategory.Kind.Model:
				return dark ? Color.FromArgb(120, 220, 220) : Color.FromArgb(10, 120, 130);
			default:
				return Foreground;
		}
	}

	/// <summary>Repaints a form and everything inside it.</summary>
	public static void Apply(Control root)
	{
		if (root == null)
			return;

		if (root is Form form)
		{
			form.BackColor = Background;
			form.ForeColor = Foreground;
			ApplyTitleBar(form);
		}

		foreach (Control child in root.Controls)
			ApplyTo(child);

		root.Invalidate(true);
	}

	private static void ApplyTo(Control control)
	{
		switch (control)
		{
			case Button button:
				button.UseVisualStyleBackColor = !dark;
				button.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
				button.BackColor = ButtonFace;
				button.ForeColor = Foreground;
				button.FlatAppearance.BorderColor = Border;
				break;

			case TextBoxBase textBox:
				textBox.BackColor = Surface;
				textBox.ForeColor = Foreground;
				textBox.BorderStyle = dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
				break;

			case ListBox listBox:
				listBox.BackColor = Surface;
				listBox.ForeColor = Foreground;
				listBox.BorderStyle = dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
				break;

			case NumericUpDown numeric:
				numeric.BackColor = Surface;
				numeric.ForeColor = Foreground;
				numeric.BorderStyle = dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
				break;

			case DataGridView grid:
				grid.EnableHeadersVisualStyles = false;
				grid.BackgroundColor = Surface;
				grid.GridColor = Border;
				grid.DefaultCellStyle.BackColor = Surface;
				grid.DefaultCellStyle.ForeColor = Foreground;
				grid.DefaultCellStyle.SelectionBackColor = Accent;
				grid.DefaultCellStyle.SelectionForeColor = Color.White;
				grid.ColumnHeadersDefaultCellStyle.BackColor = ButtonFace;
				grid.ColumnHeadersDefaultCellStyle.ForeColor = Foreground;
				grid.RowHeadersDefaultCellStyle.BackColor = ButtonFace;
				grid.RowHeadersDefaultCellStyle.ForeColor = Foreground;
				break;

			case ClassicThemedProgressBar bar:
				bar.Invalidate();
				break;

			default:
				control.BackColor = Background;
				control.ForeColor = Foreground;
				break;
		}

		foreach (Control child in control.Controls)
			ApplyTo(child);
	}

	[DllImport("dwmapi.dll", ExactSpelling = true)]
	private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

	/// <summary>Darkens the window chrome. Silently does nothing on older Windows builds.</summary>
	public static void ApplyTitleBar(Form form)
	{
		if (form == null || !form.IsHandleCreated)
			return;

		try
		{
			int useDark = dark ? 1 : 0;

			// 20 on current Windows 10/11, 19 on the first builds that supported it
			if (DwmSetWindowAttribute(form.Handle, 20, ref useDark, sizeof(int)) != 0)
				DwmSetWindowAttribute(form.Handle, 19, ref useDark, sizeof(int));
		}
		catch (System.Exception)
		{
			// the tool works fine with a light title bar
		}
	}
}
