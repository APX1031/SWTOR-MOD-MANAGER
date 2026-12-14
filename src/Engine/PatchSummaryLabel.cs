using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Right-aligned, word-wrapping, multi-coloured status line (see lblPatchSummary: "N mods
/// applied" in one colour, ", N errors" in another). This used to be a RichTextBox, but
/// RichTextBox is a native Rich Edit control that always paints its own opaque background -
/// it silently ignores Control.BackgroundImage, so there was no way to make it blend with the
/// hex-tiled panel behind it. This is a small owner-drawn replacement that paints that same
/// tile itself, phase-aligned with the panel behind it, so it actually reads as see-through.
/// </summary>
public class PatchSummaryLabel : Control
{
	private readonly List<(string text, Color color)> runs = new();

	public PatchSummaryLabel()
	{
		SetStyle(
			ControlStyles.AllPaintingInWmPaint
			| ControlStyles.UserPaint
			| ControlStyles.ResizeRedraw,
			true);

		BackColor = Theme.Background;
		TabStop = false;
	}

	public void ClearRuns()
	{
		runs.Clear();
		Invalidate();
	}

	public void AppendRun(string text, Color color)
	{
		runs.Add((text, color));
		Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		SciFiPaint.PaintBuffered(this, e.Graphics, g =>
		{
			SciFiPaint.FillParentTile(this, g);
			DrawWrappedRightAligned(g);
		});
	}

	private void DrawWrappedRightAligned(Graphics g)
	{
		List<(string word, Color color)> words = new();
		foreach ((string text, Color color) run in runs)
		{
			string[] parts = run.text.Split(' ');
			for (int i = 0; i < parts.Length; i++)
			{
				string word = parts[i] + (i < parts.Length - 1 ? " " : "");
				if (word.Length > 0)
					words.Add((word, run.color));
			}
		}

		if (words.Count == 0)
			return;

		// GenericTypographic (cloned - the shared static instance must never be mutated or
		// disposed) doesn't measure trailing spaces by default, so each word's trailing space
		// collapsed to zero width and every word ran into the next with no gap at all. Adding
		// MeasureTrailingSpaces is what actually reserves room for it.
		using StringFormat format = new(StringFormat.GenericTypographic)
		{
			FormatFlags = StringFormatFlags.MeasureTrailingSpaces
		};

		List<List<(string word, Color color)>> lines = new();
		List<(string word, Color color)> currentLine = new();
		float currentWidth = 0;

		foreach ((string word, Color color) token in words)
		{
			float wordWidth = g.MeasureString(token.word, Font, PointF.Empty, format).Width;
			if (currentWidth + wordWidth > Width && currentLine.Count > 0)
			{
				lines.Add(currentLine);
				currentLine = new List<(string word, Color color)>();
				currentWidth = 0;
			}

			currentLine.Add(token);
			currentWidth += wordWidth;
		}
		if (currentLine.Count > 0)
			lines.Add(currentLine);

		float lineHeight = Font.Height;
		float y = (Height - lines.Count * lineHeight) / 2;

		foreach (List<(string word, Color color)> line in lines)
		{
			float lineWidth = 0;
			foreach ((string word, Color color) token in line)
				lineWidth += g.MeasureString(token.word, Font, PointF.Empty, format).Width;

			float x = Width - lineWidth;
			foreach ((string word, Color color) token in line)
			{
				float wordWidth = g.MeasureString(token.word, Font, PointF.Empty, format).Width;
				using (SolidBrush brush = new(token.color))
					g.DrawString(token.word, Font, brush, new PointF(x, y), format);
				x += wordWidth;
			}

			y += lineHeight;
		}
	}
}
