using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// A small always-on-top readout in a corner of the main monitor. It is an ordinary click-through
/// window, not something drawn inside the game, so it works with borderless and windowed games and
/// shows up on the phone too. Exclusive-fullscreen games draw over it.
/// </summary>
public sealed class TelemetryOverlay : Window
{
    private readonly TextBlock _text;

    public TelemetryOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        _text = new TextBlock
        {
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 13,
            Text = "OmniDeck",
        };
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(205, 0x0B, 0x10, 0x17)),
            BorderBrush = new SolidColorBrush(Theme.A(170)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Child = _text,
        };
        SizeChanged += (_, _) => Place();
    }

    public OverlayCorner Corner { get; set; } = OverlayCorner.TopRight;

    /// <summary>Which readings to show (Settings › Display › Performance overlay).</summary>
    public OverlayItems Items { get; set; } = new();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        // Click-through, never takes focus, hidden from Alt+Tab.
        SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate);
    }

    public void Display(TelemetrySnapshot s)
    {
        _text.Text = Format(s, Items);
        // Everything switched off: hide the box, but keep the window so readings resume when something is switched back on.
        ((UIElement)Content).Visibility = _text.Text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>The overlay's text: one line each for the game, the stream, the CPU and each GPU, with only the chosen readings.</summary>
    public static string Format(TelemetrySnapshot s, OverlayItems items)
    {
        var lines = new List<string>();
        if (s.Game is { } g && (items.Fps || items.FrameTime))
            lines.Add(Line(Trim(s.GameName), items.Fps ? $"{g.Fps,4:0} FPS" : null, items.FrameTime ? $"{g.AvgFrameTimeMs,5:0.0} ms frametime" : null));
        if (s.Stream is { } st && items.Stream)
            lines.Add(Line("Stream", $"{st.ActualFps,4:0} FPS", items.FrameTime ? $"{1000 / Math.Max(1, st.ActualFps),5:0.0} ms" : null, $"{st.Mbps,5:0.0} Mbps", st.Connection.ToString()));
        var hw = s.Hardware;
        if (items.CpuUsage || items.CpuTemperature || items.CpuPower)
            lines.Add(Line("CPU", items.CpuUsage ? Pct(hw.CpuUsagePercent) : null, items.CpuTemperature ? Temp(hw.CpuTemperatureC) : null, items.CpuPower ? Watts(hw.CpuPowerW) : null));
        if (items.GpuUsage || items.GpuTemperature || items.GpuPower)
            foreach (var gpu in hw.Gpus.Take(2))
                lines.Add(Line("GPU", items.GpuUsage ? Pct(gpu.UsagePercent) : null, items.GpuTemperature ? Temp(gpu.TemperatureC) : null, items.GpuPower ? Watts(gpu.PowerW) : null, gpu.Vendor));
        return string.Join("\n", lines.Where(l => l.Length > 0));
    }

    private static string Line(string label, params string?[] parts) => string.Join("  ", parts.Where(p => !string.IsNullOrEmpty(p)).Prepend(label.PadRight(6)));
    private static string Trim(string? name) => name is { Length: > 18 } n ? n[..17] + "…" : name ?? "Game";
    private static string Pct(double? v) => v is double d ? $"{d,3:0}%" : "  —%";
    private static string Temp(double? c) => c is double d ? $"{d,3:0}°C" : "  —°C";
    private static string Watts(double? w) => w is double d ? $"{d,4:0} W" : "   — W";

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        const double margin = 12;
        Left = Corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? area.Left + margin : area.Right - ActualWidth - margin;
        Top = Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? area.Top + margin : area.Bottom - ActualHeight - margin;
    }

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20, WsExLayered = 0x80000, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
