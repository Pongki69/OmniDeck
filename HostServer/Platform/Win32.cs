using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteGameStreamer.Host.Platform;

/// <summary>
/// Small read-only Windows queries. Process lookups use PROCESS_QUERY_LIMITED_INFORMATION only
/// (the right Task Manager uses): OmniDeck never reads, writes or injects into another process.
/// </summary>
public static class Win32
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>Full path of a running program, or null when Windows won't say (for example protected processes).</summary>
    public static string? ProcessImagePath(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// A handle to watch a game's process for exit, opened with PROCESS_QUERY_LIMITED_INFORMATION only. Holding it
    /// keeps the id from being reused while OmniDeck watches it. Null when Windows refuses (protected processes).
    /// </summary>
    public static Microsoft.Win32.SafeHandles.SafeProcessHandle? OpenForQuery(int pid)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        return handle == IntPtr.Zero ? null : new Microsoft.Win32.SafeHandles.SafeProcessHandle(handle, ownsHandle: true);
    }

    /// <summary>True while the process behind <paramref name="handle"/> is still running.</summary>
    public static bool IsRunning(Microsoft.Win32.SafeHandles.SafeProcessHandle handle) =>
        !handle.IsInvalid && !handle.IsClosed && GetExitCodeProcess(handle, out uint code) && code == StillActive;

    private const uint StillActive = 259;

    /// <summary>Process id that owns <paramref name="window"/>, or 0.</summary>
    public static int WindowProcessId(IntPtr window)
    {
        if (window == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(window, out uint pid);
        return (int)pid;
    }

    /// <summary>Process id that owns the window in front, or 0.</summary>
    public static int ForegroundProcessId()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(window, out uint pid);
        return (int)pid;
    }

    /// <summary>Time since the last physical mouse or keyboard input on this PC.</summary>
    public static TimeSpan SinceLastInput()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    /// <summary>Lists running processes as (id, name) without opening any of them.</summary>
    public static IEnumerable<(int Id, string Name)> Processes()
    {
        foreach (var p in Process.GetProcesses())
        {
            using (p) yield return (p.Id, p.ProcessName);
        }
    }

    /// <summary>Asks a program to close its main window, like clicking its X. Never force-kills.</summary>
    public static bool RequestClose(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.CloseMainWindow();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out uint exitCode);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
