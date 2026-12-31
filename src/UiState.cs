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
	public int Tab { get; set; }   // the tab that was open last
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
