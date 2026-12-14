using System;

namespace FileChanger;

// MOD MANAGER: these types lived in the PM branch's Program.cs, which is not copied (the
// mod manager has its own entry point). Same shapes, so the copied engine compiles unchanged.

public enum LogLevel { Info, Warning, Error }

public interface ILogger
{
	void Log(object message, LogLevel level = LogLevel.Info);
	void Error(object message);
	void Warning(object message);
	void Debug(object message);

	/// <summary>Writes out anything the logger is holding back.</summary>
	void Flush();
}

/// <summary>Discards everything - for one-off calls that don't have a real log to write to.</summary>
public class NullLogger : ILogger
{
	public void Log(object message, LogLevel level = LogLevel.Info) { }
	public void Error(object message) { }
	public void Warning(object message) { }
	public void Debug(object message) { }
	public void Flush() { }
}

public class ConsoleLogger : ILogger
{
	public void Log(object message, LogLevel level = LogLevel.Info) => Console.WriteLine(message);
	public void Error(object message) => Log(message, LogLevel.Error);
	public void Warning(object message) => Log(message, LogLevel.Warning);
	public void Debug(object message) { if (Program.debug) Log(message); }
	public void Flush() { }
}

internal static class Program
{
	public static bool debug = false;
	public static bool switchUiRequested;
}
