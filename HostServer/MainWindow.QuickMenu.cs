using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

/// <summary>
/// The Quick Menu drawer, the session lifecycle around games launched from OmniDeck, and the per-game
/// "mouse and keyboard while the launcher is open" switch.
/// </summary>
public partial class MainWindow
{
    private QuickMenu? _quickMenu;
    private IDisposable? _quickWatch;
    private IInputElement? _focusBeforeQuick;
    private readonly LauncherInput _launcherInput = new();
    private readonly DispatcherTimer _launcherTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private string? _launchedGameId;

    // ---------------- Quick Menu ----------------

    private void OnOpenQuickMenu(object sender, RoutedEventArgs e) => ToggleQuickMenu();

    private void OnQuickScrimClick(object sender, MouseButtonEventArgs e) => CloseQuickMenu();

    private void ToggleQuickMenu()
    {
        if (QuickLayer.IsVisible) CloseQuickMenu();
        else OpenQuickMenu();
    }

    private void OpenQuickMenu()
    {
        if (QuickLayer.IsVisible) return;
        if (OverlayLayer.IsVisible) CloseOverlay();
        if (_quickMenu == null)
        {
            _quickMenu = new QuickMenu(_app);
            _quickMenu.Requested += OnQuickAction;
            QuickHost.Content = _quickMenu;
        }
        _quickMenu.ShowStatus(_engine.Status);
        _quickMenu.ShowPad(_pad);
        if (_engine.Health is { } health && _engine.Status.State == HostState.Streaming) _quickMenu.ShowHealth(health);
        if (_app.Telemetry.Latest is { } telemetry) _quickMenu.ShowTelemetry(telemetry);
        _quickWatch ??= _app.Telemetry.Watch();

        _focusBeforeQuick = Keyboard.FocusedElement;
        QuickLayer.Visibility = Visibility.Visible;
        var slide = new System.Windows.Media.TranslateTransform(60, 0);
        _quickMenu.RenderTransform = slide;
        slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(160))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        QuickLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(140))));
        NavSounds.Play(NavSounds.Cue.Select);
        Dispatcher.BeginInvoke(() =>
        {
            SpatialFocus.Focus(_quickMenu.FirstRow);
            BuildShortcutBar();
        }, DispatcherPriority.Loaded);
    }

    private void CloseQuickMenu()
    {
        if (QuickLayer == null || !QuickLayer.IsVisible) return;
        QuickLayer.Visibility = Visibility.Collapsed;
        _quickWatch?.Dispose();
        _quickWatch = null;
        if (_focusBeforeQuick is UIElement { IsVisible: true } previous) previous.Focus();
        _focusBeforeQuick = null;
        BuildShortcutBar();
    }

    private void OnQuickAction(QuickAction action)
    {
        switch (action)
        {
            case QuickAction.Close:
                CloseQuickMenu();
                break;
            case QuickAction.OpenStream:
                CloseQuickMenu();
                ShowPage(NavStream);
                break;
            case QuickAction.OpenPerformance:
                CloseQuickMenu();
                ShowPage(NavPerformance);
                break;
            case QuickAction.OpenControllerSettings:
                CloseQuickMenu();
                ShowPage(NavSettings);
                _settings.ShowCategory(SettingsCategory.Controller);
                break;
            case QuickAction.CopyPin:
                Toast.Copy(_pin, "PIN");
                break;
            case QuickAction.ToggleMouseKeyboard:
                SetRemoteInput(!_engine.RemoteInputAllowed);
                break;
            case QuickAction.EndStream:
            case QuickAction.ToggleServer:
                CloseQuickMenu();
                ConfirmServerAction();
                break;
            case QuickAction.ReturnToDesktop:
                CloseQuickMenu();
                ReturnToDesktop();
                break;
            case QuickAction.OptionsChanged:
                ApplyAppOptions();
                break;
        }
    }

    /// <summary>Steps out of the console view: leaves full screen and minimises, so the desktop is in front.</summary>
    private void ReturnToDesktop()
    {
        if (_fullscreen) SetFullscreen(false, remember: false);
        WindowState = WindowState.Minimized;
    }

    // ---------------- Phone mouse and keyboard ----------------

    private void OnRemoteInputToggle(object sender, RoutedEventArgs e) => SetRemoteInput(RemoteInputBox.IsChecked == true);

    /// <summary>The user's own choice: it also stops the per-game launcher switch from changing it back.</summary>
    private void SetRemoteInput(bool on)
    {
        _launcherInput.Forget();
        _engine.RemoteInputAllowed = on;
        if (_app.Settings.Current.PhoneMouseKeyboard != on)
        {
            _app.Settings.Current.PhoneMouseKeyboard = on;
            _app.Settings.Save();
        }
        ShowRemoteInput();
    }

    private void ShowRemoteInput()
    {
        bool on = _engine.RemoteInputAllowed;
        RemoteInputBox.IsChecked = on;
        RemoteInputState.Text = on ? "On" : "Off";
        RemoteInputState.Foreground = Forms.Res(on ? "AccentText" : "Muted");
    }

    private void OnRemoteInputChanged(bool _) => Dispatcher.BeginInvoke(ShowRemoteInput);

    // ---------------- Games launched from OmniDeck ----------------

    /// <summary>
    /// Steps aside so the game (and the stream) shows it, and turns on the phone's mouse and keyboard
    /// for the launcher if the game asks for that. OmniDeck comes back when the game closes.
    /// </summary>
    private void OnGameLaunched(GameEntry game)
    {
        _launchedGameId = game.Id;
        if (_launcherInput.Launched(game.Id, game.LauncherMouseKeyboard, _engine.RemoteInputAllowed, DateTime.Now) is bool on)
        {
            _engine.RemoteInputAllowed = on;
            AppLog.Info($"Phone mouse and keyboard on for {game.Name}'s launcher; they turn off once the game is running.");
            _launcherTimer.Start();
        }
        CloseQuickMenu();
        WindowState = WindowState.Minimized;
    }

    private void OnGameRunningChanged(GameEntry game, bool running) => Dispatcher.BeginInvoke(() =>
    {
        bool? input = running ? _launcherInput.GameStarted(game.Id) : _launcherInput.GameStopped(game.Id);
        if (input is bool on)
        {
            _engine.RemoteInputAllowed = on;
            AppLog.Info(running ? $"{game.Name} is running: phone mouse and keyboard off." : $"{game.Name} closed: phone mouse and keyboard back to {(on ? "on" : "off")}.");
        }
        if (_launcherInput.Waiting == null) _launcherTimer.Stop();

        // The game OmniDeck started has closed: come back to the front, like a console returning to its home screen.
        if (!running && game.Id == _launchedGameId)
        {
            _launchedGameId = null;
            if (WindowState == WindowState.Minimized && IsVisible) ShowFromTray();
        }
    });

    private void OnLauncherTimer(object? sender, EventArgs e)
    {
        if (_launcherInput.Tick(DateTime.Now) is bool on)
        {
            _engine.RemoteInputAllowed = on;
            AppLog.Info("The game didn't start from its launcher, so the phone's mouse and keyboard are back to how they were.");
        }
        if (_launcherInput.Waiting == null) _launcherTimer.Stop();
    }

    /// <summary>Asked on the controller thread: desktop mouse mode works only when it's on and no library game is in front.</summary>
    private bool DesktopMouseAllowed() => _app.Settings.Current.DesktopMouse && !_app.Tracker.GameInForeground();

    private static string FormatPin(string? pin) => pin is { Length: 6 } ? $"{pin[..3]} {pin[3..]}" : pin ?? "--- ---";
}
