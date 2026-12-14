using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;

namespace FileChanger;

/// <summary>
/// Loads the Sci-Fi skin's PNGs straight out of the assembly (same embedded-resource
/// approach as EmbeddedFonts, for the same reason: the tool has to work standalone, not
/// depend on a loose folder existing next to the exe). Names are looked up by suffix match
/// against the embedded resource names, so callers just pass e.g. "buttons/Btn_Options_Normal"
/// without worrying about the exact manifest prefix.
/// </summary>
public static class UIAssets
{
	private static readonly Dictionary<string, Bitmap> cache = new(StringComparer.OrdinalIgnoreCase);
	private static readonly object sync = new();

	/// <summary>
	/// Loads a bundled PNG, e.g. Get("buttons/Btn_Options_Normal"). Returns null (never
	/// throws) if the asset is missing - callers fall back to the procedural style.
	/// </summary>
	public static Bitmap Get(string relativeName)
	{
		lock (sync)
		{
			if (cache.TryGetValue(relativeName, out Bitmap cached))
				return cached;

			Bitmap bitmap = Load(relativeName);
			cache[relativeName] = bitmap;
			return bitmap;
		}
	}

	private static Bitmap Load(string relativeName)
	{
		try
		{
			// resource names use '.' as the path separator, and the caller's name uses '/'
			string fileName = relativeName.Replace('/', '.').Replace('\\', '.') + ".png";

			Assembly assembly = Assembly.GetExecutingAssembly();
			string resourceName = null;

			foreach (string candidate in assembly.GetManifestResourceNames())
			{
				if (candidate.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
				{
					resourceName = candidate;
					break;
				}
			}

			if (resourceName == null)
				return null;

			using Stream stream = assembly.GetManifestResourceStream(resourceName);
			if (stream == null)
				return null;

			// copied into a MemoryStream we own rather than handing the bitmap the assembly's
			// stream directly - Bitmap keeps its backing stream open for the life of the image,
			// which would otherwise pin part of the embedded resource stream indefinitely
			using MemoryStream memory = new();
			stream.CopyTo(memory);
			memory.Position = 0;

			using Bitmap loaded = new(memory);

			// PNGs exported with a limited/indexed palette (common for flat, few-colour art
			// like this pack's hex background) decode with an Indexed PixelFormat. GDI+'s
			// TextureBrush cannot use an indexed image as its source and throws
			// OutOfMemoryException when asked to - a famously misleading GDI+ error for
			// "unsupported pixel format", not an actual memory problem. Re-drawing into a
			// fresh 32bppArgb bitmap sidesteps it entirely, for every asset, regardless of
			// how it happens to be encoded.
			Bitmap converted = new(loaded.Width, loaded.Height, PixelFormat.Format32bppArgb);
			using (Graphics g = Graphics.FromImage(converted))
				g.DrawImage(loaded, 0, 0, loaded.Width, loaded.Height);

			return converted;
		}
		catch (Exception)
		{
			return null;
		}
	}
}
