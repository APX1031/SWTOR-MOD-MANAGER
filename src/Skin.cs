using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ModManager;

// Palette, fonts and window chrome. Named Skin so it never collides with the PM engine's
// FileChanger.Theme.
//
// Four themes share every control: "devkit" (the original amber-on-black look, DEVKIT build only)
// and three plain ones for the public build - graphite, paper and brass. Controls read the colour
// properties below at paint time; fonts are created when a window is built, so a theme change
// applies on the next start. The plain themes also sentence-case the ALL-CAPS DEVKIT labels
// (L()) instead of every label being written twice.
sealed class Palette
{
	public string Id, Name, Description;
	public bool Devkit, Dark = true;
	public Color Bg, Panel, Card, CardHover, Select, Border, Text, Dim, Faint, Watermark;
	public Color Accent, AccentFill, OnAccent, On, Warn, Info, Alert;
	public Color CategoryText, AltRow, ConsoleBg, ConsoleText, Wem, Glow, Caption, CaptionText;
}

static class Skin
{
	static Color H(string hex) => ColorTranslator.FromHtml(hex);

	public static readonly Palette[] All =
	{
		new Palette
		{
			Id = "devkit", Name = "DEVKIT", Description = "Amber on black, hazard tape and readouts. The internal look.", Devkit = true,
			Bg = Color.FromArgb(10, 12, 15), Panel = Color.FromArgb(17, 20, 25), Card = Color.FromArgb(23, 27, 33), CardHover = Color.FromArgb(31, 36, 44),
			Select = Color.FromArgb(44, 38, 20), Border = Color.FromArgb(42, 48, 57), Text = Color.FromArgb(214, 220, 228), Dim = Color.FromArgb(122, 132, 146),
			Faint = Color.FromArgb(66, 74, 86), Watermark = Color.FromArgb(24, 28, 34), Accent = Color.FromArgb(255, 176, 0), AccentFill = Color.FromArgb(255, 176, 0),
			OnAccent = Color.FromArgb(10, 12, 15), On = Color.FromArgb(61, 220, 132), Warn = Color.FromArgb(255, 132, 26), Info = Color.FromArgb(63, 182, 255),
			Alert = Color.FromArgb(232, 72, 77), CategoryText = Color.FromArgb(255, 176, 0), AltRow = Color.FromArgb(20, 23, 29),
			ConsoleBg = Color.FromArgb(8, 9, 11), ConsoleText = Color.FromArgb(160, 170, 182), Wem = Color.FromArgb(190, 120, 255),
			Glow = Color.FromArgb(255, 190, 40), Caption = Color.FromArgb(10, 12, 15), CaptionText = Color.FromArgb(255, 176, 0),
		},
		new Palette
		{
			Id = "graphite", Name = "Graphite", Description = "Neutral dark grey with a muted slate-blue accent.",
			Bg = H("#1f2023"), Panel = H("#232428"), Card = H("#2a2c30"), CardHover = H("#303237"), Select = H("#2c3440"), Border = H("#34363b"),
			Text = H("#d6d8db"), Dim = H("#9aa0a8"), Faint = H("#6c7078"), Watermark = H("#26282c"), Accent = H("#7f9cbc"), AccentFill = H("#5b7a9c"),
			OnAccent = H("#f2f5f8"), On = H("#6f9e7c"), Warn = H("#c9a35c"), Info = H("#7f9cbc"), Alert = H("#c46a6a"), CategoryText = H("#aeb3ba"),
			AltRow = H("#25262a"), ConsoleBg = H("#1a1b1e"), ConsoleText = H("#8b8f96"), Wem = H("#a08bc4"), Glow = H("#7f9cbc"),
			Caption = H("#1a1b1e"), CaptionText = H("#d6d8db"),
		},
		new Palette
		{
			Id = "paper", Name = "Paper", Description = "Light, Windows 11 style, with a muted teal accent.", Dark = false,
			Bg = H("#f6f6f4"), Panel = H("#ffffff"), Card = H("#ffffff"), CardHover = H("#f0f0ed"), Select = H("#e3eeeb"), Border = H("#d8d8d3"),
			Text = H("#2b2b29"), Dim = H("#6e6e68"), Faint = H("#9a9a94"), Watermark = H("#efefec"), Accent = H("#3f7f74"), AccentFill = H("#3f7f74"),
			OnAccent = H("#ffffff"), On = H("#4f8d5d"), Warn = H("#a8742a"), Info = H("#3f7f74"), Alert = H("#b54a45"), CategoryText = H("#4a4a46"),
			AltRow = H("#f8f8f6"), ConsoleBg = H("#f6f6f4"), ConsoleText = H("#55554f"), Wem = H("#7a5aa6"), Glow = H("#3f7f74"),
			Caption = H("#ffffff"), CaptionText = H("#2b2b29"),
		},
		new Palette
		{
			Id = "brass", Name = "Muted brass", Description = "Warm charcoal with a dull brass accent.",
			Bg = H("#22201d"), Panel = H("#262420"), Card = H("#2c2925"), CardHover = H("#33302a"), Select = H("#38332a"), Border = H("#3a3631"),
			Text = H("#d9d3c9"), Dim = H("#a39a8c"), Faint = H("#7a7368"), Watermark = H("#2a2723"), Accent = H("#b08d57"), AccentFill = H("#8a6c3e"),
			OnAccent = H("#f3ead9"), On = H("#8aa37a"), Warn = H("#c0875a"), Info = H("#b08d57"), Alert = H("#c0665a"), CategoryText = H("#c8b48f"),
			AltRow = H("#29261f"), ConsoleBg = H("#1c1a18"), ConsoleText = H("#8d857a"), Wem = H("#a48bb8"), Glow = H("#c9a36a"),
			Caption = H("#1c1a18"), CaptionText = H("#d9d3c9"),
		},
	};

#if PUBLIC_BUILD
	public static readonly string DefaultTheme = "graphite";
	public static Palette[] Available => All.Where(p => !p.Devkit).ToArray();
#else
	public static readonly string DefaultTheme = "devkit";
	public static Palette[] Available => All;
#endif

	public static Palette P { get; private set; } = All[0];
	public static bool Devkit => P.Devkit;

	public static Color Bg => P.Bg;
	public static Color Panel => P.Panel;
	public static Color Card => P.Card;
	public static Color CardHover => P.CardHover;
	public static Color Select => P.Select;
	public static Color Border => P.Border;
	public static Color Text => P.Text;
	public static Color Dim => P.Dim;
	public static Color Faint => P.Faint;
	public static Color Watermark => P.Watermark;
	public static Color Amber => P.Accent;   // the accent; "Amber" is its DEVKIT name
	public static Color Accent => P.Accent;
	public static Color On => P.On;
	public static Color Warn => P.Warn;
	public static Color Info => P.Info;
	public static Color Alert => P.Alert;

	public static string MonoName { get; private set; } = "Consolas";
	public static FontFamily Display { get; private set; }

	static readonly PrivateFontCollection fonts = new();

	public static void Init(string theme = null)
	{
		P = Available.FirstOrDefault(p => p.Id == theme) ?? Available.First(p => p.Id == DefaultTheme);

		using (var installed = new InstalledFontCollection())
			if (installed.Families.Any(f => f.Name == "Cascadia Mono")) MonoName = "Cascadia Mono";

		// Registered both ways: GDI+ (DrawString) only sees the private collection,
		// GDI (TextRenderer) only sees fonts added with AddFontMemResourceEx.
		try
		{
			using var s = typeof(Skin).Assembly.GetManifestResourceStream("SWEuroRegular.ttf");
			if (s == null) return;
			var data = new byte[s.Length];
			s.ReadExactly(data);
			IntPtr mem = Marshal.AllocCoTaskMem(data.Length);   // must outlive the collection: never freed
			Marshal.Copy(data, 0, mem, data.Length);
			fonts.AddMemoryFont(mem, data.Length);
			uint count = 0;
			AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, ref count);
			Display = fonts.Families.FirstOrDefault();
		}
		catch { Display = null; }
	}

	// UI text: the monospace DEVKIT look, or Segoe UI in the plain themes
	public static Font Mono(float size, FontStyle style = FontStyle.Regular) =>
		Devkit ? new Font(MonoName, size, style) : new Font("Segoe UI", size + 0.25f, style);

	// paths, game files, the console: monospace in every theme
	public static Font Code(float size, FontStyle style = FontStyle.Regular) => new(MonoName, size, style);

	public static Font DisplayFont(float size) =>
		!Devkit ? new Font("Segoe UI Semibold", (float)Math.Round(size * 0.75f, 1))
		: Display != null ? new Font(Display, size) : new Font(MonoName, size, FontStyle.Bold);

	// ---- labels ---------------------------------------------------------------------------

	static readonly System.Collections.Generic.HashSet<string> keepCaps = new(StringComparer.Ordinal)
	{
		"PLAY", "SWTOR", "WEM", "WEMS", "OK", "PM", "FX", "GB", "MB", "ID", "DDS", "GR2", "TOR", "UI", "DEVKIT",
		"BROKEN", "PTS", "NPC", "RNG", "MTX", "TOP", "OF", "FILE",   // TOP OF FILE is a section name
	};

	// "APPLY MODS" -> "Apply mods" in the plain themes; untouched in DEVKIT. Only ALL-CAPS words
	// change: anything with a lowercase letter (settings.txt, files\, user text) or a digit is kept.
	public static string L(string s)
	{
		if (Devkit || string.IsNullOrEmpty(s)) return s;
		s = s.Replace("  //  ", "  ·  ").Replace(" // ", " · ");
		bool topOfFile = s.Contains("TOP OF FILE");
		s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![\w+])([A-Z][A-Z']*)(?![\w])", m =>
		{
			string w = m.Value;
			if (w == "CTRL") return "Ctrl";
			if (w.Length == 1) return m.Index > 0 && (s[m.Index - 1] == '+' || s[m.Index - 1] == '–' || (m.Index + 1 < s.Length && s[m.Index + 1] == '–')) ? w : w.ToLowerInvariant();
			if (keepCaps.Contains(w) && (topOfFile || (w != "TOP" && w != "OF" && w != "FILE"))) return w;
			return w.ToLowerInvariant();
		});
		s = s.Replace("file changer", "File Changer").Replace("File changer", "File Changer").Replace("google drive", "Google Drive").Replace("pc's", "PC's");
		// sentence case: capitalise a leading word only ("11 replace line(s)" stays as it is)
		int first = 0;
		while (first < s.Length && !char.IsLetterOrDigit(s[first])) first++;
		if (first < s.Length && char.IsLower(s[first])) s = s.Substring(0, first) + char.ToUpperInvariant(s[first]) + s.Substring(first + 1);
		return s;
	}

	// one pass over a window: labels, buttons, check boxes and grid headers (Tag "data" = user text, left alone)
	public static void ApplyLabels(Control root)
	{
		if (Devkit) return;
		foreach (Control c in root.Controls)
		{
			if (!Equals(c.Tag, "data") && c is Label or ButtonBase) c.Text = L(c.Text);
			if (c is DataGridView grid) foreach (DataGridViewColumn col in grid.Columns) col.HeaderText = L(col.HeaderText);
			ApplyLabels(c);
		}
	}

	public static void ApplyLabels(ToolStripItemCollection items)
	{
		if (Devkit) return;
		foreach (ToolStripItem it in items)
		{
			if (!Equals(it.Tag, "data")) it.Text = L(it.Text);
			if (it is ToolStripMenuItem mi && mi.HasDropDownItems) ApplyLabels(mi.DropDownItems);
		}
	}

	public static string AppName => Devkit ? "MOD MANAGER" : "SWTOR Mod Manager";
	public static string Caption(string what) => Devkit ? "MOD MANAGER // " + what : "SWTOR Mod Manager - " + L(what);

	public static void StyleButton(Button b, Color accent)
	{
		b.FlatStyle = FlatStyle.Flat;
		b.FlatAppearance.BorderColor = accent;
		b.FlatAppearance.MouseOverBackColor = CardHover;
		b.FlatAppearance.MouseDownBackColor = Border;
		b.BackColor = Card;
		b.ForeColor = accent;
		b.Cursor = Cursors.Hand;
		b.UseVisualStyleBackColor = false;
	}

	public static void StyleInput(Control c)
	{
		c.BackColor = Card;
		c.ForeColor = Text;
		if (c is TextBox t) t.BorderStyle = BorderStyle.FixedSingle;
		if (c is ComboBox cb) cb.FlatStyle = FlatStyle.Flat;
	}

	public const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
	                                   TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

	// ---- window chrome ------------------------------------------------------------------

	public static void DarkChrome(IntPtr hwnd)
	{
		int on = P.Dark ? 1 : 0;
		DwmSetWindowAttribute(hwnd, 20, ref on, 4);                         // DWMWA_USE_IMMERSIVE_DARK_MODE
		int caption = ToColorRef(P.Caption), text = ToColorRef(P.CaptionText), border = ToColorRef(Devkit ? Color.FromArgb(120, 84, 0) : P.Border);
		DwmSetWindowAttribute(hwnd, 35, ref caption, 4);                    // DWMWA_CAPTION_COLOR (Win11)
		DwmSetWindowAttribute(hwnd, 36, ref text, 4);                       // DWMWA_TEXT_COLOR
		DwmSetWindowAttribute(hwnd, 34, ref border, 4);                     // DWMWA_BORDER_COLOR
	}

	public static void DarkScrollbars(IntPtr hwnd) => SetWindowTheme(hwnd, P.Dark ? "DarkMode_Explorer" : "Explorer", null);

	static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

	public static Image LoadLogo()
	{
		try
		{
			using var s = typeof(Skin).Assembly.GetManifestResourceStream("swtor_logo.png");
			if (s == null) return null;
			using var img = Image.FromStream(s);
			return new Bitmap(img);
		}
		catch { return null; }
	}

	public static void HazardStripes(Graphics g, Rectangle r, int stripe, float offset)
	{
		var state = g.Save();
		g.SetClip(r);
		g.SmoothingMode = SmoothingMode.AntiAlias;
		using (var bg = new SolidBrush(Color.FromArgb(14, 14, 14))) g.FillRectangle(bg, r);
		using var amber = new SolidBrush(Amber);
		int period = stripe * 2;
		float start = r.Left - r.Height - period + (offset % period);
		for (float x = start; x < r.Right + r.Height; x += period)
		{
			g.FillPolygon(amber, new[]
			{
				new PointF(x, r.Bottom), new PointF(x + stripe, r.Bottom),
				new PointF(x + stripe + r.Height, r.Top), new PointF(x + r.Height, r.Top),
			});
		}
		g.Restore(state);
	}

	public static void Open(string path)
	{
		try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
		catch { }
	}

	public static void Reveal(string path)
	{
		try
		{
			if (File.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
			else Open(path);
		}
		catch { }
	}

	[DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, ref uint pcFonts);
	[DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
	[DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
}

sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
	public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

	protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
	{
		if (e.Item is ToolStripMenuItem)
			e.TextColor = !e.Item.Enabled ? Skin.Faint : e.Item.Selected ? Skin.Amber : e.Item.ForeColor == SystemColors.ControlText ? Skin.Text : e.Item.ForeColor;
		base.OnRenderItemText(e);
	}

	protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
	{
		e.ArrowColor = Skin.Dim;
		base.OnRenderArrow(e);
	}

	protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
	{
		var r = e.ImageRectangle;
		using var b = new SolidBrush(Skin.Amber);
		e.Graphics.FillRectangle(b, r.X + r.Width / 2 - 3, r.Y + r.Height / 2 - 3, 7, 7);
	}

	sealed class DarkMenuColors : ProfessionalColorTable
	{
		public override Color ToolStripDropDownBackground => Skin.Panel;
		public override Color MenuBorder => Skin.Border;
		public override Color MenuItemBorder => Skin.Amber;
		public override Color MenuItemSelected => Skin.CardHover;
		public override Color MenuItemSelectedGradientBegin => Skin.CardHover;
		public override Color MenuItemSelectedGradientEnd => Skin.CardHover;
		public override Color MenuItemPressedGradientBegin => Skin.CardHover;
		public override Color MenuItemPressedGradientEnd => Skin.CardHover;
		public override Color ImageMarginGradientBegin => Skin.Panel;
		public override Color ImageMarginGradientMiddle => Skin.Panel;
		public override Color ImageMarginGradientEnd => Skin.Panel;
		public override Color SeparatorDark => Skin.Border;
		public override Color SeparatorLight => Skin.Panel;
		public override Color CheckBackground => Skin.Panel;
		public override Color CheckSelectedBackground => Skin.CardHover;
		public override Color CheckPressedBackground => Skin.CardHover;
	}
}
