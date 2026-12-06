using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RemoteGameStreamer.Host.Library;

/// <summary>
/// Finds installed games by reading launcher manifest files (Steam, Epic) and folders the user picks.
/// Only files on disk are read: no launcher is started and no running process is touched.
/// </summary>
public static partial class LibraryScanner
{
    public static IReadOnlyList<GameEntry> ScanAll(IEnumerable<string> extraFolders)
    {
        var found = new List<GameEntry>();
        Try("Steam", () => found.AddRange(ScanSteam()));
        Try("Epic Games", () => found.AddRange(ScanEpic()));
        foreach (var folder in extraFolders) Try(folder, () => found.AddRange(ScanFolder(folder)));
        return found;

        static void Try(string what, Action scan)
        {
            try { scan(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
            {
                AppLog.Warn($"Couldn't scan {what}: {ex.Message}");
            }
        }
    }

    // ---------------- Steam ----------------

    public static IEnumerable<GameEntry> ScanSteam()
    {
        string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrEmpty(steam)) yield break;
        steam = Path.GetFullPath(steam.Replace('/', '\\'));

        var libraries = new List<string> { steam };
        string folders = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(folders))
            libraries.AddRange(VdfValues(File.ReadAllText(folders), "path").Select(p => Path.GetFullPath(p)));

        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var game = ParseSteamManifest(File.ReadAllText(manifest), apps);
                if (game == null) continue;
                game.CoverPath = SteamCover(steam, game.Id["steam:".Length..]);
                yield return game;
            }
        }
    }

    /// <summary>Turns one appmanifest_*.acf into a game, or null for tools such as Proton and redistributables.</summary>
    public static GameEntry? ParseSteamManifest(string acf, string steamappsDir)
    {
        string? appId = VdfValues(acf, "appid").FirstOrDefault();
        string? name = VdfValues(acf, "name").FirstOrDefault();
        string? installDir = VdfValues(acf, "installdir").FirstOrDefault();
        if (appId == null || name == null || installDir == null || IsSteamTool(appId, name)) return null;

        return new GameEntry
        {
            Id = "steam:" + appId,
            Name = name,
            Source = GameSource.Steam,
            LaunchUri = $"steam://rungameid/{appId}",
            InstallDir = Path.Combine(steamappsDir, "common", installDir),
        };
    }

    private static bool IsSteamTool(string appId, string name) =>
        appId is "228980" or "1070560" or "1391110" or "1628350" or "250820" ||
        name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase);

    /// <summary>Steam's own cached box art, which Steam stores in two layouts depending on its version.</summary>
    private static string? SteamCover(string steam, string appId)
    {
        string cache = Path.Combine(steam, "appcache", "librarycache");
        string old = Path.Combine(cache, $"{appId}_library_600x900.jpg");
        if (File.Exists(old)) return old;
        string folder = Path.Combine(cache, appId);
        if (!Directory.Exists(folder)) return null;
        return Directory.EnumerateFiles(folder, "library_600x900*.jpg", SearchOption.AllDirectories).FirstOrDefault()
            ?? Directory.EnumerateFiles(folder, "header*.jpg", SearchOption.AllDirectories).FirstOrDefault();
    }

    /// <summary>Every value for <paramref name="key"/> in Valve's KeyValues text format, in file order.</summary>
    public static IEnumerable<string> VdfValues(string vdf, string key) =>
        VdfPair().Matches(vdf)
            .Where(m => string.Equals(m.Groups["k"].Value, key, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Groups["v"].Value.Replace(@"\\", @"\"));

    [GeneratedRegex("\"(?<k>[^\"]+)\"\\s+\"(?<v>(?:\\\\.|[^\"\\\\])*)\"")]
    private static partial Regex VdfPair();

    // ---------------- Epic Games ----------------

    public static IEnumerable<GameEntry> ScanEpic()
    {
        string manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests)) yield break;
        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            var game = ParseEpicManifest(File.ReadAllText(file));
            if (game != null) yield return game;
        }
    }

    public static GameEntry? ParseEpicManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string? Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        if (r.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) return null;
        if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array &&
            !cats.EnumerateArray().Any(c => c.GetString() == "games")) return null; // DLC, plugins and engine builds

        string? name = Str("DisplayName"), location = Str("InstallLocation"), app = Str("AppName");
        if (name == null || location == null || app == null) return null;

        string? exe = Str("LaunchExecutable") is { Length: > 0 } launch ? Path.Combine(location, launch) : null;
        string? ns = Str("CatalogNamespace"), item = Str("CatalogItemId");
        return new GameEntry
        {
            Id = "epic:" + app,
            Name = name,
            Source = GameSource.Epic,
            ExePath = exe,
            InstallDir = location,
            // Launching through Epic keeps its sign-in and cloud saves working.
            LaunchUri = ns != null && item != null
                ? $"com.epicgames.launcher://apps/{Uri.EscapeDataString($"{ns}:{item}:{app}")}?action=launch&silent=true"
                : null,
        };
    }

    // ---------------- Folders and single programs ----------------

    private static readonly Regex NotAGame = new(
        @"unins|setup|install|crash|report|redist|vc_?redist|dxsetup|directx|dotnet|prereq|helper|updater|update|" +
        @"easyanticheat|battleye|be_service|eac|config|benchmark|server|cleanup|touchup|ue4prereq|vcrun|unitycrashhandler",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Treats each sub-folder as one game and picks its most likely program.</summary>
    public static IEnumerable<GameEntry> ScanFolder(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(folder))
        {
            string? exe = BestExe(dir);
            if (exe == null) continue;
            var game = FromExe(exe, GameSource.Folder);
            game.InstallDir = dir;
            game.Name = Prettify(Path.GetFileName(dir));
            yield return game;
        }
    }

    public static string? BestExe(string dir)
    {
        var candidates = new List<FileInfo>();
        Collect(new DirectoryInfo(dir), 0);
        string folderName = Simplify(Path.GetFileName(dir));
        return candidates
            .OrderByDescending(f => Simplify(Path.GetFileNameWithoutExtension(f.Name)) == folderName)
            .ThenByDescending(f => folderName.Contains(Simplify(Path.GetFileNameWithoutExtension(f.Name))))
            .ThenBy(f => LooksLikeLauncher(f.Name)) // the game itself, not the launcher next to it
            .ThenByDescending(f => f.Length)
            .Select(f => f.FullName)
            .FirstOrDefault();

        void Collect(DirectoryInfo d, int depth)
        {
            try
            {
                candidates.AddRange(d.EnumerateFiles("*.exe").Where(f => !NotAGame.IsMatch(f.Name)));
                if (depth < 3)
                    foreach (var sub in d.EnumerateDirectories())
                        if (!NotAGame.IsMatch(sub.Name)) Collect(sub, depth + 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A program whose name says it launches something (Launcher.exe, GameLaunch.exe).</summary>
    public static bool LooksLikeLauncher(string fileName) =>
        Path.GetFileNameWithoutExtension(fileName).Contains("launch", StringComparison.OrdinalIgnoreCase) && !NotAGame.IsMatch(fileName);

    /// <summary>
    /// Launcher programs near a game's program: in its folder and up to three folders above it (games often
    /// keep the real program in bin\x64 under the launcher). Nearest first. Drive roots are never searched.
    /// </summary>
    public static List<string> FindLaunchers(string exePath)
    {
        var found = new List<string>();
        var dir = new FileInfo(exePath).Directory;
        for (int level = 0; level < 4 && dir?.Parent != null; level++, dir = dir.Parent)
        {
            try
            {
                found.AddRange(dir.EnumerateFiles("*.exe")
                    .Where(f => LooksLikeLauncher(f.Name) && !string.Equals(f.FullName, exePath, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(f => f.FullName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return found;
    }

    public static GameEntry FromExe(string exe, GameSource source = GameSource.Manual)
    {
        var info = FileVersionInfo.GetVersionInfo(exe);
        string name = !string.IsNullOrWhiteSpace(info.ProductName) && !info.ProductName.Contains("Unity", StringComparison.OrdinalIgnoreCase)
            ? info.ProductName.Trim()
            : Prettify(Path.GetFileNameWithoutExtension(exe));
        return new GameEntry
        {
            Id = "exe:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(exe.ToLowerInvariant())))[..16],
            Name = name,
            Source = source,
            ExePath = exe,
            Developer = string.IsNullOrWhiteSpace(info.CompanyName) ? null : info.CompanyName.Trim(),
        };
    }

    private static string Simplify(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string Prettify(string s) => Regex.Replace(s.Replace('_', ' ').Replace('-', ' '), @"\s+", " ").Trim();
}
