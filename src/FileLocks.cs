using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ModManager;

// Which programs have a file open. Uses the Windows Restart Manager, the same thing Windows uses for
// "the action can't be completed because the file is open in ...". Best effort: empty when it can't tell.
static class FileLocks
{
	[StructLayout(LayoutKind.Sequential)]
	struct RM_UNIQUE_PROCESS
	{
		public int dwProcessId;
		public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	struct RM_PROCESS_INFO
	{
		public RM_UNIQUE_PROCESS Process;
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
		public int ApplicationType;
		public uint AppStatus;
		public uint TSSessionId;
		[MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
	}

	[DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint handle, int flags, StringBuilder key);
	[DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint handle);
	[DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
	static extern int RmRegisterResources(uint handle, uint nFiles, string[] files, uint nApps, RM_UNIQUE_PROCESS[] apps, uint nServices, string[] services);
	[DllImport("rstrtmgr.dll")]
	static extern int RmGetList(uint handle, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[] info, ref uint rebootReasons);

	const int ERROR_MORE_DATA = 234;

	// "SWTOR (swtor.exe, PID 1234)" for every process holding one of the files; empty if none found or unknown.
	public static List<string> WhoHas(params string[] paths)
	{
		var result = new List<string>();
		var files = paths.Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		if (files.Length == 0) return result;
		uint handle = 0;
		try
		{
			if (RmStartSession(out handle, 0, new StringBuilder(33)) != 0) return result;
			if (RmRegisterResources(handle, (uint)files.Length, files, 0, null, 0, null) != 0) return result;
			uint count = 0, reasons = 0;
			int rc = RmGetList(handle, out uint needed, ref count, null, ref reasons);
			if (rc == ERROR_MORE_DATA && needed > 0)
			{
				var info = new RM_PROCESS_INFO[needed];
				count = needed;
				rc = RmGetList(handle, out needed, ref count, info, ref reasons);
				if (rc != 0) return result;
				for (int i = 0; i < count; i++)
				{
					int pid = info[i].Process.dwProcessId;
					string exe = null;
					try { using var p = Process.GetProcessById(pid); exe = p.ProcessName + ".exe"; } catch { }
					string app = info[i].strAppName?.Trim();
					string label = string.IsNullOrEmpty(app) || string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)
						? $"{exe ?? "unknown program"} (PID {pid})"
						: exe == null ? $"{app} (PID {pid})" : $"{app} ({exe}, PID {pid})";
					if (!result.Contains(label)) result.Add(label);
				}
			}
		}
		catch { }
		finally { if (handle != 0) try { RmEndSession(handle); } catch { } }
		return result;
	}
}
