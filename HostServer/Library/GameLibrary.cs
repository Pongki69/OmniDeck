using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Library;

public enum GameSource { Manual, Steam, Epic, Folder }

public sealed class PlaySession
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    /// <summary>Seconds that counted as play: excludes time paused by the idle or unfocused rules.</summary>
    public long ActiveSeconds { get; set; }
    /// <summary>
    /// Seconds the game's program was running, from Windows' process list (sleep and hibernate left out).
    /// This is what the Stats rankings count. 0 on sessions saved before it existed: use <see cref="RunTime"/>.
    /// </summary>
    public long RunSeconds { get; set; }
    public bool Streamed { get; set; }

    /// <summary>How long the program ran: <see cref="RunSeconds"/>, or start to end for older sessions.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double RunTime => RunSeconds > 0 ? RunSeconds : Math.Max(0, (End - Start).TotalSeconds);
}

/// <summary>
/// How a cover picture is framed: the point to centre on (0–1 across and down the picture) and how far
/// to zoom in past "just fills the frame". Kept separate from the picture so the original is never altered.
/// </summary>
public sealed class CoverCrop
{
    public const double MaxZoom = 5;

    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
    public double Zoom { get; set; } = 1;

    [JsonIgnore]
    public bool IsDefault => Math.Abs(X - 0.5) < 0.001 && Math.Abs(Y - 0.5) < 0.001 && Math.Abs(Zoom - 1) < 0.001;

    public CoverCrop Clone() => (CoverCrop)MemberwiseClone();

    /// <summary>
    /// The part of a picture (in 0–1 units) to show in a frame of <paramref name="frameAspect"/> (width ÷ height).
    /// Zoom 1 fills the frame like "cover"; the centre is clamped so the frame never shows past the picture's edge.
    /// </summary>
    public static (double X, double Y, double Width, double Height) Viewbox(double imageWidth, double imageHeight, CoverCrop? crop, double frameAspect)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || frameAspect <= 0 || !double.IsFinite(frameAspect)) return (0, 0, 1, 1);
        double imageAspect = imageWidth / imageHeight;
        double w = imageAspect > frameAspect ? frameAspect / imageAspect : 1;
        double h = imageAspect > frameAspect ? 1 : imageAspect / frameAspect;
        double zoom = Math.Clamp(crop?.Zoom is double z && double.IsFinite(z) ? z : 1, 1, MaxZoom);
        w /= zoom;
        h /= zoom;
        double cx = crop?.X is double x && double.IsFinite(x) ? x : 0.5;
        double cy = crop?.Y is double y && double.IsFinite(y) ? y : 0.5;
        return (Math.Clamp(cx - w / 2, 0, 1 - w), Math.Clamp(cy - h / 2, 0, 1 - h), w, h);
    }
}

public sealed class GameEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public GameSource Source { get; set; }

    /// <summary>The game's program. Also used to spot the game running.</summary>
    public string? ExePath { get; set; }
    public string? Arguments { get; set; }
    /// <summary>
    /// A launcher program to start instead of <see cref="ExePath"/>, for games that must be opened through one.
    /// The game's own program is still what counts as playing; the launcher never does.
    /// </summary>
    public string? LauncherPath { get; set; }
    /// <summary>A launcher link such as steam://rungameid/570. Used instead of <see cref="ExePath"/> to start the game.</summary>
    public string? LaunchUri { get; set; }
    /// <summary>Any program running from inside this folder counts as the game (used for Steam and Epic games).</summary>
    public string? InstallDir { get; set; }

    public string? CoverPath { get; set; }
    /// <summary>How the cover is framed in the library poster (and the small squares). Null shows it centred.</summary>
    public CoverCrop? CoverCrop { get; set; }
    /// <summary>
    /// How the cover is framed in the big pictures: the game's page and the Home banner. Framed on its own,
    /// so a poster crop doesn't decide the banner. Null (games framed before this existed) uses <see cref="CoverCrop"/>.
    /// </summary>
    public CoverCrop? BannerCrop { get; set; }
    [JsonIgnore] public CoverCrop? BannerFraming => BannerCrop ?? CoverCrop;
    /// <summary>A YouTube link to play on the game's page. Set in Edit game.</summary>
    public string? TrailerUrl { get; set; }
    public string? Developer { get; set; }
    public string? Notes { get; set; }

    public bool Favorite { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Place in the library's custom order (dragged by the user); null until the first arrange.</summary>
    public int? SortIndex { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;

    public long PlaytimeSeconds { get; set; }
    public DateTime? LastPlayed { get; set; }
    public List<PlaySession> Sessions { get; set; } = new();

    /// <summary>Stream settings for this game. Unset fields use the global profile.</summary>
    public StreamProfile Profile { get; set; } = new();
    /// <summary>Display and sound changes for this game. Null uses the global ones.</summary>
    public AutomationOptions? Automation { get; set; }
    /// <summary>
    /// Lets the phone use the mouse and keyboard while this game's launcher is open (to log in or press
    /// Play), then turns them off once the game itself is running, and back to how they were when it closes.
    /// </summary>
    public bool LauncherMouseKeyboard { get; set; }

    [JsonIgnore]
    public bool Installed =>
        (ExePath != null && File.Exists(ExePath)) || (InstallDir != null && Directory.Exists(InstallDir));

    [JsonIgnore]
    public string PlaytimeText => FormatPlaytime(PlaytimeSeconds);

    [JsonIgnore]
    public string LastPlayedText => LastPlayed is DateTime t ? FormatAgo(DateTime.Now - t) : "Never played";

    public static string FormatPlaytime(long seconds) => seconds switch
    {
        < 60 => seconds == 0 ? "Not played" : "Under a minute",
        < 3600 => $"{seconds / 60} min",
        _ => $"{seconds / 3600.0:0.#} h",
    };

    public static string FormatAgo(TimeSpan ago) => ago.TotalMinutes switch
    {
        < 2 => "Just now",
        < 60 => $"{(int)ago.TotalMinutes} min ago",
        < 60 * 24 => $"{(int)ago.TotalHours} h ago",
        < 60 * 24 * 2 => "Yesterday",
        _ => $"{(int)ago.TotalDays} days ago",
    };
}

/// <summary>The saved list of games. Thread-safe; changes are saved straight away.</summary>
public sealed class GameLibrary
{
    /// <summary>Enough for a year of play (several sessions a day), so the yearly Stats ranking is complete.</summary>
    public const int MaxSessionsPerGame = 1500;

    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<GameEntry> _games;

    public GameLibrary(string? path = null)
    {
        _path = path ?? AppPaths.LibraryFile;
        _games = Load(_path);
    }

    /// <summary>Raised after any change, on the thread that made it.</summary>
    public event Action? Changed;

    public IReadOnlyList<GameEntry> Snapshot()
    {
        lock (_gate) return _games.ToArray();
    }

    public GameEntry? Find(string id)
    {
        lock (_gate) return _games.FirstOrDefault(g => g.Id == id);
    }

    public void Add(GameEntry game) => Mutate(() => _games.Add(game));

    public void Remove(string id) => Mutate(() => _games.RemoveAll(g => g.Id == id));

    /// <summary>Applies <paramref name="change"/> to the game with <paramref name="id"/> and saves.</summary>
    /// <summary>Saves a custom order: each listed game gets its position. Games not listed keep theirs, after these.</summary>
    public void Reorder(IReadOnlyList<string> ids) => Mutate(() =>
    {
        var place = new Dictionary<string, int>();
        for (int i = 0; i < ids.Count; i++) place[ids[i]] = i;
        foreach (var game in _games)
            game.SortIndex = place.TryGetValue(game.Id, out int at) ? at : ids.Count + (game.SortIndex ?? 0);
    });

    public void Update(string id, Action<GameEntry> change) => Mutate(() =>
    {
        var game = _games.FirstOrDefault(g => g.Id == id);
        if (game != null) change(game);
    });

    /// <summary>
    /// Adds games found by a scan. Games already in the library (same id, program or folder) are left
    /// as they are, so playtime, favorites and profiles survive rescans. Returns how many were added.
    /// </summary>
    public int Merge(IEnumerable<GameEntry> found)
    {
        int added = 0;
        Mutate(() =>
        {
            foreach (var g in found)
            {
                bool known = _games.Any(e => e.Id == g.Id
                    || (g.ExePath != null && string.Equals(e.ExePath, g.ExePath, StringComparison.OrdinalIgnoreCase))
                    || (g.InstallDir != null && string.Equals(e.InstallDir, g.InstallDir, StringComparison.OrdinalIgnoreCase)));
                if (known) continue;
                // A game restored from a stats file has its history but no program yet: the scan fills it in.
                var restored = _games.FirstOrDefault(e => e.ExePath == null && e.InstallDir == null && e.LaunchUri == null
                    && string.Equals(e.Name.Trim(), g.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (restored != null)
                {
                    restored.Source = g.Source;
                    restored.ExePath = g.ExePath;
                    restored.Arguments = g.Arguments;
                    restored.LaunchUri = g.LaunchUri;
                    restored.InstallDir = g.InstallDir;
                    restored.CoverPath ??= g.CoverPath;
                    continue;
                }
                _games.Add(g);
                added++;
            }
        });
        return added;
    }

    /// <summary>Merges a stats file into the library and saves (see <see cref="Cloud.StatsFile.MergeInto"/>).</summary>
    public Cloud.StatsImportResult ImportStats(Cloud.StatsDocument doc)
    {
        Cloud.StatsImportResult result = default;
        Mutate(() => result = Cloud.StatsFile.MergeInto(_games, doc));
        return result;
    }

    public void RecordSession(string id, PlaySession session) => Update(id, g =>
    {
        g.PlaytimeSeconds += session.ActiveSeconds;
        g.LastPlayed = session.End;
        g.Sessions.Add(session);
        if (g.Sessions.Count > MaxSessionsPerGame) g.Sessions.RemoveRange(0, g.Sessions.Count - MaxSessionsPerGame);
    });

    private void Mutate(Action change)
    {
        lock (_gate)
        {
            change();
            try
            {
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_games, SettingsStore.Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Couldn't save the game library: {ex.Message}");
            }
        }
        Changed?.Invoke();
    }

    private static List<GameEntry> Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<List<GameEntry>>(File.ReadAllText(path), SettingsStore.Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn($"The game library file couldn't be read: {ex.Message}");
            try { File.Copy(path, path + ".broken", overwrite: true); } catch (IOException) { }
        }
        return new();
    }
}
