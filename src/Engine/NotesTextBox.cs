using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// A plain multi-line editor - Enter inserts a newline and Tab inserts a tab character, like
/// Notepad, instead of falling through to the dialog's default key handling. Without this, a
/// RichTextBox on a form with an AcceptButton doesn't claim Enter/Tab as its own input: Enter
/// triggers the AcceptButton (closing the dialog) and Tab moves focus to the next control,
/// instead of either one actually typing into the box.
/// </summary>
public class NotesTextBox : RichTextBox
{
	protected override bool IsInputKey(Keys keyData)
	{
		Keys key = keyData & Keys.KeyCode;
		if (key == Keys.Enter || key == Keys.Tab)
			return true;

		return base.IsInputKey(keyData);
	}
}
