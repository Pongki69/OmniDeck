using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.Cloud;

/// <summary>
/// The play-stats file: the same JSON for Export / Import on the PC and the phone, and for the Google
/// Drive backup. Version 1. Times are ISO 8601 with the UTC offset, so a file moves between time zones.
/// Sessions are optional: a file made on the phone from the account's totals has only the totals.
/// </summary>
public sealed class StatsDocument
{
    public const string FormatName = "omnideck-stats";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;
    /// <summary>"pc" or "phone": which app wrote the file.</summary>
    public string App { get; set; } = "pc";
    public List<StatsGame> Games { get; set; } = new();
}

public sealed class StatsGame
{
    /// <summary>The game's id in the PC's library. Matching falls back to the name, since a reinstall gives new ids.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The PC the game was played on (its 9-digit ID) and its name.</summary>
    public string? PcId { get; set; }
    public string? PcName { get; set; }
    /// <summary>Time that counted as play (idle and background time left out).</summary>
    public long PlaytimeSeconds { get; set; }
    /// <summary>Time the game's program ran: what the Stats rankings count.</summary>
    public long RunSeconds { get; set; }
    public int SessionCount { get; set; }
    public DateTimeOffset? LastPlayed { get; set; }
    public List<StatsSession>? Sessions { get; set; }
    /// <summary>A small square picture of the game, Base64 PNG, for the phone's list. Optional.</summary>
    public string? Icon { get; set; }
}

public sealed class StatsSession
{
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public long RunSeconds { get; set; }
    public long ActiveSeconds { get; set; }
    public bool Streamed { get; set; }
}

/// <summary>What an import changed.</summary>
public readonly record struct StatsImportResult(int GamesMatched, int GamesAdded, int SessionsAdded);

public static class StatsFile
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string DefaultFileName(DateTime now) => $"omnideck-stats-{now:yyyy-MM-dd}.json";

    /// <summary>Every game with play history in the library, with all its sessions.</summary>
    public static StatsDocument FromLibrary(IEnumerable<GameEntry> games, uint pcId, string pcName, bool includeIcons = true)
    {
        var doc = new StatsDocument();
        foreach (var g in games)
        {
            if (g.Sessions.Count == 0 && g.PlaytimeSeconds == 0) continue;
            doc.Games.Add(new StatsGame
            {
                Id = g.Id,
                Name = g.Name,
                PcId = pcId == 0 ? null : pcId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                PcName = pcName,
                PlaytimeSeconds = g.PlaytimeSeconds,
                RunSeconds = (long)g.Sessions.Sum(s => s.RunTime),
                SessionCount = g.Sessions.Count,
                LastPlayed = g.LastPlayed is DateTime t ? Local(t) : null,
                Icon = includeIcons ? GameIcons.For(g) : null,
                Sessions = g.Sessions.Select(s => new StatsSession
                {
                    Start = Local(s.Start), End = Local(s.End), RunSeconds = (long)s.RunTime, ActiveSeconds = s.ActiveSeconds, Streamed = s.Streamed,
                }).ToList(),
            });
        }
        return doc;
    }

    public static string Write(StatsDocument doc) => JsonSerializer.Serialize(doc, Json);

    /// <summary>Reads a stats file. Throws <see cref="InvalidDataException"/> with a message for the user when it isn't one.</summary>
    public static StatsDocument Read(string json)
    {
        StatsDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<StatsDocument>(json, Json);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("This isn't an OmniDeck stats file.");
        }
        if (doc == null || doc.Format != StatsDocument.FormatName) throw new InvalidDataException("This isn't an OmniDeck stats file.");
        if (doc.Version > StatsDocument.CurrentVersion) throw new InvalidDataException("This stats file is from a newer OmniDeck. Update the app to import it.");
        doc.Games ??= new();
        doc.Games.RemoveAll(g => string.IsNullOrWhiteSpace(g.Name));
        return doc;
    }

    /// <summary>
    /// Merges an imported file into the library. Sessions already there (same game, start within a
    /// second) are skipped, so importing the same file twice changes nothing. A game the library doesn't
    /// have is added without a program; a later scan that finds it fills the program in (see
    /// <see cref="GameLibrary.Merge"/>), keeping the history.
    /// </summary>
    public static StatsImportResult MergeInto(List<GameEntry> games, StatsDocument doc)
    {
        int matched = 0, added = 0, sessions = 0;
        foreach (var src in doc.Games)
        {
            var g = games.FirstOrDefault(e => e.Id == src.Id)
                ?? games.FirstOrDefault(e => string.Equals(e.Name.Trim(), src.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (g == null)
            {
                g = new GameEntry { Id = string.IsNullOrEmpty(src.Id) || games.Any(e => e.Id == src.Id) ? Guid.NewGuid().ToString("N") : src.Id, Name = src.Name.Trim(), Source = GameSource.Manual };
                games.Add(g);
                added++;
            }
            else
            {
                matched++;
            }

            long activeAdded = 0;
            foreach (var s in src.Sessions ?? new())
            {
                var start = s.Start.LocalDateTime;
                if (g.Sessions.Any(e => Math.Abs((e.Start - start).TotalSeconds) < 1)) continue;
                g.Sessions.Add(new PlaySession { Start = start, End = s.End.LocalDateTime, RunSeconds = Math.Max(0, s.RunSeconds), ActiveSeconds = Math.Max(0, s.ActiveSeconds), Streamed = s.Streamed });
                activeAdded += Math.Max(0, s.ActiveSeconds);
                sessions++;
            }
            g.Sessions.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (g.Sessions.Count > GameLibrary.MaxSessionsPerGame) g.Sessions.RemoveRange(0, g.Sessions.Count - GameLibrary.MaxSessionsPerGame);
            // Totals: the new sessions' time, and never less than the file's own total (a file with totals only).
            g.PlaytimeSeconds = Math.Max(g.PlaytimeSeconds + activeAdded, src.PlaytimeSeconds);
            var last = src.LastPlayed?.LocalDateTime;
            if (last != null && (g.LastPlayed == null || last > g.LastPlayed)) g.LastPlayed = last;
        }
        return new StatsImportResult(matched, added, sessions);
    }

    private static DateTimeOffset Local(DateTime t) =>
        new(DateTime.SpecifyKind(t, t.Kind == DateTimeKind.Utc ? DateTimeKind.Utc : DateTimeKind.Local));
}
