using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The controller-mode focus ring: 2.5 px of accent with a soft halo outside it. Drawn as an adorner so
/// it shows on every control however focus got there (WPF's own focus visual only follows the keyboard).
/// </summary>
public sealed class FocusHalo : Adorner
{
    private static readonly Pen Ring = Frozen(new Pen(Forms.Res("AccentHover"), 2.5));
    private static readonly Pen Glow = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x48, 0x78, 0xF0, 0xC8)), 4));

    private static FocusHalo? _current;

    private FocusHalo(UIElement target) : base(target) => IsHitTestVisible = false;

    /// <summary>Moves the ring to <paramref name="target"/>; null removes it.</summary>
    public static void Show(UIElement? target)
    {
        if (_current != null && _current.AdornedElement == target) return;
        Hide();
        if (target == null || AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
        _current = new FocusHalo(target);
        layer.Add(_current);
    }

    public static void Hide()
    {
        if (_current == null) return;
        AdornerLayer.GetAdornerLayer(_current.AdornedElement)?.Remove(_current);
        _current = null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        double radius = Math.Min(12, Math.Min(size.Width, size.Height) / 2 + 3);
        var inner = new Rect(-3, -3, size.Width + 6, size.Height + 6);
        var outer = new Rect(-6.5, -6.5, size.Width + 13, size.Height + 13);
        dc.DrawRoundedRectangle(null, Glow, outer, radius + 3, radius + 3);
        dc.DrawRoundedRectangle(null, Ring, inner, radius, radius);
    }

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }
}

/// <summary>Short, quiet navigation sounds made in code (no sound files to ship).</summary>
public static class NavSounds
{
    public enum Cue { Move, Select, Back, Edge }

    private static readonly Dictionary<Cue, SoundPlayer> Players = new();

    public static bool Enabled { get; set; }

    public static void Play(Cue cue)
    {
        if (!Enabled) return;
        try
        {
            if (!Players.TryGetValue(cue, out var player))
            {
                player = new SoundPlayer(new MemoryStream(cue switch
                {
                    Cue.Move => Tone(1320, 0, 0.018, 0.10),
                    Cue.Select => Tone(880, 1320, 0.05, 0.14),
                    Cue.Back => Tone(990, 660, 0.05, 0.12),
                    _ => Tone(220, 0, 0.04, 0.12),
                }));
                player.Load();
                Players[cue] = player;
            }
            player.Play(); // asynchronous; a new cue cuts the previous one off
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
        {
            Enabled = false; // no sound device: stay quiet rather than fail every move
        }
    }

    /// <summary>
    /// A 16-bit mono WAV: a sine at <paramref name="from"/> Hz that glides to <paramref name="to"/> Hz
    /// (0 = no glide), with a quick fade in and out so it never clicks.
    /// </summary>
    public static byte[] Tone(double from, double to, double seconds, double volume)
    {
        const int Rate = 44100;
        int samples = (int)(Rate * seconds);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + samples * 2);
        w.Write("WAVEfmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(Rate);
        w.Write(Rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(samples * 2);
        double phase = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / samples;
            double freq = to > 0 ? from + (to - from) * t : from;
            phase += 2 * Math.PI * freq / Rate;
            double envelope = Math.Min(1, Math.Min(t / 0.1, (1 - t) / 0.35));
            w.Write((short)(Math.Sin(phase) * envelope * volume * short.MaxValue));
        }
        w.Flush();
        return stream.ToArray();
    }
}

/// <summary>Xbox-style button chips for the prompt bar.</summary>
public static class PadGlyphs
{

    /// <summary>The real Xbox face-button colours: A green, B red, X blue, Y yellow. Null for any other button.</summary>
    public static Color? FaceColor(string button) => button switch
    {
        "A" => Color.FromRgb(0x5D, 0xC2, 0x1E),
        "B" => Color.FromRgb(0xE8, 0x3B, 0x3B),
        "X" => Color.FromRgb(0x2B, 0x8A, 0xF0),
        "Y" => Color.FromRgb(0xF5, 0xC2, 0x18),
        _ => null,
    };

    private static readonly Dictionary<string, Brush> FaceBrushes = new();

    public static Brush? FaceBrush(string button)
    {
        if (FaceColor(button) is not { } c) return null;
        if (!FaceBrushes.TryGetValue(button, out var brush))
        {
            brush = new SolidColorBrush(c);
            brush.Freeze();
            FaceBrushes[button] = brush;
        }
        return brush;
    }

    /// <summary>Lit from above like the real buttons: the colour, a touch lighter at the top.</summary>
    private static Brush FaceFill(Color c)
    {
        var light = Color.FromRgb((byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 40), (byte)Math.Min(255, c.B + 40));
        var brush = new LinearGradientBrush(light, c, 90);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// A round face button in its real Xbox colour (A green, B red, X blue, Y yellow), or a rounded chip for
    /// LB, RB, LT, RT, LS, RS, View and Menu.
    /// </summary>
    public static FrameworkElement Chip(string button)
    {
        if (FaceColor(button) is { } face)
            return new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center,
                Background = FaceFill(face),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = button, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = button == "Y" ? new SolidColorBrush(Color.FromRgb(0x2A, 0x1E, 0x00)) : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0),
                },
            };
        return new Border
        {
            MinWidth = 30, Height = 24, CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = button, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Forms.Res("Text"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private const string PadHints = "PadHintVisibility", MouseHints = "MouseHintVisibility";

    /// <summary>
    /// Shows <paramref name="element"/> only while a controller drives the app. Controller button hints are noise
    /// with a mouse, so they stay hidden until a controller is used (the controller map in Settings is exempt).
    /// </summary>
    public static T PadOnly<T>(T element) where T : FrameworkElement
    {
        element.SetResourceReference(UIElement.VisibilityProperty, PadHints);
        return element;
    }

    /// <summary>The opposite of <see cref="PadOnly"/>: for mouse stand-ins such as a Close button.</summary>
    public static T MouseOnly<T>(T element) where T : FrameworkElement
    {
        element.SetResourceReference(UIElement.VisibilityProperty, MouseHints);
        return element;
    }

    /// <summary>Called when the input in use changes; every <see cref="PadOnly"/> element follows.</summary>
    public static void SetPadActive(bool pad)
    {
        var res = Application.Current.Resources;
        var want = pad ? Visibility.Visible : Visibility.Collapsed;
        if (res[PadHints] is Visibility now && now == want) return;
        res[PadHints] = want;
        res[MouseHints] = pad ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A keyboard key: a small keycap with a thicker bottom edge, so it reads as a key rather than a pad button.</summary>
    public static FrameworkElement Key(string key) => new Border
    {
        MinWidth = 26, Height = 24, CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
        Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1, 1, 1, 3),
        Child = new TextBlock
        {
            Text = key, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Forms.Res("Text"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0),
        },
    };

    /// <summary>
    /// One "button + label" pair. Several buttons can share a label: "LB RB". With <paramref name="keys"/> the
    /// buttons are keyboard keys ("Ctrl G" is Ctrl+G).
    /// </summary>
    public static FrameworkElement Prompt(string button, string label, bool keys = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
        if (!keys) PadOnly(row);
        foreach (string b in button.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var chip = keys ? Key(b) : Chip(b);
            if (row.Children.Count > 0) chip.Margin = new Thickness(4, 0, 0, 0);
            row.Children.Add(chip);
        }
        row.Children.Add(new TextBlock { Text = label, Foreground = Forms.Res("TabText"), FontSize = 13, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
