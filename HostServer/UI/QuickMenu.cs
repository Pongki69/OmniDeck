using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;

namespace RemoteGameStreamer.Host.UI;

/// <summary>Things the Quick Menu asks the window to do.</summary>
public enum QuickAction { Close, OpenStream, OpenPerformance, OpenControllerSettings, CopyPin, ToggleMouseKeyboard, EndStream, ToggleServer, ReturnToDesktop, OptionsChanged }

/// <summary>
/// The Quick Menu: a drawer from the right over any page, like a console's quick settings. Opened with
/// Y or the Xbox button on a controller, View + Menu, Ctrl+G or the header button; Y or B closes it.
/// Live stream numbers at the top, then one-press stream, display, controller and session controls.
/// </summary>
public sealed class QuickMenu : Border
{
    private readonly AppServices _app;
    private readonly HostEngine _engine;
    private readonly Ellipse _statusDot = new() { Width = 9, Height = 9, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusTitle = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Forms.Res("Text") };
    private readonly TextBlock _statusSub = new() { FontSize = 13, Foreground = Forms.Res("Muted"), Margin = new Thickness(19, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly UniformGrid _live = new() { Columns = 3, Margin = new Thickness(0, 14, 0, 0) };
    private readonly TextBlock _fps, _bitrate, _link;
    private readonly TextBlock _readout = new() { Foreground = Forms.Res("Muted"), FontSize = 13, Margin = new Thickness(16, 4, 16, 6), TextWrapping = TextWrapping.Wrap };
    private readonly MenuItemRow _pair, _pin, _quality, _mouseKeyboard, _virtualDisplay, _sound, _overlay, _controller, _desktopMouse, _endStream, _server;
    private HostStatus _status = new(HostState.Stopped);

    public event Action<QuickAction>? Requested;

    /// <summary>The first row, for focus when the menu opens.</summary>
    public Button FirstRow => _pair.Button;

    public QuickMenu(AppServices app)
    {
        _app = app;
        _engine = app.Engine;
        Width = 510;
        Background = Forms.Res("Card");
        BorderBrush = Forms.Res("RimStrong");
        BorderThickness = new Thickness(1, 0, 0, 0);
        Padding = new Thickness(22, 26, 22, 18);

        // Header: title, and how to close.
        var head = new DockPanel { Margin = new Thickness(6, 0, 0, 18) };
        // With a controller: the Y / B hint. With a mouse: a plain Close button instead.
        var close = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var prompt = PadGlyphs.Prompt("Y B", "Close");
        prompt.Margin = new Thickness(0);
        close.Children.Add(prompt);
        var closeButton = PadGlyphs.MouseOnly(Forms.Button("Close", () => Requested?.Invoke(QuickAction.Close), style: "Ghost", glyph: ""));
        closeButton.Margin = new Thickness(0);
        close.Children.Add(closeButton);
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new TextBlock { Text = "Quick Menu", Foreground = Forms.Res("Text"), FontSize = 26, FontWeight = FontWeights.SemiBold });

        // Status and live numbers.
        var statusLine = new StackPanel { Orientation = Orientation.Horizontal };
        statusLine.Children.Add(_statusDot);
        statusLine.Children.Add(_statusTitle);
        _fps = LiveTile("FPS");
        _bitrate = LiveTile("BITRATE");
        _link = LiveTile("CONNECTION");
        var statusBody = new StackPanel();
        statusBody.Children.Add(statusLine);
        statusBody.Children.Add(_statusSub);
        statusBody.Children.Add(_live);
        var status = new Border
        {
            Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, 4), Child = statusBody,
        };

        _pair = Forms.MenuRow("Connect phone", "Pair now", () => Requested?.Invoke(QuickAction.OpenStream), "→");
        _pin = Forms.MenuRow("Copy PIN", "------", () => Requested?.Invoke(QuickAction.CopyPin), "");
        _quality = Forms.MenuRow("Stream quality", "", CycleQuality, "›", "");
        _mouseKeyboard = Forms.MenuRow("Mouse & keyboard", "", () => Requested?.Invoke(QuickAction.ToggleMouseKeyboard), "›",
            "Lets the phone use this PC's mouse and keyboard");

        _virtualDisplay = Forms.MenuRow("Virtual display", "", ToggleVirtualDisplay, "›", "");
        _sound = Forms.MenuRow("PC sound while streaming", "", CycleSound, "›");
        _overlay = Forms.MenuRow("Performance overlay", "", ToggleOverlay, "›");

        _controller = Forms.MenuRow("Controller", "", () => Requested?.Invoke(QuickAction.OpenControllerSettings), "›", "Button tester and controller settings");
        _desktopMouse = Forms.MenuRow("Desktop mouse mode", "", ToggleDesktopMouse, "›",
            "Hold the Xbox button: right stick moves the mouse, RT / LT click, X opens the keyboard. Off while a game is in front.");

        var performance = Forms.MenuRow("Open Performance", "View details", () => Requested?.Invoke(QuickAction.OpenPerformance), "→");
        _endStream = Forms.MenuRow("End stream", "", () => Requested?.Invoke(QuickAction.EndStream), "");
        _server = Forms.MenuRow("Stop server", "", () => Requested?.Invoke(QuickAction.ToggleServer), "");
        var desktop = Forms.MenuRow("Return to desktop", "Exit OS", () => Requested?.Invoke(QuickAction.ReturnToDesktop), "→");

        var list = new StackPanel();
        list.Children.Add(Forms.MenuSection("Stream"));
        foreach (var r in new[] { _pair, _pin, _quality, _mouseKeyboard }) list.Children.Add(r.Button);
        list.Children.Add(Forms.MenuSection("Display & performance"));
        foreach (var r in new[] { _virtualDisplay, _sound, _overlay }) list.Children.Add(r.Button);
        list.Children.Add(_readout);
        list.Children.Add(Forms.MenuSection("Controller"));
        foreach (var r in new[] { _controller, _desktopMouse }) list.Children.Add(r.Button);
        list.Children.Add(Forms.MenuSection("Session & system"));
        foreach (var r in new[] { performance, _endStream, _server, desktop }) list.Children.Add(r.Button);

        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 6, -10, 0), Padding = new Thickness(0, 0, 10, 0) };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 14, 0, 0) };
        footer.Children.Add(PadGlyphs.Prompt("A", "Select"));
        footer.Children.Add(PadGlyphs.Prompt("B", "Close"));

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(status);
        root.Children.Add(footer);
        root.Children.Add(scroll);
        Child = root;

        _engine.RemoteInputChanged += OnRemoteInputChanged;
        Unloaded += (_, _) => _engine.RemoteInputChanged -= OnRemoteInputChanged;
        ShowOptions();
        ShowStatus(_engine.Status);
        ShowPad(null);
    }

    private TextBlock LiveTile(string caption)
    {
        var value = new TextBlock { Text = "—", Foreground = Forms.Res("AccentText"), FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
        var tile = new StackPanel();
        tile.Children.Add(new TextBlock { Text = caption, Style = Forms.StyleOf("Caption") });
        tile.Children.Add(value);
        _live.Children.Add(tile);
        return value;
    }

    private void OnRemoteInputChanged(bool _) => Dispatcher.BeginInvoke(ShowOptions);

    // ---------------- Live state ----------------

    public void ShowStatus(HostStatus s)
    {
        _status = s;
        bool streaming = s.State == HostState.Streaming;
        bool serving = s.State is HostState.Waiting or HostState.Streaming;
        var tone = s.State switch
        {
            HostState.Streaming => Tone.Success,
            HostState.Waiting or HostState.Starting => Tone.Warning,
            HostState.Failed => Tone.Danger,
            _ => Tone.Neutral,
        };
        _statusDot.Fill = tone == Tone.Neutral ? Forms.Res("Dim") : Forms.Colors(tone).Edge;
        _statusTitle.Text = s.State switch
        {
            HostState.Streaming => "Streaming",
            HostState.Waiting => "Waiting for phone",
            HostState.Starting => "Starting",
            HostState.Failed => "Problem",
            _ => "Server stopped",
        };
        _statusSub.Text = streaming && s.Session is { } session
            ? $"{session.Control.Address} · {session.Parameters.Width}×{session.Parameters.Height} at {session.Parameters.Fps} FPS"
            : s.State == HostState.Failed && s.Problem != null ? s.Problem
            : "No active streaming session";
        _live.Visibility = streaming ? Visibility.Visible : Visibility.Collapsed;
        if (!streaming) _fps.Text = _bitrate.Text = _link.Text = "—";

        _pair.Button.IsEnabled = true;
        if (streaming)
        {
            _pair.Show("Connected", highlight: true);
            _pair.Trail.Text = "→";
        }
        else _pair.Show(serving ? "Pair now" : "Start the server first");
        _pin.Show(serving && s.Pin is { Length: 6 } pin ? $"{pin[..3]} {pin[3..]}" : "------", highlight: serving);
        _pin.Button.IsEnabled = serving;

        _endStream.Show(streaming ? "Disconnect phone" : "No active stream");
        _endStream.Button.IsEnabled = streaming;
        _server.Button.IsEnabled = s.State != HostState.Starting;
        _server.Label.Text = serving ? "Stop server" : "Start server";
        _server.Show(serving ? "Phones can't connect until restarted" : "Let a phone connect");
    }

    public void ShowStats(StreamStats stats)
    {
        if (_status.Session is not { } session) return;
        _fps.Text = $"{stats.Fps:0} / {session.Parameters.Fps}";
        _bitrate.Text = $"{stats.Mbps:0.0} Mbps";
    }

    public void ShowHealth(StreamHealth h)
    {
        _link.Text = h.Connection switch { ConnectionQuality.Good => "Good", ConnectionQuality.Unstable => "Unstable", _ => "Lost" };
        _link.Foreground = Forms.Res(h.Connection switch { ConnectionQuality.Good => "AccentText", ConnectionQuality.Unstable => "WarningText", _ => "DangerText" });
    }

    /// <summary>CPU, GPU and the game's frame time, from the once-a-second telemetry.</summary>
    public void ShowTelemetry(TelemetrySnapshot t)
    {
        var parts = new List<string>();
        if (t.Hardware.CpuUsagePercent is double cpu) parts.Add($"CPU {cpu:0}%");
        if (t.Hardware.Gpus.FirstOrDefault(g => g.UsagePercent != null) is { UsagePercent: double gpu }) parts.Add($"GPU {gpu:0}%");
        if (t.Game is { } game) parts.Add($"Frame time {game.AvgFrameTimeMs:0.0} ms ({game.Fps:0} FPS)");
        _readout.Text = parts.Count > 0 ? string.Join("  ·  ", parts) : "Reading the PC's sensors…";
    }

    public void ShowPad(PadInfo? pad)
    {
        _controller.Show(pad == null ? "None connected"
            : pad.Power switch
            {
                PadPower.Wired => "Connected · wired",
                PadPower.Full => "Connected · battery full",
                PadPower.Medium => "Connected · battery medium",
                PadPower.Low => "Connected · battery low",
                PadPower.Empty => "Connected · battery empty",
                _ => "Connected",
            }, highlight: pad != null);
    }

    // ---------------- Options ----------------

    private HostSettings Settings => _app.Settings.Current;

    private void ShowOptions()
    {
        var preset = QualityPresets.Detect(Settings.DefaultProfile);
        _quality.Show(QualityPresets.Label(preset), highlight: preset != QualityPreset.PhoneDecides);
        _quality.Hint!.Text = QualityPresets.Describe(preset) + ". Applies at the next connection.";
        _mouseKeyboard.Show(_engine.RemoteInputAllowed ? "On" : "Off", _engine.RemoteInputAllowed);

        var vdd = DisplayControl.FindVirtualDisplay();
        _virtualDisplay.Show(Settings.Automation.UseVirtualDisplay ? "On" : "Off", Settings.Automation.UseVirtualDisplay);
        _virtualDisplay.Hint!.Text = vdd.State switch
        {
            VirtualDisplayState.Ready => "Streams the virtual display instead of your monitor",
            VirtualDisplayState.InstalledButOff => "Driver installed but its display is off",
            _ => "Needs a virtual display driver (not installed)",
        };
        _sound.Show(Settings.Automation.Audio switch
        {
            AudioAction.MutePc => "Mute the PC",
            AudioAction.RouteToDevice => "Other device",
            _ => "Leave it alone",
        }, Settings.Automation.Audio != AudioAction.None);
        _overlay.Show(Settings.TelemetryOverlay ? "On" : "Off", Settings.TelemetryOverlay);
        _desktopMouse.Show(Settings.DesktopMouse ? "On" : "Off", Settings.DesktopMouse);
    }

    private void Save(bool appOptions = false)
    {
        _app.Settings.Save();
        ShowOptions();
        if (appOptions) Requested?.Invoke(QuickAction.OptionsChanged);
    }

    private void CycleQuality()
    {
        var next = QualityPresets.Next(QualityPresets.Detect(Settings.DefaultProfile));
        QualityPresets.Apply(Settings.DefaultProfile, next);
        Save();
        Toast.Show($"Stream quality: {QualityPresets.Label(next)}");
    }

    private void ToggleVirtualDisplay()
    {
        Settings.Automation.UseVirtualDisplay = !Settings.Automation.UseVirtualDisplay;
        Save();
    }

    private void CycleSound()
    {
        // Mute or leave alone; "another device" needs a device chosen, so it lives in Settings.
        Settings.Automation.Audio = Settings.Automation.Audio == AudioAction.None ? AudioAction.MutePc : AudioAction.None;
        Save();
    }

    private void ToggleOverlay()
    {
        Settings.TelemetryOverlay = !Settings.TelemetryOverlay;
        Save(appOptions: true);
    }

    private void ToggleDesktopMouse()
    {
        Settings.DesktopMouse = !Settings.DesktopMouse;
        Save();
        Toast.Show(Settings.DesktopMouse ? "Desktop mouse mode on: hold the Xbox button" : "Desktop mouse mode off");
    }
}
