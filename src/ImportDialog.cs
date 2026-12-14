using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ModManager;

// Review a dropped mod before anything is copied or written: title, note, category, and every
// line with what will happen to its file and whether the File Changer would actually use it.
sealed class ImportDialog : Form
{
	readonly ModPackage pkg;
	readonly SettingsDocument doc;
	readonly TextBox title, note;
	readonly ComboBox category;
	readonly DataGridView grid;
	readonly Toggle enabled, keepCopy;
	readonly Label summary;
	bool loading;

	public string ModTitle => title.Text;
	public string ModNote => note.Text;
	public string CategoryName => category.Text.Trim();
	public bool AddEnabled => enabled.Checked;
	public bool KeepProjectCopy => keepCopy.Checked;
	public bool TitleEditable => pkg.DistinctMods <= 1;

	int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

	public ImportDialog(ModPackage pkg, SettingsDocument doc, string defaultCategory, int index, int count)
	{
		this.pkg = pkg;
		this.doc = doc;
		Text = Skin.Caption("IMPORT") + (count > 1 ? $"  ({index} of {count})" : "");
		AutoScaleMode = AutoScaleMode.Dpi;
		BackColor = Skin.Bg;
		ForeColor = Skin.Text;
		Font = Skin.Mono(9f);
		StartPosition = FormStartPosition.CenterParent;
		MinimizeBox = false;
		ShowInTaskbar = false;
		ClientSize = new Size(S(1180), S(700));
		MinimumSize = new Size(S(900), S(520));

		var head = new Label { Tag = "data", Text = Skin.Devkit ? "IMPORT  //  " + pkg.Name.ToUpperInvariant() : "Import  ·  " + pkg.Name, Font = Skin.DisplayFont(15f), ForeColor = Skin.Amber, AutoEllipsis = true, Dock = DockStyle.Top, Height = S(34), Padding = new Padding(S(14), S(6), 0, 0) };
		var src = new Label { Tag = "data", Text = Skin.L("SOURCE") + "  " + pkg.SourceDescription, ForeColor = Skin.Dim, Font = Skin.Mono(7.75f), AutoEllipsis = true, Dock = DockStyle.Top, Height = S(20), Padding = new Padding(S(16), 0, 0, 0) };

		// fields
		var fields = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(64), ColumnCount = 3, RowCount = 2, Padding = new Padding(S(14), S(4), S(14), 0), BackColor = Skin.Bg };
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
		fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
		Label Cap(string t) => new() { Text = t, ForeColor = Skin.Dim, Font = Skin.Mono(7.5f, FontStyle.Bold), Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft };
		fields.Controls.Add(Cap(TitleEditable ? "MOD TITLE" : $"MOD TITLES  (the package has {pkg.DistinctMods}, kept as they are)"), 0, 0);
		fields.Controls.Add(Cap("NOTE  (optional, shown as the mod's note)"), 1, 0);
		fields.Controls.Add(Cap("CATEGORY  (pick one or type a new name)"), 2, 0);

		string firstMod = pkg.Rows.FirstOrDefault()?.Mod ?? pkg.Name;
		title = new TextBox { Dock = DockStyle.Fill, Text = TitleEditable ? firstMod : string.Join("  |  ", pkg.Rows.Select(r => r.Mod).Distinct()), Enabled = TitleEditable };
		note = new TextBox { Dock = DockStyle.Fill, Text = pkg.Notes.TryGetValue(firstMod, out var n) && TitleEditable ? n : "", Enabled = TitleEditable };
		category = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
		foreach (var c in doc.Categories) category.Items.Add(c.Implicit ? c.DisplayName : c.Name);
		category.Text = pkg.SuggestedCategory ?? defaultCategory ?? "IMPORTED MODS";
		foreach (Control c in new Control[] { title, note, category }) Skin.StyleInput(c);
		fields.Controls.Add(title, 0, 1);
		fields.Controls.Add(note, 1, 1);
		fields.Controls.Add(category, 2, 1);

		// lines
		grid = new DataGridView
		{
			Dock = DockStyle.Fill,
			AllowUserToAddRows = false,
			AllowUserToDeleteRows = false,
			AllowUserToResizeRows = false,
			RowHeadersVisible = false,
			SelectionMode = DataGridViewSelectionMode.CellSelect,
			BackgroundColor = Skin.Panel,
			GridColor = Skin.Border,
			BorderStyle = BorderStyle.None,
			EnableHeadersVisualStyles = false,
			ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
			ColumnHeadersHeight = S(26),
			AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
			EditMode = DataGridViewEditMode.EditOnEnter,
		};
		grid.RowTemplate.Height = S(24);
		grid.DefaultCellStyle.BackColor = Skin.Panel;
		grid.DefaultCellStyle.ForeColor = Skin.Text;
		grid.DefaultCellStyle.SelectionBackColor = Skin.Select;
		grid.DefaultCellStyle.SelectionForeColor = Skin.Amber;
		grid.DefaultCellStyle.Font = Skin.Mono(8.25f);
		grid.AlternatingRowsDefaultCellStyle.BackColor = Skin.P.AltRow;
		grid.ColumnHeadersDefaultCellStyle.BackColor = Skin.Card;
		grid.ColumnHeadersDefaultCellStyle.ForeColor = Skin.Dim;
		grid.ColumnHeadersDefaultCellStyle.Font = Skin.Mono(7.5f, FontStyle.Bold);
		grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Skin.Card;

		grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "inc", HeaderText = "✓", Width = S(30) });
		if (!TitleEditable) grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "mod", HeaderText = "MOD", Width = S(170), ReadOnly = true });
		var verb = new DataGridViewComboBoxColumn { Name = "verb", HeaderText = "VERB", Width = S(110), FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing };
		verb.Items.AddRange(SettingsDocument.Verbs);
		verb.DefaultCellStyle.BackColor = Skin.Panel;
		grid.Columns.Add(verb);
		grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "target", HeaderText = "GAME PATH / NODE / HASH / WEM ID  (edit me)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 55, MinimumWidth = S(220) });
		grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "file", HeaderText = "FILE", Width = S(190), ReadOnly = true });
		var action = new DataGridViewComboBoxColumn { Name = "action", HeaderText = "IF NAME IS TAKEN", Width = S(120), FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing };
		action.Items.AddRange("RENAME", "OVERWRITE", "KEEP EXISTING", "—");
		grid.Columns.Add(action);
		grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "status", HeaderText = "STATUS", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 45, ReadOnly = true, MinimumWidth = S(160) });
		grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex >= 0) e.ToolTipText = grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value as string ?? ""; };

		grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
		grid.CellValueChanged += (_, e) => { if (!loading && e.RowIndex >= 0) PullRow(e.RowIndex); };
		grid.DataError += (_, e) => e.ThrowException = false;

		// footer
		var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(56), BackColor = Skin.Bg };
		enabled = new Toggle { Text = "ADD THE LINES ENABLED", Checked = true, Location = new Point(S(14), S(6)) };
		enabled.Size = enabled.GetPreferredSize(Size.Empty);
		// a mod with its own settings.txt already says where every file goes; only loose files get the extra copy by default
		keepCopy = new Toggle { Text = "KEEP A COPY IN files\\_Projects", Checked = pkg.SnippetPath == null, Location = new Point(S(14), S(30)) };
		keepCopy.Size = keepCopy.GetPreferredSize(Size.Empty);
		summary = new Label { AutoSize = false, ForeColor = Skin.Dim, Font = Skin.Mono(8f), Location = new Point(S(330), S(8)), Size = new Size(S(470), S(42)) };
		var ok = new Button { Text = "IMPORT", Size = new Size(S(120), S(34)) };
		var skip = new Button { Text = count > 1 ? "SKIP" : "CANCEL", DialogResult = DialogResult.Cancel, Size = new Size(S(110), S(34)) };
		Skin.StyleButton(ok, Skin.Amber);
		Skin.StyleButton(skip, Skin.Dim);
		ok.Click += (_, _) => TryAccept();
		bottom.Controls.AddRange(new Control[] { enabled, keepCopy, summary, ok, skip });
		bottom.Resize += (_, _) =>
		{
			skip.Location = new Point(bottom.Width - S(14) - skip.Width, S(11));
			ok.Location = new Point(skip.Left - S(10) - ok.Width, S(11));
			summary.Width = Math.Max(S(100), ok.Left - S(20) - summary.Left);
		};
		CancelButton = skip;

		var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(14), S(8), S(14), S(4)), BackColor = Skin.Bg };
		gridHost.Controls.Add(grid);

		Controls.Add(gridHost);
		Controls.Add(bottom);
		Controls.Add(fields);
		Controls.Add(src);
		Controls.Add(head);

		pkg.Analyse(doc, firstTime: true);
		Fill();
		Skin.ApplyLabels(this);
	}

	protected override void OnShown(EventArgs e)
	{
		base.OnShown(e);
		Skin.DarkChrome(Handle);
		Skin.DarkScrollbars(grid.Handle);
		title.Focus();
		title.SelectAll();
	}

	static string ActionText(CopyAction a) => a switch
	{
		CopyAction.Rename => "RENAME",
		CopyAction.Overwrite => "OVERWRITE",
		CopyAction.KeepExisting => "KEEP EXISTING",
		_ => "—",
	};

	void Fill()
	{
		loading = true;
		grid.Rows.Clear();
		foreach (var r in pkg.Rows)
		{
			int i = grid.Rows.Add();
			var row = grid.Rows[i];
			row.Tag = r;
			row.Cells["inc"].Value = r.Include;
			if (!TitleEditable) row.Cells["mod"].Value = r.Mod;
			row.Cells["verb"].Value = r.Verb;
			row.Cells["target"].Value = r.Target;
			row.Cells["file"].Value = r.Token + (r.Active ? "" : "   (off in package)");
			ShowRowState(row, r);
		}
		loading = false;
		UpdateSummary();
	}

	void ShowRowState(DataGridViewRow row, ImportRow r)
	{
		bool conflict = r.Source != null && r.Action is CopyAction.Rename or CopyAction.Overwrite or CopyAction.KeepExisting;
		var cell = row.Cells["action"];
		cell.Value = conflict ? ActionText(r.Action) : "—";
		cell.ReadOnly = !conflict;
		row.Cells["status"].Value = r.Status.Contains('(') ? r.Status : Skin.L(r.Status);
		row.Cells["status"].Style.ForeColor = r.StatusColor;
		row.Cells["target"].Style.ForeColor = r.Target.Length == 0 ? Skin.Alert : Skin.Text;
		row.DefaultCellStyle.ForeColor = r.Include ? Skin.Text : Skin.Faint;
	}

	void PullRow(int i)
	{
		var row = grid.Rows[i];
		if (row.Tag is not ImportRow r) return;
		r.Include = row.Cells["inc"].Value is true;
		r.Verb = row.Cells["verb"].Value as string ?? r.Verb;
		r.Target = ((row.Cells["target"].Value as string) ?? "").Trim().Replace('\\', '/');
		if (r.Target.Contains(' ')) r.Target = r.Target.Replace(" ", "");   // a space would split the line
		string act = row.Cells["action"].Value as string;
		if (!row.Cells["action"].ReadOnly)
			r.Action = act switch { "OVERWRITE" => CopyAction.Overwrite, "KEEP EXISTING" => CopyAction.KeepExisting, _ => CopyAction.Rename };

		pkg.Analyse(doc, firstTime: false);
		loading = true;
		for (int k = 0; k < grid.Rows.Count; k++)
			if (grid.Rows[k].Tag is ImportRow rr) ShowRowState(grid.Rows[k], rr);
		loading = false;
		UpdateSummary();
	}

	void UpdateSummary()
	{
		var inc = pkg.Rows.Where(r => r.Include).ToList();
		int ok = inc.Count(r => r.Target.Length > 0);
		int missingPath = inc.Count - ok;
		int shadow = inc.Count(r => r.StatusColor == Skin.Warn && r.Status.Contains("FIRST WINS"));
		int copy = inc.Count(r => r.Action is CopyAction.Copy or CopyAction.Rename or CopyAction.Overwrite);
		summary.Text = $"{ok} line(s) to add, {copy} file(s) to copy into files\\" +
		               (missingPath > 0 ? $"\n{missingPath} without a game path will be skipped" : "") +
		               (shadow > 0 ? $"{(missingPath > 0 ? ", " : "\n")}{shadow} already replaced by an earlier line" : "");
		summary.ForeColor = missingPath > 0 ? Skin.Alert : shadow > 0 ? Skin.Warn : Skin.Dim;
	}

	void TryAccept()
	{
		grid.EndEdit();
		if (CategoryName.Length == 0) { MessageBox.Show(this, "Pick or type a category.", Skin.Caption("IMPORT"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
		if (TitleEditable && SettingsDocument.CleanTitle(ModTitle).Length == 0) { MessageBox.Show(this, "Give the mod a title.", Skin.Caption("IMPORT"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
		var inc = pkg.Rows.Where(r => r.Include).ToList();
		if (inc.Count(r => r.Target.Length > 0) == 0)
		{
			MessageBox.Show(this, "Nothing to import: every included line still needs a game path (or node / hash / WEM id).", Skin.Caption("IMPORT"), MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}
		int noPath = inc.Count(r => r.Target.Length == 0);
		if (noPath > 0 && MessageBox.Show(this, $"{noPath} line(s) have no game path and will be skipped (their files are not copied).\n\nImport the rest?",
			    Skin.Caption("IMPORT"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
			return;
		int overwrite = inc.Count(r => r.Target.Length > 0 && r.Action == CopyAction.Overwrite);
		if (overwrite > 0 && MessageBox.Show(this, $"{overwrite} file(s) in files\\ will be OVERWRITTEN. Any other mod that uses them will change too.\n\nContinue?",
			    Skin.Caption("IMPORT"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
			return;
		if (TitleEditable)
			foreach (var r in pkg.Rows) r.Mod = SettingsDocument.CleanTitle(ModTitle);
		DialogResult = DialogResult.OK;
	}
}
