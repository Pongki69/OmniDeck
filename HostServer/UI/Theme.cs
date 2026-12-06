using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Sets the accent colour across the whole app. It runs once at start-up, before any window loads: every
/// accent resource in App.xaml (the solid ones and the see-through "AccentB…"/"AccentC…" variants) is
/// replaced with the chosen colour, so styles, pages and code that read <see cref="Accent"/> all agree.
/// A change in Settings takes effect on the next start (Settings offers to restart).
/// </summary>
public static class Theme
{
    public static IReadOnlyList<(string Label, ThemeColor Value)> Choices { get; } = new[]
    {
        ("Mint", ThemeColor.Mint), ("Sky", ThemeColor.Sky), ("Violet", ThemeColor.Violet), ("Rose", ThemeColor.Rose),
        ("Coral", ThemeColor.Coral), ("Gold", ThemeColor.Gold), ("Lime", ThemeColor.Lime),
    };

    /// <summary>The accent in use (fully opaque).</summary>
    public static Color Accent { get; private set; } = Base(ThemeColor.Mint);

    /// <summary>The theme the app started with; Settings compares against it to offer a restart.</summary>
    public static ThemeColor Current { get; private set; } = ThemeColor.Mint;

    public static Color Base(ThemeColor theme) => theme switch
    {
        ThemeColor.Sky => Color.FromRgb(0x6C, 0xC4, 0xFF),
        ThemeColor.Violet => Color.FromRgb(0xB4, 0x9C, 0xFF),
        ThemeColor.Rose => Color.FromRgb(0xFF, 0x7E, 0xB6),
        ThemeColor.Coral => Color.FromRgb(0xFF, 0x9A, 0x6E),
        ThemeColor.Gold => Color.FromRgb(0xF5, 0xCC, 0x5C),
        ThemeColor.Lime => Color.FromRgb(0xA8, 0xEB, 0x5E),
        _ => Color.FromRgb(0x78, 0xF0, 0xC8),
    };

    /// <summary>The accent at <paramref name="alpha"/> (0–255).</summary>
    public static Color A(byte alpha) => Color.FromArgb(alpha, Accent.R, Accent.G, Accent.B);

    /// <summary>A new brush of the accent at <paramref name="alpha"/>.</summary>
    public static SolidColorBrush Brush(byte alpha = 0xFF) => new(A(alpha));

    /// <summary>The accent mixed toward black: 0 = accent, 1 = black. For the deeper end of gradients.</summary>
    public static Color Shade(double amount) => Mix(Accent, Colors.Black, amount);

    /// <summary>The colour tokens a theme sets: hover is lighter, the text on the accent and the container are deep tints of it.</summary>
    public static IReadOnlyDictionary<string, Color> Tokens(ThemeColor theme)
    {
        Color c = Base(theme);
        return new Dictionary<string, Color>
        {
            ["Accent"] = c,
            ["AccentText"] = c,
            ["AccentHover"] = Mix(c, Colors.White, 0.35),
            ["AccentSoft"] = Color.FromArgb(0x24, c.R, c.G, c.B),
            ["OnAccent"] = Mix(c, Color.FromRgb(0x02, 0x05, 0x06), 0.9),
            ["AccentContainer"] = Mix(c, Color.FromRgb(0x0E, 0x16, 0x1F), 0.85),
        };
    }

    /// <summary>Replaces the accent resources in <paramref name="resources"/>. Call before any window is created.</summary>
    public static void Apply(ResourceDictionary resources, ThemeColor theme)
    {
        Current = theme;
        Accent = Base(theme);
        foreach (var (key, color) in Tokens(theme)) resources[key] = Frozen(new SolidColorBrush(color));
        // See-through variants named by their alpha in hex: AccentB40 is a brush at 0x40, AccentC1C a colour at 0x1C.
        foreach (var key in resources.Keys.OfType<string>().ToArray())
        {
            if (key.Length != 9 || !key.StartsWith("Accent", StringComparison.Ordinal) || key[6] is not ('B' or 'C')) continue;
            if (!byte.TryParse(key.AsSpan(7), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte alpha)) continue;
            resources[key] = key[6] == 'B' ? Frozen(new SolidColorBrush(A(alpha))) : A(alpha);
        }
        resources["AccentColor"] = Accent;
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static SolidColorBrush Frozen(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }
}
