using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Platform;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

public enum SettingsCategory { Streaming, Appearance, Controller, Network, System }

/// <summary>
/// "Make it your console.": settings in five categories down the left, each a set of value rows that a
/// controller can change with A or Left / Right. Global stream profile, display and sound while
/// streaming, controller (with a live button tester), network and system.
/// </summary>
public sealed class SettingsPage : UserControl
{
    private static readonly (string Label, PadButtons Buttons)[] ChordChoices =
    {
        ("Off", PadButtons.None),
        ("View + Menu", PadButtons.Back | PadButtons.Start),
        ("View + RB", PadButtons.Back | PadButtons.RightShoulder),
        ("View + LB", PadButtons.Back | PadButtons.LeftShoulder),
        ("View + LB + RB", PadButtons.Back | PadButtons.LeftShoulder | PadButtons.RightShoulder),
        ("View + Menu + LB + RB", PadButtons.Back | PadButtons.Start | PadButtons.LeftShoulder | PadButtons.RightShoulder),
        ("View + Y", PadButtons.Back | PadButtons.Y),
        ("Both stick clicks", PadButtons.LeftThumb | PadButtons.RightThumb),
    };

    private static readonly (string Label, int W, int H)[] Sizes =
    {
        ("1280×720", 1280, 720), ("1920×1080", 1920, 1080), ("2560×1440", 2560, 1440), ("3840×2160", 3840, 2160),
        ("1920×1200 (16:10)", 1920, 1200), ("2340×1080 (phone)", 2340, 1080), ("2400×1080 (phone)", 2400, 1080),
        ("3200×1440 (phone)", 3200, 1440), ("2560×1080 (21:9)", 2560, 1080),
    };

    private readonly AppServices _app;
    private readonly TextBlock _headline = new() { Foreground = Forms.Res("Text"), FontSize = 30, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _crumb1 = new() { Foreground = Forms.Res("TabText"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _crumb2 = new() { Foreground = Forms.Res("Dim"), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Grid _body = new();
    private readonly StackPanel _side = new();
    private readonly Border _info;
    private readonly WrapPanel _sideCompact = new();
    private readonly ContentControl _content = new() { Focusable = false };
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<SettingsCategory, RadioButton> _categories = new();
    private SettingsCategory _current = SettingsCategory.Streaming;
    private bool _compact;
    private ControllerNavigator? _navigator;
    private ControllerMap? _tester;
    private PadInfo? _pad;

    /// <summary>Raised when an option that the window applies itself (overlay, navigation, tray) changes.</summary>
    public event Action? AppOptionsChanged;
    public event Action? ExportDiagnosticsRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? PairPhoneRequested;
    /// <summary>The user asked to restart OmniDeck (to apply a new theme colour).</summary>
    public event Action? RestartRequested;
    /// <summary>The user asked to watch the logo intro.</summary>
    public event Action? IntroRequested;

    public SettingsPage(AppServices app)
    {
        _app = app;
        Focusable = false;

        var crumbs = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 8, 4) };
        crumbs.Children.Add(_crumb1);
        crumbs.Children.Add(_crumb2);
        var headline = new DockPanel { Margin = new Thickness(0, 6, 0, 24) };
        DockPanel.SetDock(crumbs, Dock.Right);
        headline.Children.Add(crumbs);
        headline.Children.Add(_headline);

        foreach (var (category, label, glyph) in new[]
        {
            (SettingsCategory.Streaming, "Streaming", ""),
            (SettingsCategory.Appearance, "Appearance", ""),
            (SettingsCategory.Controller, "Controller", ""),
            (SettingsCategory.Network, "Network", ""),
            (SettingsCategory.System, "System", ""),
        })
        {
            var item = new RadioButton { Style = Forms.StyleOf("CategoryItem"), Content = label, Tag = glyph, GroupName = "SettingsCategory" };
            item.Checked += (_, _) => ShowCategory(category, focusContent: false);
            _categories[category] = item;
            _side.Children.Add(item);
        }

        var infoText = new StackPanel();
        infoText.Children.Add(new TextBlock { Text = "FOLLOWS YOUR PHONE", Foreground = Forms.Res("AccentText"), FontSize = 11.5, FontWeight = FontWeights.Bold });
        infoText.Children.Add(new TextBlock
        {
            Text = "Resolution, frame rate and the rest come from the phone app. Games can still have their own profile in the Library.",
            Foreground = Forms.Res("TabText"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), LineHeight = 19,
        });
        _info = new Border
        {
            Background = Forms.Res("AccentContainer"), BorderBrush = new SolidColorBrush(Theme.A(0x33)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 16, 18, 18), Margin = new Thickness(0, 20, 0, 0), Child = infoText,
        };
        _side.Children.Add(_info);

        _scroll = new ScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        _content.Margin = new Thickness(0, 0, 8, 24);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition());
        Grid.SetRowSpan(_side, 2);
        Grid.SetColumn(_scroll, 2);
        Grid.SetRowSpan(_scroll, 2);
        _body.Children.Add(_side);
        _body.Children.Add(_scroll);

        var root = new DockPanel();
        DockPanel.SetDock(headline, Dock.Top);
        root.Children.Add(headline);
        root.Children.Add(_body);
        Content = root;

        _app.Engine.StatusChanged += _ => Dispatcher.BeginInvoke(() => { if (_current == SettingsCategory.Network && IsVisible) ShowCategory(_current, focusContent: false); });
        IsVisibleChanged += (_, _) => WatchController();
        _categories[SettingsCategory.Streaming].IsChecked = true;
    }

    private HostSettings S => _app.Settings.Current;
    private void Save() => _app.Settings.Save();
    private void SaveApp()
    {
        Save();
        AppOptionsChanged?.Invoke();
    }

    // ---------------- Layout and navigation ----------------

    /// <summary>Narrow windows put the categories in a row above the settings instead of beside them.</summary>
    public void SetCompact(bool compact)
    {
        if (compact == _compact) return;
        _compact = compact;
        _body.ColumnDefinitions[0].Width = compact ? new GridLength(0) : new GridLength(250);
        _body.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 28);
        var host = compact ? (Panel)_sideCompact : _side;
        var from = compact ? (Panel)_side : _sideCompact;
        foreach (var item in _categories.Values)
        {
            from.Children.Remove(item);
            item.Margin = compact ? new Thickness(0, 0, 6, 6) : new Thickness(0, 0, 0, 4);
            host.Children.Insert(host.Children.Count - (compact ? 0 : 1), item);
        }
        _info.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (compact)
        {
            _body.Children.Remove(_sideCompact);
            Grid.SetColumnSpan(_sideCompact, 3);
            _sideCompact.Margin = new Thickness(0, 0, 0, 14);
            _body.Children.Add(_sideCompact);
            Grid.SetRow(_scroll, 1);
            Grid.SetRowSpan(_scroll, 1);
            Grid.SetColumn(_scroll, 0);
            Grid.SetColumnSpan(_scroll, 3);
        }
        else
        {
            _body.Children.Remove(_sideCompact);
            Grid.SetRow(_scroll, 0);
            Grid.SetRowSpan(_scroll, 2);
            Grid.SetColumn(_scroll, 2);
            Grid.SetColumnSpan(_scroll, 1);
        }
        ShowCategory(_current, focusContent: false);
    }

    public void ShowCategory(SettingsCategory category) => ShowCategory(category, focusContent: true);

    private void ShowCategory(SettingsCategory category, bool focusContent)
    {
        _current = category;
        if (_categories[category].IsChecked != true) _categories[category].IsChecked = true; // raises Checked, which comes back here
        (string head, string c1, string c2) = category switch
        {
            SettingsCategory.Streaming => ("Make it your console.", "Settings / Streaming", "Stream from your phone, display and sound on the PC"),
            SettingsCategory.Appearance => ("Make it yours.", "Settings / Appearance", "Colour, intro and performance overlay"),
            SettingsCategory.Controller => ("Every button. Under your control.", "Settings / Controller", "Works with any Xbox-compatible controller"),
            SettingsCategory.Network => ("Your PC, on your network.", "Settings / Network", "How your phone finds this PC"),
            _ => ("Runs quietly. Ready when you are.", "Settings / System", $"OmniDeck {Version}"),
        };
        _headline.Text = head;
        _crumb1.Text = c1;
        _crumb2.Text = c2;
        _content.Content = category switch
        {
            SettingsCategory.Streaming => StreamingPage(),
            SettingsCategory.Appearance => AppearancePage(),
            SettingsCategory.Controller => ControllerPage(),
            SettingsCategory.Network => NetworkPage(),
            _ => SystemPage(),
        };
        _scroll.ScrollToTop();
        WatchController();
        if (focusContent) Dispatcher.BeginInvoke(() => { if (SpatialFocus.First(_content) is { } first) SpatialFocus.Focus(first); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static string Version
    {
        get
        {
            var v = AppUpdater.Current;
            return $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    /// <summary>Two cards side by side (one column on narrow windows).</summary>
    private UIElement Pair(UIElement left, UIElement right)
    {
        var grid = new Grid();
        if (_compact)
        {
            var stack = new StackPanel();
            if (left is FrameworkElement l) l.Margin = new Thickness(0, 0, 0, 20);
            stack.Children.Add(left);
            stack.Children.Add(right);
            return stack;
        }
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static StackPanel Stack(params UIElement[] items)
    {
        var stack = new StackPanel();
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0 && items[i] is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 20, 0, 0);
            stack.Children.Add(items[i]);
        }
        return stack;
    }

    // ---------------- Streaming ----------------

    private UIElement StreamingPage() => Pair(Stack(ProfileCard(), CustomSizeCard()), DisplayCard());

    /// <summary>Lets the page show what a phone just sent, if it's open.</summary>
    public void RefreshIfShown()
    {
        if (IsVisible) ShowCategory(_current, focusContent: false);
    }

    /// <summary>
    /// The stream follows the phone: its resolution, frame rate, bitrate, codec and playback, shown here as the phone
    /// last sent them. They're changed on the phone. A game's own profile (in the Library) still applies to that game.
    /// </summary>
    private Border ProfileCard()
    {
        var last = S.LastPhoneRequest;
        string Show(string? value) => value ?? "Connect your phone";
        string? res = last == null ? null : last.MaxHeight is 0 or >= 2160 ? "Native" : $"{last.MaxHeight}p";
        string? fps = last?.Fps > 0 ? $"{last.Fps} FPS" : null;
        string? rate = last?.BitrateMbps > 0 ? $"{last.BitrateMbps} Mbps" : null;
        string? codec = last?.Codec switch { VideoCodec.Hevc => "HEVC", VideoCodec.Av1 => "AV1", VideoCodec.H264 => "H.264", _ => null };
        string? mode = last?.Mode switch { LatencyProfile.UltraLow => "Ultra-low", LatencyProfile.HighQuality => "Quality", LatencyProfile.Balanced => "Balanced", _ => null };
        string? playback = last?.SmoothPlayback switch { true => "Smooth", false => "Lowest latency", _ => last == null ? null : "Set on the phone" };
        const string where = "Change it in the phone app: Settings › Video";
        MenuItemRow Row(string label, string? value)
        {
            var row = Forms.MenuRow(label, Show(value), () => Toast.Show(where), "", where);
            row.Value.Foreground = Forms.Res(value == null ? "Muted" : "AccentText");
            return row;
        }
        return Forms.MenuCard("Stream", last == null
                ? "Follows your phone's settings. They show here once your phone connects."
                : "Follows your phone's settings, updated each time it connects. A game's own profile in the Library still applies to that game.",
            Row("Resolution", res).Button,
            Row("Frame rate", fps).Button,
            Row("Bitrate", rate).Button,
            Row("Video codec", codec).Button,
            Row("Streaming mode", mode).Button,
            Row("Playback on phone", playback).Button);
    }

    private Border DisplayCard()
    {
        var a = S.Automation;
        var outputs = Dxgi.CaptureOutputs().Where(o => o.Attached).ToArray();
        var displays = new[] { ("Main monitor", (string?)null) }
            .Concat(outputs.Select(o => ($"{o.Index + 1}: {DisplayControl.MonitorName(o.DeviceName) ?? o.DeviceName}", (string?)o.DeviceName))).ToList();
        var devices = AudioControl.OutputDevices();
        MenuItemRow? device = null;
        var sound = Forms.ChoiceRow("PC sound", new[] { ("Leave it alone", AudioAction.None), ("Mute the PC", AudioAction.MutePc), ("Another device", AudioAction.RouteToDevice) },
            () => a.Audio, v =>
            {
                a.Audio = v;
                if (v == AudioAction.RouteToDevice && a.AudioDeviceId == null && devices.Count > 0)
                {
                    a.AudioDeviceId = devices[0].Id;
                    a.AudioDeviceName = devices[0].Name;
                }
                Save();
                if (device != null) device.Button.IsEnabled = v == AudioAction.RouteToDevice && devices.Count > 0;
            });
        device = devices.Count > 0
            ? Forms.ChoiceRow("Other device", devices.Select(d => (d.Name, (string?)d.Id)).ToList(), () => a.AudioDeviceId,
                v => { a.AudioDeviceId = v; a.AudioDeviceName = devices.FirstOrDefault(d => d.Id == v)?.Name; Save(); }, otherLabel: _ => a.AudioDeviceName ?? "Choose")
            : Forms.MenuRow("Other device", "No sound outputs found", null, "");
        device.Button.IsEnabled = a.Audio == AudioAction.RouteToDevice && devices.Count > 0;
        device.Value.MaxWidth = 200;

        var vdd = DisplayControl.FindVirtualDisplay();
        return Forms.MenuCard("Display & sound", "Applied when your phone connects. Everything is put back when the stream ends.",
            Forms.ChoiceRow("Display to stream", displays, () => S.StreamDisplay, v => { S.StreamDisplay = v; Save(); },
                outputs.Length > 1 ? null : "Only one monitor is connected.", otherLabel: v => v ?? "Main monitor").Button,
            Forms.ToggleRow("Change display mode", () => a.ChangeDisplayMode, v => { a.ChangeDisplayMode = v; Save(); }, "Switch to the size and refresh rate below while streaming").Button,
            Forms.ChoiceRow("Display size", Sizes.Select(z => (z.Label, (z.W, z.H))).ToList(), () => (a.Width, a.Height),
                v => { (a.Width, a.Height) = v; Save(); }, otherLabel: v => $"Custom {v.Item1}×{v.Item2}").Button,
            Forms.ChoiceRow("Refresh rate", new[] { ("Keep current", 0) }.Concat(new[] { 60, 90, 120, 144, 165, 240 }.Select(hz => ($"{hz} Hz", hz))).ToList(),
                () => a.RefreshHz, v => { a.RefreshHz = v; Save(); }, otherLabel: v => $"{v} Hz").Button,
            Forms.ToggleRow("Virtual display", () => a.UseVirtualDisplay, v => { a.UseVirtualDisplay = v; Save(); },
                vdd.State switch
                {
                    VirtualDisplayState.Ready => "Stream the virtual display when it's on",
                    VirtualDisplayState.InstalledButOff => "Driver installed, display turned off",
                    _ => "Needs a virtual display driver",
                }).Button,
            sound.Button,
            device.Button);
    }

    // ---------------- Appearance ----------------

    private Border CustomSizeCard()
    {
        var a = S.Automation;
        TextBox SizeBox(int value, string name)
        {
            var box = new TextBox { Text = value.ToString(), Width = 96, MinHeight = 40, Margin = new Thickness(0, 0, 0, 0), ToolTip = "640–7680 wide, 360–4320 high" };
            SpatialFocus.SetStep(box, 8);
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            return box;
        }
        var width = SizeBox(a.Width, "Display width");
        var height = SizeBox(a.Height, "Display height");
        void ReadSize()
        {
            bool okW = int.TryParse(width.Text, out int w) && w is >= 640 and <= 7680;
            bool okH = int.TryParse(height.Text, out int h) && h is >= 360 and <= 4320;
            width.ClearValue(Control.BorderBrushProperty);
            height.ClearValue(Control.BorderBrushProperty);
            if (!okW) width.BorderBrush = Forms.Res("Danger");
            if (!okH) height.BorderBrush = Forms.Res("Danger");
            if (!okW || !okH) return;
            a.Width = w;
            a.Height = h;
            Save();
        }
        width.LostFocus += (_, _) => ReadSize();
        height.LostFocus += (_, _) => ReadSize();
        var sizeRow = new DockPanel { Margin = new Thickness(16, 6, 16, 10) };
        var boxes = Forms.Horizontal(width, new TextBlock { Text = "×", Foreground = Forms.Res("Muted"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, height);
        DockPanel.SetDock(boxes, Dock.Right);
        sizeRow.Children.Add(boxes);
        sizeRow.Children.Add(new TextBlock { Text = "Width × height", Foreground = Forms.Res("Text"), FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center });
        var custom = Forms.MenuCard("Custom display size", "Any size from 640×360 to 7680×4320. Phone sizes (20:9) fill the phone without black bars.", sizeRow);
        custom.Margin = new Thickness(0, 18, 0, 0);
        return custom;
    }

    private UIElement AppearancePage()
    {

        UIElement Item(string label, Func<OverlayItems, bool> get, Action<OverlayItems, bool> set, string? hint = null) =>
            Forms.ToggleRow(label, () => get(S.OverlayItems), v => { set(S.OverlayItems, v); SaveApp(); }, hint).Button;
        var overlay = Forms.MenuCard("Performance overlay", "A small always-on-top readout of FPS, CPU and GPU. It shows on the phone too.",
            Forms.ToggleRow("Show the overlay", () => S.TelemetryOverlay, v => { S.TelemetryOverlay = v; SaveApp(); }).Button,
            Forms.ChoiceRow("Corner", new[] { ("Top right", OverlayCorner.TopRight), ("Top left", OverlayCorner.TopLeft), ("Bottom right", OverlayCorner.BottomRight), ("Bottom left", OverlayCorner.BottomLeft) },
                () => S.OverlayCorner, v => { S.OverlayCorner = v; SaveApp(); }).Button,
            Item("Game FPS", o => o.Fps, (o, v) => o.Fps = v, "Needs PresentMon (see the Performance page)"),
            Item("Frametime", o => o.FrameTime, (o, v) => o.FrameTime = v, "Average time per frame, in milliseconds"),
            Item("CPU usage", o => o.CpuUsage, (o, v) => o.CpuUsage = v),
            Item("CPU temperature", o => o.CpuTemperature, (o, v) => o.CpuTemperature = v, "If it stays blank (most AMD Ryzen desktops): run HWiNFO with Shared Memory Support on"),
            Item("CPU power", o => o.CpuPower, (o, v) => o.CpuPower = v, "Intel: built in. AMD Ryzen: run HWiNFO with Shared Memory Support on"),
            Item("GPU usage", o => o.GpuUsage, (o, v) => o.GpuUsage = v),
            Item("GPU temperature", o => o.GpuTemperature, (o, v) => o.GpuTemperature = v),
            Item("GPU power", o => o.GpuPower, (o, v) => o.GpuPower = v, "From the AMD or NVIDIA driver"),
            Item("Stream stats", o => o.Stream, (o, v) => o.Stream = v, "FPS, bitrate and connection while the phone streams"));
        var theme = Forms.MenuCard("Theme colour", "The accent across the whole app: tabs, focus rings, buttons, glows and the background.",
            Forms.ChoiceRow("Accent colour", Theme.Choices, () => S.ThemeColor, v =>
            {
                S.ThemeColor = v;
                SaveApp();
                Toast.Show(v == Theme.Current ? "That's the colour in use" : "Restart OmniDeck to see the new colour");
            }).Button,
            Forms.MenuRow("Apply now", "Restart OmniDeck", () => RestartRequested?.Invoke(), "→",
                "Closes and reopens OmniDeck. A stream in progress ends.").Button,
            Forms.ToggleRow("Intro animation", () => S.PlayIntro, v => { S.PlayIntro = v; SaveApp(); },
                "The logo builds itself when OmniDeck opens. Any button skips it").Button,
            Forms.MenuRow("Preview the intro", "Play", () => IntroRequested?.Invoke(), "→").Button);
        return Pair(theme, overlay);
    }

    // ---------------- Controller ----------------

    /// <summary>Lets the page show the live button tester and the connected pad.</summary>
    public void AttachController(ControllerNavigator navigator)
    {
        _navigator = navigator;
        WatchController();
    }

    public void ShowPad(PadInfo? pad)
    {
        _pad = pad;
        if (_current == SettingsCategory.Controller && IsVisible) ShowCategory(_current, focusContent: false);
    }

    private void WatchController()
    {
        if (_navigator == null) return;
        _navigator.SnapshotChanged -= OnSnapshot;
        if (IsVisible && _current == SettingsCategory.Controller && _tester != null)
        {
            _navigator.SnapshotChanged += OnSnapshot;
            _tester.Show(_navigator.Snapshot);
        }
    }

    private void OnSnapshot(PadSnapshot s) => Dispatcher.BeginInvoke(() => _tester?.Show(s));

    private UIElement ControllerPage()
    {
        // Banner: the controller OmniDeck is listening to, or a nudge to pair the phone.
        var dot = new Ellipse { Width = 9, Height = 9, Fill = Forms.Res(_pad != null ? "Accent" : "Warning"), Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var bannerText = new TextBlock
        {
            Text = _pad == null ? "Waiting for phone controller" : $"Controller {_pad.Slot + 1} connected" + _pad.Power switch
            {
                PadPower.Wired => " · wired", PadPower.Full => " · battery full", PadPower.Medium => " · battery medium",
                PadPower.Low => " · battery low", PadPower.Empty => " · battery empty", _ => "",
            },
            Foreground = Forms.Res("Text"), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        };
        var pair = new Button { MinHeight = 42, Padding = new Thickness(16, 0, 16, 0), Content = Forms.Horizontal(new TextBlock { Text = _pad == null ? "Pair phone" : "Phone pairing", FontSize = 14 }, new TextBlock { Text = "  →", FontSize = 14, Foreground = Forms.Res("AccentText") }) };
        pair.Click += (_, _) => PairPhoneRequested?.Invoke();
        var bannerRow = new DockPanel();
        DockPanel.SetDock(pair, Dock.Right);
        bannerRow.Children.Add(pair);
        bannerRow.Children.Add(Forms.Horizontal(dot, bannerText));
        var banner = new Border
        {
            Background = Forms.Res("AccentContainer"), BorderBrush = new SolidColorBrush(Theme.A(0x33)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(22, 14, 16, 14), Child = bannerRow,
        };

        // The phone app's controller screen: photo, rotating input wheel, and live presses lighting up.
        _tester = new ControllerMap { Margin = new Thickness(16, 4, 16, 12) };
        var testerCard = Forms.MenuCard("Controller map", "Turn the wheel or press a button to find it on the controller.", _tester);

        var c = S.Chords;
        var layout = Forms.MenuCard("Xbox layout", "Global controller profile.",
            Forms.ChoiceRow("Controller mode", new[] { ("Automatic", ControllerUiMode.Auto), ("Always on", ControllerUiMode.On), ("Off", ControllerUiMode.Off) },
                () => S.EffectiveControllerMode, v => { S.ControllerMode = v; S.ControllerNavigation = v != ControllerUiMode.Off; SaveApp(); },
                "Automatic: big targets and prompts while you use a controller").Button,
            Forms.ToggleRow("Navigation sounds", () => S.NavigationSounds, v =>
            {
                S.NavigationSounds = v;
                SaveApp();
                NavSounds.Enabled = v;
                NavSounds.Play(NavSounds.Cue.Select); // heard only when turning them on
            }, "Console-style menu sounds as you move and press, with a controller, mouse or keyboard").Button,
            Forms.ChoiceRow("Sound volume", new[] { ("Quiet", 25), ("Medium", 50), ("Normal", 70), ("Loud", 100) },
                () => S.NavigationSoundVolume, v =>
                {
                    S.NavigationSoundVolume = v;
                    SaveApp();
                    NavSounds.Volume = v / 100.0;
                    NavSounds.Play(NavSounds.Cue.Select); // a sample at the new level
                }, otherLabel: v => $"{v}%").Button,
            Forms.ToggleRow("Confirm with B", () => S.ConfirmWithB, v =>
            {
                S.ConfirmWithB = v;
                SaveApp();
                ConfirmButtons.Swapped = v; // prompts and sounds follow straight away
            }, "B selects and A goes back, like on a Nintendo console. When your phone connects, its own setting is used so the two always match.").Button,
            Forms.ToggleRow("Desktop mouse mode", () => S.DesktopMouse, v => { S.DesktopMouse = v; SaveApp(); },
                "Hold the Xbox button: right stick moves, RT / LT click, X keyboard. Off while a game is in front.").Button,
            Forms.ChoiceRow("Library or Quick Menu", ChordChoices, () => c.ShowLibrary, v => { c.ShowLibrary = v; SaveApp(); }, "Hold ½ s. From a game: the library; in OmniDeck: the Quick Menu").Button,
            Forms.ChoiceRow("Performance overlay", ChordChoices, () => c.ToggleTelemetry, v => { c.ToggleTelemetry = v; SaveApp(); }, "Hold ½ s").Button,
            Forms.ChoiceRow("End the stream", ChordChoices, () => c.EndStream, v => { c.EndStream = v; SaveApp(); }, "Hold 1½ s").Button,
            Forms.MenuRow("Restore defaults", "Reset", RestoreControllerDefaults).Button);

        return Stack(banner, testerCard, layout);
    }

    private void RestoreControllerDefaults()
    {
        S.ControllerMode = ControllerUiMode.Auto;
        S.ControllerNavigation = true;
        S.NavigationSounds = true;
        S.NavigationSoundVolume = 70;
        S.ConfirmWithB = false;
        ConfirmButtons.Swapped = false;
        S.DesktopMouse = false;
        S.Chords = new ChordSettings();
        SaveApp();
        Toast.Show("Controller settings restored");
        ShowCategory(SettingsCategory.Controller, focusContent: false);
    }

    // ---------------- Network ----------------

    private UIElement NetworkPage()
    {
        var status = _app.Engine.Status;
        bool serving = status.State is HostState.Waiting or HostState.Streaming;
        var rows = new List<UIElement>();
        // The permanent ID: type it in the phone app instead of an address (the phone finds the PC on the network).
        var idRow = Forms.MenuRow("PC ID", PcAccess.Format(S.DeviceId), () => Toast.Copy(S.DeviceId.ToString("D9"), "PC ID"), "",
            "Never changes. Type it in the phone app instead of the address");
        idRow.Value.Foreground = Forms.Res("AccentText");
        idRow.Value.FontSize = 18;
        idRow.Value.FontWeight = FontWeights.Bold;
        rows.Add(idRow.Button);
        var addresses = serving ? status.Addresses ?? Array.Empty<PcAddress>() : Array.Empty<PcAddress>();
        if (addresses.Count == 0) rows.Add(Forms.MenuRow("PC address", "Server not running", null, "").Button);
        for (int i = 0; i < addresses.Count; i++)
        {
            var a = addresses[i];
            string label = i == 0 ? "PC address" : a.IsVpn ? "VPN address" : "Other address";
            rows.Add(Forms.MenuRow(label, a.Ip, () => Toast.Copy(a.Ip, label), "", i == 0 ? "Click to copy" : null).Button);
        }
        string pin = serving && status.Pin is { Length: 6 } p ? $"{p[..3]} {p[3..]}" : "--- ---";
        var pinRow = Forms.MenuRow("Pairing PIN", pin, () => Toast.Copy(status.Pin, "PIN"), "");
        pinRow.Value.Foreground = Forms.Res("AccentText");
        pinRow.Value.FontSize = 18;
        pinRow.Value.FontWeight = FontWeights.Bold;
        pinRow.Button.IsEnabled = serving && S.AccessPasswordKey == null;
        rows.Add(pinRow.Button);
        var connect = Forms.MenuCard("Connect your phone", "Enter these in the OmniDeck phone app.", rows.ToArray());

        var phone = Forms.MenuCard("Phone controls", "What the phone may do on this PC.",
            Forms.ToggleRow("Mouse & keyboard", () => _app.Engine.RemoteInputAllowed, v => { _app.Engine.RemoteInputAllowed = v; S.PhoneMouseKeyboard = v; Save(); },
                "Lets the phone control this PC: turn on to log in, then off").Button,
            Forms.ToggleRow("One input at a time", () => S.ExclusiveInput, v => { S.ExclusiveInput = v; _app.Engine.ExclusiveInput = v; Save(); },
                "Mouse or keyboard from the phone unplugs the virtual Xbox controller, and the controller brings it back, so games never see both").Button);
        var tips = Forms.Callout("",
            "Same Wi-Fi on both devices works out of the box. Away from home, install Tailscale on the PC and the phone and use the VPN address. " +
            "OmniDeck only listens on your private networks; Windows may ask once to allow it through the firewall.", Tone.Accent);
        tips.Margin = new Thickness(0, 18, 0, 0);
        // Next to Mouse & keyboard: without the helper, admin windows (Task Manager) and UAC prompts ignore the phone.
        var helper = new SecureDesktopCard { Margin = new Thickness(0, 18, 0, 0) };
        return Stack(Pair(connect, phone), helper, AccessCard(), tips);
    }

    /// <summary>The access password: a phone that knows it connects without the one-time PIN.</summary>
    private Border AccessCard()
    {
        bool has = S.AccessPasswordKey != null;
        var box = new TextBox { MinHeight = 42, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = $"At least {PcAccess.MinPasswordLength} characters" };
        System.Windows.Automation.AutomationProperties.SetName(box, "New password");
        void Apply()
        {
            string password = box.Text;
            if (password.Length < PcAccess.MinPasswordLength)
            {
                Toast.Show($"Use at least {PcAccess.MinPasswordLength} characters.");
                return;
            }
            S.AccessPasswordKey = SecretVault.Protect(PcAccess.Derive(password, S.DeviceId));
            Save();
            box.Clear();
            Toast.Show("Password saved. Phones now sign in with it; the PIN no longer works.");
            Dispatcher.BeginInvoke(() => ShowCategory(_current, focusContent: false));
        }
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
        var set = Forms.Button(has ? "Change password" : "Set password", Apply, primary: true);
        set.Margin = new Thickness(12, 0, 0, 0);
        set.MinWidth = 150;

        // The box takes the width and the button sits beside it, so neither is ever cut off.
        var entry = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        entry.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        entry.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        entry.Children.Add(box);
        Grid.SetColumn(set, 1);
        entry.Children.Add(set);
        var editor = new StackPanel();
        editor.Children.Add(new TextBlock { Text = has ? "New password" : "Choose a password", Foreground = Forms.Res("Text"), FontSize = 13.5 });
        editor.Children.Add(new TextBlock
        {
            Text = $"At least {PcAccess.MinPasswordLength} characters. It shows while you type, so check no one is watching.",
            Foreground = Forms.Res("Muted"), FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
        editor.Children.Add(entry);

        var rows = new List<UIElement>
        {
            Forms.Row("Password", new ContentControl { Content = Forms.Badge(has ? "On" : "Off", has ? Tone.Success : Tone.Neutral), Focusable = false, HorizontalAlignment = HorizontalAlignment.Right },
                has ? "Phones sign in with the password only. The PIN is off" : "Without one, the phone needs the PIN each time"),
            editor,
        };
        if (has)
        {
            var remove = Forms.Button("Remove password", () =>
            {
                S.AccessPasswordKey = null;
                Save();
                Toast.Show("Password removed. Phones need the PIN again.");
                Dispatcher.BeginInvoke(() => ShowCategory(_current, focusContent: false));
            }, style: "Ghost");
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            rows.Add(remove);
        }
        var card = Forms.Card("Instant connect", "Like RustDesk's permanent password: with one set, phones sign in with the password only (and can remember it for one tap), and the one-time PIN is turned off.", rows.ToArray());
        card.Margin = new Thickness(0, 18, 0, 0);
        return card;
    }

    // ---------------- System ----------------

    private UIElement SystemPage()
    {
        var startup = Forms.MenuCard("Startup and tray", null,
            Forms.ToggleRow("Start with Windows", () => S.StartWithWindows, v => { S.StartWithWindows = v; SaveApp(); }).Button,
            Forms.ToggleRow("Start hidden in the tray", () => S.StartMinimizedToTray, v => { S.StartMinimizedToTray = v; SaveApp(); }).Button,
            Forms.ToggleRow("Keep running when closed", () => S.CloseToTray, v => { S.CloseToTray = v; SaveApp(); }, "The window hides to the notification area").Button,
            Forms.ToggleRow("Open in full screen", () => S.Fullscreen, v => { S.Fullscreen = v; Save(); }, "Like a console; F11 switches any time").Button);

        var t = S.Tracking;
        var playtime = Forms.MenuCard("Playtime", "OmniDeck only checks which programs run; it never looks inside them.",
            Forms.ToggleRow("Pause when the game isn't in front", () => t.PauseWhenUnfocused, v => { t.PauseWhenUnfocused = v; Save(); }).Button,
            Forms.ToggleRow("Pause when nobody is playing", () => t.PauseWhenIdle, v => { t.PauseWhenIdle = v; Save(); }).Button,
            Forms.ChoiceRow("Nobody playing after", new[] { 2, 5, 10, 15, 30 }.Select(m => ($"{m} minutes", m)).ToList(), () => t.IdleMinutes,
                v => { t.IdleMinutes = v; Save(); }, otherLabel: v => $"{v} minutes").Button);

        var about = Forms.MenuCard("About OmniDeck", null,
            Forms.MenuRow("Version", Version, () => CheckUpdatesRequested?.Invoke(), "", "Click to check for updates").Button,
            Forms.MenuRow("Diagnostics", "Export", () => ExportDiagnosticsRequested?.Invoke(), "→",
                "Logs, settings and system details in one zip. Never the PIN or the PC's private key.").Button,
            Forms.MenuRow("Support OmniDeck", "Buy me a coffee", () => (Window.GetWindow(this) as MainWindow)?.ShowDonate(), "☕",
                "Scan the QR code with GCash or any InstaPay app").Button);

        return Stack(Pair(Stack(startup, AccountCard()), Stack(playtime, about)));
    }

    private Cloud.AccountInfo? _shownAccount;
    private bool _cloudWatched;
    private bool _signingIn;

    /// <summary>
    /// Google account: sign in, sync status, restore from Drive, and Export / Import of the stats file
    /// (those two work without an account).
    /// </summary>
    private UIElement AccountCard()
    {
        var cloud = _app.Cloud;
        var export = Forms.MenuRow("Export play stats", "JSON file", () => StatsTransfer.Export(Window.GetWindow(this), _app), "→",
            "Every game and session, to keep or move to another PC or the phone").Button;
        var import = Forms.MenuRow("Import play stats", "", () => StatsTransfer.Import(Window.GetWindow(this), _app), "→",
            "Adds a saved file's history. Nothing here is removed or doubled").Button;
        if (!_cloudWatched)
        {
            _cloudWatched = true;
            cloud.StatusChanged += () => Dispatcher.BeginInvoke(() =>
            {
                if (_current != SettingsCategory.System || !IsVisible) return;
                if (cloud.Account?.Current != _shownAccount) RefreshIfShown();
                else _syncRow?.Show(cloud.StatusText, cloud.LastError == null && cloud.LastSynced != null);
            });
        }
        _shownAccount = cloud.Account?.Current;

        if (!cloud.Configured)
        {
            return Forms.MenuCard("Google account", "Sign-in isn't set up in this build. Export and Import still work.",
                Forms.MenuRow("Google sign-in", "Not set up", null, "", "Add cloud-config.json (see docs/CLOUD_SETUP.md)").Button, export, import);
        }
        if (_shownAccount is not { } user)
        {
            _syncRow = null;
            return Forms.MenuCard("Google account", "Save your play stats to your account and back them up to Google Drive.",
                Forms.MenuRow("Sign in with Google", _signingIn ? "Waiting for the browser…" : "", SignIn, "→",
                    "Opens your browser. OmniDeck only gets your name, email and its own hidden Drive folder").Button,
                export, import);
        }
        _syncRow = Forms.MenuRow("Sync now", cloud.StatusText, () => { _syncRow?.Show("Syncing…"); _ = cloud.SyncAsync(force: true, backup: true); }, "→",
            "Totals go to your account; the full history is backed up to Drive");
        _syncRow.Show(cloud.StatusText, cloud.LastError == null && cloud.LastSynced != null);
        return Forms.MenuCard("Google account", $"Signed in as {user.Email}",
            _syncRow.Button,
            Forms.MenuRow("Restore from Google Drive", cloud.LastBackedUp is DateTime b ? $"Backed up {Library.GameEntry.FormatAgo(DateTime.Now - b).ToLowerInvariant()}" : "",
                RestoreFromDrive, "→", "Adds the backed-up history to this PC, for example after a reinstall").Button,
            export, import,
            Forms.MenuRow("Sign out", "", () => { cloud.SignOut(); RefreshIfShown(); }, "→", "Your stats stay on this PC and in your account").Button);
    }

    private MenuItemRow? _syncRow;

    private async void SignIn()
    {
        if (_signingIn) return;
        _signingIn = true;
        RefreshIfShown();
        try
        {
            var info = await _app.Cloud.SignInAsync(CancellationToken.None);
            Toast.Show($"Signed in as {info.Email}");
        }
        catch (Exception ex) when (ex is Cloud.CloudException or OperationCanceledException or System.Net.Http.HttpRequestException or System.Net.HttpListenerException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn($"Google sign-in: {ex.Message}");
            Toast.Show(ex is OperationCanceledException ? "Sign-in wasn't finished" : "Couldn't sign in. Check the connection and try again");
        }
        finally
        {
            _signingIn = false;
            RefreshIfShown();
        }
    }

    private async void RestoreFromDrive()
    {
        Toast.Show("Restoring from Google Drive…");
        try
        {
            var result = await _app.Cloud.RestoreAsync(CancellationToken.None);
            Toast.Show(result is { } r ? StatsTransfer.Describe(r) : "There's no backup in your Google Drive yet");
        }
        catch (Exception ex) when (ex is Cloud.CloudException or System.Net.Http.HttpRequestException or TaskCanceledException or System.IO.InvalidDataException)
        {
            AppLog.Warn($"Restore from Drive: {ex.Message}");
            Toast.Show("Couldn't restore from Google Drive. Try again later");
        }
    }
}
