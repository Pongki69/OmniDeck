using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.Cloud;

/// <summary>
/// A small square picture of each game for the phone's stats: the centre of its cover, or the program's
/// own icon when it has no cover. 72 px PNG in Base64 (a few kB), cached until the picture file changes.
/// </summary>
public static class GameIcons
{
    public const int Size = 72;
    private static readonly Dictionary<string, (string Path, DateTime Stamp, string? Data)> Cache = new();
    private static readonly object Gate = new();

    /// <summary>The icon as Base64 PNG, or null when the game has no picture that can be read.</summary>
    public static string? For(GameEntry game)
    {
        string? path = game.CoverPath;
        if ((path == null || !File.Exists(path)) && game.ExePath != null) path = CoverArt.FromExeIcon(game.Id, game.ExePath);
        if (path == null || !File.Exists(path)) return null;
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(path); } catch (IOException) { return null; }
        lock (Gate)
        {
            if (Cache.TryGetValue(game.Id, out var hit) && hit.Path == path && hit.Stamp == stamp) return hit.Data;
        }
        string? data = Make(path);
        lock (Gate) Cache[game.Id] = (path, stamp, data);
        return data;
    }

    private static string? Make(string path)
    {
        try
        {
            var source = CoverArt.Load(path, Size * 3);
            if (source == null || source.PixelWidth == 0 || source.PixelHeight == 0) return null;
            // The middle square, scaled to the icon size.
            int side = Math.Min(source.PixelWidth, source.PixelHeight);
            var square = new CroppedBitmap(source, new Int32Rect((source.PixelWidth - side) / 2, (source.PixelHeight - side) / 2, side, side));
            double scale = (double)Size / side;
            var small = new TransformedBitmap(square, new ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(small));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return Convert.ToBase64String(stream.ToArray());
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or ArgumentException or FileFormatException)
        {
            return null;
        }
    }
}
