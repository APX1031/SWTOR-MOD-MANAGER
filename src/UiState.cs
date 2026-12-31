using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ModManager;

// Per-user view state: which categories are open, splitter positions, last import category.
sealed class UiState
{
	public List<string> Expanded { get; set; } = new();
	public string Selected { get; set; }
	public int LibraryWidth { get; set; }
	public int ConsoleHeight { get; set; }
	public int Tab { get; set; }              // the tab that was used last (a MainForm.Page, not its place in the window)
	public int OtherTab { get; set; } = 1;    // the one before it, which is the other half in split view
	public bool Split { get; set; }
	public double SplitShare { get; set; } = 0.5;     // of the width, for the left half
	public double LibraryShare { get; set; } = 0.5;   // of the height, for the mod list, where SELECTED is under it
	public bool ShowNotes { get; set; } = true;
	public bool FastSwap { get; set; } = true;
	public string Theme { get; set; }
	public string LastImportCategory { get; set; }
	public string LastExportFolder { get; set; }
	public int[] Bounds { get; set; }
	public bool Maximized { get; set; }

	static string FilePath => AppPaths.Data("ui_state.json");

	public static UiState Load()
	{
		try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<UiState>(File.ReadAllText(FilePath)) ?? new() : new(); }
		catch { return new(); }
	}

	public void Save()
	{
		try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
		catch { }
	}
}
