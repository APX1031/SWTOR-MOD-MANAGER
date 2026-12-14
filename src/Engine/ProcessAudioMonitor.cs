using System;
using System.Runtime.InteropServices;

namespace FileChanger;

/// <summary>
/// Reads the audio peak level of one process through the Windows Core Audio session API,
/// which is how the tool notices the launcher playing its "ready" sound.
/// Everything here degrades to "no audio" rather than throwing.
/// </summary>
public class ProcessAudioMonitor : IDisposable
{
	private const int RENDER = 0;      // eRender
	private const int MULTIMEDIA = 1;  // eMultimedia
	private const int CLSCTX_ALL = 23;

	private IAudioMeterInformation meter;
	private int meterProcessId = -1;
	private int missedLookups;

	/// <summary>True when the last lookup found no audio session for the process yet.</summary>
	public bool SessionFound => meter != null;

	/// <summary>
	/// Current peak level (0..1) for the process, or 0 when it has no audio session.
	/// A process only gets a session once it has actually opened an audio stream.
	/// </summary>
	public float GetPeak(int processId)
	{
		if (meter == null || meterProcessId != processId)
		{
			// re-enumerating is not free, so back off a little while nothing is found
			if (meter == null && meterProcessId == processId && missedLookups > 0)
			{
				missedLookups--;
				return 0f;
			}

			Release();
			meterProcessId = processId;
			meter = FindMeter(processId);

			if (meter == null)
			{
				missedLookups = 4;
				return 0f;
			}
		}

		try
		{
			if (meter.GetPeakValue(out float peak) != 0)
				return 0f;
			return peak;
		}
		catch (Exception)
		{
			// session went away, next call will look it up again
			Release();
			return 0f;
		}
	}

	public void Reset()
	{
		Release();
		meterProcessId = -1;
		missedLookups = 0;
	}

	private void Release()
	{
		if (meter != null)
		{
			try { Marshal.ReleaseComObject(meter); }
			catch (Exception) { }
			meter = null;
		}
	}

	public void Dispose()
	{
		Release();
		GC.SuppressFinalize(this);
	}

	private static IAudioMeterInformation FindMeter(int processId)
	{
		object enumeratorObject = null;
		IMMDeviceEnumerator enumerator = null;
		IMMDevice device = null;
		object managerObject = null;
		IAudioSessionManager2 manager = null;
		IAudioSessionEnumerator sessions = null;

		try
		{
			enumeratorObject = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
			enumerator = (IMMDeviceEnumerator)enumeratorObject;

			if (enumerator.GetDefaultAudioEndpoint(RENDER, MULTIMEDIA, out device) != 0 || device == null)
				return null;

			Guid managerId = typeof(IAudioSessionManager2).GUID;
			if (device.Activate(ref managerId, CLSCTX_ALL, IntPtr.Zero, out managerObject) != 0 || managerObject == null)
				return null;

			manager = (IAudioSessionManager2)managerObject;
			if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null)
				return null;

			if (sessions.GetCount(out int count) != 0)
				return null;

			for (int i = 0; i < count; i++)
			{
				IAudioSessionControl session = null;
				try
				{
					if (sessions.GetSession(i, out session) != 0 || session == null)
						continue;

					if (session is not IAudioSessionControl2 session2)
						continue;

					if (session2.GetProcessId(out int sessionPid) != 0 || sessionPid != processId)
						continue;

					if (session is IAudioMeterInformation found)
					{
						// handed to the caller, so it must not be released here
						session = null;
						return found;
					}
				}
				catch (Exception)
				{
					// skip a session we cannot inspect
				}
				finally
				{
					if (session != null)
					{
						try { Marshal.ReleaseComObject(session); }
						catch (Exception) { }
					}
				}
			}

			return null;
		}
		catch (Exception)
		{
			return null;
		}
		finally
		{
			ReleaseCom(sessions);
			ReleaseCom(manager);
			ReleaseCom(managerObject);
			ReleaseCom(device);
			ReleaseCom(enumerator);
			ReleaseCom(enumeratorObject);
		}
	}

	private static void ReleaseCom(object instance)
	{
		if (instance == null)
			return;
		try
		{
			if (Marshal.IsComObject(instance))
				Marshal.ReleaseComObject(instance);
		}
		catch (Exception)
		{
		}
	}
}

// --- Core Audio interop. Method order is the COM vtable order and must not change. ---

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
	[PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
	[PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
	[PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
	[PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
	[PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
	[PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
	[PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
	[PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
	[PreserveSig] int GetState(out int state);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
	// IAudioSessionManager
	[PreserveSig] int GetAudioSessionControl(ref Guid sessionId, int streamFlags, out IAudioSessionControl sessionControl);
	[PreserveSig] int GetSimpleAudioVolume(ref Guid sessionId, int streamFlags, out IntPtr audioVolume);
	// IAudioSessionManager2
	[PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
	[PreserveSig] int RegisterSessionNotification(IntPtr notification);
	[PreserveSig] int UnregisterSessionNotification(IntPtr notification);
	[PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
	[PreserveSig] int UnregisterDuckNotification(IntPtr notification);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
	[PreserveSig] int GetCount(out int sessionCount);
	[PreserveSig] int GetSession(int index, out IAudioSessionControl session);
}

[ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl
{
	[PreserveSig] int GetState(out int state);
	[PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
	[PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
	[PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
	[PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
	[PreserveSig] int GetGroupingParam(out Guid groupingParam);
	[PreserveSig] int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
	[PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
	[PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
	// IAudioSessionControl
	[PreserveSig] int GetState(out int state);
	[PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
	[PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
	[PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
	[PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
	[PreserveSig] int GetGroupingParam(out Guid groupingParam);
	[PreserveSig] int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
	[PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
	[PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
	// IAudioSessionControl2
	[PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
	[PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
	[PreserveSig] int GetProcessId(out int processId);
	[PreserveSig] int IsSystemSoundsSession();
	[PreserveSig] int SetDuckingPreference(bool optOut);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
	[PreserveSig] int GetPeakValue(out float peak);
	[PreserveSig] int GetMeteringChannelCount(out int channelCount);
	[PreserveSig] int GetChannelsPeakValues(int channelCount, [Out] float[] peakValues);
	[PreserveSig] int QueryHardwareSupport(out int hardwareSupportMask);
}
