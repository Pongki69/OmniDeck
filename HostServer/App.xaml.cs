using System.Runtime.InteropServices;
using System.Windows;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.SecureDesktop;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

public partial class App : Application
{
    // A developer copy with its own data folder (OMNIDECK_DATA_DIR) runs beside the installed one, so it gets its own names.
    private static readonly string InstanceName = Environment.GetEnvironmentVariable("OMNIDECK_DATA_DIR") is { Length: > 0 } dir
        ? "OmniDeckHost." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(dir).ToUpperInvariant())))[..16] : "OmniDeckHost";
    private static readonly string ShowSignalName = InstanceName + ".Show";

    private Mutex? _singleInstance;
    private EventWaitHandle? _showSignal;

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterApplicationRestart(string commandLine, int flags);

    // Before any XAML loads, so every animation, including the style storyboards, runs at the monitor's rate.
    static App() => UI.Motion.UseDisplayRate();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is ["--finish-update", var targetDir, var pidText] && int.TryParse(pidText, out int pid))
        {
            AppUpdater.FinishUpdate(targetDir, pid);
            Shutdown(0);
            return;
        }

        // The secure desktop helper runs this same program in other roles. None of them shows a window
        // or touches the user's settings, so they're handled before anything else starts.
        if (RunHelperRole(e.Args) is int helperExit)
        {
            Shutdown(helperExit);
            return;
        }

        // Developers can point settings, library and covers at another folder (logs stay in the usual place).
        if (Environment.GetEnvironmentVariable("OMNIDECK_DATA_DIR") is { Length: > 0 } dataDir)
            Settings.AppPaths.Root = dataDir;

        AppLog.Initialize();
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Error($"Unexpected error: {args.Exception}");
            args.Handled = true;
        };
        // Errors off the UI thread: write them down (a background task's error no longer ends the app).
        AppDomain.CurrentDomain.UnhandledException += (_, args) => AppLog.Error($"Unexpected error (closing): {args.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error($"Unexpected background error: {args.Exception}");
            args.SetObserved();
        };

        var options = HostOptions.Parse(e.Args);
        if (options == null)
        {
            MessageBox.Show(HostOptions.Usage, "OmniDeck options", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(2);
            return;
        }

        // Two copies would fight over the port and the virtual controller. A second launch shows the first one instead.
        _singleInstance = new Mutex(true, InstanceName, out bool isFirst);
        if (!isFirst)
        {
            // Started hidden (at sign-in) while OmniDeck already runs: stay out of sight, don't open the window.
            if (options.Tray)
            {
                Shutdown(0);
                return;
            }
            if (EventWaitHandle.TryOpenExisting(ShowSignalName, out var signal))
            {
                signal.Set();
                signal.Dispose();
            }
            else
            {
                MessageBox.Show("OmniDeck is already open.", "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }

        timeBeginPeriod(1); // 1 ms sleep granularity for packet pacing

        // Keep OmniDeck running: if it ever crashes or hangs (after its first minute), or Windows restarts for an
        // update, Windows starts it again, hidden in the tray. Closing it on purpose (Quit) doesn't bring it back.
        if (InstanceName == "OmniDeckHost")
        {
            try { RegisterApplicationRestart("--tray", 0); }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { }
        }

        // Watches for UAC prompts and the lock screen, and talks to the helper if it's installed.
        // A developer copy beside the installed one leaves the helper to the installed one: it takes one caller at a time.
        if (InstanceName == "OmniDeckHost") SecureDesktopClient.Start();

        // Undo display or sound changes left by a stream that ended in a crash or power cut.
        SessionAutomation.RecoverAfterCrash();

        var services = new AppServices(new HostEngine(options));
        // The accent colour, before any window or style loads, so everything picks up the same one.
        Theme.Apply(Resources, services.Settings.Current.ThemeColor);
        _args = e.Args;
        var window = new MainWindow(services);
        MainWindow = window;
        if (!options.Tray) window.Show();
        else AppLog.Info("OmniDeck started in the notification area.");

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        var listener = new Thread(() =>
        {
            while (_showSignal.WaitOne())
                Dispatcher.BeginInvoke(window.ShowFromTray);
        }) { IsBackground = true, Name = "ShowSignal" };
        listener.Start();
    }

    /// <summary>Exit code if <paramref name="args"/> asks for a helper role, otherwise null (start OmniDeck normally).</summary>
    private static int? RunHelperRole(string[] args) => args switch
    {
        [HelperProtocol.ServiceArgument] => HelperService.Run(),
        [HelperProtocol.AgentArgument] => DesktopAgent.Run(),
        [HelperProtocol.InstallArgument] => HelperInstaller.Install(),
        [HelperProtocol.RemoveArgument] => HelperInstaller.Remove(),
        _ => null,
    };

    private string[] _args = Array.Empty<string>();

    /// <summary>Set before quitting to start OmniDeck again once this copy has fully closed (used to apply a new theme).</summary>
    public static bool RestartRequested { get; set; }

    protected override void OnExit(ExitEventArgs e)
    {
        SecureDesktopClient.Current?.Dispose();
        if (RestartRequested && _singleInstance != null)
        {
            // Let go of the single-copy lock first, or the new copy would just hand over to this closing one.
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _singleInstance?.Dispose();
        if (RestartRequested && Environment.ProcessPath is { } exe)
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
                foreach (var arg in _args.Where(a => a != "--tray")) start.ArgumentList.Add(arg); // come back on screen
                System.Diagnostics.Process.Start(start);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                AppLog.Warn($"Couldn't restart OmniDeck: {ex.Message}");
            }
        }
        base.OnExit(e);
    }
}
