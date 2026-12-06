using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteGameStreamer.Host.UI;
using Xunit;

namespace HostServer.Tests;

public class ArtPaletteTests
{
    private static BitmapSource Image(params (Color Color, int Pixels)[] parts)
    {
        int n = parts.Sum(p => p.Pixels);
        var px = new byte[n * 4];
        int i = 0;
        foreach (var (c, count) in parts)
            for (int k = 0; k < count; k++, i += 4) { px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255; }
        return BitmapSource.Create(n, 1, 96, 96, PixelFormats.Bgra32, null, px, n * 4);
    }

    [Fact]
    public void PicksTheMainVividColourOverGrey()
    {
        // Mostly grey, with a big yellow area and a little blue: yellow wins.
        var c = ArtPalette.Dominant(Image((Color.FromRgb(120, 120, 120), 500), (Color.FromRgb(235, 220, 20), 300), (Color.FromRgb(30, 80, 220), 60)));
        Assert.NotNull(c);
        var (h, _, _) = ArtPalette.Hsv(c!.Value.R / 255.0, c.Value.G / 255.0, c.Value.B / 255.0);
        Assert.InRange(h, 45, 65);
    }

    [Fact]
    public void GreyArtHasNoTint() =>
        Assert.Null(ArtPalette.Dominant(Image((Color.FromRgb(40, 40, 40), 400), (Color.FromRgb(200, 200, 200), 400))));
}
