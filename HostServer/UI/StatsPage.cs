using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Stats: how long each game ran today, this week, this month and this year, ranked, with totals, the
/// daily average, the longest session, the play streak and a chart. Time comes from Windows' list of
/// running programs, the same list Task Manager shows, so OmniDeck never touches a game to count it.
/// </summary>
public sealed class StatsPage : UserControl
{
    private const double ChartHeight = 170;

    private readonly AppServices _app;
    private readonly Dictionary<StatsPeriod, RadioButton> _periods = new();
    private readonly AdaptiveTilePanel _tiles = new() { MinItemWidth = 170, Spacing = 16, MaxColumns = 5 };
    private readonly Dictionary<string, (TextBlock Value, TextBlock Note)> _tileText = new();
    private readonly TextBlock _chartTitle = new() { Foreground = Forms.Res("Text"), FontSize = 18, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _chartNote = new() { Foreground = Forms.Res("Muted"), FontSize = 13, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Grid _chart = new() { Height = ChartHeight + 26 + 18, Margin = new Thickness(0, 10, 0, 0) }; // 18: room for the top scale label
    private readonly WrapPanel _legend = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _wholePeriod = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(8, -4, -8, 0), VerticalAlignment = VerticalAlignment.Top };
    private List<GameSession> _sessions = new();
    private Dictionary<string, GameEntry> _games = new();
    private PeriodStats? _stats;
    /// <summary>The bar clicked in the chart (its start), whose games the ranking shows. Null shows the whole period.</summary>
    private DateTime? _selected;
    private readonly Dictionary<string, Brush> _gameColors = new();
    private readonly Dictionary<string, Color> _gameColorValues = new();

    /// <summary>Game colours in the chart and its legend: the accent for the leader, then hues that tell apart on the dark cards.</summary>
    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x5B, 0x9D, 0xFF), Color.FromRgb(0xFF, 0xB5, 0x47), Color.FromRgb(0xFF, 0x6B, 0x9A),
        Color.FromRgb(0xB4, 0x8C, 0xFF), Color.FromRgb(0x4F, 0xD1, 0xC5), Color.FromRgb(0xF5, 0xE6, 0x63),
    };
    private readonly StackPanel _ranking = new();
    private readonly TextBlock _rankingTitle = new() { Foreground = Forms.Res("Text"), FontSize = 18, FontWeight = FontWeights.SemiBold };
    private readonly Grid _lower = new() { Margin = new Thickness(0, 22, 0, 0) };
    private readonly Border _chartCard, _rankCard;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private StatsPeriod _period = StatsPeriod.Week;
    private bool _compact;
    private bool _firstShow = true;

    /// <summary>A ranked game was chosen: open its page in the library.</summary>
    public event Action<GameEntry>? OpenGameRequested;

    public StatsPage(AppServices app)
    {
        _app = app;
        Focusable = false;

        var headline = new DockPanel { Margin = new Thickness(0, 6, 0, 20) };
        var note = new TextBlock { Text = "Counted from the window in front · Anti-cheat safe", Foreground = Forms.Res("Muted"), FontSize = 14, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 8, 5) };
        // The stats file: keep a copy, or bring history from another PC or the phone.
        var transfer = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 0, 0) };
        var exportButton = new Button { Content = "Export", Style = Forms.StyleOf("Ghost"), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Save every game and session to a JSON file" };
        exportButton.Click += (_, _) => StatsTransfer.Export(Window.GetWindow(this), _app);
        var importButton = new Button { Content = "Import", Style = Forms.StyleOf("Ghost"), ToolTip = "Add the history from a saved stats file" };
        importButton.Click += (_, _) => StatsTransfer.Import(Window.GetWindow(this), _app);
        transfer.Children.Add(exportButton);
        transfer.Children.Add(importButton);
        DockPanel.SetDock(transfer, Dock.Right);
        headline.Children.Add(transfer);
        DockPanel.SetDock(note, Dock.Right);
        headline.Children.Add(note);
        headline.Children.Add(new TextBlock { Text = "Your playtime, ranked.", Foreground = Forms.Res("Text"), FontSize = 30, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });

        var periodBar = new WrapPanel { Margin = new Thickness(-4, 0, 0, 18) };
        foreach (var (period, label) in new[] { (StatsPeriod.Day, "Today"), (StatsPeriod.Week, "This week"), (StatsPeriod.Month, "This month"), (StatsPeriod.Year, "This year") })
        {
            var tab = new RadioButton { Content = label, Style = Forms.StyleOf("Tab"), GroupName = "StatsPeriod", Margin = new Thickness(0, 0, 6, 0), IsChecked = period == _period };
            tab.Checked += (_, _) => ShowPeriod(period);
            _periods[period] = tab;
            periodBar.Children.Add(tab);
        }

        foreach (var caption in new[] { "TOTAL PLAYTIME", "SESSIONS", "DAILY AVERAGE", "LONGEST SESSION", "STREAK" })
            _tiles.Children.Add(Tile(caption));

        var chartHead = new DockPanel();
        var colorPicker = ColoursButton();
        DockPanel.SetDock(colorPicker, Dock.Right);
        chartHead.Children.Add(colorPicker);
        chartHead.Children.Add(_chartTitle);
        _chartCard = new Border { Style = Forms.StyleOf("CardBorder"), Padding = new Thickness(26, 22, 26, 20), Child = Stack(chartHead, _chartNote, _chart, _legend) };
        _wholePeriod.Style = Forms.StyleOf("Ghost");
        _wholePeriod.Click += (_, _) => Select(null);
        var rankHead = new DockPanel();
        DockPanel.SetDock(_wholePeriod, Dock.Right);
        rankHead.Children.Add(_wholePeriod);
        rankHead.Children.Add(_rankingTitle);
        _rankCard = new Border { Style = Forms.StyleOf("CardBorder"), Padding = new Thickness(22, 22, 22, 16), Child = Stack(rankHead, _ranking) };
        _lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) });
        _lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        _lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        _lower.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _lower.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(_rankCard, 2);
        _lower.Children.Add(_chartCard);
        _lower.Children.Add(_rankCard);

        var how = new Border
        {
            Background = Forms.Res("AccentContainer"), BorderBrush = new SolidColorBrush(Theme.A(0x33)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(26, 20, 26, 20), Margin = new Thickness(0, 22, 0, 0),
            Child = Stack(
                new TextBlock { Text = "HOW IT'S MEASURED", Foreground = Forms.Res("AccentText"), FontSize = 11.5, FontWeight = FontWeights.Bold },
                new TextBlock
                {
                    Text = "Windows tells OmniDeck when the window in front changes. OmniDeck then asks only for that program's path, with the " +
                           "same limited right Task Manager uses, and counts the time until the next switch. It never reads a game's memory, " +
                           "injects anything or hooks into a game, so anti-cheat has nothing to flag. Idle time and sleep aren't counted.",
                    Foreground = Forms.Res("TabText"), FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
                }),
        };

        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 24) };
        foreach (var e in new UIElement[] { headline, periodBar, _tiles, _lower, how }) page.Children.Add(e);
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        _timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Refresh();
                _timer.Start();
            }
            else _timer.Stop();
        };
        _app.Library.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(); });
    }

    /// <summary>Opens the colour picker; Save stores each game's colour and redraws the page.</summary>
    private Button ColoursButton()
    {
        var button = new Button { Style = Forms.StyleOf("Ghost"), Content = Forms.IconText("", "Colours"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -12, 0), ToolTip = "Choose each game's colour in the chart" };
        button.Click += (_, _) => OpenColors(null);
        return button;
    }

    /// <summary>Shows a sheet over the window (set by the main window), and closes it.</summary>
    public Action<FrameworkElement, FrameworkElement?>? ShowSheet { get; set; }
    public Action? CloseSheet { get; set; }

    /// <summary>The colour picker, on <paramref name="gameId"/> or the top game. Lists this period's games, then every other game played.</summary>
    private void OpenColors(string? gameId)
    {
        if (ShowSheet == null || CloseSheet == null) return;
        var ids = (_stats?.Ranking.Select(r => (r.GameId, r.Name)) ?? Enumerable.Empty<(string, string)>()).ToList();
        foreach (var g in _games.Values.Where(g => g.Sessions.Count > 0).OrderByDescending(g => g.PlaytimeSeconds))
            if (ids.All(i => i.Item1 != g.Id)) ids.Add((g.Id, g.Name));
        if (ids.Count == 0)
        {
            Toast.Show("Play a game first: its colour can be chosen here once it has time on the chart");
            return;
        }
        var items = ids.Select((g, i) =>
        {
            var (color, fallback, custom) = ColorOf(g.Item1, i);
            return new GameColorSheet.Item(g.Item1, g.Item2, color, fallback, custom);
        }).ToList();
        var sheet = new GameColorSheet(items, gameId, SaveColors, () => CloseSheet());
        ShowSheet(sheet, sheet.FirstFocus);
    }

    private void SaveColors(IReadOnlyDictionary<string, Color?> changed)
    {
        var map = _app.Settings.Current.GameColors;
        foreach (var (id, c) in changed)
        {
            if (c is { } color) map[id] = HexColor.Format(color);
            else map.Remove(id);
        }
        _app.Settings.Save();
        Refresh();
    }

    /// <summary>A game's colour at <paramref name="rank"/> (0 = most played): its own if chosen, otherwise the default for its rank.</summary>
    private (Color Color, Color Default, bool Custom) ColorOf(string gameId, int rank)
    {
        var s = _app.Settings.Current;
        Color fallback = rank == 0 ? (HexColor.TryParse(s.ChartColor, out var main) ? main : Theme.Accent)
            : rank <= Palette.Length ? Palette[rank - 1]
            : (Forms.Res("Dim") as SolidColorBrush)?.Color ?? Colors.Gray;
        return s.GameColors.TryGetValue(gameId, out var hex) && HexColor.TryParse(hex, out var own) ? (own, fallback, true) : (fallback, fallback, false);
    }

    private static StackPanel Stack(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    private Border Tile(string caption)
    {
        var value = new TextBlock { Text = "—", Foreground = Forms.Res("AccentText"), FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var note = new TextBlock { Foreground = Forms.Res("Muted"), FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _tileText[caption] = (value, note);
        return new Border { Style = Forms.StyleOf("CardBorder"), Padding = new Thickness(20, 18, 20, 18), Child = Stack(new TextBlock { Text = caption, Style = Forms.StyleOf("Caption") }, value, note) };
    }

    public void SetCompact(bool compact)
    {
        _compact = compact;
        _lower.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 22);
        _lower.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(5, GridUnitType.Star);
        Grid.SetColumn(_rankCard, compact ? 0 : 2);
        Grid.SetRow(_rankCard, compact ? 1 : 0);
        _rankCard.Margin = compact ? new Thickness(0, 22, 0, 0) : new Thickness(0);
    }

    /// <summary>View / LB-RB style paging through Today, This week, This month and This year.</summary>
    public void CyclePeriod(int step)
    {
        var all = Enum.GetValues<StatsPeriod>();
        var next = all[(Array.IndexOf(all, _period) + step + all.Length) % all.Length];
        _periods[next].IsChecked = true;
    }

    private void ShowPeriod(StatsPeriod period)
    {
        _period = period;
        _selected = null;
        Refresh(animate: true);
    }

    private void Refresh() => Refresh(animate: false);

    private void Refresh(bool animate)
    {
        var games = _app.Library.Snapshot().ToDictionary(g => g.Id);
        var sessions = new List<GameSession>();
        foreach (var g in games.Values)
            foreach (var s in g.Sessions) sessions.Add(new GameSession(g.Id, g.Name, s));
        foreach (var (id, s) in _app.Tracker.OpenSessions()) // the game being played counts straight away
            if (games.TryGetValue(id, out var g)) sessions.Add(new GameSession(id, g.Name, s));

        var stats = PlayStats.Compute(sessions, _period, DateTime.Now);
        _sessions = sessions;
        _games = games;
        _stats = stats;
        // Each game keeps one colour for the period, by its rank: the leader in the accent.
        _gameColors.Clear();
        _gameColorValues.Clear();
        for (int i = 0; i < stats.Ranking.Count; i++)
        {
            var id = stats.Ranking[i].GameId;
            var (color, _, custom) = ColorOf(id, i);
            _gameColorValues[id] = color;
            // The default leader and the games past the palette keep the theme's own brushes, so they follow a theme change.
            bool themed = !custom && ((i == 0 && !HexColor.TryParse(_app.Settings.Current.ChartColor, out _)) || i > Palette.Length);
            _gameColors[id] = !themed ? new SolidColorBrush(color) : i == 0 ? Forms.Res("Accent") : Forms.Res("Dim");
        }
        if (_selected is { } picked && stats.Buckets.All(b => b.Start != picked)) _selected = null;
        string span = _period switch
        {
            StatsPeriod.Day => "yesterday",
            StatsPeriod.Week => "last week",
            StatsPeriod.Month => "last month",
            _ => "last year",
        };

        SetTile("TOTAL PLAYTIME", PlayStats.Format(stats.TotalSeconds), Change(stats.TotalSeconds, stats.PreviousTotalSeconds, span));
        SetTile("SESSIONS", stats.Sessions.ToString(), stats.Ranking.Count == 1 ? "1 game" : $"{stats.Ranking.Count} games");
        SetTile("DAILY AVERAGE", PlayStats.Format(stats.DailyAverageSeconds), _period == StatsPeriod.Day ? "Today so far" : "Per day so far");
        SetTile("LONGEST SESSION", PlayStats.Format(stats.LongestSessionSeconds), stats.LongestSessionGame ?? "No sessions yet");
        SetTile("STREAK", stats.StreakDays == 1 ? "1 day" : $"{stats.StreakDays} days", stats.StreakDays > 0 ? "Days in a row with play" : "Play today to start one");

        _chartTitle.Text = _period switch
        {
            StatsPeriod.Day => "Today, session by session",
            StatsPeriod.Week => "This week, day by day",
            StatsPeriod.Month => $"{stats.From:MMMM}, day by day",
            _ => $"{stats.From:yyyy}, month by month",
        };
        _chartNote.Text = $"{stats.From:d MMM} – {stats.To.AddDays(-1):d MMM yyyy}";
        ShowChart(stats.Buckets, animate);
        ShowLegend(stats.Ranking);
        ShowSelection(animate || _firstShow);
        _firstShow = false;
        if (animate) Motion.Stagger(_tiles, stepMs: 40, startMs: 0);
    }

    private void SetTile(string caption, string value, string note)
    {
        var (v, n) = _tileText[caption];
        v.Text = value;
        n.Text = note;
    }

    private static string Change(double now, double before, string span)
    {
        if (before < 60) return now < 60 ? $"Nothing {span} either" : $"Up from nothing {span}";
        double pct = (now - before) / before * 100;
        return Math.Abs(pct) < 1 ? $"Same as {span}" : $"{(pct > 0 ? "+" : "−")}{Math.Abs(pct):0}% vs {span}";
    }

    /// <summary>Picks a bar (null: the whole period) and shows its games beside the chart.</summary>
    private void Select(DateTime? start)
    {
        _selected = start;
        if (_stats != null) ShowChart(_stats.Buckets, animate: false);
        ShowSelection(animate: true);
    }

    private void ShowSelection(bool animate)
    {
        if (_stats == null) return;
        var bucket = _selected is { } start ? _stats.Buckets.FirstOrDefault(b => b.Start == start) : null;
        if (bucket == null)
        {
            _rankingTitle.Text = _period switch
            {
                StatsPeriod.Day => "Top games today",
                StatsPeriod.Week => "Top games this week",
                StatsPeriod.Month => "Top games this month",
                _ => "Top games this year",
            };
            _wholePeriod.Visibility = Visibility.Collapsed;
            ShowRanking(_stats.Ranking, _games, animate);
            return;
        }
        _rankingTitle.Text = "Top games " + BucketName(bucket);
        _wholePeriod.Content = _period switch
        {
            StatsPeriod.Day => "All day",
            StatsPeriod.Week => "All week",
            StatsPeriod.Month => "All month",
            _ => "All year",
        };
        _wholePeriod.Visibility = Visibility.Visible;
        ShowRanking(bucket.Games, _games, animate);
    }

    /// <summary>"on Sat 6 Dec", "from 2:00 PM to 3:00 PM", "in March".</summary>
    private string BucketName(StatsBucket b) => _period switch
    {
        StatsPeriod.Day => $"from {ClockFormat.Time(b.Start)} to {ClockFormat.Time(b.End)}",
        StatsPeriod.Year => $"in {b.Start:MMMM}",
        _ => $"on {b.Start:ddd d MMM}",
    };

    /// <summary>A round time for the top of the chart's scale, so its lines read "1 h", "30 min" and so on.</summary>
    private static double NiceCeiling(double seconds)
    {
        foreach (double step in new double[] { 600, 900, 1800, 3600, 7200, 10800, 14400, 21600, 28800, 43200, 86400, 172800, 360000, 720000, 1440000 })
            if (seconds <= step) return step;
        return Math.Ceiling(seconds / 1440000) * 1440000;
    }

    private void ShowLegend(IReadOnlyList<GameTotal> ranking)
    {
        _legend.Children.Clear();
        // Games with a colour of their own, plus the palette's; the rest share grey and are counted.
        var custom = _app.Settings.Current.GameColors;
        var shown = ranking.Where((g, i) => i <= Palette.Length || custom.ContainsKey(g.GameId)).ToList();
        foreach (var g in shown)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal };
            item.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = _gameColors[g.GameId], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            item.Children.Add(new TextBlock { Text = g.Name, Foreground = Forms.Res("TabText"), FontSize = 12, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
            // Each entry opens the colour picker on its game.
            var pick = new Button { Style = Forms.StyleOf("Ghost"), Content = item, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(-6, 2, 10, 0), ToolTip = $"Change {g.Name}'s colour" };
            string id = g.GameId;
            pick.Click += (_, _) => OpenColors(id);
            _legend.Children.Add(pick);
        }
        if (ranking.Count > shown.Count)
            _legend.Children.Add(new TextBlock { Text = $"+{ranking.Count - shown.Count} more", Foreground = Forms.Res("Muted"), FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
        _legend.Visibility = ranking.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A bar's tooltip: when, the total, and each game's part, so it's clear who filled it.</summary>
    private object BarTip(StatsBucket b)
    {
        var tip = new StackPanel { MinWidth = 180 };
        tip.Children.Add(new TextBlock { Text = char.ToUpper(BucketName(b)[0]) + BucketName(b)[1..], FontWeight = FontWeights.SemiBold });
        tip.Children.Add(new TextBlock { Text = PlayStats.Format(b.Seconds) + " played", Margin = new Thickness(0, 2, 0, 6), Opacity = 0.8 });
        foreach (var g in b.Games.Take(8))
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var swatch = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = _gameColors.GetValueOrDefault(g.GameId) ?? Forms.Res("Dim"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var time = new TextBlock { Text = PlayStats.Format(g.Seconds), Margin = new Thickness(14, 0, 0, 0) };
            DockPanel.SetDock(swatch, Dock.Left);
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(swatch);
            row.Children.Add(time);
            row.Children.Add(new TextBlock { Text = g.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 });
            tip.Children.Add(row);
        }
        if (b.Seconds > 0) tip.Children.Add(new TextBlock { Text = "Click to see this in the ranking", FontSize = 11, Opacity = 0.6, Margin = new Thickness(0, 6, 0, 0) });
        return tip;
    }

    private void ShowChart(IReadOnlyList<StatsBucket> buckets, bool animate)
    {
        _chart.Children.Clear();
        _chart.ColumnDefinitions.Clear();
        double max = NiceCeiling(Math.Max(60, buckets.Count == 0 ? 0 : buckets.Max(b => b.Seconds)));

        // The time scale: a line at half and at the top, labelled, behind the bars.
        foreach (double share in new[] { 0.5, 1.0 })
        {
            var line = new Border { Height = 1, Background = Forms.Res("Rim"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 26 + share * ChartHeight) };
            var mark = new TextBlock { Text = PlayStats.Format(max * share), Foreground = Forms.Res("Dim"), FontSize = 11, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 28 + share * ChartHeight) };
            Grid.SetColumnSpan(line, Math.Max(1, buckets.Count));
            Grid.SetColumnSpan(mark, Math.Max(1, buckets.Count));
            Panel.SetZIndex(line, -1);
            _chart.Children.Add(line);
            _chart.Children.Add(mark);
        }

        for (int i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            _chart.ColumnDefinitions.Add(new ColumnDefinition());
            double height = b.Seconds <= 0 ? 3 : Math.Max(6, b.Seconds / max * ChartHeight);
            bool picked = _selected == b.Start && b.Seconds > 0;

            // Stacked by game, the period's leader at the bottom, each in its colour.
            var stack = new Grid();
            var parts = b.Games.OrderBy(g => _stats?.Ranking.ToList().FindIndex(r => r.GameId == g.GameId) ?? 0).Reverse().ToList();
            for (int k = 0; k < parts.Count; k++)
            {
                stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(parts[k].Seconds, 1), GridUnitType.Star) });
                var seg = new Border { Background = _gameColors.GetValueOrDefault(parts[k].GameId) ?? Forms.Res("AccentSoft") };
                Grid.SetRow(seg, k);
                stack.Children.Add(seg);
            }
            var bar = new Border
            {
                Height = height, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(buckets.Count > 14 ? 1.5 : 5, 0, buckets.Count > 14 ? 1.5 : 5, 26),
                CornerRadius = new CornerRadius(4, 4, 1, 1), ClipToBounds = true,
                Background = b.Seconds <= 0 ? Forms.Res("CardRaised") : Brushes.Transparent,
                Child = b.Seconds > 0 ? stack : null,
                ToolTip = BarTip(b),
                Opacity = _selected != null && !picked && b.Seconds > 0 ? 0.45 : 1,
                BorderBrush = picked ? Forms.Res("Text") : null,
                BorderThickness = picked ? new Thickness(1.5) : new Thickness(0),
                Cursor = b.Seconds > 0 ? System.Windows.Input.Cursors.Hand : null,
            };
            ToolTipService.SetInitialShowDelay(bar, 80);
            ToolTipService.SetShowDuration(bar, 20000);
            if (b.Seconds > 0)
            {
                var start = b.Start;
                // A wide invisible hit area, so thin bars in the month view are easy to click.
                var hit = new Border { Background = Brushes.Transparent, ToolTip = BarTip(b), Cursor = System.Windows.Input.Cursors.Hand }; // its own tip: one element can't sit in two
                ToolTipService.SetInitialShowDelay(hit, 80);
                ToolTipService.SetShowDuration(hit, 20000);
                hit.MouseLeftButtonUp += (_, _) => Select(_selected == start ? null : start);
                bar.MouseLeftButtonUp += (_, _) => Select(_selected == start ? null : start);
                Grid.SetColumn(hit, i);
                _chart.Children.Add(hit);
            }
            var label = new TextBlock { Text = b.Label, Foreground = Forms.Res("Muted"), FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetColumn(bar, i);
            Grid.SetColumn(label, i);
            _chart.Children.Add(bar);
            _chart.Children.Add(label);
            if (animate && Motion.Enabled && b.Seconds > 0)
                bar.BeginAnimation(HeightProperty, new DoubleAnimation(3, height, TimeSpan.FromMilliseconds(420))
                {
                    BeginTime = TimeSpan.FromMilliseconds(i * (buckets.Count > 14 ? 8 : 30)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
        }
    }

    private void ShowRanking(IReadOnlyList<GameTotal> ranking, IReadOnlyDictionary<string, GameEntry> games, bool animate)
    {
        _ranking.Children.Clear();
        if (ranking.Count == 0)
        {
            _ranking.Children.Add(EmptyRanking());
            return;
        }
        double best = ranking[0].Seconds;
        int rank = 0;
        foreach (var g in ranking.Take(10))
        {
            rank++;
            games.TryGetValue(g.GameId, out var entry);
            _ranking.Children.Add(RankRow(rank, g, entry, best, animate));
        }
        _ranking.Children.Add(Scale(best));
    }

    /// <summary>A friendly placeholder when nothing ran in the period: three ghost bars and a hint.</summary>
    private static UIElement EmptyRanking()
    {
        var ghosts = new StackPanel { Margin = new Thickness(0, 18, 0, 0), Opacity = 0.55 };
        foreach (var share in new[] { 1.0, 0.68, 0.4 })
        {
            var track = new Grid { Height = 14, Margin = new Thickness(0, 0, 0, 12) };
            var bar = new Border { CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left, Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(1) };
            track.SizeChanged += (_, e) => bar.Width = e.NewSize.Width * share;
            track.Children.Add(bar);
            ghosts.Children.Add(track);
        }
        return Stack(
            ghosts,
            new TextBlock { Text = "No play in this period yet.", Foreground = Forms.Res("Text"), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) },
            new TextBlock { Text = "Launch a game from your library, or start it any way you like. OmniDeck notices it running and the bars fill in here.", Foreground = Forms.Res("Muted"), FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
    }

    /// <summary>Time marks under the bars: 0, half and the leader's time, so bar length reads as hours.</summary>
    private static UIElement Scale(double best)
    {
        var grid = new Grid { Margin = new Thickness(RankIndent, 10, 0, 0) };
        grid.Children.Add(new Border { Height = 1, Background = Forms.Res("Rim"), VerticalAlignment = VerticalAlignment.Top });
        foreach (var (text, align) in new[] { ("0", HorizontalAlignment.Left), (PlayStats.Format(best / 2), HorizontalAlignment.Center), (PlayStats.Format(best), HorizontalAlignment.Right) })
            grid.Children.Add(new TextBlock { Text = text, Foreground = Forms.Res("Dim"), FontSize = 11.5, HorizontalAlignment = align, Margin = new Thickness(0, 6, 0, 0) });
        return grid;
    }

    /// <summary>Rank number and cover take this much room on the left; the bars and scale start after it.</summary>
    private const double RankIndent = 30 + 40 + 12;

    private Button RankRow(int rank, GameTotal g, GameEntry? entry, double best, bool animate)
    {
        bool leader = rank == 1;
        var number = new TextBlock
        {
            Text = rank.ToString(), Width = 30, FontSize = leader ? 19 : 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Forms.Res(leader ? "AccentText" : rank <= 3 ? "TabText" : "Dim"),
        };
        var art = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 12, 0), Background = Forms.Res("CardRaised"), VerticalAlignment = VerticalAlignment.Center };
        if (entry != null && CoverImages.Brush(entry.CoverPath, entry.CoverCrop, 1.0, baseWidth: 120) is { } cover) art.Background = cover;

        // Line 1: name, then sessions and share. Line 2: the bar, with the time printed just past its end.
        var name = new TextBlock { Text = g.Name, Foreground = Forms.Res("Text"), FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock { Text = $"{g.Sessions} session{(g.Sessions == 1 ? "" : "s")} · {g.Share:P0}", Foreground = Forms.Res("Muted"), FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(detail, Dock.Right);
        head.Children.Add(detail);
        head.Children.Add(name);

        // The bar takes the game's chart colour: full and glowing for the leader, softer below it.
        var c = _gameColorValues.TryGetValue(g.GameId, out var own) ? own : Theme.Accent;
        var time = new TextBlock { Text = PlayStats.Format(g.Seconds), Foreground = leader ? new SolidColorBrush(c) : Forms.Res("Text"), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        var fill = new Border
        {
            Height = 14, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left,
            Background = leader
                ? new LinearGradientBrush(Theme.Mix(c, Colors.Black, 0.12), c, 0)
                : new LinearGradientBrush(Color.FromArgb(0x99, c.R, c.G, c.B), Color.FromArgb(0xD9, c.R, c.G, c.B), 0),
        };
        if (leader) fill.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = c, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.35 };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        bar.Children.Add(fill);
        bar.Children.Add(time);
        var track = new Grid { Margin = new Thickness(0, 7, 0, 0) };
        track.Children.Add(new Border { Height = 14, CornerRadius = new CornerRadius(7), Background = Forms.Res("CardRaised"), Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
        bool grown = false;
        track.SizeChanged += (_, e) =>
        {
            // Leave room for the time label at the end of the longest bar.
            double width = Math.Max(14, (e.NewSize.Width - 78) * (best > 0 ? g.Seconds / best : 0));
            if (animate && !grown) Motion.GrowWidth(fill, width, delayMs: 60 + rank * 45);
            else fill.Width = width;
            grown = true;
        };
        track.Children.Add(bar);
        bar.Margin = new Thickness(0);

        var text = Stack(head, track);
        var row = new DockPanel();
        DockPanel.SetDock(number, Dock.Left);
        DockPanel.SetDock(art, Dock.Left);
        row.Children.Add(number);
        row.Children.Add(art);
        row.Children.Add(text);

        var button = new Button { Style = Forms.StyleOf("MenuRow"), Content = row, Padding = new Thickness(10, 9, 12, 9), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(-10, 2, -10, 0) };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{rank}. {g.Name}, {PlayStats.Format(g.Seconds)}");
        button.ToolTip = $"{g.Name}: {PlayStats.Format(g.Seconds)} over {g.Sessions} session{(g.Sessions == 1 ? "" : "s")}";
        if (entry != null) button.Click += (_, _) => OpenGameRequested?.Invoke(entry);
        return button;
    }
}

/// <summary>Hex colour codes typed by the user: "#33AAFF", "33aaff" or the short "#3AF".</summary>
public static class HexColor
{
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string hex = text.Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(ch => new string(ch, 2)));
        if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint v)) return false;
        color = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>"#33AAFF".</summary>
    public static string Format(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
