using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace RemoteGameStreamer.Host.Automation;

public readonly record struct DisplayMode(int Width, int Height, int RefreshHz)
{
    public override string ToString() => RefreshHz > 0 ? $"{Width}×{Height} at {RefreshHz} Hz" : $"{Width}×{Height}";
}

public enum VirtualDisplayState { NotInstalled, InstalledButOff, Ready }

public sealed record VirtualDisplayInfo(VirtualDisplayState State, string? AdapterName, string? DeviceName)
{
    public string Describe() => State switch
    {
        VirtualDisplayState.Ready => $"Ready: {AdapterName} ({DeviceName})",
        VirtualDisplayState.InstalledButOff => $"{AdapterName} is installed but turned off. Turn its display on in Windows display settings.",
        _ => "No virtual display driver found. OmniDeck streams a real monitor instead.",
    };
}

/// <summary>
/// Changes and restores display modes with the standard Windows display API.
/// Changes are made without saving them to the registry, so Windows' saved mode is
/// always the original and a restart puts the screen back even if OmniDeck crashes.
/// </summary>
public static class DisplayControl
{
    private const int CurrentSettings = -1;
    private const uint DmPelsWidth = 0x80000, DmPelsHeight = 0x100000, DmDisplayFrequency = 0x400000;
    private const uint CdsTest = 0x2;
    private const int DispChangeSuccessful = 0;
    private const uint AttachedToDesktop = 0x1, PrimaryDevice = 0x4;

    private static readonly Regex VirtualAdapter = new(
        @"virtual display|iddsample|parsec virtual|mttvdd|sudomaker|amyuni|usbmmidd|virtual monitor|virtual desktop monitor",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static DisplayMode? Current(string deviceName)
    {
        var mode = NewMode();
        return EnumDisplaySettings(deviceName, CurrentSettings, ref mode)
            ? new DisplayMode((int)mode.dmPelsWidth, (int)mode.dmPelsHeight, (int)mode.dmDisplayFrequency)
            : null;
    }

    public static IReadOnlyList<DisplayMode> Modes(string deviceName)
    {
        var list = new HashSet<DisplayMode>();
        var mode = NewMode();
        for (int i = 0; EnumDisplaySettings(deviceName, i, ref mode); i++)
            if (mode.dmBitsPerPel >= 24) list.Add(new DisplayMode((int)mode.dmPelsWidth, (int)mode.dmPelsHeight, (int)mode.dmDisplayFrequency));
        return list.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.RefreshHz).ToArray();
    }

    /// <summary>
    /// The supported mode closest to what was asked: same size, and the requested refresh rate
    /// or the nearest one below it (0 keeps the current rate when possible). Null if the size isn't offered.
    /// </summary>
    public static DisplayMode? BestMatch(IEnumerable<DisplayMode> modes, int width, int height, int refreshHz, int currentHz)
    {
        var sameSize = modes.Where(m => m.Width == width && m.Height == height).ToArray();
        if (sameSize.Length == 0) return null;
        int wanted = refreshHz > 0 ? refreshHz : currentHz;
        return sameSize.Where(m => m.RefreshHz <= wanted).OrderByDescending(m => m.RefreshHz).Cast<DisplayMode?>().FirstOrDefault()
            ?? sameSize.OrderBy(m => m.RefreshHz).First();
    }

    /// <summary>Switches <paramref name="deviceName"/> to <paramref name="target"/> without saving it. Returns a problem, or null.</summary>
    public static string? Apply(string deviceName, DisplayMode target)
    {
        var mode = NewMode();
        if (!EnumDisplaySettings(deviceName, CurrentSettings, ref mode)) return "Windows didn't report this display's current mode.";
        mode.dmPelsWidth = (uint)target.Width;
        mode.dmPelsHeight = (uint)target.Height;
        mode.dmFields = DmPelsWidth | DmPelsHeight;
        if (target.RefreshHz > 0)
        {
            mode.dmDisplayFrequency = (uint)target.RefreshHz;
            mode.dmFields |= DmDisplayFrequency;
        }

        int test = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (test != DispChangeSuccessful) return $"The display doesn't support {target} (code {test}).";
        int result = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, 0, IntPtr.Zero);
        return result == DispChangeSuccessful ? null : $"Windows refused to switch to {target} (code {result}).";
    }

    /// <summary>Puts a display back to the mode saved in Windows' settings.</summary>
    public static bool Restore(string deviceName) =>
        ChangeDisplaySettingsEx(deviceName, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero) == DispChangeSuccessful;

    public static string? PrimaryDeviceName() =>
        Devices().FirstOrDefault(d => (d.StateFlags & PrimaryDevice) != 0).DeviceName;

    /// <summary>Looks for an installed virtual display driver such as Virtual Display Driver or Parsec VDD.</summary>
    public static VirtualDisplayInfo FindVirtualDisplay()
    {
        var match = Devices().Where(d => VirtualAdapter.IsMatch(d.DeviceString) || VirtualAdapter.IsMatch(d.DeviceID)).ToArray();
        if (match.Length == 0) return new VirtualDisplayInfo(VirtualDisplayState.NotInstalled, null, null);
        var on = match.FirstOrDefault(d => (d.StateFlags & AttachedToDesktop) != 0);
        return on.DeviceName != null
            ? new VirtualDisplayInfo(VirtualDisplayState.Ready, on.DeviceString, on.DeviceName)
            : new VirtualDisplayInfo(VirtualDisplayState.InstalledButOff, match[0].DeviceString, match[0].DeviceName);
    }

    /// <summary>Friendly monitor name for a display such as \\.\DISPLAY1, or null.</summary>
    public static string? MonitorName(string deviceName)
    {
        var monitor = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
        return EnumDisplayDevices(deviceName, 0, ref monitor, 0) && !string.IsNullOrWhiteSpace(monitor.DeviceString)
            ? monitor.DeviceString
            : null;
    }

    private static IEnumerable<DISPLAY_DEVICE> Devices()
    {
        for (uint i = 0; ; i++)
        {
            var d = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, i, ref d, 0)) yield break;
            yield return d;
        }
    }

    private static DEVMODE NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE mode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string deviceName, ref DEVMODE mode, IntPtr hwnd, uint flags, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string deviceName, IntPtr mode, IntPtr hwnd, uint flags, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);
}
