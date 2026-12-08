using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using RemoteGameStreamer.Host.Platform;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

/// <summary>
/// Background mode, so OmniDeck never costs a game frames:
/// <list type="bullet">
/// <item>Whenever OmniDeck isn't the app in front (a game is, or the window is hidden or minimized), endless
/// animations pause, so WPF stops redrawing at the monitor's refresh rate behind the game.</item>
/// <item>At the same time, unless a stream is running, the process steps back to below-normal priority and
/// efficiency mode (<see cref="GameFriendly"/>), so the game always gets the CPU first.</item>
/// <item>Shortly after the window is hidden or minimized, the memory the pages used is handed back to Windows.</item>
/// </list>
/// Playtime tracking, cloud sync and streaming carry on as normal.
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
        // Registered after the handlers that set _appActive, so they have run by the time these do.
        Application.Current.Activated += (_, _) => UpdateBackground();
        Application.Current.Deactivated += (_, _) => UpdateBackground();
        _engine.StatusChanged += _ => Dispatcher.BeginInvoke(UpdateBackground);
        UpdateBackground(); // started with --tray: the window is never shown, so begin in background mode
    }

    private void UpdateBackground()
    {
        bool hidden = !IsVisible || WindowState == WindowState.Minimized;
        bool away = hidden || !_appActive;
        Motion.Suspend(away);
        GameFriendly.Yield(away && _engine.Status.State != HostState.Streaming);

        if (hidden == _inBackground) return;
        _inBackground = hidden;
        if (hidden)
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
