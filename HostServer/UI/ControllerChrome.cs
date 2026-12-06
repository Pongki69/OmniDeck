using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using RemoteGameStreamer.Host.Input;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The controller-mode focus ring: 2.5 px of accent with a soft halo outside it. Drawn as an adorner so
/// it shows on every control however focus got there (WPF's own focus visual only follows the keyboard).
/// </summary>
public sealed class FocusHalo : Adorner
{
    private static readonly Pen Ring = Frozen(new Pen(Forms.Res("AccentHover"), 2.5));
    private static readonly Pen Glow = Frozen(new Pen(new SolidColorBrush(Theme.A(0x48)), 4));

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

/// <summary>
/// Console-dashboard menu sounds, synthesised in code (no sound files to ship): a short rounded tick to move,
/// a fuller click with a soft rising pair of notes to select, the same falling to go back, a low dull tok at an
/// edge, a swish between pages and a warm swell when a game starts. Quick decays and no ringing, so they sit
/// under game audio instead of beeping over it.
/// </summary>
public static class NavSounds
{
    public enum Cue { Move, Select, Back, Edge, Page, Launch, Intro, Hover, Tick, Adjust }

    /// <summary>Which way a move went. Each way has its own pitch, so you can hear where you're going.</summary>
    public enum Way { None, Up, Down, Left, Right }

    /// <summary>Pitch for each way: up lifts, down drops, sideways sit just either side of level.</summary>
    public static double PitchFor(Way way) => way switch { Way.Up => 1.12, Way.Down => 0.89, Way.Left => 0.95, Way.Right => 1.05, _ => 1.0 };

    // Sounds heard over and over cycle through a few slightly different takes, so a run of them sounds alive, not looped.
    private static readonly double[] Takes = { 1.0, 1.025, 0.975 };
    private static int _take;
    private static bool Repeats(Cue cue) => cue is Cue.Move or Cue.Hover or Cue.Tick or Cue.Adjust;

    /// <summary>Stops whatever cue is playing (the intro, when it's skipped).</summary>
    public static void Stop()
    {
        foreach (var p in Players.Values)
        {
            try { p.Stop(); } catch (InvalidOperationException) { }
        }
    }

    private const int Rate = 44100;
    private static readonly Dictionary<(Cue, Way, int), SoundPlayer> Players = new();
    private static double _volume = 0.7;

    public static bool Enabled { get; set; }

    /// <summary>0–1. Changing it rebuilds the sounds at the new level.</summary>
    public static double Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(double.IsFinite(value) ? value : 0.7, 0, 1);
            if (Math.Abs(value - _volume) < 0.001) return;
            _volume = value;
            foreach (var p in Players.Values) p.Dispose();
            Players.Clear();
        }
    }

    public static void Play(Cue cue, Way way = Way.None)
    {
        if (!Enabled || _volume <= 0) return;
        try
        {
            int take = Repeats(cue) ? _take = (_take + 1) % Takes.Length : 0;
            var key = (cue, way, take);
            if (!Players.TryGetValue(key, out var player))
            {
                player = new SoundPlayer(new MemoryStream(Render(cue, _volume, PitchFor(way) * Takes[take])));
                player.Load();
                Players[key] = player;
            }
            player.Play(); // asynchronous; a new cue cuts the previous one off, like a console menu
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
        {
            Enabled = false; // no sound device: stay quiet rather than fail every move
        }
    }

    /// <summary>The cue as a 16-bit mono WAV, its loudest sample at the cue's level × <paramref name="volume"/>.</summary>
    public static byte[] Render(Cue cue, double volume, double pitch = 1)
    {
        pitch = Math.Clamp(pitch, 0.5, 2);
        // Dashboard-style: rounded "tok" clicks (a pitch that drops fast, a soft body, almost no ring) instead of
        // chimes. Pitches sit in one key (D major) so every cue fits with the others.
        const double C5 = 523.25, E5 = 659.25, G5 = 784, C6 = 1046.5, E6 = 1318.5, D5 = 587.33, A5 = 880;
        double[] buffer;
        double level;
        switch (cue)
        {
            case Cue.Move: // a soft, low, rounded tap: heard on every move, so it stays out of the way
                buffer = new double[(int)(Rate * 0.06)];
                Tok(buffer, 0, 1150 * pitch, 680 * pitch, 1.0, 0.012);
                level = 0.075;
                break;
            case Cue.Hover: // the pointer passing over things: quieter still
                buffer = new double[(int)(Rate * 0.05)];
                Tok(buffer, 0, 1000 * pitch, 620 * pitch, 1.0, 0.009);
                level = 0.045;
                break;
            case Cue.Tick: // one detent of a turning wheel: short, dry and light, so a fast spin purrs instead of rattling
                buffer = new double[(int)(Rate * 0.03)];
                Tok(buffer, 0, 2200 * pitch, 1300 * pitch, 1.0, 0.0035);
                Tick(buffer, 0, 0.18, 3000);
                level = 0.06;
                break;
            case Cue.Adjust: // a value stepping (slider, choice, filter): a soft double notch, like a dial clicking round
                buffer = new double[(int)(Rate * 0.07)];
                Tok(buffer, 0, 1500 * pitch, 900 * pitch, 1.0, 0.004);
                Tok(buffer, 0.022, 1250 * pitch, 760 * pitch, 0.55, 0.005);
                level = 0.07;
                break;
            case Cue.Select:
                buffer = new double[(int)(Rate * 0.2)];
                Tok(buffer, 0, 1500, 760, 1.0, 0.022);
                Tok(buffer, 0.004, 3000, 1500, 0.25, 0.01); // a little snap on top
                Bell(buffer, 0.01, D5, 0.3, 0.05, brightness: 0.15);
                Bell(buffer, 0.03, A5, 0.35, 0.06, brightness: 0.15);
                level = 0.15;
                break;
            case Cue.Back:
                buffer = new double[(int)(Rate * 0.18)];
                Tok(buffer, 0, 1100, 520, 1.0, 0.022);
                Bell(buffer, 0.012, A5, 0.25, 0.04, brightness: 0.1);
                Bell(buffer, 0.035, D5, 0.3, 0.05, brightness: 0.1);
                level = 0.12;
                break;
            case Cue.Edge:
                buffer = new double[(int)(Rate * 0.1)];
                Tok(buffer, 0, 420 * pitch, 190 * pitch, 1.0, 0.03);
                level = 0.13;
                break;
            case Cue.Page:
                buffer = new double[(int)(Rate * 0.15)];
                Swish(buffer, 0, 0.1, 1.0);
                Tok(buffer, 0.085, 1300, 800, 0.8, 0.012);
                level = 0.09;
                break;
            case Cue.Intro:
                buffer = Intro();
                level = 0.26;
                break;
            default: // Launch: a soft tok, then a warm rising swell
                buffer = new double[(int)(Rate * 1.1)];
                Tok(buffer, 0, 1500, 760, 0.8, 0.022);
                double[] notes = { C5, E5, G5, C6, E6 };
                for (int i = 0; i < notes.Length; i++) Bell(buffer, 0.03 + i * 0.07, notes[i], 0.4 + i * 0.08, 0.16 + i * 0.05, brightness: 0.15);
                Bell(buffer, 0.03, C5 / 2, 0.35, 0.5, brightness: 0.05); // a low bed under the swell
                level = 0.22;
                break;
        }
        return Wav(buffer, level * Math.Clamp(volume, 0, 1));
    }

    /// <summary>
    /// The logo intro's soundtrack, timed to <see cref="SplashIntro"/> (seconds): a low pad under everything;
    /// ticks as each outline starts drawing (0.2–0.75); a swish with the guide arrows (0.8) and the fill (1.2);
    /// the play triangle's click and chime (1.9); a sparkle while the arrows orbit (2.05–2.5); the wordmark's
    /// streak (2.5); and a warm chord as the lockup lands (3.0), ringing out before the fade (4.7).
    /// </summary>
    private static double[] Intro()
    {
        const double D3 = 146.83, A3 = 220, D5 = 587.33, Fs5 = 739.99, A5 = 880, D6 = 1174.66, E6 = 1318.5, Fs6 = 1479.98, A6 = 1760;
        var b = new double[(int)(Rate * 5.0)];
        Pad(b, 0, 4.9, D3, 0.5, attack: 1.4, release: 1.6);
        Pad(b, 0.4, 4.4, A3, 0.32, attack: 1.4, release: 1.6);
        double[] drawStarts = { 0.2, 0.35, 0.6, 0.75 };
        for (int i = 0; i < drawStarts.Length; i++) Tok(b, drawStarts[i], 900 + i * 180, 500 + i * 90, 0.32, 0.018);
        Swish(b, 0.8, 0.3, 0.35);
        Swish(b, 1.15, 0.45, 0.45);
        Tok(b, 1.2, 380, 190, 0.45, 0.04);
        Tok(b, 1.9, 1500, 760, 0.9, 0.022);
        Bell(b, 1.92, A5, 0.45, 0.25, brightness: 0.2);
        Bell(b, 1.98, D6, 0.4, 0.3, brightness: 0.2);
        double[] sparkle = { E6, A6, Fs6, D6 * 2 };
        for (int i = 0; i < sparkle.Length; i++) Bell(b, 2.05 + i * 0.15, sparkle[i], 0.16, 0.12, brightness: 0.1);
        Swish(b, 2.48, 0.4, 0.9);
        foreach (var (f, delay) in new[] { (D5, 0.0), (Fs5, 0.04), (A5, 0.08), (D6, 0.12) })
            Bell(b, 3.0 + delay, f, 0.42, 1.1, brightness: 0.12);
        Bell(b, 3.0, D3 * 2, 0.5, 1.4, brightness: 0.05);
        Bell(b, 3.35, A6, 0.12, 0.3, brightness: 0.1); // a glint as the tagline appears
        int fade = (int)(Rate * 0.5); // ring out to silence with the picture's fade, never a click at the end
        for (int i = 0; i < fade; i++) b[b.Length - fade + i] *= 1 - (double)i / fade;
        return b;
    }

    /// <summary>A soft sustained tone with slow attack and release and a little shimmer, for the intro's bed.</summary>
    private static void Pad(double[] b, double start, double seconds, double freq, double gain, double attack, double release)
    {
        int s0 = (int)(start * Rate), n = Math.Min(b.Length - s0, (int)(seconds * Rate));
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / Rate;
            double env = Math.Min(1, t / attack) * Math.Min(1, (seconds - t) / release);
            double w = 2 * Math.PI * freq * t;
            b[s0 + i] += gain * env * (Math.Sin(w) + 0.3 * Math.Sin(2.003 * w) + 0.12 * Math.Sin(3 * w + Math.Sin(2 * Math.PI * 0.4 * t)));
        }
    }

    /// <summary>A soft bell: a sine and two faint overtones, 3 ms rise, exponential fade over <paramref name="decay"/> s.</summary>
    private static void Bell(double[] b, double start, double freq, double gain, double decay, double brightness = 0.35)
    {
        int s0 = (int)(start * Rate);
        for (int i = s0; i < b.Length; i++)
        {
            double t = (double)(i - s0) / Rate;
            double env = Math.Min(1, t / 0.003) * Math.Exp(-t / decay);
            if (env < 0.0005 && t > 0.003) break;
            double w = 2 * Math.PI * freq * t;
            b[i] += gain * env * (Math.Sin(w) + brightness * Math.Sin(2 * w) * Math.Exp(-t / (decay * 0.5)) + brightness * 0.3 * Math.Sin(3.01 * w) * Math.Exp(-t / (decay * 0.3)));
        }
    }

    /// <summary>A tiny click: a few ms of noise through a high-pass, like a physical button.</summary>
    private static void Tick(double[] b, double start, double gain, double cutoff)
    {
        var rng = new Random(7); // same click every time
        int s0 = (int)(start * Rate), n = Math.Min(b.Length - s0, (int)(Rate * 0.006));
        double a = Math.Exp(-2 * Math.PI * cutoff / Rate), lastIn = 0, lastOut = 0;
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 2 - 1;
            lastOut = a * (lastOut + x - lastIn); // one-pole high-pass
            lastIn = x;
            b[s0 + i] += gain * lastOut * Math.Exp(-i / (Rate * 0.0012));
        }
    }

    /// <summary>
    /// A rounded "tok": a sine whose pitch falls quickly from <paramref name="from"/> to <paramref name="to"/>, with a
    /// 1 ms rise and an exponential fade, plus a touch of its octave for body. Reads as a soft physical click.
    /// </summary>
    private static void Tok(double[] b, double start, double from, double to, double gain, double decay)
    {
        int s0 = (int)(start * Rate);
        double phase = 0;
        for (int i = s0; i < b.Length; i++)
        {
            double t = (double)(i - s0) / Rate;
            double env = Math.Min(1, t / 0.001) * Math.Exp(-t / decay);
            if (env < 0.0005 && t > 0.001) break;
            phase += 2 * Math.PI * (to + (from - to) * Math.Exp(-t / 0.006)) / Rate;
            b[i] += gain * env * (Math.Sin(phase) + 0.18 * Math.Sin(2 * phase) * Math.Exp(-t / (decay * 0.4)));
        }
    }

    /// <summary>Air sweeping upward: noise through a band-pass whose centre rises, faded in and out.</summary>
    private static void Swish(double[] b, double start, double seconds, double gain)
    {
        var rng = new Random(11);
        int s0 = (int)(start * Rate), n = Math.Min(b.Length - s0, (int)(Rate * seconds));
        double low = 0, band = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / n;
            double f = 2 * Math.Sin(Math.PI * (900 + 4200 * t * t) / Rate); // state-variable filter
            double x = rng.NextDouble() * 2 - 1;
            low += f * band;
            double high = x - low - 0.6 * band;
            band += f * high;
            b[s0 + i] += gain * band * Math.Sin(Math.PI * t);
        }
    }

    /// <summary>Peak-normalises to <paramref name="peak"/> (0–1 of full scale) and wraps it as a 16-bit mono WAV.</summary>
    private static byte[] Wav(double[] samples, double peak)
    {
        double max = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
        double scale = max > 0 ? peak / max : 0;
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        WriteHeader(w, samples.Length);
        foreach (double s in samples) w.Write((short)Math.Clamp(s * scale * short.MaxValue, short.MinValue, short.MaxValue));
        w.Flush();
        return stream.ToArray();
    }

    private static void WriteHeader(BinaryWriter w, int samples)
    {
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
    }

    /// <summary>
    /// A 16-bit mono WAV: a sine at <paramref name="from"/> Hz that glides to <paramref name="to"/> Hz
    /// (0 = no glide), with a quick fade in and out so it never clicks.
    /// </summary>
    public static byte[] Tone(double from, double to, double seconds, double volume)
    {
        int samples = (int)(Rate * seconds);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        WriteHeader(w, samples);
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
    /// <summary>Prompt tokens for the confirm and back buttons, which follow <see cref="ConfirmButtons"/> while shown.</summary>
    public const string OkToken = "@ok", BackToken = "@back";

    /// <summary>
    /// The confirm (or back) button's chip, kept up to date if the setting changes while it's on screen.
    /// For prompts built once; prompts rebuilt each time can use <see cref="ConfirmButtons.AcceptGlyph"/>.
    /// </summary>
    public static FrameworkElement LiveChip(bool accept, Func<string, FrameworkElement>? make = null)
    {
        make ??= Chip;
        var host = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        void Show() => host.Content = make(accept ? ConfirmButtons.AcceptGlyph : ConfirmButtons.CancelGlyph);
        void OnChanged() => host.Dispatcher.BeginInvoke(Show);
        Show();
        host.Loaded += (_, _) => { Show(); ConfirmButtons.Changed += OnChanged; };
        host.Unloaded += (_, _) => ConfirmButtons.Changed -= OnChanged;
        return host;
    }

    public static FrameworkElement Prompt(string button, string label, bool keys = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
        if (!keys) PadOnly(row);
        foreach (string b in button.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var chip = keys ? Key(b) : b is OkToken or BackToken ? LiveChip(b == OkToken) : Chip(b);
            if (row.Children.Count > 0) chip.Margin = new Thickness(4, 0, 0, 0);
            row.Children.Add(chip);
        }
        row.Children.Add(new TextBlock { Text = label, Foreground = Forms.Res("TabText"), FontSize = 13, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
