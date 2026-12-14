using System.Reflection;
using System.Windows.Forms;

namespace FileChanger;

/// <summary>
/// Control.DoubleBuffered is protected, so a stock Panel/TabPage/TabControl/FlowLayoutPanel
/// created directly (rather than through a subclass) can never have it turned on the normal
/// way. Without it, a container repaints itself in more than one pass instead of atomically -
/// harmless most of the time, but every extra repaint it gets kicked into (a ToolTip popping in
/// and out as the mouse crosses several owner-drawn siblings, an AutoSize control settling) is a
/// chance for one of those passes to be visible on screen, which is what reads as "ghosting".
/// This flips the flag via reflection so any stock control can opt in.
/// </summary>
public static class DoubleBufferHelper
{
	private static readonly PropertyInfo doubleBufferedProperty =
		typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);

	public static void Enable(Control control)
	{
		doubleBufferedProperty?.SetValue(control, true, null);
	}
}
