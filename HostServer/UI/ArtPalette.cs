using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The main colour of a game's art, for tinting its page (cards, glow, caption). Takes the most common vivid hue
/// rather than the plain average, which would turn most art a muddy grey.
/// </summary>
public static class ArtPalette
{
    private const int Buckets = 24; // 15° of hue each

    /// <summary>The art's main vivid colour, or null when it's mostly grey (then the page keeps its mint).</summary>
    public static Color? Dominant(BitmapSource image)
    {
        var src = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        src.CopyPixels(px, stride, 0);

        var weight = new double[Buckets];
        var r = new double[Buckets]; var g = new double[Buckets]; var b = new double[Buckets];
        double total = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] < 128) continue; // transparent edges of icons
            double bl = px[i] / 255.0, gr = px[i + 1] / 255.0, rd = px[i + 2] / 255.0;
            var (hue, sat, val) = Hsv(rd, gr, bl);
            total++;
            double wgt = sat * sat * val; // vivid, bright pixels count most
            if (sat < 0.25 || val < 0.2) continue;
            int k = (int)(hue / 360 * Buckets) % Buckets;
            weight[k] += wgt; r[k] += rd * wgt; g[k] += gr * wgt; b[k] += bl * wgt;
        }
        int best = 0;
        for (int k = 1; k < Buckets; k++) if (weight[k] > weight[best]) best = k;
        if (total == 0 || weight[best] / total < 0.02) return null;
        double sum = weight[best];
        return Color.FromRgb((byte)(r[best] / sum * 255), (byte)(g[best] / sum * 255), (byte)(b[best] / sum * 255));
    }

    /// <summary>The same hue at a fixed saturation and brightness, so every game's tint sits well on the navy.</summary>
    public static Color Tone(Color c, double sat, double val, byte alpha = 255)
    {
        var (h, _, _) = Hsv(c.R / 255.0, c.G / 255.0, c.B / 255.0);
        var (r, g, b) = Rgb(h, sat, val);
        return Color.FromArgb(alpha, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    /// <summary><paramref name="a"/> moved <paramref name="t"/> of the way to <paramref name="b"/>.</summary>
    public static Color Mix(Color a, Color b, double t, byte alpha = 255) => Color.FromArgb(alpha,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static (double H, double S, double V) Hsv(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static (double R, double G, double B) Rgb(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return (r + m, g + m, b + m);
    }
}
