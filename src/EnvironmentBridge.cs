using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;

namespace ModManager;

// What Resources\environment_bridge.py tells the ENVIRONMENT tab: the settings and every planet.
sealed class SkyState
{
	public int Seq { get; set; }
	public List<SkyMode> Modes { get; set; } = new();
	public string Mode { get; set; }
	public int Speed { get; set; }
	public double DayHours { get; set; }
	public double Brightness { get; set; } = 1;
	public double Saturation { get; set; } = 1;
	public bool AuroraStale { get; set; }   // the look of the aurora has changed: one file for all planets
	public bool AutoGenerate { get; set; }
	public bool RngOnExit { get; set; }
	public bool StarFortress { get; set; }
	public string[] Statuses { get; set; } = Array.Empty<string>();
	public string[] AllSlots { get; set; } = Array.Empty<string>();
	public string[] AllWeathers { get; set; } = Array.Empty<string>();
	public List<SkyPlanet> Planets { get; set; } = new();
}

sealed class SkyMode
{
	public string Key { get; set; }
	public string Name { get; set; }
}

sealed class SkyPlanet
{
	public string Key { get; set; }
	public string Status { get; set; }
	public bool On { get; set; }
	public bool Locked { get; set; }
	public string Slot { get; set; }           // null = auto
	public string Weather { get; set; }        // null = auto
	public string[] Slots { get; set; } = Array.Empty<string>();
	public string[] Weathers { get; set; } = Array.Empty<string>();
	public Dictionary<string, double> Odds { get; set; }   // null = the default ones
	public Dictionary<string, double> OddsDefault { get; set; } = new();
	public long Combos { get; set; }
	public double Days { get; set; }
	public string[] Now { get; set; }          // time of day and weather. null = off, the game's own sky
	public string Clock { get; set; }
	public string Error { get; set; } = "";
	public bool Stale { get; set; }            // its files hold another sky than the settings ask for
}

// Runs the Day/Night & Weather generator (files\_Projects\DayNightWeather, Python) in the background and talks to it in
// lines of JSON. Everything arrives on the owner's thread. It ends when its input is closed, also when this program crashes.
sealed class EnvironmentBridge
{
	public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

	readonly Control owner;
	readonly Action<string, JsonElement> on;   // an event of the script, or "ended" / "nopython" from here
	Process process;
	Queue<string> pythons;
	string missing;                            // the package that the last Python didn't have
	readonly Queue<string> errors = new();     // the last lines that Python wrote besides the events

	public static string Folder => Path.Combine(AppPaths.ProjectsPath, "DayNightWeather");
	public static bool Installed => File.Exists(Path.Combine(Folder, "make_sky.py")) && Directory.Exists(Path.Combine(Folder, "configs"));

	// The scripts belong to the weather mod, and they run with this program's administrator rights. An import, a sync folder
	// or an unzipped mod can bring some too, so nothing of it runs before the user has said yes, and again when they change.
	// The DEVKIT build doesn't ask: there they are edited all the time.
#if PUBLIC_BUILD
	static string AllowedFile => AppPaths.Data("environment_allowed.txt");
	static readonly string[] Code = { ".py", ".pyw", ".pyc", ".pyd", ".pth", ".dll", ".exe", ".bat", ".cmd", ".ps1" };

	// One number for everything in the mod's folder that can run, null if it can't be read. (__pycache__ isn't used, see
	// environment_bridge.py)
	static string Scripts()
	{
		try
		{
			var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false, MaxRecursionDepth = 16 };
			var list = new StringBuilder();
			foreach (string f in Directory.EnumerateFiles(Folder, "*", all)
				.Where(f => Code.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase) && !f.Contains("\\__pycache__\\", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f, StringComparer.Ordinal))
			{
				using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				list.Append(Path.GetRelativePath(Folder, f)).Append('|').Append(Convert.ToHexString(SHA256.HashData(s))).Append('\n');
			}
			return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(list.ToString())));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
	}

	public static bool Allowed(out string scripts, out bool changed)
	{
		string before = null;
		try { if (File.Exists(AllowedFile)) before = File.ReadAllText(AllowedFile).Trim(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		scripts = Scripts();
		changed = before != null;
		return scripts != null && scripts == before;
	}

	public static void Allow(string scripts)
	{
		try { File.WriteAllText(AllowedFile, scripts); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // it asks again
	}
#else
	public static bool Allowed(out string scripts, out bool changed) { scripts = null; changed = false; return true; }
	public static void Allow(string scripts) { }
#endif

	public bool Running => process != null;
	public bool Ready { get; private set; }
	public int Sent { get; private set; }      // number of the last edit. A state with a lower one is from before it

	public EnvironmentBridge(Control owner, Action<string, JsonElement> on) => (this.owner, this.on) = (owner, on);

	public void Start()
	{
		if (process != null) return;
		pythons = new Queue<string>(Find());
		missing = null;
		Next();
	}

	// Several Pythons can be installed, and not every one has the two packages: take the first that works.
	void Next()
	{
		Ready = false;
		Sent = 0;   // a new one counts from the start
		if (pythons.Count == 0) { Tell("nopython", new { missing }); return; }
		string python = pythons.Dequeue();
		Process p = null;
		try
		{
			string script = AppPaths.Data("environment_bridge.py");
			using (var from = typeof(EnvironmentBridge).Assembly.GetManifestResourceStream("environment_bridge.py"))
			{
				var bytes = new byte[from.Length];
				from.ReadExactly(bytes);
				if (!File.Exists(script) || !File.ReadAllBytes(script).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(script, bytes);
			}
			var utf8 = new UTF8Encoding(false);
			var start = new ProcessStartInfo(python)
			{
				UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder,
				RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
				StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
			};
#if PUBLIC_BUILD
			start.Environment["ENVIRONMENT_FIXED_CODE"] = "1";   // edited scripts aren't loaded while it runs: see Allowed
#endif
			start.ArgumentList.Add(script);
			start.ArgumentList.Add(Folder);
			lock (errors) errors.Clear();
			p = Process.Start(start);
			process = p;
			p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) { errors.Enqueue(e.Data); if (errors.Count > 200) errors.Dequeue(); } };
			p.BeginErrorReadLine();
			new Thread(() => Read(p)) { IsBackground = true, Name = "environment" }.Start();
		}
		catch (Exception ex) when (p == null)
		{
			lock (errors) errors.Enqueue(python + ": " + ex.Message);
			process = null;
			Next();
		}
	}

	void Read(Process p)
	{
		try
		{
			while (p.StandardOutput.ReadLine() is string line)
			{
				JsonElement e;
				try { using var d = JsonDocument.Parse(line); e = d.RootElement.Clone(); }
				catch (JsonException) { continue; }
				Post(() => { if (process == p) Got(e); });
			}
			p.WaitForExit();
		}
		catch (Exception ex) { lock (errors) errors.Enqueue(ex.Message); }
		Post(() =>
		{
			if (process != p) return;          // stopped from here, or the next Python is running already
			process = null;
			p.Dispose();
			if (!Ready) Next();                // it couldn't even start (the Store's placeholder, a damaged install)
			else { Ready = false; Tell("ended", new { }); }
		});
	}

	void Got(JsonElement e)
	{
		string name = e.GetProperty("event").GetString();
		if (name == "missing")
		{
			missing = e.GetProperty("module").GetString();
			process = null;
			Next();
			return;
		}
		if (name == "ready") Ready = true;
		if (name == "fatal") process = null;
		on(name, e);
	}

	void Tell(string name, object data) => on(name, JsonSerializer.SerializeToElement(data));

	void Post(Action a)
	{
		try { if (owner.IsHandleCreated && !owner.IsDisposed) owner.BeginInvoke(a); }
		catch (InvalidOperationException) { }   // the window is closing
	}

	// An edit: the state that has it in carries its number
	public void Edit(Dictionary<string, object> command)
	{
		command["seq"] = ++Sent;
		Send(command);
	}

	public void Send(Dictionary<string, object> command)
	{
		try
		{
			if (process == null) return;
			process.StandardInput.Write(JsonSerializer.Serialize(command) + "\n");
			process.StandardInput.Flush();
		}
		catch (Exception ex) when (ex is IOException or InvalidOperationException) { }   // it has ended: Read says so
	}

	// It finishes the planet that it is making and ends by itself
	public void Stop()
	{
		var p = process;
		process = null;
		Ready = false;
		try { p?.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
	}

	public string LastErrors(int lines) { lock (errors) return string.Join(Environment.NewLine, errors.TakeLast(lines)); }

	internal static Func<IEnumerable<string>> Find = Pythons;   // (--envtest puts others in)
	internal int TestProcess => process?.Id ?? 0;

	// python.exe from PATH first, as the panel's own starter does, then the usual folders. The Store's comes last: it can be
	// a placeholder that only says that Python isn't installed.
	static IEnumerable<string> Pythons()
	{
		var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0).ToList();
		static IEnumerable<string> Under(string dir) => !Directory.Exists(dir) ? Enumerable.Empty<string>()
			: Directory.GetDirectories(dir, "Python3*").OrderByDescending(d => int.TryParse(new string(Path.GetFileName(d).Skip(6).TakeWhile(char.IsDigit).ToArray()), out int v) ? v : 0);
		string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
		folders.AddRange(Under(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python")));
		folders.AddRange(Under(programs));
		folders.Add(Path.Combine(programs, "Inkscape", "bin"));
		static bool Store(string d) => d.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase);
		return folders.OrderBy(Store).Select(d => { try { return Path.Combine(d, "python.exe"); } catch (ArgumentException) { return ""; } })
			.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}
}
