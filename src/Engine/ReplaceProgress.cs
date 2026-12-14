namespace FileChanger;

/// <summary>
/// How far along a patch or restore run is. Reported from the worker thread
/// through an IProgress so the GUI can move the progress bar.
/// </summary>
public class ReplaceProgress
{
	/// <summary>Steps completed so far.</summary>
	public int current { get; set; }

	/// <summary>Total number of steps, 0 when it is not known.</summary>
	public int total { get; set; }
}
