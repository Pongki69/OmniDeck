using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;
using Xunit;

namespace HostServer.Tests;

public class PlayStatsTests
{
    // Wednesday 9 December 2026, 15:00.
    private static readonly DateTime Now = new(2026, 12, 9, 15, 0, 0);

    private static GameSession S(string id, DateTime start, double hours, long? run = null) =>
        new(id, id.ToUpperInvariant(), new PlaySession { Start = start, End = start.AddHours(hours), RunSeconds = run ?? (long)(hours * 3600) });

    [Fact]
    public void Periods_are_today_this_week_from_monday_this_month_and_this_year()
    {
        Assert.Equal((new DateTime(2026, 12, 9), new DateTime(2026, 12, 10)), PlayStats.Range(StatsPeriod.Day, Now));
        Assert.Equal((new DateTime(2026, 12, 7), new DateTime(2026, 12, 14)), PlayStats.Range(StatsPeriod.Week, Now));
        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2027, 1, 1)), PlayStats.Range(StatsPeriod.Month, Now));
        Assert.Equal((new DateTime(2026, 1, 1), new DateTime(2027, 1, 1)), PlayStats.Range(StatsPeriod.Year, Now));
        // Sunday still belongs to the week that started on Monday.
        Assert.Equal(new DateTime(2026, 12, 7), PlayStats.Range(StatsPeriod.Week, new DateTime(2026, 12, 13, 23, 0, 0)).From);
        Assert.Equal((new DateTime(2026, 11, 30), new DateTime(2026, 12, 7)), PlayStats.Previous(StatsPeriod.Week, Now));
    }

    [Fact]
    public void Games_are_ranked_by_running_time_with_their_share()
    {
        var sessions = new[]
        {
            S("a", Now.AddHours(-5), 1),
            S("b", Now.AddHours(-3), 2),
            S("a", Now.AddHours(-1), 0.5),
        };
        var day = PlayStats.Compute(sessions, StatsPeriod.Day, Now);
        Assert.Equal(new[] { "b", "a" }, day.Ranking.Select(r => r.GameId));
        Assert.Equal(7200, day.Ranking[0].Seconds, 3);
        Assert.Equal(2, day.Ranking[1].Sessions);
        Assert.Equal(7200.0 / 12600, day.Ranking[0].Share, 3);
        Assert.Equal(12600, day.TotalSeconds, 3);
        Assert.Equal(3, day.Sessions);
        Assert.Equal("B", day.LongestSessionGame);
    }

    [Fact]
    public void Each_bar_knows_which_games_filled_it_so_a_click_can_rank_that_day()
    {
        var sessions = new[]
        {
            S("a", new DateTime(2026, 12, 8, 10, 0, 0), 1),
            S("b", new DateTime(2026, 12, 8, 12, 0, 0), 2),
            S("a", new DateTime(2026, 12, 9, 10, 0, 0), 3),
        };
        var tuesday = PlayStats.Compute(sessions, StatsPeriod.Week, Now).Buckets[1];
        Assert.Equal(new DateTime(2026, 12, 8), tuesday.Start);
        Assert.Equal(new DateTime(2026, 12, 9), tuesday.End);
        Assert.Equal(new[] { "b", "a" }, tuesday.Games.Select(g => g.GameId)); // b led on Tuesday, though a leads the week
        Assert.Equal(10800, tuesday.Seconds, 3);
        Assert.Equal(2.0 / 3, tuesday.Games[0].Share, 3);
    }

    [Fact]
    public void A_session_through_midnight_is_split_between_the_days()
    {
        var late = S("a", new DateTime(2026, 12, 8, 23, 0, 0), 2); // 23:00 → 01:00
        Assert.Equal(3600, PlayStats.SecondsIn(late.Session, new DateTime(2026, 12, 9), new DateTime(2026, 12, 10)), 3);
        Assert.Equal(3600, PlayStats.SecondsIn(late.Session, new DateTime(2026, 12, 8), new DateTime(2026, 12, 9)), 3);
    }

    [Fact]
    public void A_sleep_gap_inside_a_session_is_not_counted()
    {
        // Open for 10 hours, but the PC slept for 8 of them: 2 hours of running time.
        var s = S("a", Now.AddHours(-10), 10, run: 7200);
        Assert.Equal(7200, PlayStats.Compute(new[] { s }, StatsPeriod.Day, Now).TotalSeconds, 3);
    }

    [Fact]
    public void Older_sessions_without_run_time_use_start_to_end()
    {
        var old = new PlaySession { Start = Now.AddHours(-2), End = Now.AddHours(-1), ActiveSeconds = 1200 };
        Assert.Equal(3600, old.RunTime, 3);
    }

    [Fact]
    public void Week_chart_has_a_bar_per_day_and_the_change_is_against_last_week()
    {
        var sessions = new[] { S("a", new DateTime(2026, 12, 8, 10, 0, 0), 1), S("a", new DateTime(2026, 12, 1, 10, 0, 0), 2) };
        var week = PlayStats.Compute(sessions, StatsPeriod.Week, Now);
        Assert.Equal(7, week.Buckets.Count);
        Assert.Equal(3600, week.Buckets[1].Seconds, 3); // Tuesday
        Assert.Equal(7200, week.PreviousTotalSeconds, 3);
        Assert.Equal(12, PlayStats.Compute(sessions, StatsPeriod.Year, Now).Buckets.Count);
        Assert.Empty(PlayStats.Compute(sessions, StatsPeriod.Day, Now).Buckets); // nothing today, so no session bars
        Assert.Equal(31, PlayStats.Compute(sessions, StatsPeriod.Month, Now).Buckets.Count);
    }

    [Fact]
    public void Today_chart_has_one_whole_bar_per_session_not_one_per_hour()
    {
        var sessions = new[]
        {
            S("b", new DateTime(2026, 12, 9, 13, 10, 0), 1.5),  // 13:10 to 14:40, crosses two hours
            S("a", new DateTime(2026, 12, 8, 23, 0, 0), 2),     // from yesterday: only 00:00 to 01:00 is today
            S("a", new DateTime(2026, 12, 7, 10, 0, 0), 1),     // not today
        };
        var bars = PlayStats.Compute(sessions, StatsPeriod.Day, Now).Buckets;
        Assert.Equal(2, bars.Count);
        Assert.Equal("12:00 AM", bars[0].Label);
        Assert.Equal(3600, bars[0].Seconds, 3);
        Assert.Equal("1:10 PM", bars[1].Label);
        Assert.Equal(5400, bars[1].Seconds, 3);
        Assert.Equal(new DateTime(2026, 12, 9, 14, 40, 0), bars[1].End);
        Assert.Equal("b", Assert.Single(bars[1].Games).GameId);
    }

    [Fact]
    public void Streak_counts_days_in_a_row_and_today_may_still_be_empty()
    {
        var sessions = new[]
        {
            S("a", new DateTime(2026, 12, 8, 20, 0, 0), 1),
            S("a", new DateTime(2026, 12, 7, 20, 0, 0), 1),
            S("a", new DateTime(2026, 12, 5, 20, 0, 0), 1), // gap on the 6th ends the streak
        };
        Assert.Equal(2, PlayStats.Streak(sessions, Now));
        Assert.Equal(0, PlayStats.Streak(Array.Empty<GameSession>(), Now));
    }

    [Fact]
    public void Durations_read_naturally()
    {
        Assert.Equal("None", PlayStats.Format(0));
        Assert.Equal("Under a minute", PlayStats.Format(30));
        Assert.Equal("45 min", PlayStats.Format(2700));
        Assert.Equal("3 h", PlayStats.Format(10800));
        Assert.Equal("3 h 20 min", PlayStats.Format(12000));
    }

    [Fact]
    public void The_tracker_records_running_time_even_while_play_is_paused()
    {
        var acc = new PlaytimeAccumulator();
        var rules = new TrackingRules { PauseWhenUnfocused = true };
        var t = Now;
        acc.Tick(t, new[] { new GameObservation("a", Focused: false) }, idle: false, streaming: false, rules);
        for (int i = 0; i < 10; i++)
        {
            t = t.AddSeconds(3);
            acc.Tick(t, new[] { new GameObservation("a", Focused: false) }, idle: false, streaming: false, rules);
        }
        var (ended, _) = acc.Tick(t.AddSeconds(3), Array.Empty<GameObservation>(), false, false, rules);
        var s = Assert.Single(ended).Session;
        Assert.Equal(30, s.RunSeconds);
        Assert.Equal(0, s.ActiveSeconds); // unfocused: not "play", but the program ran
    }

    [Fact]
    public void Chart_colour_hex_codes_are_read_in_the_usual_forms()
    {
        Assert.True(RemoteGameStreamer.Host.UI.HexColor.TryParse("#33aaff", out var c));
        Assert.Equal("#33AAFF", RemoteGameStreamer.Host.UI.HexColor.Format(c));
        Assert.True(RemoteGameStreamer.Host.UI.HexColor.TryParse("3AF", out c));
        Assert.Equal("#33AAFF", RemoteGameStreamer.Host.UI.HexColor.Format(c));
        Assert.False(RemoteGameStreamer.Host.UI.HexColor.TryParse("#33AAF", out _));
        Assert.False(RemoteGameStreamer.Host.UI.HexColor.TryParse("blue", out _));
        Assert.False(RemoteGameStreamer.Host.UI.HexColor.TryParse(null, out _));
    }

    [Fact]
    public void Colour_picker_maths_round_trips_every_kind_of_colour()
    {
        foreach (var hex in new[] { "#00B050", "#FF0000", "#5B9DFF", "#FFFFFF", "#000000", "#808080", "#FF6B9A", "#F5E663" })
        {
            Assert.True(RemoteGameStreamer.Host.UI.HexColor.TryParse(hex, out var c));
            var (h, s, v) = RemoteGameStreamer.Host.UI.GameColorSheet.ToHsv(c);
            Assert.Equal(hex, RemoteGameStreamer.Host.UI.HexColor.Format(RemoteGameStreamer.Host.UI.GameColorSheet.FromHsv(h, s, v)));
        }
        // A grey keeps the hue it is given, so the hue bar doesn't jump when the colour is dragged to grey.
        Assert.Equal(200, RemoteGameStreamer.Host.UI.GameColorSheet.ToHsv(System.Windows.Media.Colors.Gray, keepHue: 200).H);
    }
}
