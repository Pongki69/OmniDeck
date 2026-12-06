using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

/// <summary>
/// Background mode: while the window is in the notification area or minimized, OmniDeck is only a playtime
/// tracker and a host waiting for the phone. Endless animations pause, and shortly after hiding the memory the
/// pages used is handed back to Windows. Playtime tracking, cloud sync and streaming carry on as normal.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan TrimDelay = TimeSpan.FromSeconds(8);
    private readonly DispatcherTimer _trimTimer = new() { Interval = TrimDelay };
    private bool _inBackground;

    private void WatchBackground()
    {
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            if (_inBackground) TrimMemory();
        };
        IsVisibleChanged += (_, _) => UpdateBackground();
        StateChanged += (_, _) => UpdateBackground();
        UpdateBackground(); // started with --tray: the window is never shown, so begin in background mode
    }

    private void UpdateBackground()
    {
        bool background = !IsVisible || WindowState == WindowState.Minimized;
        if (background == _inBackground) return;
        _inBackground = background;
        Motion.Suspend(background);
        if (background)
        {
            _trimTimer.Start();
        }
        else
        {
            _trimTimer.Stop();
        }
    }

    /// <summary>Frees what the pages left behind and lets Windows page out what isn't in use.</summary>
    private static void TrimMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect();
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(self.Handle, -1, -1);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Trimming is only a courtesy: nothing to do if Windows refuses.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
