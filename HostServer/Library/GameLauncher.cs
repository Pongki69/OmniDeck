using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Library;

/// <summary>Starts games the way a user would: through their launcher link or by opening the program.</summary>
public static class GameLauncher
{
    /// <summary>
    /// What starting the game runs: its launcher link, else its launcher program, else the game's own program.
    /// Null (with <paramref name="problem"/> set) when the file that should be started is missing.
    /// </summary>
    public static ProcessStartInfo? StartInfo(GameEntry game, out string? problem)
    {
        problem = null;
        if (game.LaunchUri != null) return new ProcessStartInfo(game.LaunchUri) { UseShellExecute = true };
        if (game.LauncherPath != null)
        {
            if (File.Exists(game.LauncherPath)) return Program(game.LauncherPath, game.Arguments);
            problem = $"{game.Name}'s launcher ({Path.GetFileName(game.LauncherPath)}) isn't where OmniDeck expected it. Edit the game to pick it again, or clear it to start the game directly.";
            return null;
        }
        if (game.ExePath != null && File.Exists(game.ExePath)) return Program(game.ExePath, game.Arguments);
        problem = $"{game.Name} isn't installed where OmniDeck expected it. Edit the game to pick its program again.";
        return null;
    }

    private static ProcessStartInfo Program(string path, string? arguments) => new(path, arguments ?? "")
    {
        UseShellExecute = true, // lets Windows show its usual admin prompt for games that need it
        WorkingDirectory = Path.GetDirectoryName(path)!,
    };

    public static bool Launch(GameEntry game, out string? problem)
    {
        try
        {
            if (StartInfo(game, out problem) is not { } start) return false;
            Platform.GameFriendly.StartAtNormal(start)?.Dispose();
            AppLog.Info(game.LaunchUri == null && game.LauncherPath != null
                ? $"Launching {game.Name} through {Path.GetFileName(game.LauncherPath)}."
                : $"Launching {game.Name}.");
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            problem = $"Couldn't start {game.Name}: {ex.Message}";
            return false;
        }
    }
}

/// <summary>Box art: the launcher's cached image, a picture the user chose, or the program's icon.</summary>
public static class CoverArt
{
    /// <summary>
    /// Copies a picture the user picked into OmniDeck's folder, so it survives the original moving. Each
    /// import gets a new name, so cancelling the editor never replaces the cover the game already has.
    /// Returns null if the copy fails or the file isn't a picture Windows can read.
    /// </summary>
    public static string? Import(string gameId, string imagePath)
    {
        string? target = null;
        try
        {
            Directory.CreateDirectory(AppPaths.Covers);
            target = Path.Combine(AppPaths.Covers, $"{SafeName(gameId)}-{DateTime.UtcNow.Ticks:x}{Path.GetExtension(imagePath).ToLowerInvariant()}");
            File.Copy(imagePath, target, overwrite: true);
            if (Load(target, 64) == null)
            {
                Delete(target);
                AppLog.Warn($"{Path.GetFileName(imagePath)} isn't a picture OmniDeck can read.");
                return null;
            }
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLog.Warn($"Couldn't copy the cover picture: {ex.Message}");
            if (target != null) Delete(target);
            return null;
        }
    }

    /// <summary>Removes a cover file OmniDeck made. Files outside OmniDeck's covers folder (launcher art) are never touched.</summary>
    public static void Delete(string? path)
    {
        if (path == null) return;
        try
        {
            string folder = Path.GetFullPath(AppPaths.Covers).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(path).StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLog.Warn($"Couldn't remove an old cover picture: {ex.Message}");
        }
    }

    /// <summary>Saves the program's largest icon as a PNG and returns its path, or null.</summary>
    public static string? FromExeIcon(string gameId, string exePath)
    {
        if (!File.Exists(exePath)) return null;
        IntPtr large = IntPtr.Zero, small = IntPtr.Zero;
        try
        {
            if (SHDefExtractIcon(exePath, 0, 0, out large, out small, 256 | (16 << 16)) != 0 || large == IntPtr.Zero) return null;
            var source = Imaging.CreateBitmapSourceFromHIcon(large, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            Directory.CreateDirectory(AppPaths.Covers);
            string target = Path.Combine(AppPaths.Covers, SafeName(gameId) + "-icon.png");
            using var file = File.Create(target);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            encoder.Save(file);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (large != IntPtr.Zero) DestroyIcon(large);
            if (small != IntPtr.Zero) DestroyIcon(small);
        }
    }

    /// <summary>Loads an image without locking the file, scaled down for tiles. Null if it can't be read.</summary>
    public static BitmapImage? Load(string? path, int decodeWidth = 300)
    {
        if (path == null || !File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or InvalidOperationException or FileFormatException)
        {
            return null;
        }
    }

    private static string SafeName(string id) => string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string iconFile, int index, uint flags, out IntPtr large, out IntPtr small, uint iconSize);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
