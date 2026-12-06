using System.Runtime.InteropServices;
using System.Windows;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.SecureDesktop;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

public partial class App : Application
{
    private const string ShowSignalName = "OmniDeckHost.Show";

    private Mutex? _singleInstance;
    private EventWaitHandle? _showSignal;

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);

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

        var options = HostOptions.Parse(e.Args);
        if (options == null)
        {
            MessageBox.Show(HostOptions.Usage, "OmniDeck options", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(2);
            return;
        }

        // Two copies would fight over the port and the virtual controller. A second launch shows the first one instead.
        _singleInstance = new Mutex(true, "OmniDeckHost", out bool isFirst);
        if (!isFirst)
        {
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

        // Watches for UAC prompts and the lock screen, and talks to the helper if it's installed.
        SecureDesktopClient.Start();

        // Undo display or sound changes left by a stream that ended in a crash or power cut.
        SessionAutomation.RecoverAfterCrash();

        var services = new AppServices(new HostEngine(options));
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

    protected override void OnExit(ExitEventArgs e)
    {
        SecureDesktopClient.Current?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
