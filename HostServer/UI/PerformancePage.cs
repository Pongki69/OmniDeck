using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;

namespace RemoteGameStreamer.Host.UI;

/// <summary>Live game, stream and hardware readings. Measures only while it's on screen.</summary>
public sealed class PerformancePage : UserControl
{
    /// <summary>One tile: caption, big value, detail line and an optional sparkline.</summary>
    private sealed class Kpi
    {
        public required Border Root { get; init; }
        public required TextBlock Value { get; init; }
        public required TextBlock Detail { get; init; }
        public Sparkline? Spark { get; init; }
    }

    private static readonly string ToolsFolder = System.IO.Path.Combine(AppPaths.Root, "tools");

    private readonly AppServices _app;
    private readonly AdaptiveTilePanel _hardware = new() { MinItemWidth = 150, Spacing = 16, MaxColumns = 5 };
    private readonly AdaptiveTilePanel _health = new() { MinItemWidth = 170, Spacing = 12, Margin = new Thickness(0, 18, 0, 0) };
    private readonly UniformGrid _summary = new() { Columns = 3, Margin = new Thickness(0, 18, 0, 0) };
    private readonly Dictionary<string, Kpi> _tiles = new();
    private readonly Dictionary<string, Kpi> _healthTiles = new();
    private readonly Dictionary<string, TextBlock> _summaryValues = new();
    private readonly TextBlock _gameStatus = new() { Style = Forms.StyleOf("Hint"), FontSize = 13, Margin = new Thickness(2, 14, 0, 0) };
    private readonly Ellipse _liveDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _liveText = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _lower = new() { Margin = new Thickness(0, 22, 0, 0) };
    private readonly Border _healthCard, _signalCard;
    private readonly Border _presentMonTip;
    private readonly FrameworkElement _healthEmpty;
    private IDisposable? _watch;
    private bool _wasStreaming;
    private bool _compact;

    public PerformancePage(AppServices app)
    {
        _app = app;

        // "Every frame, accounted for."
        var headline = new DockPanel { Margin = new Thickness(0, 6, 0, 24) };
        var note = new TextBlock { Text = "Measured on this PC · Every second", Foreground = Forms.Res("Muted"), FontSize = 14, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 0, 5) };
        DockPanel.SetDock(note, Dock.Right);
        headline.Children.Add(note);
        headline.Children.Add(new TextBlock { Text = "Every frame, accounted for.", Foreground = Forms.Res("Text"), FontSize = 30, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });

        Tile(_tiles, _hardware, "Game FPS", max: null);
        Tile(_tiles, _hardware, "Frame time", max: null);
        Tile(_tiles, _hardware, "Stream FPS", max: null);
        Tile(_tiles, _hardware, "CPU", max: 100);
        Tile(_tiles, _hardware, "GPU", max: 100);

        _presentMonTip = Forms.Callout("",
            "Game FPS and frame time need PresentMon, which the installer includes but this copy couldn't find. Reinstall OmniDeck, or on github.com/GameTechDev/PresentMon/releases, download the program file " +
            "(PresentMon-<version>-x64.exe, under Assets), not the \"Source code\" zip, and put it in " + ToolsFolder + ". OmniDeck picks it up straight away.",
            Tone.Warning,
            Forms.Button("Open tools folder", OpenToolsFolder, glyph: ""),
            Forms.Button("Copy path", () => Toast.Copy(ToolsFolder, "Folder path"), glyph: ""),
            Forms.Button("Hide", HideTip, style: "Ghost"));
        _presentMonTip.Margin = new Thickness(0, 16, 0, 0);
        _presentMonTip.Visibility = Visibility.Collapsed;

        // Stream health: the three numbers that matter most, and the full set while a phone is connected.
        foreach (var caption in new[] { "CONNECTION", "MISSED FRAMES", "SEND ERRORS" })
        {
            var value = new TextBlock { Text = "—", Foreground = Forms.Res("Text"), FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
            var cell = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            cell.Children.Add(new TextBlock { Text = caption, Style = Forms.StyleOf("Caption") });
            cell.Children.Add(value);
            _summary.Children.Add(cell);
            _summaryValues[caption] = value;
        }
        foreach (var key in new[] { "Phone last heard", "Frame rate", "Bitrate", "Video", "Settings in use" })
            Tile(_healthTiles, _health, key, max: null, spark: key is "Frame rate" or "Bitrate", small: true);
        _healthEmpty = EmptyState("Ready when you are.", "Connect a phone to see connection quality and frame delivery.");
        _health.Visibility = Visibility.Collapsed;

        var healthHead = new DockPanel();
        var live = Forms.Horizontal(_liveDot, _liveText);
        DockPanel.SetDock(live, Dock.Right);
        healthHead.Children.Add(live);
        healthHead.Children.Add(new TextBlock { Text = "Stream health", Foreground = Forms.Res("Text"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        var healthBody = new StackPanel();
        healthBody.Children.Add(healthHead);
        healthBody.Children.Add(_healthEmpty);
        healthBody.Children.Add(_health);
        healthBody.Children.Add(new Border { Height = 1, Background = Forms.Res("Rim"), Margin = new Thickness(0, 18, 0, 0) });
        healthBody.Children.Add(_summary);
        _healthCard = new Border { Style = Forms.StyleOf("CardBorder"), Padding = new Thickness(26, 22, 26, 24), Child = healthBody };

        // Teal card: how the numbers are measured.
        var signal = new StackPanel();
        signal.Children.Add(new TextBlock { Text = "Built for a clean signal", Foreground = Forms.Res("Text"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        foreach (var (title, text) in new[]
        {
            ("Hardware counters", "CPU and GPU load and temperatures come from the counters Windows itself exposes. No extra driver is installed."),
            ("Privacy by design", "OmniDeck never reads game memory. Game FPS comes from PresentMon's frame events, the same ones Windows tools use."),
            ("Unavailable sensors", "A sensor Windows doesn't expose shows a dash, never a guess."),
        })
        {
            signal.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Forms.Res("AccentText"), FontSize = 11.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 18, 0, 0) });
            signal.Children.Add(new TextBlock { Text = text, Foreground = Forms.Res("TabText"), FontSize = 13.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0) });
        }
        _signalCard = new Border
        {
            Background = Forms.Res("AccentContainer"), BorderBrush = new SolidColorBrush(Theme.A(0x33)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(26, 22, 26, 24), Child = signal,
        };

        _lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) });
        _lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        _lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        _lower.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _lower.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(_signalCard, 2);
        _lower.Children.Add(_healthCard);
        _lower.Children.Add(_signalCard);

        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 24) };
        stack.Children.Add(headline);
        stack.Children.Add(_hardware);
        stack.Children.Add(_gameStatus);
        stack.Children.Add(_presentMonTip);
        stack.Children.Add(_lower);
        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        ShowLive(false);

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _watch ??= _app.Telemetry.Watch();
                if (_app.Telemetry.Latest is { } latest) Show(latest, record: false);
            }
            else
            {
                _watch?.Dispose();
                _watch = null;
            }
        };
        _app.Telemetry.Updated += s => Dispatcher.BeginInvoke(() => { if (IsVisible) Show(s, record: true); });
    }

    /// <summary>Narrow windows put the teal card under Stream health.</summary>
    public void SetCompact(bool compact)
    {
        if (compact == _compact) return;
        _compact = compact;
        _lower.ColumnDefinitions[0].Width = new GridLength(compact ? 1 : 7, GridUnitType.Star);
        _lower.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 22);
        _lower.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(4, GridUnitType.Star);
        Grid.SetColumn(_signalCard, compact ? 0 : 2);
        Grid.SetRow(_signalCard, compact ? 1 : 0);
        _signalCard.Margin = compact ? new Thickness(0, 22, 0, 0) : new Thickness(0);
    }

    private static FrameworkElement EmptyState(string title, string body)
    {
        var p = new StackPanel { Margin = new Thickness(0, 34, 0, 26), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 460 };
        p.Children.Add(new TextBlock { Text = title, Foreground = Forms.Res("Text"), FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = body, Foreground = Forms.Res("Muted"), FontSize = 14, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
        return p;
    }

    private void ShowLive(bool streaming)
    {
        _liveDot.Fill = Forms.Res(streaming ? "Accent" : "Dim");
        _liveText.Text = streaming ? "Live" : "Offline";
        _liveText.Foreground = Forms.Res(streaming ? "AccentText" : "Muted");
    }

    /// <summary>
    /// A tile: caption, big mint value, one detail line, and the sparkline docked to the bottom, so every
    /// tile in a row (they share the row's height) puts its graph on the same baseline.
    /// </summary>
    private static Kpi Tile(Dictionary<string, Kpi> into, Panel panel, string title, double? max, bool spark = true, bool small = false)
    {
        if (into.TryGetValue(title, out var t)) return t;
        var value = new TextBlock
        {
            Text = "—", Foreground = Forms.Res(small ? "Text" : "AccentText"), FontSize = small ? 18 : 34, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, small ? 6 : 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var detail = new TextBlock { Foreground = Forms.Res("Muted"), FontSize = small ? 12 : 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Style = Forms.StyleOf("Caption") });
        top.Children.Add(value);
        top.Children.Add(detail);
        var body = new DockPanel { LastChildFill = true };
        Sparkline? line = null;
        if (spark)
        {
            line = new Sparkline { Stroke = Forms.Res("Accent"), Max = max, Height = small ? 26 : 36, Margin = new Thickness(0, 14, 0, 0) };
            DockPanel.SetDock(line, Dock.Bottom);
            body.Children.Add(line);
        }
        body.Children.Add(top);
        var root = new Border { Style = Forms.StyleOf("TileBorder"), Background = Forms.Res(small ? "CardRaised" : "Card"), Padding = small ? new Thickness(16, 12, 16, 14) : new Thickness(20, 18, 20, 18), Child = body };
        root.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = detail });
        panel.Children.Add(root);
        var kpi = new Kpi { Root = root, Value = value, Detail = detail, Spark = line };
        into[title] = kpi;
        return kpi;
    }

    private static void Set(Kpi tile, string value, string detail, double? reading, bool record, Brush? color = null, string normal = "AccentText")
    {
        tile.Value.Text = value;
        tile.Detail.Text = detail;
        tile.Value.Foreground = color ?? Forms.Res(normal);
        if (record) tile.Spark?.Push(reading);
    }

    private static Brush? TempColor(double? c) => c switch { >= 85 => Forms.Res("DangerText"), >= 75 => Forms.Res("WarningText"), _ => null };

    private void Show(TelemetrySnapshot s, bool record)
    {
        if (s.Game is { } g)
        {
            Set(_tiles["Game FPS"], $"{g.Fps:0}", s.GameName ?? "", g.Fps, record);
            Set(_tiles["Frame time"], $"{g.AvgFrameTimeMs:0.0} ms", $"worst {g.WorstFrameTimeMs:0.0} ms", g.AvgFrameTimeMs, record);
        }
        else
        {
            Set(_tiles["Game FPS"], "—", s.GameName ?? "No game running", null, record);
            Set(_tiles["Frame time"], "—", PresentMonReader.Locate() == null ? "Needs PresentMon" : "Waiting for frames", null, record);
        }

        if (s.Stream is { } st)
            Set(_tiles["Stream FPS"], $"{st.ActualFps:0}", $"{1000 / Math.Max(1, st.ActualFps):0.0} ms · target {st.TargetFps}", st.ActualFps, record);
        else Set(_tiles["Stream FPS"], "—", "Not streaming", null, record);

        var hw = s.Hardware;
        Set(_tiles["CPU"], hw.CpuUsagePercent is double cpu ? $"{cpu:0}%" : "—",
            (hw.CpuPowerW is double cw ? $"{cw:0} W · " : "") + (hw.CpuTemperatureC is double ct ? $"{ct:0} °C · Motherboard sensor" : "Temperature not available"), hw.CpuUsagePercent, record, TempColor(hw.CpuTemperatureC));
        if (hw.Gpus.Count == 0) Set(_tiles["GPU"], "—", "No GPU readings", null, record);
        for (int i = 0; i < hw.Gpus.Count; i++)
        {
            var gpu = hw.Gpus[i];
            var tile = i == 0 ? _tiles["GPU"] : Tile(_tiles, _hardware, $"GPU {i + 1}", max: 100);
            Set(tile, gpu.UsagePercent is double u ? $"{u:0}%" : "—",
                (gpu.PowerW is double gw ? $"{gw:0} W · " : "") + (gpu.TemperatureC is double t ? $"{t:0} °C · " : "No temperature · ") + gpu.Name, gpu.UsagePercent, record, TempColor(gpu.TemperatureC));
        }

        bool haveTool = PresentMonReader.Locate() != null;
        _presentMonTip.Visibility = !haveTool && !_app.Settings.Current.HidePresentMonTip ? Visibility.Visible : Visibility.Collapsed;
        _gameStatus.Text = s.GameFpsStatus + (haveTool || !_app.Settings.Current.HidePresentMonTip ? "" : $". Game FPS needs PresentMon.exe in {ToolsFolder}.");

        ShowHealth(s.Stream, record);
    }

    private void ShowHealth(StreamHealth? h, bool record)
    {
        bool streaming = h != null;
        _healthEmpty.Visibility = streaming ? Visibility.Collapsed : Visibility.Visible;
        _health.Visibility = streaming ? Visibility.Visible : Visibility.Collapsed;
        ShowLive(streaming);
        if (streaming != _wasStreaming)
        {
            foreach (var t in _healthTiles.Values) t.Spark?.Clear();
            _wasStreaming = streaming;
        }
        if (h == null)
        {
            foreach (var v in _summaryValues.Values)
            {
                v.Text = "—";
                v.Foreground = Forms.Res("Text");
            }
            return;
        }

        var (label, tone) = h.Connection switch
        {
            ConnectionQuality.Good => ("Good", Tone.Success),
            ConnectionQuality.Unstable => ("Unstable", Tone.Warning),
            _ => ("Lost", Tone.Danger),
        };
        _summaryValues["CONNECTION"].Text = label;
        _summaryValues["CONNECTION"].Foreground = h.Connection == ConnectionQuality.Good ? Forms.Res("AccentText") : Forms.Colors(tone).Fore;
        _summaryValues["MISSED FRAMES"].Text = h.FramesBelowTarget.ToString("N0");
        _summaryValues["MISSED FRAMES"].Foreground = Forms.Res(h.FramesBelowTarget > 0 ? "WarningText" : "Text");
        _summaryValues["SEND ERRORS"].Text = h.SendErrors.ToString("N0");
        _summaryValues["SEND ERRORS"].Foreground = Forms.Res(h.SendErrors > 0 ? "DangerText" : "Text");

        Set(_healthTiles["Phone last heard"], h.PhoneSilenceMs is long ms ? $"{ms:N0} ms ago" : "—", "Time since the last packet from the phone", null, record,
            h.PhoneSilenceMs is >= 1000 ? Forms.Res("WarningText") : null, normal: "Text");
        Set(_healthTiles["Frame rate"], $"{h.ActualFps:0} / {h.TargetFps}", "Frames sent per second, of the target", h.ActualFps, record,
            h.ActualFps < h.TargetFps * 0.8 ? Forms.Res("WarningText") : null, normal: "Text");
        Set(_healthTiles["Bitrate"], $"{h.Mbps:0.0} Mbps", "Video sent to the phone", h.Mbps, record, normal: "Text");
        Set(_healthTiles["Video"], h.Codec, h.Encoder, null, record, normal: "Text");
        Set(_healthTiles["Settings in use"], h.ProfileSource, _app.Engine.Automation.Status, null, record, normal: "Text");
    }

    private void OpenToolsFolder()
    {
        try
        {
            Directory.CreateDirectory(ToolsFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ToolsFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn($"Couldn't open {ToolsFolder}: {ex.Message}");
            Toast.Show("Couldn't open the tools folder");
        }
    }

    private void HideTip()
    {
        _app.Settings.Current.HidePresentMonTip = true;
        _app.Settings.Save();
        _presentMonTip.Visibility = Visibility.Collapsed;
    }
}
