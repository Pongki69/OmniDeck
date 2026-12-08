using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Diagnostics;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

public sealed record LogRow(string Time, string Message, LogLevel Level);

public partial class MainWindow : Window
{
    private const int MaxRows = 500;
    private const double WideBreakpoint = 1460, MediumBreakpoint = 1120, NarrowBreakpoint = 820;
    private static readonly Duration Fast = new(TimeSpan.FromMilliseconds(150));

    /// <summary>
    /// How much the header shows. Wide: everything. Medium: the version and playing-now text step aside.
    /// Compact: icon tabs. Narrow: icon tabs without the LB / RB chips, brand mark only.
    /// </summary>
    private enum ShellMode { None, Wide, Medium, Compact, Narrow }

    /// <summary>One tile in the live stream grid.</summary>
    private sealed class Metric
    {
        public required TextBlock Value { get; init; }
        public Ellipse? Dot { get; init; }
    }

    private readonly AppServices _app;
    private readonly HostEngine _engine;
    private readonly ObservableCollection<LogRow> _rows = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly HomePage _home;
    private readonly LibraryPage _library;
    private readonly PerformancePage _performance;
    private readonly StatsPage _stats;
    private readonly SettingsPage _settings;
    private readonly TrayIcon _tray;
    private readonly ControllerNavigator _navigator;
    private readonly Metric _resolution, _fps, _bitrate, _codec, _phone, _controller, _encoder, _connectedFor, _connection, _dropped, _sendErrors, _profile;
    private TelemetryOverlay? _overlay;
    private IDisposable? _overlayWatch;
    private DateTime _connectedAt;
    private AppRelease? _update;
    private bool _quitting;
    private volatile bool _appActive;
    private ShellMode _mode = ShellMode.None;
    private ScrollViewer? _logScroller;
    private bool _followLog = true, _followPaused;
    private readonly ICollectionView? _logView;
    private int _warningCount, _errorCount;
    private string? _address, _vpnAddress, _pin;

    public MainWindow(AppServices app)
    {
        _app = app;
        _engine = app.Engine;
        InitializeComponent();
        LogList.ItemsSource = _rows;
        _logView = CollectionViewSource.GetDefaultView(_rows);
        _logView.Filter = o => o is LogRow r && LogMatches(r);
        RemoteInputBox.IsChecked = _engine.RemoteInputAllowed;
        var version = AppUpdater.Current;
        BrandVersionText.Text = $"v{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        BrandVersion.ToolTip = $"OmniDeck {version}";

        _resolution = AddTile("Resolution");
        _fps = AddTile("Frame rate");
        _bitrate = AddTile("Bitrate");
        _codec = AddTile("Codec");
        _encoder = AddRow(HostRows, "Encoder");
        _connection = AddRow(HostRows, "Connection", dot: true);
        _connectedFor = AddRow(HostRows, "Connected for");
        _dropped = AddRow(HostRows, "Missed frames");
        _sendErrors = AddRow(HostRows, "Send errors");
        _profile = AddRow(HostRows, "Settings in use");
        _phone = AddRow(PhoneRows, "Phone", dot: true);
        _controller = AddRow(PhoneRows, "Controller", dot: true);

        _home = new HomePage(app);
        _library = new LibraryPage(app);
        _performance = new PerformancePage(app);
        _stats = new StatsPage(app);
        _settings = new SettingsPage(app);
        HomeHost.Content = _home;
        LibraryHost.Content = _library;
        PerformanceHost.Content = _performance;
        StatsHost.Content = _stats;
        _stats.OpenGameRequested += OnStatsOpenGame;
        _stats.ShowSheet = (sheet, focus) => ShowOverlay(sheet, focus);
        _stats.CloseSheet = CloseOverlay;
        SettingsHost.Content = _settings;
        _home.OpenLibraryRequested += game => { ShowPage(NavLibrary); if (game != null) _library.ShowDetail(game); };
        _home.ShowInLibraryRequested += game => { ShowPage(NavLibrary); if (game != null) _library.SelectGame(game); };
        _home.OpenStreamRequested += () => ShowPage(NavStream);
        _library.OpenStreamRequested += () => ShowPage(NavStream);
        _library.GameLaunched += OnGameLaunched;
        _settings.AppOptionsChanged += ApplyAppOptions;
        _settings.ExportDiagnosticsRequested += ExportDiagnostics;
        _settings.CheckUpdatesRequested += () => _ = CheckForUpdateAsync(reportResult: true);
        _settings.PairPhoneRequested += () => ShowPage(NavStream);
        _settings.RestartRequested += () => { App.RestartRequested = true; Quit(); };
        _settings.IntroRequested += PlayIntro;

        foreach (var entry in AppLog.Snapshot()) AddRow(entry);
        ShowFollowState();
        AppLog.Written += OnLog;
        _app.Library.Changed += () => Dispatcher.BeginInvoke(BuildRecent);
        _app.Tracker.GameRunningChanged += (_, _) => Dispatcher.BeginInvoke(BuildRecent);
        BuildRecent();
        // The phone's mouse and keyboard stay as they were last set (a --mouse start still turns them on).
        if (_app.Settings.Current.PhoneMouseKeyboard && !_engine.RemoteInputAllowed) _engine.RemoteInputAllowed = true;
        _engine.ExclusiveInput = _app.Settings.Current.ExclusiveInput;
        _engine.StatusChanged += OnStatus;
        _app.Settings.Saved += OnSettingsSaved; // a password set or removed swaps the PIN card at once
        _engine.StatsUpdated += OnStats;
        _engine.HealthUpdated += OnHealth;
        _engine.RemoteInputChanged += OnRemoteInputChanged;
        _engine.PhoneConfirmChoice += OnPhoneConfirmChoice;
        _engine.PhoneTheme += OnPhoneTheme;
        _engine.PhoneRequested += OnPhoneRequested;
        _engine.PhoneOptions += OnPhoneOptions;
        _engine.PhoneExclusiveInput += OnPhoneExclusiveInput;
        _engine.PcTheme = () => (byte)_app.Settings.Current.ThemeColor;
        ConfirmButtons.Changed += UpdatePrompts;
        _app.Tracker.GameRunningChanged += OnGameRunningChanged;
        _launcherTimer.Tick += OnLauncherTimer;
        _engine.Automation.StatusChanged += s => Dispatcher.BeginInvoke(() =>
        {
            AutomationText.Text = s == "Nothing changed" ? "" : s;
            AutomationText.Visibility = AutomationText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
        _app.Tracker.GameRunningChanged += (_, _) => Dispatcher.BeginInvoke(ShowActiveGame);
        _app.Telemetry.Updated += OnTelemetry;
        _clock.Tick += (_, _) => ShowUptime();
        _toastTimer.Tick += (_, _) => HideToast();
        Toast.Requested += OnToastRequested;

        _tray = new TrayIcon(ShowFromTray, () => { ShowFromTray(); ShowPage(NavLibrary); }, () => _engine.EndStream(), Quit);
        ShowPage(NavHome, remember: false);

        Application.Current.Activated += (_, _) => _appActive = true;
        Application.Current.Deactivated += (_, _) => _appActive = false;
        _navigator = new ControllerNavigator(() => _app.Settings.Current.Chords, () => _appActive);
        _navigator.Chord += a => Dispatcher.BeginInvoke(() => OnChord(a));
        _navigator.DesktopMouseAllowed = DesktopMouseAllowed;
        _settings.AttachController(_navigator);
        InitControllerMode();
        if (SecureDesktop.SecureDesktopClient.Current is { } secureDesktop) secureDesktop.Changed += OnSecureDesktopChanged;

        StateChanged += (_, _) =>
        {
            Root.Margin = WindowState == WindowState.Maximized && !_fullscreen ? new Thickness(7) : new Thickness(0);
            MaximizeButton.Content = WindowState == WindowState.Maximized ? "" : "";
            MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
        };
        BrandMark.Content = BrandLogo.Mark(26);
        WatchBackground();
        Loaded += (_, _) =>
        {
            if (_app.Settings.Current.PlayIntro) PlayIntro();
            SetFullscreen(_app.Settings.Current.Fullscreen, remember: false);
            ApplyResponsiveLayout();
            Dispatcher.BeginInvoke(() => MoveTabIndicator(animate: false), DispatcherPriority.Loaded);
            ShowAccount();
            _app.Cloud.StatusChanged += () => Dispatcher.BeginInvoke(() =>
            {
                if (_app.Cloud.Account?.Current?.Uid != _avatarFor || _avatarFor == null) ShowAccount();
            });
            // The backdrop drifts only while OmniDeck is the window in front: a game or another app never pays for it.
            var motion = (System.Windows.Media.Animation.Storyboard)FindResource("BackdropMotion");
            motion.Begin(this, isControllable: true);
            if (!IsActive) motion.Pause(this);
            Activated += (_, _) => motion.Resume(this);
            Deactivated += (_, _) => motion.Pause(this);
        };
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        // The toolbar changes width on its own too ("Update to …" appears, the status changes): check the fit again.
        TitleTools.SizeChanged += (_, e) =>
        {
            if (!_fittingTools && Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                Dispatcher.BeginInvoke(FitTitleTools, System.Windows.Threading.DispatcherPriority.Loaded);
        };
        TabStrip.SizeChanged += (_, _) => MoveTabIndicator(animate: false); // text tabs became icons, or the reverse
        PreviewKeyDown += OnWindowPreviewKeyDown;
        KeyDown += OnWindowKeyDown;
        ShowStatus(_engine.Status);
        ShowActiveGame();
        ApplyAppOptions();

        // Runs even when the window starts hidden in the notification area.
        Dispatcher.BeginInvoke(() =>
        {
            _engine.Start();
            _ = CheckForUpdateAsync(reportResult: false);
        });
    }

    // ---------------- Layout ----------------

    /// <summary>A big tile in the Live stream card: small caps caption over a large value.</summary>
    private Metric AddTile(string caption)
    {
        var value = new TextBlock
        {
            Text = "—", Foreground = Forms.Res("Text"), FontSize = 20, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        value.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self });
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = caption.ToUpperInvariant(), Style = Forms.StyleOf("Caption") });
        body.Children.Add(value);
        // Recessed: darker than the card, so the four stats read as sunk into it.
        MetricsGrid.Children.Add(new Border { Background = Forms.Res("Recessed"), BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 16, 18, 18), Child = body });
        return new Metric { Value = value };
    }

    /// <summary>A "label ...... value" row in the Host and Phone cards, with an optional status dot.</summary>
    private static Metric AddRow(Panel panel, string caption, bool dot = false)
    {
        var row = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        Ellipse? statusDot = null;
        if (dot)
        {
            statusDot = new Ellipse { Width = 8, Height = 8, Fill = Forms.Res("Dim"), Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(statusDot);
        }
        var value = new TextBlock
        {
            Text = "—", Foreground = Forms.Res("Text"), FontSize = 14, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, VerticalAlignment = VerticalAlignment.Center,
        };
        value.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self });
        right.Children.Add(value);
        row.Children.Add(right);
        row.Children.Add(new TextBlock { Text = caption, Foreground = Forms.Res("Muted"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        // A hairline under each row, as in a key-value table.
        panel.Children.Add(new Border { BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 10, 0, 10), Child = row });
        return new Metric { Value = value, Dot = statusDot };
    }

    /// <summary>Home, Library, Stream, Performance, Settings: the order of the tabs, LB / RB and Ctrl+1–5.</summary>
    private RadioButton[] Tabs => new[] { NavHome, NavLibrary, NavStats, NavStream, NavPerformance, NavSettings };

    /// <summary>
    /// One header for every width: text tabs while they fit, then icon tabs; the version and the
    /// playing-now text step aside first. Pages reflow with it so nothing clips or scrolls sideways.
    /// </summary>
    private void ApplyResponsiveLayout()
    {
        if (!IsLoaded) return;
        double width = ActualWidth;
        var mode = width >= WideBreakpoint ? ShellMode.Wide
            : width >= MediumBreakpoint ? ShellMode.Medium
            : width >= NarrowBreakpoint ? ShellMode.Compact
            : ShellMode.Narrow;
        if (mode == _mode) { FitTitleTools(); return; }
        _mode = mode;

        bool wide = mode == ShellMode.Wide, iconTabs = mode is ShellMode.Compact or ShellMode.Narrow, narrow = mode == ShellMode.Narrow;
        foreach (var tab in Tabs)
        {
            tab.Style = Forms.StyleOf(iconTabs ? "TopTabCompact" : "TopTab");
            tab.ToolTip = iconTabs ? tab.Content : null;
        }
        BrandText.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        BrandPanel.Margin = new Thickness(narrow ? 16 : 28, 0, narrow ? 14 : 28, 0);
        ActiveGameText.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        ShortcutCaption.Visibility = iconTabs ? Visibility.Collapsed : Visibility.Visible;
        Workspace.Margin = narrow ? new Thickness(16, 14, 16, 0) : new Thickness(28, 20, 28, 0);
        ShortcutBar.Padding = new Thickness(narrow ? -12 : 0, 0, narrow ? -12 : 0, 0);

        SetStreamStacked(mode is not (ShellMode.Wide or ShellMode.Medium));
        DetailCards.Columns = narrow ? 1 : 2;
        HostCard.Margin = narrow ? new Thickness(0, 0, 0, 22) : new Thickness(0, 0, 11, 0);
        PhoneCard.Margin = narrow ? new Thickness(0) : new Thickness(11, 0, 0, 0);
        _home.SetCompact(iconTabs);
        _library.SetCompact(iconTabs);
        _performance.SetCompact(iconTabs);
        _stats.SetCompact(iconTabs);
        _settings.SetCompact(iconTabs);
        FitTitleTools();
    }

    /// <summary>
    /// The breakpoints are a guess at what fits; this checks. While the toolbar at the top right would run into the
    /// tabs, its labels step aside one at a time (Donate, then Quick menu, then the status text), leaving their icons.
    /// </summary>
    private bool _fittingTools;

    private void FitTitleTools()
    {
        if (_fittingTools) return;
        _fittingTools = true;
        try { FitTitleToolsNow(); UpdateLayout(); }
        finally { _fittingTools = false; }
    }

    private void FitTitleToolsNow()
    {
        bool labels = _mode is ShellMode.Wide or ShellMode.Medium;
        var steps = new FrameworkElement[] { DonateLabel, QuickMenuLabel, StatusText };
        DonateLabel.Visibility = QuickMenuLabel.Visibility = labels ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Visibility = _mode is ShellMode.Compact or ShellMode.Narrow ? Visibility.Collapsed : Visibility.Visible;
        foreach (var label in steps)
        {
            UpdateLayout();
            if (!TabStrip.IsVisible || !TitleTools.IsVisible) return;
            double tabsEnd = TabStrip.TranslatePoint(new Point(TabStrip.ActualWidth, 0), this).X;
            double toolsStart = TitleTools.TranslatePoint(new Point(0, 0), this).X;
            if (tabsEnd + 16 <= toolsStart) return;
            label.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Wide: the pairing card beside the live stream cards. Narrower: one column.</summary>
    private void SetStreamStacked(bool stacked)
    {
        Grid.SetRow(MainStack, stacked ? 1 : 0);
        Grid.SetColumn(MainStack, stacked ? 0 : 2);
        Grid.SetColumnSpan(MainStack, stacked ? 3 : 1);
        Grid.SetColumnSpan(PairCard, stacked ? 3 : 1);
        StreamRow1.Height = stacked ? GridLength.Auto : new GridLength(0);
        MainStack.Margin = stacked ? new Thickness(0, 22, 0, 0) : new Thickness(0);
        // Side by side: 35 / 65, as in the design. Stacked: the pairing card takes the full width.
        PairColumn.Width = new GridLength(stacked ? 1 : 35, GridUnitType.Star);
        PairColumn.MinWidth = stacked ? 0 : 360;
        MainColumn.Width = stacked ? new GridLength(0) : new GridLength(65, GridUnitType.Star);
        StreamGap.Width = new GridLength(stacked ? 0 : 22);
    }

    /// <summary>"Jump back in": the three most recently played games, one click to launch.</summary>
    private void BuildRecent()
    {
        var recent = _app.Library.Snapshot()
            .Where(g => g.LastPlayed != null && !g.Hidden)
            .OrderByDescending(g => g.LastPlayed)
            .Take(3)
            .ToList();
        RecentPanel.Children.Clear();
        foreach (var g in recent) RecentPanel.Children.Add(RecentTile(g));
        RecentCard.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Button RecentTile(GameEntry g)
    {
        bool running = _app.Tracker.IsRunning(g.Id);
        // A square app-style icon: program icons fill it edge to edge, posters are cropped to their middle.
        var cover = CoverImages.Brush(g.CoverPath, g.CoverCrop, 1, baseWidth: 160);
        var art = new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 14, 0),
            Background = cover ?? Forms.Res("CardRaised"), BorderBrush = Forms.Res("SoftRim"), BorderThickness = new Thickness(1),
        };
        if (cover == null) // missing or unreadable picture: initials, like the library grid
            art.Child = new TextBlock
            {
                Text = string.Concat(g.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0]))),
                Foreground = Forms.Res("Dim"), FontSize = 12, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = g.Name, Foreground = Forms.Res("Text"), FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = running ? "Running now" : g.LastPlayedText, Foreground = Forms.Res(running ? "SuccessText" : "Muted"),
            FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var play = new TextBlock
        {
            Text = running ? "" : "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12,
            Foreground = Forms.Res(running ? "SuccessText" : "AccentText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0),
        };
        var row = new DockPanel();
        DockPanel.SetDock(art, Dock.Left);
        DockPanel.SetDock(play, Dock.Right);
        row.Children.Add(art);
        row.Children.Add(play);
        row.Children.Add(text);

        var button = new Button
        {
            Style = Forms.StyleOf("Action"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 7, 10, 7),
            ToolTip = running ? $"{g.Name} is running" : $"Play {g.Name}",
        };
        System.Windows.Automation.AutomationProperties.SetName(button, running ? $"{g.Name}, running" : $"Play {g.Name}");
        button.Click += (_, _) => _library.Launch(g);
        return button;
    }

    private void OnOpenLibrary(object sender, RoutedEventArgs e) => ShowPage(NavLibrary);

    /// <summary>The prompt bar: button prompts for what has focus, shown with or without a controller (keyboard: Enter, Esc, Ctrl+G, Ctrl+Tab).</summary>
    private void BuildShortcutBar() => UpdatePrompts();

    // ---------------- Toasts and copying ----------------

    private void OnToastRequested(string message) => Dispatcher.BeginInvoke(() => ShowToast(message));

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBox.Visibility = Visibility.Visible;
        ToastBox.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Fast));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        var fade = new DoubleAnimation(0, Fast);
        fade.Completed += (_, _) => { if (!_toastTimer.IsEnabled) ToastBox.Visibility = Visibility.Collapsed; };
        ToastBox.BeginAnimation(OpacityProperty, fade);
    }

    private bool _secureShown;

    /// <summary>Tells the person at the PC (and in the log) when a UAC prompt or the lock screen takes over while a phone is connected.</summary>
    private void OnSecureDesktopChanged() => Dispatcher.BeginInvoke(() =>
    {
        var helper = SecureDesktop.SecureDesktopClient.Current;
        bool secure = helper?.SecureActive == true;
        if (secure == _secureShown) return;
        _secureShown = secure;
        if (_engine.Status.State != HostState.Streaming) return;
        if (secure)
            Toast.Show(helper!.IsConnected ? "Security prompt on screen: answer it from your phone" : "Security prompt on screen: the phone's picture pauses until it closes");
        else
            Toast.Show("Security prompt closed");
    });

    private void OnCopyAddress(object sender, RoutedEventArgs e) => FlashCopied(sender, Toast.Copy(_address, "PC address"));
    private void OnCopyVpn(object sender, RoutedEventArgs e) => FlashCopied(sender, Toast.Copy(_vpnAddress, "VPN address"));
    private void OnCopyPin(object sender, RoutedEventArgs e) => FlashCopied(sender, Toast.Copy(_pin, "PIN"));

    /// <summary>Turns a chip's copy icon into a green check for a moment, so the copy is confirmed right where you clicked.</summary>
    private void FlashCopied(object sender, bool copied)
    {
        if (!copied || sender is not DependencyObject chip || FindCopyGlyph(chip) is not { } glyph) return;
        glyph.Text = "";
        glyph.Foreground = Forms.Res("Success");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            glyph.ClearValue(TextBlock.TextProperty);
            glyph.ClearValue(TextBlock.ForegroundProperty);
        };
        timer.Start();
    }

    private TextBlock? FindCopyGlyph(DependencyObject parent)
    {
        var style = (Style)FindResource("CopyGlyph");
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock t && t.Style == style) return t;
            if (FindCopyGlyph(child) is { } found) return found;
        }
        return null;
    }

    private Button AddressChip(PcAddress address)
    {
        // Same shape as the PC address row above it: label (with a Tailscale badge) on the left, the address and a copy icon on the right.
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock { Text = address.Ip, Foreground = Forms.Res("Text"), FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        right.Children.Add(new TextBlock { Style = (Style)FindResource("CopyGlyph") });
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = address.IsVpn ? "VPN" : "Also on", Foreground = Forms.Res("Muted"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        if (address.IsVpn)
        {
            var badge = Forms.Badge("Tailscale", Tone.Accent);
            badge.Margin = new Thickness(10, 0, 0, 0);
            left.Children.Add(badge);
        }
        var content = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        content.Children.Add(right);
        content.Children.Add(left);
        var chip = new Button { Style = (Style)FindResource("CopyChip"), Content = content, Padding = new Thickness(8, 12, 8, 12), ToolTip = $"Copy {address.Ip}" };
        System.Windows.Automation.AutomationProperties.SetName(chip, $"Copy {(address.IsVpn ? "VPN" : "other")} address {address.Ip}");
        chip.Click += (_, _) => Toast.Copy(address.Ip, address.IsVpn ? "VPN address" : "Address");
        return chip;
    }

    // ---------------- Pages ----------------

    private void OnStatsOpenGame(GameEntry game)
    {
        ShowPage(NavLibrary);
        _library.ShowDetail(game);
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton r) ShowPage(r);
    }

    private void ShowPage(RadioButton tab) => ShowPage(tab, remember: true);

    /// <summary>Shows a page. <paramref name="remember"/> adds the page we're leaving to the controller's B history.</summary>
    private void ShowPage(RadioButton tab, bool remember)
    {
        if (remember && _currentPage != null && _currentPage != tab) _pageHistory.Push(_currentPage);
        _currentPage = tab;
        tab.IsChecked = true;
        if (StreamScroll == null || HomeHost.Content == null) return; // during InitializeComponent
        CloseQuickMenu();
        HomeHost.Visibility = tab == NavHome ? Visibility.Visible : Visibility.Collapsed;
        StreamScroll.Visibility = tab == NavStream ? Visibility.Visible : Visibility.Collapsed;
        LibraryHost.Visibility = tab == NavLibrary ? Visibility.Visible : Visibility.Collapsed;
        StatsHost.Visibility = tab == NavStats ? Visibility.Visible : Visibility.Collapsed;
        PerformanceHost.Visibility = tab == NavPerformance ? Visibility.Visible : Visibility.Collapsed;
        SettingsHost.Visibility = tab == NavSettings ? Visibility.Visible : Visibility.Collapsed;
        MoveTabIndicator(animate: true);
        if (PageFor(tab) is { } page) Motion.Enter(page, rise: 18);
        if (tab == NavHome) _home.PlayEntrance();
        if (tab == NavLibrary) Dispatcher.BeginInvoke(_library.FocusList, DispatcherPriority.Input);
        if (tab == NavHome) Dispatcher.BeginInvoke(_home.FocusHero, DispatcherPriority.Input);
        BuildShortcutBar();
    }

    private FrameworkElement? PageFor(RadioButton tab) =>
        tab == NavHome ? HomeHost : tab == NavLibrary ? LibraryHost : tab == NavStats ? StatsHost : tab == NavStream ? StreamScroll : tab == NavPerformance ? PerformanceHost : tab == NavSettings ? SettingsHost : null;

    /// <summary>Slides the mint underline under the chosen tab (at once on first show and after resizing).</summary>
    private void MoveTabIndicator(bool animate)
    {
        if (_currentPage is not { } tab || !tab.IsLoaded || tab.ActualWidth <= 0) return;
        double inset = tab.Padding.Left + 2;
        double x = tab.TransformToAncestor(TabArea).Transform(new Point(0, 0)).X + inset;
        Motion.SlideTo(TabIndicator, TabIndicatorShift, x, Math.Max(14, tab.ActualWidth - 2 * inset), animate);
    }

    /// <summary>Pages whose own first control takes focus when shown (instead of the tab itself).</summary>
    private bool FocusesItself(RadioButton page) => page == NavLibrary || page == NavHome;

    private void CyclePage(int step)
    {
        var tabs = Tabs;
        int current = Array.FindIndex(tabs, t => t.IsChecked == true);
        var next = tabs[(current + step + tabs.Length) % tabs.Length];
        ShowPage(next);
        if (!FocusesItself(next)) next.Focus();
    }


    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            SetFullscreen(!_fullscreen);
            BuildShortcutBar();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.G)
        {
            ToggleQuickMenu();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D6)
        {
            ShowPage(Tabs[e.Key - Key.D1]);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Tab)
        {
            CyclePage(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
        }
        // Library search and "add a game" from anywhere in the window, whatever has focus (or nothing does,
        // as after a file dialog): Ctrl+F and Ctrl+N.
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.F or Key.N && !QuickLayer.IsVisible && !OverlayLayer.IsVisible)
        {
            if (LibraryHost.Visibility != Visibility.Visible) ShowPage(NavLibrary);
            var key = e.Key;
            Dispatcher.BeginInvoke(() => { if (key == Key.F) _library.FocusSearch(); else _library.ShowAddTools(); }, DispatcherPriority.Loaded);
            e.Handled = true;
        }
    }

    /// <summary>Esc after the focused control had its chance: close the quick menu or step back in the library.</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled) return;
        if (OverlayLayer.IsVisible) CloseOverlay();
        else if (QuickLayer.IsVisible) CloseQuickMenu();
        else if (LibraryHost.Visibility == Visibility.Visible) _library.HandleBack();
        else return;
        e.Handled = true;
    }

    private void ShowActiveGame()
    {
        var game = _app.Tracker.ActiveGame;
        ActiveGameText.Text = game != null ? $"Playing {game.Name}" : "";
    }

    /// <summary>The phone said which button confirms: the PC follows it, so a controller works the same on both.</summary>
    private void OnPhoneConfirmChoice(bool withB) => Dispatcher.BeginInvoke(() =>
    {
        var s = _app.Settings.Current;
        if (s.ConfirmWithB == withB && ConfirmButtons.Swapped == withB) return;
        s.ConfirmWithB = withB;
        _app.Settings.Save();
        ConfirmButtons.Swapped = withB;
        _settings.RefreshIfShown();
        Toast.Show(withB ? "Matched your phone: B confirms, A goes back" : "Matched your phone: A confirms, B goes back");
    });

    /// <summary>Remembers what the phone asked for, so Settings shows the real values behind "Phone decides".</summary>
    private void OnPhoneRequested(Protocol.Hello hello) => Dispatcher.BeginInvoke(() =>
    {
        var s = _app.Settings.Current;
        var r = s.LastPhoneRequest;
        var codec = (VideoCodec)Math.Min(hello.Codec, (byte)VideoCodec.Av1);
        var mode = Enum.IsDefined((LatencyProfile)hello.Profile) ? (LatencyProfile)hello.Profile : LatencyProfile.Balanced;
        if (r != null && r.MaxHeight == hello.MaxHeight && r.Fps == hello.Fps && r.BitrateMbps == hello.BitrateMbps && r.Codec == codec && r.Mode == mode) return;
        s.LastPhoneRequest = new PhoneRequest
        {
            MaxHeight = hello.MaxHeight, Fps = hello.Fps, BitrateMbps = hello.BitrateMbps, Codec = codec, Mode = mode,
            SmoothPlayback = r?.SmoothPlayback, // comes a moment later, with the phone's other options
        };
        _app.Settings.Save();
        _settings.RefreshIfShown();
    });

    /// <summary>The PC's performance overlay and the phone's playback, as set on the phone (the phone always wins).</summary>
    private void OnPhoneOptions(bool? overlay, bool smooth) => Dispatcher.BeginInvoke(() =>
    {
        var s = _app.Settings.Current;
        bool changed = false;
        if (s.LastPhoneRequest is { } r && r.SmoothPlayback != smooth)
        {
            r.SmoothPlayback = smooth;
            changed = true;
        }
        if (overlay is bool on && s.TelemetryOverlay != on)
        {
            s.TelemetryOverlay = on;
            changed = true;
            ApplyAppOptions();
            Toast.Show(on ? "Set from your phone: PC performance overlay on" : "Set from your phone: PC performance overlay off");
        }
        if (!changed) return;
        _app.Settings.Save();
        _settings.RefreshIfShown();
    });

    /// <summary>"One input at a time" as set on the phone (the engine already uses it): saved so the PC's switch matches.</summary>
    private void OnPhoneExclusiveInput(bool exclusive) => Dispatcher.BeginInvoke(() =>
    {
        var s = _app.Settings.Current;
        if (s.ExclusiveInput == exclusive) return;
        s.ExclusiveInput = exclusive;
        _app.Settings.Save();
        _settings.RefreshIfShown();
        Toast.Show(exclusive ? "Set from your phone: one input at a time" : "Set from your phone: controller and mouse together");
    });

    /// <summary>
    /// The theme colour was changed on the phone: the PC saves it so both match. Colours are applied when
    /// OmniDeck starts, so restarting now would end the stream; the toast says when it shows.
    /// </summary>
    private void OnPhoneTheme(byte index) => Dispatcher.BeginInvoke(() =>
    {
        var s = _app.Settings.Current;
        var theme = (ThemeColor)index;
        if (s.ThemeColor == theme) return;
        s.ThemeColor = theme;
        _app.Settings.Save();
        _settings.RefreshIfShown();
        Toast.Show(theme == Theme.Current
            ? $"Matched your phone: {theme}"
            : $"Matched your phone: {theme}. It shows the next time OmniDeck starts");
    });

    /// <summary>Overlay, controller navigation and start-with-Windows follow the saved settings.</summary>
    private void ApplyAppOptions()
    {
        var s = _app.Settings.Current;
        _navigator.Enabled = true; // chords keep working; menu navigation follows the controller mode
        NavSounds.Enabled = s.NavigationSounds;
        NavSounds.Volume = s.NavigationSoundVolume / 100.0;
        ConfirmButtons.Swapped = s.ConfirmWithB;
        if (s.EffectiveControllerMode == ControllerUiMode.On) SetControllerActive(true);
        else if (s.EffectiveControllerMode == ControllerUiMode.Off) SetControllerActive(false);

        ShowPadBadge();
        if (s.TelemetryOverlay)
        {
            _overlay ??= new TelemetryOverlay();
            _overlay.Corner = s.OverlayCorner;
            _overlay.Items = s.OverlayItems.Clone();
            if (_app.Telemetry.Latest is { } latest) _overlay.Display(latest); // a switched item shows straight away
            _overlay.Show();
            _overlayWatch ??= _app.Telemetry.Watch();
        }
        else
        {
            _overlay?.Hide();
            _overlayWatch?.Dispose();
            _overlayWatch = null;
        }
        if (s.StartWithWindows || StartupRegistration.IsEnabled()) StartupRegistration.Set(s.StartWithWindows, s.StartMinimizedToTray);
        BuildShortcutBar();
    }

    private SplashIntro? _intro;

    /// <summary>Plays the logo intro over the whole window (on opening, or from Settings to preview it).</summary>
    private void PlayIntro()
    {
        if (_intro != null) return;
        var intro = new SplashIntro();
        Grid.SetRowSpan(intro, 2);
        Panel.SetZIndex(intro, 100);
        Shell.Children.Add(intro);
        _intro = intro;
        intro.Finished += () =>
        {
            Shell.Children.Remove(intro);
            _intro = null;
        };
        intro.Play();
    }

    private void OnTelemetry(TelemetrySnapshot snapshot) => Dispatcher.BeginInvoke(() =>
    {
        if (_overlay is { IsVisible: true } overlay) overlay.Display(snapshot);
        if (QuickLayer.IsVisible) _quickMenu?.ShowTelemetry(snapshot);
    });

    // ---------------- Controller ----------------

    private void OnChord(ChordAction action)
    {
        switch (action)
        {
            case ChordAction.ShowLibrary:
                // View + Menu: from a game, bring OmniDeck's library forward; inside OmniDeck, the Quick Menu.
                if (_appActive && WindowState != WindowState.Minimized)
                {
                    ToggleQuickMenu();
                    break;
                }
                ShowFromTray();
                ShowPage(NavLibrary);
                break;
            case ChordAction.ToggleTelemetry:
                _app.Settings.Current.TelemetryOverlay = !_app.Settings.Current.TelemetryOverlay;
                _app.Settings.Save();
                ApplyAppOptions();
                Toast.Show(_app.Settings.Current.TelemetryOverlay ? "Performance overlay on" : "Performance overlay off");
                break;
            case ChordAction.EndStream:
                if (!_engine.EndStream()) AppLog.Info("End-stream shortcut pressed, but no phone is connected.");
                break;
        }
    }

    // ---------------- Tray and closing ----------------

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // Windows may refuse to bring a window forward when the last input came from a controller,
        // so briefly make it topmost.
        Topmost = true;
        Activate();
        Topmost = false;
        Focus();
    }

    private void Quit()
    {
        _quitting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_quitting && _app.Settings.Current.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowHiddenHint();
            return;
        }

        AppLog.Written -= OnLog;
        Toast.Requested -= OnToastRequested;
        if (SecureDesktop.SecureDesktopClient.Current is { } secureDesktop) secureDesktop.Changed -= OnSecureDesktopChanged;
        _engine.StatusChanged -= OnStatus;
        _app.Settings.Saved -= OnSettingsSaved;
        _engine.StatsUpdated -= OnStats;
        _engine.HealthUpdated -= OnHealth;
        _engine.RemoteInputChanged -= OnRemoteInputChanged;
        _engine.PhoneConfirmChoice -= OnPhoneConfirmChoice;
        ConfirmButtons.Changed -= UpdatePrompts;
        _app.Tracker.GameRunningChanged -= OnGameRunningChanged;
        _launcherTimer.Stop();
        _quickWatch?.Dispose();
        _navigator.Dispose();
        _overlayWatch?.Dispose();
        _overlay?.Close();
        _tray.Dispose();
        _engine.Dispose();
        _app.Dispose();
        base.OnClosing(e);
        Application.Current.Shutdown();
    }

    // ---------------- Logs ----------------

    private void OnLog(LogEntry entry) => Dispatcher.BeginInvoke(() => AddRow(entry));

    private void AddRow(LogEntry e)
    {
        var row = new LogRow(ClockFormat.TimeWithSeconds(e.Time), e.Message, e.Level);
        _rows.Add(row);
        CountLevel(row, +1);
        if (_rows.Count > MaxRows)
        {
            CountLevel(_rows[0], -1);
            _rows.RemoveAt(0);
        }
        ShowLogCounts();
    }

    private void CountLevel(LogRow row, int delta)
    {
        if (row.Level == LogLevel.Warning) _warningCount += delta;
        else if (row.Level == LogLevel.Error) _errorCount += delta;
    }

    private bool LogMatches(LogRow r)
    {
        if (LogWarnings.IsChecked == true && r.Level != LogLevel.Warning) return false;
        if (LogErrors.IsChecked == true && r.Level != LogLevel.Error) return false;
        string q = LogSearch.Text.Trim();
        return q.Length == 0 || r.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Time.Contains(q, StringComparison.Ordinal);
    }

    private void ShowLogCounts()
    {
        LogAll.Content = FilterLabel("All", _rows.Count);
        LogWarnings.Content = FilterLabel("Warnings", _warningCount);
        LogErrors.Content = FilterLabel("Errors", _errorCount);
        ShowLogEmpty();
    }

    private static StackPanel FilterLabel(string label, int count)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(new TextBlock { Text = count.ToString("N0"), Opacity = 0.65, Margin = new Thickness(6, 0, 0, 0), FontWeight = FontWeights.Normal });
        return panel;
    }

    private void ShowLogEmpty()
    {
        if (_logView == null) return;
        bool empty = _logView.IsEmpty;
        LogEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        LogEmpty.Text = _rows.Count == 0 ? "Nothing logged yet."
            : LogSearch.Text.Trim().Length > 0 ? "No lines match your search."
            : LogErrors.IsChecked == true ? "No errors. All good." : "No warnings. All good.";
    }

    private void OnLogFilterChanged(object sender, RoutedEventArgs e) => RefreshLogView();

    /// <summary>Controller View on the Stream page: All, Warnings, Errors, round again.</summary>
    private void CycleLogFilter()
    {
        var filters = new[] { LogAll, LogWarnings, LogErrors };
        int current = Array.FindIndex(filters, f => f.IsChecked == true);
        filters[(current + 1) % filters.Length].IsChecked = true;
    }

    private void OnLogSearchChanged(object sender, TextChangedEventArgs e)
    {
        bool typed = LogSearch.Text.Length > 0;
        LogSearchHint.Visibility = typed ? Visibility.Collapsed : Visibility.Visible;
        LogSearchClear.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
        RefreshLogView();
    }

    private void OnClearLogSearch(object sender, RoutedEventArgs e)
    {
        LogSearch.Clear();
        LogSearch.Focus();
    }

    private void RefreshLogView()
    {
        if (_logView == null) return;
        _logView.Refresh();
        ShowLogEmpty();
        if (_followLog) _logScroller?.ScrollToEnd();
    }

    /// <summary>
    /// Follows new lines while you're at the bottom. Scrolling up, or the pause button, stops that until
    /// "Latest" (or the button again) is pressed.
    /// </summary>
    private void OnLogScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer sv) return;
        _logScroller = sv;
        if (e.ExtentHeightChange == 0) { if (!_followPaused) _followLog = sv.VerticalOffset >= sv.ScrollableHeight - 0.5; }
        else if (_followLog) sv.ScrollToEnd();
        ShowFollowState();
    }

    private void OnJumpToLatest(object sender, RoutedEventArgs e) => FollowLatest();

    private void OnToggleFollow(object sender, RoutedEventArgs e)
    {
        if (!_followLog)
        {
            FollowLatest();
            return;
        }
        _followLog = false;
        _followPaused = true;
        ShowFollowState();
    }

    private void FollowLatest()
    {
        _followLog = true;
        _followPaused = false;
        _logScroller?.ScrollToEnd();
        ShowFollowState();
    }

    private void ShowFollowState()
    {
        JumpToLatestButton.Visibility = _followLog ? Visibility.Collapsed : Visibility.Visible;
        FollowButton.Content = _followLog ? "" : "";
        FollowButton.Foreground = Forms.Res(_followLog ? "AccentText" : "Muted");
        FollowButton.ToolTip = _followLog ? "Auto-scroll is on. Click to pause." : "Auto-scroll is paused. Click to follow new lines.";
    }

    // ---------------- Stream status ----------------

    private void OnStatus(HostStatus status) => Dispatcher.BeginInvoke(() => ShowStatus(status));
    private void OnSettingsSaved() => OnStatus(_engine.Status);

    private static void SetDot(Metric m, Tone tone) => m.Dot!.Fill = tone == Tone.Neutral ? Forms.Res("Dim") : Forms.Colors(tone).Edge;

    private void ShowStatus(HostStatus s)
    {
        var (label, tone) = s.State switch
        {
            HostState.Starting => ("Starting", Tone.Warning),
            HostState.Waiting => ("Waiting for phone", Tone.Warning),
            HostState.Streaming => ("Streaming", Tone.Success),
            HostState.Failed => ("Problem", Tone.Danger),
            _ => ("Stopped", Tone.Neutral),
        };
        var (_, fore, edge) = Forms.Colors(tone);
        // Header: a plain dot and text, like the mockup; the colour carries the state.
        var dot = tone == Tone.Neutral ? Forms.Res("Dim") : edge;
        StatusText.Text = label;
        StatusText.Foreground = Forms.Res("TabText");
        StatusDot.Fill = dot;
        StatusPill.ToolTip = label;

        bool serving = s.State is HostState.Waiting or HostState.Streaming;
        ConnectBadgeText.Text = s.State switch
        {
            HostState.Streaming => "Streaming",
            HostState.Waiting => "Host ready",
            HostState.Starting => "Starting",
            HostState.Failed => "Problem",
            _ => "Server stopped",
        };
        var badge = serving ? Forms.Res("AccentText") : tone == Tone.Neutral ? Forms.Res("Muted") : fore;
        ConnectBadgeText.Foreground = badge;
        ConnectDot.Fill = serving ? Forms.Res("Accent") : dot;

        // Live stream card: amber while waiting, green while streaming.
        LiveText.Text = label;
        LiveText.Foreground = tone == Tone.Neutral ? Forms.Res("Muted") : fore;
        LiveDot.Fill = dot;
        // The dots breathe while the host waits for a phone or streams; a stopped host is still.
        bool alive = s.State is HostState.Waiting or HostState.Streaming or HostState.Starting;
        Motion.Breathe(StatusDot, alive);
        Motion.Radar(alive, LiveRing1, LiveRing2);
        Motion.Breathe(ConnectDot, alive);
        _tray?.SetStatus(label, s.State == HostState.Streaming);

        var addresses = s.Addresses ?? Array.Empty<PcAddress>();
        _address = serving && addresses.Count > 0 ? addresses[0].Ip : null;
        _vpnAddress = serving ? addresses.Skip(1).FirstOrDefault(a => a.IsVpn)?.Ip : null;
        // With an access password only the password opens this PC (like RustDesk), so there's no PIN to show.
        bool passwordOnly = _app.Settings.Current.AccessPasswordKey != null;
        _pin = serving && !passwordOnly ? s.Pin : null;

        AddressText.Text = _address ?? "—";
        PinText.Text = passwordOnly ? "Password" : FormatPin(_pin);
        PinLabel.Text = passwordOnly ? "SIGN IN WITH" : "PAIRING PIN";
        PinButton.ToolTip = passwordOnly ? "This PC has a password: phones sign in with it (Settings › Network)" : "Copy PIN";
        AddressButton.IsEnabled = PinButton.IsEnabled = serving;
        ConnectTitle.Text = s.State switch
        {
            HostState.Waiting or HostState.Streaming => "Your console is ready.",
            HostState.Starting => "Getting your console ready…",
            HostState.Failed => "Something needs a look.",
            _ => "The server is stopped.",
        };
        var pairing = new PairingInfo(_address, _vpnAddress, FormatPin(_pin), serving, s.State == HostState.Streaming, label,
            Network.PcAccess.Format(_app.Settings.Current.DeviceId), passwordOnly);
        _home.ShowPairing(pairing);
        _library.ShowPairing(pairing);
        _quickMenu?.ShowStatus(s);
        OtherAddressPanel.Children.Clear();
        if (serving)
            foreach (var a in addresses.Skip(1)) OtherAddressPanel.Children.Add(AddressChip(a));
        OtherAddressPanel.Visibility = OtherAddressPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        ProblemBox.Visibility = s.Problem != null ? Visibility.Visible : Visibility.Collapsed;
        ProblemText.Text = s.Problem ?? "";

        ServerButton.IsEnabled = s.State != HostState.Starting;
        ServerButton.Style = Forms.StyleOf(serving ? "DangerAction" : "Primary");
        ServerButtonText.Text = serving ? "Stop server" : "Start server";
        ServerButtonGlyph.Text = serving ? "" : "";
        EndStreamButton.IsEnabled = s.State == HostState.Streaming;
        EndStreamButton.Visibility = s.State == HostState.Streaming ? Visibility.Visible : Visibility.Collapsed;
        LiveHeadline.Text = s.State == HostState.Streaming && s.Session is { } live ? $"Streaming to {live.Control.Address}" : "No phone connected";
        ShowRemoteInput();

        _encoder.Value.Text = s.EncoderName ?? "—";

        if (s.State == HostState.Streaming && s.Session is { } session)
        {
            StreamParameters p = session.Parameters;
            _resolution.Value.Text = $"{p.Width}×{p.Height}";
            _codec.Value.Text = p.Codec switch { VideoCodec.Hevc => "HEVC", VideoCodec.Av1 => "AV1", _ => "H.264" };
            _fps.Value.Text = $"— / {p.Fps}";
            _bitrate.Value.Text = $"— / {p.BitrateMbps} Mbps";
            _phone.Value.Text = session.Control.Address.ToString();
            SetDot(_phone, Tone.Success);
            _controller.Value.Text = s.ControllerEnabled ? "Connected" : "Off (--no-pad)";
            SetDot(_controller, s.ControllerEnabled ? Tone.Success : Tone.Neutral);
            StreamSummary.Text = $"Streaming to {session.Control.Address} at {p.Width}×{p.Height}, {p.Fps} FPS.";
            _connectedAt = DateTime.Now;
            ShowUptime();
            _clock.Start();
        }
        else
        {
            _clock.Stop();
            foreach (var m in new[] { _resolution, _fps, _bitrate, _codec, _connectedFor, _connection, _dropped, _sendErrors, _profile })
            {
                m.Value.Text = "—";
                m.Value.Foreground = Forms.Res("Text");
            }
            SetDot(_connection, Tone.Neutral);
            _phone.Value.Text = "Not connected";
            SetDot(_phone, Tone.Neutral);
            _controller.Value.Text = !s.ControllerEnabled ? "Off (--no-pad)" : serving ? "Ready on connect" : "Off";
            SetDot(_controller, s.ControllerEnabled && serving ? Tone.Warning : Tone.Neutral);
            StreamSummary.Text = s.State switch
            {
                HostState.Waiting => "Open OmniDeck on your phone and pair with the PIN to start streaming.",
                HostState.Starting => "Starting the server…",
                HostState.Failed => "The server hit a problem. See the message beside this card, and the log below.",
                _ => "The server is stopped. Start it to let a phone connect.",
            };
        }
    }

    private void OnStats(StreamStats stats) => Dispatcher.BeginInvoke(() =>
    {
        if (_engine.Status.Session is not { } session) return;
        _fps.Value.Text = $"{stats.Fps:0} / {session.Parameters.Fps}";
        _bitrate.Value.Text = $"{stats.Mbps:0.0} / {session.Parameters.BitrateMbps} Mbps";
        _quickMenu?.ShowStats(stats);
    });

    private void OnHealth(StreamHealth h) => Dispatcher.BeginInvoke(() =>
    {
        if (_engine.Status.State != HostState.Streaming) return;
        var tone = h.Connection switch { ConnectionQuality.Good => Tone.Success, ConnectionQuality.Unstable => Tone.Warning, _ => Tone.Danger };
        _connection.Value.Text = h.Connection switch
        {
            ConnectionQuality.Good => "Good",
            ConnectionQuality.Unstable => $"Unstable ({h.PhoneSilenceMs:N0} ms quiet)",
            _ => "Lost",
        };
        _connection.Value.Foreground = Forms.Colors(tone).Fore;
        SetDot(_connection, tone);
        _dropped.Value.Text = h.FramesBelowTarget.ToString("N0");
        _dropped.Value.Foreground = h.FramesBelowTarget > 0 ? Forms.Res("WarningText") : Forms.Res("Text");
        _sendErrors.Value.Text = h.SendErrors.ToString("N0");
        _sendErrors.Value.Foreground = h.SendErrors > 0 ? Forms.Res("DangerText") : Forms.Res("Text");
        _profile.Value.Text = h.ProfileSource;
        _quickMenu?.ShowHealth(h);
    });

    private void ShowUptime() => _connectedFor.Value.Text = (DateTime.Now - _connectedAt).ToString(@"h\:mm\:ss");

    private void OnServerToggle(object sender, RoutedEventArgs e)
    {
        if (_engine.Status.State is HostState.Waiting or HostState.Streaming)
        {
            ServerButton.IsEnabled = false;
            Task.Run(_engine.Stop);
        }
        else
        {
            _engine.Start();
        }
    }

    private void OnEndStream(object sender, RoutedEventArgs e) => _engine.EndStream();

    // ---------------- Updates, logs and diagnostics ----------------

    private async Task CheckForUpdateAsync(bool reportResult)
    {
        try
        {
            _update = await AppUpdater.CheckAsync();
            if (_update != null)
            {
                UpdateButton.Content = $"Update to {_update.Version}";
                UpdateButton.Visibility = Visibility.Visible;

                UpdateButton.ToolTip = $"You have {BrandVersionText.Text}. Install {_update.Version} and restart.";
                AppLog.Info($"OmniDeck {_update.Version} is available.");
            }
            else if (reportResult)
            {
                AppLog.Info($"OmniDeck {AppUpdater.Current} is up to date.");
                Toast.Show("OmniDeck is up to date");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (reportResult) AppLog.Warn($"Couldn't check for updates: {ex.Message}");
        }
    }

    private void OnCheckForUpdates(object sender, RoutedEventArgs e) => _ = CheckForUpdateAsync(reportResult: true);

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_update is not { } release) return;
        if (_engine.Status.State == HostState.Streaming)
        {
            AppLog.Warn("Disconnect the phone before updating.");
            Toast.Show("Disconnect the phone before updating");
            return;
        }

        UpdateButton.IsEnabled = false;
        var progress = new Progress<int>(percent => UpdateButton.Content = $"Downloading {percent}%");
        try
        {
            string stagedExe = await AppUpdater.DownloadAndStageAsync(release, progress);
            UpdateButton.Content = "Restarting";
            AppUpdater.LaunchFinisher(stagedExe);
            Quit();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException)
        {
            AppLog.Error($"Update failed: {ex.Message}");
            UpdateButton.Content = $"Update to {release.Version}";
            UpdateButton.IsEnabled = true;
        }
    }


    private void OnCopyLogs(object sender, RoutedEventArgs e) =>
        Toast.Copy(string.Join(Environment.NewLine, ((System.Collections.IEnumerable?)_logView ?? _rows).Cast<LogRow>().Select(l => $"{l.Time} {l.Level} {l.Message}")),
            LogAll.IsChecked == true && LogSearch.Text.Trim().Length == 0 ? "Log" : "Shown log lines");

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppLog.Folder}\"") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            AppLog.Warn($"Couldn't open the log folder: {ex.Message}");
        }
    }

    private void OnExportDiagnostics(object sender, RoutedEventArgs e) => ExportDiagnostics();

    private async void ExportDiagnostics()
    {
        var dialog = new SaveFileDialog
        {
            FileName = DiagnosticsExporter.DefaultFileName(),
            Filter = "Zip archive (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dialog.ShowDialog(this) != true) return;
        string path = dialog.FileName;
        AppLog.Info("Collecting diagnostics…");
        try
        {
            var telemetry = _app.Telemetry.Latest;
            await Task.Run(() => DiagnosticsExporter.Export(path, _engine, _app.Library, telemetry));
            AppLog.Info($"Diagnostics saved to {path}");
            Toast.Show("Diagnostics saved");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            AppLog.Error($"Couldn't save diagnostics: {ex.Message}");
        }
    }

    // ---------------- Window controls and full screen ----------------

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (_fullscreen)
        {
            SetFullscreen(false);
            return;
        }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnDonate(object sender, RoutedEventArgs e) => ShowDonate();

    // ---------------- Account picture ----------------

    private string? _avatarFor;

    /// <summary>
    /// The title bar's account button: the Google profile picture with a mint ring when signed in (the first letter
    /// of the name until the picture arrives), a plain person outline when signed out.
    /// </summary>
    private async void ShowAccount()
    {
        var user = _app.Cloud.Account?.Current;
        AccountButton.Visibility = _app.Cloud.Configured ? Visibility.Visible : Visibility.Collapsed;
        AccountButton.ToolTip = user == null ? "Not signed in. Sign in with Google to save your play stats"
            : $"Signed in as {(string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : $"{user.DisplayName} ({user.Email})")}";
        bool signedIn = user != null;
        AccountGlyph.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        AccountRing.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        AccountBack.Fill = Forms.Res(signedIn ? "AccentContainer" : "CardRaised");
        string name = user?.DisplayName is { Length: > 0 } n ? n : user?.Email ?? "";
        AccountInitial.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "";
        if (user == null)
        {
            _avatarFor = null;
            AccountPhoto.Visibility = AccountInitial.Visibility = Visibility.Collapsed;
            return;
        }
        if (_avatarFor == user.Uid && AccountPhoto.Visibility == Visibility.Visible) return;
        _avatarFor = user.Uid;
        AccountInitial.Visibility = Visibility.Visible;
        AccountPhoto.Visibility = Visibility.Collapsed;
        string? file = _app.Cloud.Account is { } account ? await account.AvatarFileAsync(CancellationToken.None) : null;
        if (file == null || _avatarFor != user.Uid) return;
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // don't keep the file open
            image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = 96;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            AccountPhoto.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            AccountPhoto.Visibility = Visibility.Visible;
            AccountInitial.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException)
        {
            AppLog.Info($"The account picture couldn't be shown: {ex.Message}");
        }
    }

    private void OnAccountClick(object sender, RoutedEventArgs e)
    {
        ShowPage(NavSettings);
        _settings.ShowCategory(SettingsCategory.System);
    }

    /// <summary>The donation sheet, as a modal over the app (the page dims behind it).</summary>
    public void ShowDonate()
    {
        var sheet = new DonateSheet(CloseOverlay);
        ShowOverlay(sheet, sheet.CloseButton);
    }

    private void OnToggleFullscreen(object sender, RoutedEventArgs e)
    {
        SetFullscreen(!_fullscreen);
        BuildShortcutBar();
    }

    private bool _fullscreen;
    private Rect _windowedBounds = Rect.Empty;
    private WindowState _windowedState = WindowState.Normal;

    /// <summary>
    /// Fills the whole monitor, taskbar included, like a console launcher. The window stays an
    /// ordinary window (not exclusive mode), so Alt+Tab and the stream capture keep working.
    /// </summary>
    private void SetFullscreen(bool on, bool remember = true)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (on != _fullscreen)
        {
            if (on)
            {
                _windowedState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
                _windowedBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                var screen = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
                var toDips = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                Point topLeft = toDips.Transform(new Point(screen.Left, screen.Top));
                Point bottomRight = toDips.Transform(new Point(screen.Right, screen.Bottom));

                _fullscreen = true;
                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.NoResize;
                Left = topLeft.X;
                Top = topLeft.Y;
                Width = bottomRight.X - topLeft.X;
                Height = bottomRight.Y - topLeft.Y;
                Root.BorderThickness = new Thickness(0);
                Root.Margin = new Thickness(0);
            }
            else
            {
                _fullscreen = false;
                ResizeMode = ResizeMode.CanResize;
                Root.BorderThickness = new Thickness(1);
                if (!_windowedBounds.IsEmpty)
                {
                    Left = _windowedBounds.Left;
                    Top = _windowedBounds.Top;
                    Width = _windowedBounds.Width;
                    Height = _windowedBounds.Height;
                }
                WindowState = _windowedState;
            }
        }
        FullscreenButton.Content = _fullscreen ? "" : "";
        FullscreenButton.ToolTip = _fullscreen ? "Leave full screen (F11)" : "Full screen (F11)";
        if (remember && _app.Settings.Current.Fullscreen != on)
        {
            _app.Settings.Current.Fullscreen = on;
            _app.Settings.Save();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
