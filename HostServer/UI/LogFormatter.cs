using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Highlights the useful parts of a log line: addresses and ports, encoders and codecs, and numbers
/// with units. Warnings and errors keep one colour for the whole line so they stand out.
/// Use as <c>ui:LogFormatter.Message="{Binding Message}"</c> with <c>ui:LogFormatter.Level</c> on a TextBlock.
/// </summary>
public static partial class LogFormatter
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(string), typeof(LogFormatter), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty LevelProperty = DependencyProperty.RegisterAttached(
        "Level", typeof(LogLevel), typeof(LogFormatter), new PropertyMetadata(LogLevel.Info, OnChanged));

    public static string? GetMessage(DependencyObject d) => (string?)d.GetValue(MessageProperty);
    public static void SetMessage(DependencyObject d, string? value) => d.SetValue(MessageProperty, value);
    public static LogLevel GetLevel(DependencyObject d) => (LogLevel)d.GetValue(LevelProperty);
    public static void SetLevel(DependencyObject d, LogLevel value) => d.SetValue(LevelProperty, value);

    // Order matters: the first alternative that matches at a position wins.
    [GeneratedRegex(@"(?<addr>\b\d{1,3}(?:\.\d{1,3}){3}(?::\d+)?\b)|(?<port>\b(?:UDP|TCP)?\s?port \d+\b)|(?<enc>\b(?:NVIDIA NVENC|NVENC|AMD AMF|AMF|HEVC|H\.264|AV1|ViGEmBus|PresentMon)\b)|(?<num>\b\d+(?:\.\d+)?\s?(?:x\d+|×\d+|Hz|FPS|fps|Mbps|ms|%|°C)\b|\b\d{3,4}x\d{3,4}\b)", RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();

    private static readonly Brush Plain = Frozen(0xC6, 0xCF, 0xDA);
    private static readonly Brush Address = Frozen(Theme.Accent.R, Theme.Accent.G, Theme.Accent.B); // the theme accent
    private static readonly Brush Encoder = Frozen(0x7D, 0xD3, 0xFC);
    private static readonly Brush Number = Frozen(0xF3, 0xF6, 0xF9);
    private static readonly Brush Warn = Frozen(0xFC, 0xD3, 0x4D);
    private static readonly Brush Error = Frozen(0xFF, 0x8F, 0xA6);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        block.Inlines.Clear();
        string text = GetMessage(block) ?? "";
        var level = GetLevel(block);
        if (level is LogLevel.Warning or LogLevel.Error)
        {
            block.Inlines.Add(new Run(text) { Foreground = level == LogLevel.Error ? Error : Warn });
            return;
        }

        int at = 0;
        foreach (Match m in Tokens().Matches(text))
        {
            if (m.Index > at) block.Inlines.Add(new Run(text[at..m.Index]) { Foreground = Plain });
            var brush = m.Groups["addr"].Success || m.Groups["port"].Success ? Address
                : m.Groups["enc"].Success ? Encoder
                : Number;
            block.Inlines.Add(new Run(m.Value) { Foreground = brush, FontWeight = brush == Number ? FontWeights.Normal : FontWeights.SemiBold });
            at = m.Index + m.Length;
        }
        if (at < text.Length) block.Inlines.Add(new Run(text[at..]) { Foreground = Plain });
    }
}
