using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Shows every settings.txt line whose game path is missing a file extension,
/// suggests the extension taken from the replacement file, and lets the user
/// override it by hand before anything is written back to disk.
/// </summary>
public class ExtensionFixForm : SciFiForm
{
	private const int COL_FIX = 0;
	private const int COL_LINE = 1;
	private const int COL_PATH = 2;
	private const int COL_REPLACEMENT = 3;
	private const int COL_EXTENSION = 4;

	private readonly DataGridView grid;

	/// <summary>Issues the user ticked, each with chosenExtension filled in.</summary>
	public List<SettingsIssue> Fixes { get; } = new();

	public ExtensionFixForm(List<SettingsIssue> issues)
	{
		Text = "Fix missing file extensions";
		StartPosition = FormStartPosition.CenterParent;
		MinimizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(920, 430);
		MinimumSize = new Size(700, 340 + TITLE_BAR_HEIGHT);
		ReserveTitleBar();

		Label info = new()
		{
			Dock = DockStyle.Top,
			Height = 52,
			Padding = new Padding(12, 10, 12, 0),
			Text = "These settings.txt entries point at a game path with no file extension, so they will never match "
				+ "anything in the archives." + Environment.NewLine
				+ "The suggested extension comes from the replacement file on the same line. Edit it if the suggestion is wrong, "
				+ "then press Apply fixes.",
			ForeColor = Theme.Subtle,
			BackColor = Color.Transparent
		};

		grid = new DataGridView
		{
			Dock = DockStyle.Fill,
			AllowUserToAddRows = false,
			AllowUserToDeleteRows = false,
			AllowUserToResizeRows = false,
			RowHeadersVisible = false,
			BackgroundColor = Theme.Surface,
			BorderStyle = BorderStyle.None,
			SelectionMode = DataGridViewSelectionMode.CellSelect,
			EditMode = DataGridViewEditMode.EditOnEnter,
			AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
			EnableHeadersVisualStyles = false,
			GridColor = Theme.Border
		};
		grid.DefaultCellStyle.BackColor = Theme.Surface;
		grid.DefaultCellStyle.ForeColor = Theme.Foreground;
		grid.DefaultCellStyle.SelectionBackColor = Theme.BorderDim;
		grid.DefaultCellStyle.SelectionForeColor = Theme.Foreground;
		grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.ButtonFace;
		grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Foreground;
		grid.RowHeadersDefaultCellStyle.BackColor = Theme.ButtonFace;

		DataGridViewCheckBoxColumn fixColumn = new()
		{
			HeaderText = "Fix",
			Width = 40,
			Resizable = DataGridViewTriState.False
		};
		DataGridViewTextBoxColumn lineColumn = new()
		{
			HeaderText = "Line",
			Width = 55,
			ReadOnly = true
		};
		DataGridViewTextBoxColumn pathColumn = new()
		{
			HeaderText = "Game path (missing extension)",
			ReadOnly = true,
			AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
			FillWeight = 62
		};
		DataGridViewTextBoxColumn replacementColumn = new()
		{
			HeaderText = "Replacement file",
			ReadOnly = true,
			AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
			FillWeight = 38
		};
		DataGridViewTextBoxColumn extensionColumn = new()
		{
			HeaderText = "Extension to add",
			Width = 150
		};

		grid.Columns.AddRange(fixColumn, lineColumn, pathColumn, replacementColumn, extensionColumn);

		if (issues != null)
		{
			foreach (SettingsIssue issue in issues)
			{
				string suggestion = SettingsValidator.SuggestExtension(issue.replacementFile);
				int rowIndex = grid.Rows.Add(
					suggestion.Length > 0,
					issue.lineNumber,
					issue.gamePath,
					issue.replacementFile,
					suggestion);
				grid.Rows[rowIndex].Tag = issue;

				if (suggestion.Length == 0)
					grid.Rows[rowIndex].Cells[COL_EXTENSION].Style.BackColor = Color.FromArgb(74, 58, 26);
			}
		}

		SciFiButton btnApply = new()
		{
			Text = "Apply fixes",
			Width = 110,
			Height = 30,
			Margin = new Padding(6, 0, 0, 0)
		};
		SciFiButton btnCancel = new()
		{
			Text = "Cancel",
			Width = 90,
			Height = 30,
			DialogResult = DialogResult.Cancel,
			Margin = new Padding(6, 0, 0, 0)
		};
		SciFiButton btnUseSuggested = new()
		{
			Text = "Use suggested for all",
			Width = 160,
			Height = 30,
			Margin = new Padding(6, 0, 0, 0)
		};

		btnApply.Click += BtnApply_Click;
		btnUseSuggested.Click += BtnUseSuggested_Click;

		ToolTip toolTip = new();
		toolTip.SetToolTip(btnApply, "Rewrites settings.txt, adding the extension shown for every ticked line.");
		toolTip.SetToolTip(btnCancel, "Closes without changing settings.txt.");
		toolTip.SetToolTip(btnUseSuggested, "Ticks every line that has a suggested extension and fills it in.");

		FlowLayoutPanel buttonBar = new()
		{
			Dock = DockStyle.Bottom,
			Height = 48,
			FlowDirection = FlowDirection.RightToLeft,
			Padding = new Padding(12, 9, 12, 9),
			BackColor = Color.Transparent
		};
		buttonBar.Controls.Add(btnCancel);
		buttonBar.Controls.Add(btnApply);
		buttonBar.Controls.Add(btnUseSuggested);

		// docked controls are laid out from the end of the collection backwards,
		// so the Fill control has to be added first
		ContentPanel.Controls.Add(grid);
		ContentPanel.Controls.Add(buttonBar);
		ContentPanel.Controls.Add(info);

		AcceptButton = btnApply;
		CancelButton = btnCancel;
	}

	private void BtnUseSuggested_Click(object sender, EventArgs e)
	{
		grid.EndEdit();
		foreach (DataGridViewRow row in grid.Rows)
		{
			if (row.Tag is not SettingsIssue issue)
				continue;

			string suggestion = SettingsValidator.SuggestExtension(issue.replacementFile);
			if (suggestion.Length == 0)
				continue;

			row.Cells[COL_EXTENSION].Value = suggestion;
			row.Cells[COL_FIX].Value = true;
		}
	}

	private void BtnApply_Click(object sender, EventArgs e)
	{
		grid.EndEdit();
		Fixes.Clear();

		foreach (DataGridViewRow row in grid.Rows)
		{
			if (row.Tag is not SettingsIssue issue)
				continue;

			bool ticked = row.Cells[COL_FIX].Value is bool value && value;
			if (!ticked)
				continue;

			string extension = SettingsValidator.Normalize(Convert.ToString(row.Cells[COL_EXTENSION].Value));
			if (extension.Length <= 1)
			{
				SilentMessageBox.Show(
					this,
					"Line " + issue.lineNumber + " is ticked but no extension has been entered for it."
						+ Environment.NewLine + Environment.NewLine
						+ "Either type the extension to add, or untick the line to leave it alone.",
					"Nothing to add",
					MessageBoxButtons.OK,
					MessageBoxIcon.Warning);

				grid.CurrentCell = row.Cells[COL_EXTENSION];
				return;
			}

			issue.chosenExtension = extension;
			Fixes.Add(issue);
		}

		if (Fixes.Count == 0)
		{
			SilentMessageBox.Show(
				this,
				"No lines are ticked, so nothing will be changed.",
				"Nothing selected",
				MessageBoxButtons.OK,
				MessageBoxIcon.Information);
			return;
		}

		DialogResult = DialogResult.OK;
		Close();
	}
}
