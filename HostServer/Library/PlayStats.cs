namespace RemoteGameStreamer.Host.Library;

/// <summary>The spans the Stats page ranks games over.</summary>
public enum StatsPeriod { Day, Week, Month, Year }

/// <summary>One game's share of a period: how long its program ran, over how many sessions.</summary>
public sealed record GameTotal(string GameId, string Name, double Seconds, int Sessions, double Share);

/// <summary>
/// One bar of the chart: a session of today (whole, never cut into hours), a day of the week or month, or a month of the year.
/// <paramref name="Games"/> splits it by game, most played first, so the bar can show who filled it.
/// </summary>
public sealed record StatsBucket(string Label, double Seconds, DateTime Start = default, DateTime End = default, IReadOnlyList<GameTotal>? Games = null)
{
    public IReadOnlyList<GameTotal> Games { get; init; } = Games ?? Array.Empty<GameTotal>();
}

/// <summary>Everything the Stats page shows for one period.</summary>
public sealed record PeriodStats(
    StatsPeriod Period,
    DateTime From,
    DateTime To,
    IReadOnlyList<GameTotal> Ranking,
    double TotalSeconds,
    int Sessions,
    double LongestSessionSeconds,
    string? LongestSessionGame,
    double DailyAverageSeconds,
    double PreviousTotalSeconds,
    IReadOnlyList<StatsBucket> Buckets,
    int StreakDays);

/// <summary>A session tagged with its game, the input to <see cref="PlayStats"/>.</summary>
public readonly record struct GameSession(string GameId, string Name, PlaySession Session);

/// <summary>
/// Pure statistics over play sessions. Time is the program's running time (from Windows' process list),
/// so nothing here ever needed to look inside a game. A session that crosses a period's edge (played
/// through midnight, or into a new week) counts only the part inside the period.
/// </summary>
public static class PlayStats
{
    /// <summary>The period containing <paramref name="now"/>: today, this week (from Monday), this month or this year.</summary>
    public static (DateTime From, DateTime To) Range(StatsPeriod period, DateTime now)
    {
        var day = now.Date;
        return period switch
        {
            StatsPeriod.Day => (day, day.AddDays(1)),
            StatsPeriod.Week => WeekOf(day),
            StatsPeriod.Month => (new DateTime(day.Year, day.Month, 1), new DateTime(day.Year, day.Month, 1).AddMonths(1)),
            _ => (new DateTime(day.Year, 1, 1), new DateTime(day.Year + 1, 1, 1)),
        };
    }

    private static (DateTime, DateTime) WeekOf(DateTime day)
    {
        int sinceMonday = ((int)day.DayOfWeek + 6) % 7;
        var monday = day.AddDays(-sinceMonday);
        return (monday, monday.AddDays(7));
    }

    /// <summary>The same span one step back: yesterday, last week, last month or last year.</summary>
    public static (DateTime From, DateTime To) Previous(StatsPeriod period, DateTime now)
    {
        var (from, _) = Range(period, now);
        return Range(period, period switch
        {
            StatsPeriod.Day => from.AddDays(-1),
            StatsPeriod.Week => from.AddDays(-7),
            StatsPeriod.Month => from.AddMonths(-1),
            _ => from.AddYears(-1),
        });
    }

    /// <summary>
    /// Seconds of a session inside [from, to). Running time is spread evenly over the session's span, so a
    /// session with a sleep gap in it isn't counted at full wall-clock length.
    /// </summary>
    public static double SecondsIn(PlaySession s, DateTime from, DateTime to)
    {
        double span = (s.End - s.Start).TotalSeconds;
        if (span <= 0) return s.Start >= from && s.Start < to ? s.RunTime : 0;
        var start = s.Start > from ? s.Start : from;
        var end = s.End < to ? s.End : to;
        if (end <= start) return 0;
        return (end - start).TotalSeconds / span * s.RunTime;
    }

    public static PeriodStats Compute(IReadOnlyCollection<GameSession> sessions, StatsPeriod period, DateTime now)
    {
        var (from, to) = Range(period, now);
        var (prevFrom, prevTo) = Previous(period, now);

        var totals = new Dictionary<string, (string Name, double Seconds, int Sessions)>();
        double longest = 0;
        string? longestGame = null;
        int count = 0;
        double previous = 0;
        foreach (var (id, name, s) in sessions)
        {
            previous += SecondsIn(s, prevFrom, prevTo);
            double inside = SecondsIn(s, from, to);
            if (inside <= 0) continue;
            count++;
            var t = totals.GetValueOrDefault(id, (name, 0, 0));
            totals[id] = (name, t.Seconds + inside, t.Sessions + 1);
            if (inside > longest)
            {
                longest = inside;
                longestGame = name;
            }
        }

        double total = totals.Values.Sum(t => t.Seconds);
        var ranking = totals
            .Select(kv => new GameTotal(kv.Key, kv.Value.Name, kv.Value.Seconds, kv.Value.Sessions, total > 0 ? kv.Value.Seconds / total : 0))
            .OrderByDescending(g => g.Seconds).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // Average over the days of the period so far (today counts as a day).
        var lastDay = now.Date < to ? now.Date : to.AddDays(-1);
        int days = Math.Max(1, (int)(lastDay - from).TotalDays + 1);

        return new PeriodStats(period, from, to, ranking, total, count, longest, longestGame, total / days, previous,
            Buckets(sessions, period, from, to), Streak(sessions, now));
    }

    private static List<StatsBucket> Buckets(IReadOnlyCollection<GameSession> sessions, StatsPeriod period, DateTime from, DateTime to)
    {
        if (period == StatsPeriod.Day) return SessionBuckets(sessions, from, to);
        var edges = new List<(string Label, DateTime Start, DateTime End)>();
        switch (period)
        {
            case StatsPeriod.Week:
                for (int d = 0; d < 7; d++) edges.Add((from.AddDays(d).ToString("ddd"), from.AddDays(d), from.AddDays(d + 1)));
                break;
            case StatsPeriod.Month:
                for (var d = from; d < to; d = d.AddDays(1))
                    edges.Add((d.Day == 1 || d.Day % 5 == 0 ? d.Day.ToString() : "", d, d.AddDays(1)));
                break;
            default:
                for (int m = 0; m < 12; m++) edges.Add((from.AddMonths(m).ToString("MMM"), from.AddMonths(m), from.AddMonths(m + 1)));
                break;
        }
        return edges.Select(e =>
        {
            var games = RankingIn(sessions, e.Start, e.End);
            return new StatsBucket(e.Label, games.Sum(g => g.Seconds), e.Start, e.End, games);
        }).ToList();
    }

    /// <summary>
    /// Today's chart: one bar per session, in the order they started, labelled with the start time. A session
    /// that began yesterday or runs past midnight shows only its part inside today.
    /// </summary>
    private static List<StatsBucket> SessionBuckets(IReadOnlyCollection<GameSession> sessions, DateTime from, DateTime to)
    {
        var bars = new List<StatsBucket>();
        foreach (var (id, name, s) in sessions)
        {
            double inside = SecondsIn(s, from, to);
            if (inside <= 0) continue;
            var start = s.Start > from ? s.Start : from;
            var end = s.End < to ? s.End : to;
            if (end < start) end = start;
            bars.Add(new StatsBucket(ClockFormat.Time(start), inside, start, end, new[] { new GameTotal(id, name, inside, 1, 1) }));
        }
        bars.Sort((a, b) => a.Start.CompareTo(b.Start));
        // Start is how a clicked bar is found again, so two sessions starting together get distinct ones.
        for (int i = 1; i < bars.Count; i++)
            if (bars[i].Start <= bars[i - 1].Start) bars[i] = bars[i] with { Start = bars[i - 1].Start.AddTicks(1) };
        return bars;
    }

    /// <summary>Games ranked by time inside [from, to): what a clicked bar shows beside the chart.</summary>
    public static List<GameTotal> RankingIn(IReadOnlyCollection<GameSession> sessions, DateTime from, DateTime to)
    {
        var totals = new Dictionary<string, (string Name, double Seconds, int Sessions)>();
        foreach (var (id, name, s) in sessions)
        {
            double inside = SecondsIn(s, from, to);
            if (inside <= 0) continue;
            var t = totals.GetValueOrDefault(id, (name, 0, 0));
            totals[id] = (name, t.Seconds + inside, t.Sessions + 1);
        }
        double total = totals.Values.Sum(t => t.Seconds);
        return totals
            .Select(kv => new GameTotal(kv.Key, kv.Value.Name, kv.Value.Seconds, kv.Value.Sessions, total > 0 ? kv.Value.Seconds / total : 0))
            .OrderByDescending(g => g.Seconds).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Days in a row, ending today (or yesterday, if today has no play yet), with at least a minute of play.</summary>
    public static int Streak(IReadOnlyCollection<GameSession> sessions, DateTime now)
    {
        bool Played(DateTime day) => sessions.Sum(s => SecondsIn(s.Session, day, day.AddDays(1))) >= 60;
        var day = now.Date;
        if (!Played(day)) day = day.AddDays(-1);
        int streak = 0;
        while (streak < 3660 && Played(day))
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    /// <summary>"3 h 20 min", "45 min", "Under a minute" or "None".</summary>
    public static string Format(double seconds) => seconds switch
    {
        < 1 => "None",
        < 60 => "Under a minute",
        < 3600 => $"{(int)(seconds / 60)} min",
        _ when seconds % 3600 >= 60 => $"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min",
        _ => $"{(int)(seconds / 3600)} h",
    };
}
