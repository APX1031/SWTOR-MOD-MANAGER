using System;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FileChanger;

/// <summary>
/// Loads the bundled SWEuro face straight out of the assembly, so the tool uses it
/// whether or not the font is installed on the machine.
/// </summary>
public static class EmbeddedFonts
{
	private const string FILE_NAME = "SWEuroRegular.ttf";

	private static PrivateFontCollection collection;
	private static IntPtr buffer = IntPtr.Zero;
	private static FontFamily family;
	private static bool attempted;

	public static bool Loaded => family != null;

	/// <summary>
	/// The app's base UI text size, set once at startup from AppOptions.globalFontSize before
	/// any window is constructed. Every form's base Font comes from Get(BaseSize) rather than
	/// a hardcoded literal, so the whole app scales from one setting.
	/// </summary>
	public static float BaseSize { get; set; } = 9.75f;

	public static void Load()
	{
		if (attempted)
			return;
		attempted = true;

		try
		{
			Assembly assembly = Assembly.GetExecutingAssembly();

			string resourceName = null;
			foreach (string candidate in assembly.GetManifestResourceNames())
			{
				if (candidate.EndsWith(FILE_NAME, StringComparison.OrdinalIgnoreCase))
				{
					resourceName = candidate;
					break;
				}
			}

			if (resourceName == null)
				return;

			byte[] data;
			using (Stream stream = assembly.GetManifestResourceStream(resourceName))
			{
				if (stream == null)
					return;

				using MemoryStream memory = new();
				stream.CopyTo(memory);
				data = memory.ToArray();
			}

			if (data.Length == 0)
				return;

			buffer = Marshal.AllocCoTaskMem(data.Length);
			Marshal.Copy(data, 0, buffer, data.Length);

			collection = new PrivateFontCollection();
			collection.AddMemoryFont(buffer, data.Length);

			// WinForms draws most control text through GDI, which cannot see a
			// PrivateFontCollection, so register the same bytes with the process font table
			uint installed = 0;
			AddFontMemResourceEx(buffer, (uint)data.Length, IntPtr.Zero, ref installed);

			if (collection.Families.Length > 0)
				family = collection.Families[0];
		}
		catch (Exception)
		{
			family = null;
		}
	}

	/// <summary>The bundled font at the given size, falling back to the system default.</summary>
	public static Font Get(float size, FontStyle style = FontStyle.Regular)
	{
		if (family == null)
			return new Font(SystemFonts.DefaultFont.FontFamily, size, style);

		try
		{
			if (!family.IsStyleAvailable(style) && family.IsStyleAvailable(FontStyle.Regular))
				style = FontStyle.Regular;

			return new Font(family, size, style);
		}
		catch (Exception)
		{
			return new Font(SystemFonts.DefaultFont.FontFamily, size, style);
		}
	}

	[DllImport("gdi32.dll", ExactSpelling = true)]
	private static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, [In] ref uint pcFonts);
}
