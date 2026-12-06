using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Loads cover pictures once and paints them framed by a game's <see cref="CoverCrop"/>. Every place a
/// cover appears (grid, details, Stream page, editor preview) uses this, so they always match.
/// </summary>
public static class CoverImages
{
    private static readonly Dictionary<(string Path, int Width), BitmapImage?> Cache = new();

    /// <summary>
    /// Decodes at a width that stays sharp after zooming in: 360 px for a plain tile, more when the
    /// crop zooms. Missing or damaged files give null, and the caller shows the initials instead.
    /// </summary>
    public static BitmapImage? Load(string? path, double zoom = 1, int baseWidth = 360)
    {
        if (string.IsNullOrEmpty(path)) return null;
        int width = Math.Min(1600, (int)Math.Ceiling(baseWidth * Math.Clamp(zoom, 1, CoverCrop.MaxZoom) / 360) * 360);
        var key = (path, width);
        if (!Cache.TryGetValue(key, out var image)) Cache[key] = image = CoverArt.Load(path, width);
        return image;
    }

    /// <summary>Drops cached copies of a file, after the user picks a new picture with the same name.</summary>
    public static void Forget(string? path)
    {
        if (path == null) return;
        IconCache.Clear();
        TrimCache.Clear();
        foreach (var key in Cache.Keys.Where(k => string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase)).ToList())
            Cache.Remove(key);
    }

    /// <summary>A brush showing the cropped part of the picture, for a frame of <paramref name="frameAspect"/> (width ÷ height).</summary>
    public static Brush? Brush(string? path, CoverCrop? crop, double frameAspect, int baseWidth = 360) =>
        Load(path, crop?.Zoom ?? 1, baseWidth) is { } image ? Brush(image, crop, frameAspect) : null;

    public static Brush Brush(BitmapSource image, CoverCrop? crop, double frameAspect)
    {
        // Square program icons would lose a quarter of their width to a poster crop and end up at odd sizes,
        // so they're shown whole and large on a blur of their own colours. A crop the user made still wins.
        if (IsIconShaped(image.PixelWidth, image.PixelHeight) && (crop == null || crop.IsDefault))
        {
            // A near-square frame (the library posters) shows the icon edge to edge, margins trimmed;
            // a tall or wide frame gets the icon whole and large on its own blur.
            if (!IsIconShaped((int)(frameAspect * 1000), 1000)) return IconBrush(image, frameAspect);
            image = Trimmed(image);
        }

        var (x, y, w, h) = CoverCrop.Viewbox(image.PixelWidth, image.PixelHeight, crop, frameAspect);
        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.Fill, // the viewbox already has the frame's shape, so nothing is distorted
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(x, y, w, h),
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        return brush;
    }

    /// <summary>Icon size as a share of the frame's shorter side.</summary>
    public const double IconScale = 0.74;

    /// <summary>Roughly square pictures (program icons, square box art) get the icon treatment.</summary>
    public static bool IsIconShaped(int width, int height) =>
        width > 0 && height > 0 && (double)width / height is >= 0.8 and <= 1.25;

    /// <summary>
    /// The part of a 32-bit BGRA picture that isn't see-through (alpha above 16), or null when none of it is.
    /// Icons often carry wide transparent margins; trimming them lets every icon fill the same space.
    /// </summary>
    public static Int32Rect? OpaqueBounds(byte[] bgra, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (bgra[(y * width + x) * 4 + 3] > 16)
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
        return right < 0 ? null : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    private static readonly Dictionary<(BitmapSource, int), Brush> IconCache = new();

    private static Brush IconBrush(BitmapSource image, double frameAspect)
    {
        var key = (image, (int)Math.Round(frameAspect * 100));
        if (IconCache.TryGetValue(key, out var cached)) return cached;

        var icon = Trimmed(image);
        double frameW = Math.Max(0.1, frameAspect), frameH = 1;
        var frame = new Rect(0, 0, frameW, frameH);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x14, 0x1E, 0x29)), null, new RectangleGeometry(frame)));

        // Backdrop: the icon shrunk to a few pixels and stretched back up is a soft blur of its colours.
        var tiny = new TransformedBitmap(icon, new ScaleTransform(6.0 / icon.PixelWidth, 6.0 / icon.PixelHeight));
        double cover = Math.Max(frameW, frameH) * 1.3;
        var blur = new DrawingGroup { Opacity = 0.85 };
        RenderOptions.SetBitmapScalingMode(blur, BitmapScalingMode.Linear);
        blur.Children.Add(new ImageDrawing(tiny, new Rect((frameW - cover) / 2, (frameH - cover) / 2, cover, cover)));
        group.Children.Add(blur);
        group.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromArgb(0x50, 0, 0, 0), Color.FromArgb(0xB0, 0x06, 0x0A, 0x10), 90), null, new RectangleGeometry(frame)));

        // The icon itself, as large as the frame allows, centred, with rounded corners and a soft shadow.
        double side = Math.Min(frameW, frameH) * IconScale;
        var box = new Rect((frameW - side) / 2, (frameH - side) / 2, side, side);
        double radius = side * 0.1;
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), null,
            new RectangleGeometry(new Rect(box.X, box.Y + side * 0.04, side, side), radius, radius)));
        var art = new DrawingGroup { ClipGeometry = new RectangleGeometry(box, radius, radius) };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        art.Children.Add(new ImageDrawing(icon, box));
        group.Children.Add(art);

        var brush = new DrawingBrush(group) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = frame };
        brush.Freeze();
        IconCache[key] = brush;
        return brush;
    }

    private static readonly Dictionary<BitmapSource, BitmapSource> TrimCache = new();

    private static BitmapSource Trimmed(BitmapSource image)
    {
        if (!TrimCache.TryGetValue(image, out var trimmed)) TrimCache[image] = trimmed = Trim(image);
        return trimmed;
    }

    /// <summary>The picture without its transparent margin, kept square so it isn't stretched.</summary>
    private static BitmapSource Trim(BitmapSource image)
    {
        try
        {
            var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);
            if (OpaqueBounds(pixels, w, h) is not { } b || (b.Width == w && b.Height == h)) return image;
            int side = Math.Min(Math.Max(b.Width, b.Height), Math.Min(w, h));
            int x = Math.Clamp(b.X + b.Width / 2 - side / 2, 0, w - side);
            int y = Math.Clamp(b.Y + b.Height / 2 - side / 2, 0, h - side);
            var cropped = new CroppedBitmap(bgra, new Int32Rect(x, y, side, side));
            cropped.Freeze();
            return cropped;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return image;
        }
    }
}
