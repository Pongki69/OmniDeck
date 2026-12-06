using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace RemoteGameStreamer.Host.Automation;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Mutes the PC's speakers or moves Windows' default output to another device while streaming.
/// Routing uses the same Windows sound-settings interface as the Sound control panel.
/// </summary>
public static class AudioControl
{
    public static IReadOnlyList<AudioDevice> OutputDevices()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            string? def = DefaultOutputId();
            return e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .Select(d => new AudioDevice(d.ID, d.FriendlyName, d.ID == def))
                .ToArray();
        }
        catch (COMException)
        {
            return Array.Empty<AudioDevice>();
        }
    }

    public static string? DefaultOutputId()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            return e.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                ? e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID
                : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Sets the mute switch of an output device. Returns the previous value, or null if it failed.</summary>
    public static bool? SetMute(string deviceId, bool mute)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            var volume = e.GetDevice(deviceId).AudioEndpointVolume;
            bool was = volume.Mute;
            volume.Mute = mute;
            return was;
        }
        catch (COMException ex)
        {
            AppLog.Warn($"Couldn't change the PC's mute switch: {ex.Message}");
            return null;
        }
    }

    /// <summary>Makes <paramref name="deviceId"/> Windows' default output for all roles.</summary>
    public static bool SetDefaultOutput(string deviceId)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                for (int role = 0; role < 3; role++) // console, multimedia, communications
                    Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(deviceId, role));
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            AppLog.Warn($"Couldn't switch the PC's sound output: {ex.Message}");
            return false;
        }
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    // Windows' sound-settings interface (Windows 7 and later). Unused slots are placeholders.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
        void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
        void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }
}
