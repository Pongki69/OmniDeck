using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>One poster in the library grid.</summary>
public sealed class GameTile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Subtitle { get; init; }
    public required string Initials { get; init; }
    public required string SourceLabel { get; init; }
    public Brush? CoverBrush { get; init; }
    public Visibility CoverVisibility => CoverBrush != null ? Visibility.Visible : Visibility.Collapsed;
    public bool Favorite { get; init; }
    public Visibility FavoriteVisibility => Favorite ? Visibility.Visible : Visibility.Collapsed;
    public string FavoriteLabel => Favorite ? "Remove from favorites" : "Add to favorites";
    public string StarGlyph => Favorite ? "" : "";
    public Brush StarBrush => Favorite ? Forms.Res("Warning") : Forms.Res("Text");
    public bool Running { get; init; }
    public Visibility RunningVisibility => Running ? Visibility.Visible : Visibility.Collapsed;
    public double Opacity { get; init; } = 1;
}

/// <summary>
/// "Your library": a hero for the selected game beside a grid of posters, filters, search, and a
/// pairing strip. Choosing a poster opens the game's own page (cover, Play, favorite, stream profile,
/// controller setup, edit).
/// </summary>
public partial class LibraryPage : UserControl
{
    private const int RecentCount = 30;
    private const double SearchWidth = 260, SearchWidthOpen = 340;
    /// <summary>Poster picture shape in the grid: width ÷ height of the top part of each card.</summary>
    private const double TileAspect = 1 / 0.94; // the poster picture is nearly square, as in the mockup
    private static readonly Duration Fast = new(TimeSpan.FromMilliseconds(150));

    private readonly AppServices _app;
    private string? _selectedId;
    private bool _scanning;
    private bool _compact;
    private bool _detailOpen;
    private bool _streaming;

    /// <summary>Raised after a game was started, so the window can step aside for it.</summary>
    public event Action<GameEntry>? GameLaunched;
    /// <summary>"Connect phone" and "Open Stream".</summary>
    public event Action? OpenStreamRequested;

    public LibraryPage(AppServices app)
    {
        _app = app;
        InitializeComponent();
        // Rounded corners for the trailer: a composition-drawn browser ignores CornerRadius, so clip it.
        TrailerFrame.SizeChanged += (_, e) => TrailerFrame.Clip = new RectangleGeometry(new Rect(e.NewSize), 20, 20);
        // The backdrop drifts up slower than the page and fades as you scroll, so it never ends in a hard line.
        var drift = new TranslateTransform();
        DetailBackdrop.RenderTransform = drift;
        DetailScroll.ScrollChanged += (_, e) =>
        {
            drift.Y = -e.VerticalOffset * 0.4;
            DetailBackdrop.Opacity = Math.Max(0, 1 - e.VerticalOffset / 520);
        };
        HeroPlayGlyph.Content = PadGlyphs.LiveChip(true, OnAccentGlyph); // A, or B when they're swapped
        PadGlyphs.PadOnly(HeroPlayGlyph); // the "A" shows only while a controller is in use
        PadGlyphs.PadOnly(PlayGlyph);
        PlayGlyph.Content = PadGlyphs.LiveChip(true, OnAccentGlyph);
        HeroCard.SizeChanged += (_, e) => { if (Math.Abs(e.PreviousSize.Height - e.NewSize.Height) > 1 || Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 1) ScaleHeroText(); };
        HeroCover.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 1 || Math.Abs(e.PreviousSize.Height - e.NewSize.Height) > 1) ShowHero();
        };
        _app.Library.Changed += () => Dispatcher.BeginInvoke(Refresh);
        _app.Tracker.GameRunningChanged += (_, _) => Dispatcher.BeginInvoke(Refresh);
        Loaded += (_, _) =>
        {
            ApplyScrollMode();
            Refresh();
            if (_app.Library.Snapshot().Count == 0) _ = ScanAsync(quiet: true); // first run: find games straight away
        };
        // Ctrl+F and Ctrl+N are handled by the window, so they work wherever focus is (even after a file dialog).
    }

    /// <summary>The game the grid has selected, if any.</summary>
    public GameEntry? Selected => _selectedId != null ? _app.Library.Find(_selectedId) : null;

    /// <summary>The open game page: controller focus stays inside it until it closes.</summary>
    public FrameworkElement? ModalScope => _detailOpen ? DetailView : null;

    public bool HasSearch => SearchBox.Text.Length > 0;

    public bool DrawerOpen => _detailOpen;

    /// <summary>A small dark "A" for buttons filled with the accent.</summary>
    private static Border OnAccentGlyph(string button) => new()
    {
        Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Forms.Res("OnAccent"),
        Child = new TextBlock
        {
            Text = button, Foreground = PadGlyphs.FaceBrush(button) ?? Forms.Res("Accent"), FontSize = 11, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0),
        },
    };

    // ---------------- Responsive layout ----------------

    /// <summary>Wide windows put the hero beside the posters; narrower ones stack hero, posters and the pairing strip.</summary>
    public void SetCompact(bool compact)
    {
        if (compact == _compact) return;
        _compact = compact;
        ApplyScrollMode();
        ScaleHeroText();
        if (_detailOpen && Selected is { } open) ShowTrailer(open); // the trailer only fits in wide windows
        HeroColumn.Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(3.4, GridUnitType.Star);
        PosterColumn.Width = new GridLength(8.6, GridUnitType.Star);
        if (!compact) Dispatcher.BeginInvoke(FitPosterColumn, System.Windows.Threading.DispatcherPriority.Loaded);
        HeroGap.Width = new GridLength(compact ? 0 : 26);
        Grid.SetColumnSpan(HeroCard, compact ? 3 : 1);
        Grid.SetRow(GridArea, compact ? 1 : 0);
        Grid.SetColumn(GridArea, compact ? 0 : 2);
        Grid.SetColumnSpan(GridArea, compact ? 3 : 1);
        GridArea.Margin = compact ? new Thickness(0, 22, 0, 0) : new Thickness(0);
        StackRow.Height = compact ? GridLength.Auto : new GridLength(0);
        HeroCard.MinHeight = 0;

        StripPairColumn.Width = compact ? new GridLength(0) : new GridLength(0.72, GridUnitType.Star);
        StripGap.Width = new GridLength(compact ? 0 : 22);
        StripRow.Height = compact ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(QuickPairCard, compact ? 1 : 0);
        Grid.SetColumn(QuickPairCard, compact ? 0 : 2);
        Grid.SetColumnSpan(QuickPairCard, compact ? 3 : 1);
        QuickPairCard.Margin = compact ? new Thickness(0, 16, 0, 0) : new Thickness(0);

        ApplyCoverLayout();
        DetailTiles.Columns = compact ? 1 : 3;
        DetailCards.Columns = compact ? 1 : 2;
        foreach (var panel in new Panel[] { DetailTiles, DetailCards })
            foreach (FrameworkElement child in panel.Children)
                child.Margin = compact ? new Thickness(0, 0, 0, 12) : child == panel.Children[0] ? new Thickness(0, 0, 8, 0)
                    : child == panel.Children[^1] ? new Thickness(8, 0, 0, 0) : new Thickness(8, 0, 8, 0);
    }

    /// <summary>Address and PIN for the pairing strip, and whether a phone is streaming now.</summary>
    public void ShowPairing(PairingInfo p)
    {
        _streaming = p.Streaming;
        QuickPairAddress.Text = p.Address ?? "Server not running";
        QuickPairPin.Text = p.PasswordOnly ? "Password" : p.Pin;
        StripTitle.Text = p.Streaming ? "Streaming to your phone" : "Take your library with you";
        StripText.Text = p.Streaming ? "Start a game and it plays on your phone." : p.Serving ? "Connect your phone to start streaming." : "Start the server on the Stream page to connect your phone.";
        ShowConnectLabels();
    }

    private void ShowConnectLabels()
    {
        HeroConnectText.Text = _streaming ? "Stream details" : "Connect phone";
        ConnectText.Text = _streaming ? "Streaming to your phone" : "Connect phone to stream";
    }

    // ---------------- List ----------------

    private void Refresh()
    {
        string search = SearchBox.Text.Trim();
        var all = _app.Library.Snapshot();
        var games = all.Where(g => !g.Hidden);
        if (search.Length > 0) games = games.Where(g => g.Name.Contains(search, StringComparison.OrdinalIgnoreCase));

        var sort = _app.Settings.Current.LibrarySort;
        bool recent = RecentTab.IsChecked == true;
        games = FavoritesTab.IsChecked == true ? Sorted(games.Where(g => g.Favorite), sort)
            : recent ? games.Where(g => g.LastPlayed != null).OrderByDescending(g => g.LastPlayed).Take(RecentCount)
            : InstalledTab.IsChecked == true ? Sorted(games.Where(g => g.Installed), sort)
            : Sorted(games, sort);
        SortText.Text = SortLabel(sort);
        SortButton.Visibility = recent ? Visibility.Collapsed : Visibility.Visible; // that tab is always newest first

        var tiles = games.Select(g =>
        {
            bool running = _app.Tracker.IsRunning(g.Id);
            return new GameTile
            {
                Id = g.Id,
                Name = g.Name,
                Subtitle = running ? "Running now" : g.PlaytimeSeconds > 0 ? $"{g.PlaytimeText} · {g.LastPlayedText}" : "Not played yet",
                Initials = Initials(g.Name),
                SourceLabel = SourceTag(g.Source),
                CoverBrush = CoverImages.Brush(g.CoverPath, g.CoverCrop, TileAspect),
                Favorite = g.Favorite,
                Running = running,
                Opacity = g.Installed || g.LaunchUri != null ? 1 : 0.55,
            };
        }).ToList();

        int total = all.Count(g => !g.Hidden);
        HeaderCount.Text = total == 1 ? "1 game" : $"{total} games";

        string? keep = _selectedId;
        bool listHadFocus = GameList.IsKeyboardFocusWithin;
        GameList.ItemsSource = new ObservableCollection<GameTile>(tiles);
        GameList.SelectedItem = tiles.FirstOrDefault(t => t.Id == keep) ?? tiles.FirstOrDefault();
        if (listHadFocus) FocusList();

        ShowEmptyState(tiles.Count, total, search);
        ShowHero();
        if (_detailOpen)
        {
            if (Selected == null) CloseDetail();
            else ShowDetailContent();
        }
    }

    private void ShowEmptyState(int shown, int total, string search)
    {
        bool wasShown = EmptyState.Visibility == Visibility.Visible;
        EmptyState.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        Motion.Breathe(EmptyHalo, shown == 0 && _scanning);
        if (shown > 0) return;
        if (!wasShown) Motion.Enter(EmptyState, rise: 12);
        bool filtered = total > 0;
        EmptyActions.Visibility = !filtered && !_scanning ? Visibility.Visible : Visibility.Collapsed;
        ClearFiltersButton.Visibility = filtered && !_scanning ? Visibility.Visible : Visibility.Collapsed;
        if (_scanning && !filtered)
        {
            EmptyGlyph.Text = "\uE895";
            EmptyTitle.Text = "Looking for games…";
            EmptyText.Text = "Checking Steam, Epic Games and your folders.";
        }
        else if (!filtered)
        {
            EmptyGlyph.Text = "\uE8F1";
            EmptyTitle.Text = "No games yet";
            EmptyText.Text = "Scan to find Steam and Epic Games installs, add a folder of games, or pick one game's program.";
        }
        else
        {
            bool favorites = FavoritesTab.IsChecked == true, recent = RecentTab.IsChecked == true;
            EmptyGlyph.Text = search.Length > 0 ? "\uE721" : favorites ? "\uE734" : recent ? "\uE81C" : "\uE721";
            EmptyTitle.Text = search.Length > 0 ? $"Nothing matches \"{search}\""
                : favorites ? "No favorites yet"
                : recent ? "Nothing played yet"
                : "Nothing here yet";
            EmptyText.Text = search.Length > 0 ? "Check the spelling, or try part of the name."
                : favorites ? "Tap the star on a game's poster, or press Y on its page, to pin it here."
                : recent ? "Games you launch, from here or any other way, show up here with their playtime."
                : "Try another filter.";
        }
    }

    /// <summary>The hero: the selected game, or a welcome when the library is empty.</summary>
    private void ShowHero()
    {
        var g = Selected;
        HeroPlay.IsEnabled = g != null && !_app.Tracker.IsRunning(g.Id);
        HeroDetails.Visibility = g != null ? Visibility.Visible : Visibility.Collapsed;
        HeroFacts.Visibility = g != null ? Visibility.Visible : Visibility.Collapsed;
        HeroExtra.Visibility = g != null && !_compact ? Visibility.Visible : Visibility.Collapsed;
        if (g != null) ShowHeroExtra(g);
        if (g == null)
        {
            HeroCaption.Text = "WELCOME TO OMNIDECK";
            HeroTitle.Text = "Your games, one shelf.";
            ScaleHeroText();
            HeroMeta.Text = "Scan for games or add one to get started.";
            HeroCover.Background = null;
            HeroArt.Visibility = Visibility.Hidden;
            HeroPlayText.Text = "Play on PC";
            return;
        }
        bool running = _app.Tracker.IsRunning(g.Id);
        HeroCaption.Text = running ? "PLAYING NOW" : g.LastPlayed == null ? "READY FOR YOUR NEXT ADVENTURE" : "JUMP BACK IN";
        HeroTitle.Text = g.Name;
        ScaleHeroText();
        HeroMeta.Text = g.Installed || g.LaunchUri != null ? "Installed and ready to play" : "Not installed on this PC";
        HeroPlaytime.Text = g.PlaytimeSeconds > 0 ? g.PlaytimeText : "None yet";
        HeroLastPlayed.Text = running ? "Now" : g.LastPlayed != null ? g.LastPlayedText : "Never";
        HeroSource.Text = SourceText(g.Source);
        HeroPlayText.Text = running ? "Running" : "Play on PC";
        double w = HeroCover.ActualWidth, h = HeroCover.ActualHeight;
        HeroCover.Background = w > 0 && h > 0 ? CoverImages.Brush(g.CoverPath, g.BannerFraming, w / h, baseWidth: 400) : null;
        // Art only where there's room for it to read as a picture (wide windows, enough height).
        // Hidden (not collapsed) keeps its size, so a resize still re-frames it.
        HeroArt.Visibility = HeroCover.Background != null && !_compact && h >= 110 ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>
    /// The hero's name grows with the room it has: 40 px in a small window, up to 68 on a tall screen, so a big
    /// display shows the chosen game boldly instead of a small title over empty space. Up to two lines.
    /// </summary>
    private void ScaleHeroText()
    {
        double height = _compact ? 0 : HeroCard.ActualHeight;
        double size = Math.Round(Math.Clamp(height / 14, 40, 68));
        // Always one line: a long name steps down in size until it fits the hero's width (to 24 px; past that it trims).
        double width = HeroText.ActualWidth;
        if (width > 0 && !string.IsNullOrEmpty(HeroTitle.Text))
        {
            var text = new FormattedText(HeroTitle.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(HeroTitle.FontFamily, HeroTitle.FontStyle, HeroTitle.FontWeight, HeroTitle.FontStretch), 100, Brushes.White,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double fits = Math.Floor((width - 4) * 100 / text.WidthIncludingTrailingWhitespace);
            size = Math.Max(24, Math.Min(size, fits));
        }
        HeroTitle.FontSize = size;
        HeroTitle.LineHeight = Math.Round(size * 1.15);
        HeroTitle.Margin = new Thickness(0, size >= 56 ? 14 : 12, 0, 0);
        HeroMeta.FontSize = size >= 56 ? 16.5 : 14;
        HeroMeta.Margin = new Thickness(0, size >= 56 ? 16 : 14, 0, 0);
        HeroCaption.FontSize = size >= 56 ? 13 : 11.5;
    }

    /// <summary>The hero's middle: a bar for each of the last seven days of play, then the game's details.</summary>
    private void ShowHeroExtra(GameEntry g)
    {
        var today = DateTime.Today;
        var days = new double[7];
        foreach (var s in g.Sessions)
        {
            int ago = (today - s.Start.Date).Days;
            if (ago is >= 0 and < 7) days[6 - ago] += s.ActiveSeconds > 0 ? s.ActiveSeconds : s.RunTime;
        }
        double total = days.Sum(), most = Math.Max(days.Max(), 1);
        HeroWeekTotal.Text = total > 0 ? GameEntry.FormatPlaytime((long)total) : "No play this week";
        HeroWeekTotal.Foreground = Forms.Res(total > 0 ? "Text" : "Muted");
        HeroWeekBars.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            var day = today.AddDays(i - 6);
            bool isToday = i == 6;
            double h = days[i] > 0 ? Math.Max(8, 46 * days[i] / most) : 4;
            var bar = new Border
            {
                Height = h, Width = 16, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
                Background = Forms.Res(days[i] > 0 ? "Accent" : "Rim"), Opacity = days[i] > 0 && !isToday ? 0.75 : 1,
                ToolTip = $"{day:dddd}: {(days[i] > 0 ? GameEntry.FormatPlaytime((long)days[i]) : "no play")}",
            };
            var column = new StackPanel();
            column.Children.Add(new Grid { Height = 46, Children = { bar } });
            column.Children.Add(new TextBlock
            {
                Text = isToday ? "Today" : day.ToString("ddd"), FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
                Foreground = Forms.Res(isToday ? "AccentText" : "Dim"), FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
            });
            HeroWeekBars.Children.Add(column);
        }

        HeroAboutRows.Children.Clear();
        AboutRow("Stream profile", ProfileSummary(g.Profile));
        if (!string.IsNullOrWhiteSpace(g.Developer)) AboutRow("Developer", g.Developer!);
        AboutRow("Sessions", g.Sessions.Count switch { 0 => "None yet", 1 => "1 session", var n => $"{n} sessions" });
        AboutRow("Added", g.Added.ToString("MMM d, yyyy"));
        string? folder = g.InstallDir ?? (g.ExePath != null ? Path.GetDirectoryName(g.ExePath) : null);
        if (!string.IsNullOrWhiteSpace(folder)) AboutRow("Folder", folder!, last: true);
        else if (HeroAboutRows.Children.Count > 0 && HeroAboutRows.Children[^1] is Border lastRow) lastRow.BorderThickness = new Thickness(0);
    }

    private void AboutRow(string label, string value, bool last = false)
    {
        var text = new TextBlock
        {
            Text = value, Foreground = Forms.Res("Text"), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Right,
            ToolTip = value, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new DockPanel();
        var caption = new TextBlock { Text = label, Foreground = Forms.Res("Muted"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(caption, Dock.Left);
        row.Children.Add(caption);
        row.Children.Add(text);
        HeroAboutRows.Children.Add(new Border
        {
            BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Padding = new Thickness(0, 9, 0, 9), Child = row,
        });
    }

    /// <summary>"1080p · 60 fps · 50 Mbps", or how the stream is decided when the game has no settings of its own.</summary>
    private static string ProfileSummary(StreamProfile p)
    {
        if (p.IsEmpty) return "Global settings";
        var parts = new List<string>();
        if (p.MaxHeight is int h) parts.Add(h >= 2160 ? "Native" : $"{h}p");
        if (p.Fps is int fps) parts.Add($"{fps} fps");
        if (p.BitrateMbps is int mbps) parts.Add($"{mbps} Mbps");
        if (p.Codec is { } codec) parts.Add(codec switch { VideoCodec.Hevc => "HEVC", VideoCodec.Av1 => "AV1", _ => "H.264" });
        if (p.Playback is PlaybackMode.Smooth) parts.Add("Smooth");
        else if (p.Playback is PlaybackMode.LowestLatency) parts.Add("Low latency");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Custom";
    }

    private static string SourceTag(GameSource source) => source switch
    {
        GameSource.Steam => "STEAM",
        GameSource.Epic => "EPIC",
        GameSource.Folder => "FOLDER",
        _ => "MANUAL",
    };

    private static string SourceText(GameSource source) => source switch
    {
        GameSource.Steam => "Steam",
        GameSource.Epic => "Epic Games",
        GameSource.Folder => "Found in a folder",
        _ => "Added manually",
    };

    private static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    public void FocusList()
    {
        if (_detailOpen)
        {
            PlayButton.Focus();
            return;
        }
        if (GameList.SelectedItem == null && GameList.Items.Count > 0) GameList.SelectedIndex = 0;
        if (GameList.SelectedItem == null)
        {
            SearchBox.Focus();
            return;
        }
        GameList.UpdateLayout();
        if (GameList.ItemContainerGenerator.ContainerFromItem(GameList.SelectedItem) is ListBoxItem item)
        {
            item.Focus();
            item.BringIntoView();
        }
    }

    public void FocusSearch()
    {
        if (_detailOpen) CloseDetail(refocus: false);
        ShowTools();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Y / Ctrl+N: the add-game tools, with "Add game" focused (Add folder and Scan sit beside it).</summary>
    public void ShowAddTools()
    {
        if (_detailOpen) CloseDetail(refocus: false);
        ShowTools();
        // Focus once the row has its place, so the focus ring is drawn where the button is (not where it was).
        Dispatcher.BeginInvoke(() =>
        {
            ToolsRow.UpdateLayout();
            SpatialFocus.Focus(AddGameButton);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Search and the add buttons stay out of sight, as in the mockup, until they're asked for. They fade in
    /// where they will stay: sliding them in made the focus ring land in the wrong place, then jump.
    /// </summary>
    private void ShowTools()
    {
        if (ToolsRow.Visibility == Visibility.Visible) return;
        ToolsRow.Visibility = Visibility.Visible;
        ToolsRow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Tucks the tools away again once focus leaves them, unless a search is still filtering the games.</summary>
    private void OnToolsFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (ToolsRow.IsKeyboardFocusWithin) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!ToolsRow.IsKeyboardFocusWithin && !HasSearch && !_scanning && !ToolsRow.IsMouseOver) ToolsRow.Visibility = Visibility.Collapsed;
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        string? before = _selectedId;
        if (GameList.SelectedItem is GameTile t) _selectedId = t.Id;
        ShowHero();
        if (before != null && before != _selectedId) AnimateHero();
    }

    /// <summary>The hero's text slides in softly when another game is chosen.</summary>
    private void AnimateHero()
    {
        if (!Motion.Enabled) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        HeroText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        HeroShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
    }

    // ---------------- Scrolling the poster grid ----------------

    private const double TileSpacing = 18; // the AdaptiveTilePanel's Spacing in LibraryPage.xaml
    /// <summary>The grid's top and bottom padding, where posters fade out as they scroll past (LibraryPage.xaml).</summary>
    private const double EdgeFade = 26;
    /// <summary>Rows of posters always on show, whole, in wide windows.</summary>
    private const int RowsInView = 2;

    private AdaptiveTilePanel? TilePanel => FindChild<AdaptiveTilePanel>(GameList);

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e) => FitRows();

    /// <summary>Wide windows: posters sized so exactly two whole rows show, never one cut off at the bottom.</summary>
    private void FitRows()
    {
        if (TilePanel is not { } panel) return;
        bool fit = !_compact && GameList.ActualHeight > 0;
        panel.FitRows = fit ? RowsInView : 0;
        panel.FitHeight = fit ? Math.Max(0, GameList.ActualHeight - 2 * EdgeFade) : 0;
        if (fit) Dispatcher.BeginInvoke(FitPosterColumn, System.Windows.Threading.DispatcherPriority.Loaded);
        // Keep a whole row at the top after a resize.
        if (fit && GridScroller is { } sv && sv.VerticalOffset > 0)
            Dispatcher.BeginInvoke(() => sv.ScrollToVerticalOffset(Math.Round(sv.VerticalOffset / RowStep()) * RowStep()), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private ScrollViewer? GridScroller => SmoothScroll.Find(GameList);

    private AdaptiveTilePanel? _watchedPanel;

    /// <summary>
    /// Wide windows: the poster column takes just the width its two rows of posters need, so they reach the right
    /// edge with no empty band beside them; the hero gets the rest. Bounded, so neither side gets too narrow.
    /// </summary>
    private void FitPosterColumn()
    {
        if (TilePanel is not { } panel) return;
        if (_watchedPanel != panel)
        {
            if (_watchedPanel != null) _watchedPanel.IdealWidthChanged -= FitPosterColumn;
            panel.IdealWidthChanged += FitPosterColumn;
            _watchedPanel = panel;
        }
        double room = Body.ActualWidth - HeroGap.ActualWidth;
        if (_compact || room <= 0 || panel.IdealWidth <= 0 || TilePanel is not { FitRows: > 0 }) return;
        // The list reaches 14 px past each side of its column (room for the lift); its scrollbar takes 10 inside.
        double want = panel.IdealWidth - 28 + 10;
        double width = Math.Clamp(Math.Round(want), room * 0.58, room * 0.76);
        // A few pixels either way isn't worth a relayout (and could start a back-and-forth).
        if (PosterColumn.Width.IsAbsolute && Math.Abs(PosterColumn.Width.Value - width) < 4) return;
        HeroColumn.Width = new GridLength(1, GridUnitType.Star);
        PosterColumn.Width = new GridLength(width);
    }

    /// <summary>
    /// Wide windows: the hero stays put and the posters scroll on their own, in the space beside it, down to
    /// the shortcut bar. Narrow ones stack everything, so the whole page scrolls as before.
    /// </summary>
    private void ApplyScrollMode()
    {
        bool own = !_compact;
        BrowseScroll.VerticalScrollBarVisibility = own ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        if (own) BrowseScroll.ScrollToVerticalOffset(0);
        BrowseView.RowDefinitions[2].Height = own ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Body.RowDefinitions[0].Height = own ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        ScrollViewer.SetVerticalScrollBarVisibility(GameList, own ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        // The strip's way to the Stream page is the hero's Connect button here, so the posters get its room.
        PairStrip.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        FitRows();
        if (!own && GridScroller is { } sv)
        {
            SmoothScroll.Stop(sv);
            sv.ScrollToVerticalOffset(0);
        }
        UpdateEdgeFade();
    }

    /// <summary>The height of one poster row, gap included: the unit a wheel notch moves.</summary>
    private double RowStep()
    {
        var first = GameList.Items.Count > 0 ? GameList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement : null;
        return first is { ActualHeight: > 0 } ? first.ActualHeight + TileSpacing : 300;
    }

    /// <summary>
    /// Mouse wheel: each notch glides exactly one row, so a row of posters always lines up at the top.
    /// Touchpads send small steps and scroll freely, as Windows does everywhere else. Narrow windows hand
    /// the wheel to the page.
    /// </summary>
    private void OnListWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_compact || GridScroller is not { } sv)
        {
            BrowseScroll.ScrollToVerticalOffset(BrowseScroll.VerticalOffset - e.Delta);
            return;
        }
        if (e.Delta % Mouse.MouseWheelDeltaForOneLine != 0)
        {
            SmoothScroll.Stop(sv);
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta);
            return;
        }
        double row = RowStep();
        int notches = -e.Delta / Mouse.MouseWheelDeltaForOneLine;
        double from = Math.Round(SmoothScroll.Target(sv) / row) * row; // keep to row boundaries, even mid-glide
        SmoothScroll.To(sv, from + notches * row);
    }

    /// <summary>Keyboard and controller moves: glide just far enough to show the chosen poster's whole row.</summary>
    private void OnTileBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_compact || sender is not ListBoxItem item || GridScroller is not { } sv || sv.ScrollableHeight <= 0) return;
        // Before the grid has its final size the positions are wrong; don't glide anywhere on them.
        if (!item.IsLoaded || item.ActualHeight <= 0 || TilePanel is not { FitRows: > 0 }) { e.Handled = true; return; }
        e.Handled = true;
        double top = item.TransformToAncestor(sv).Transform(new Point(0, 0)).Y + sv.VerticalOffset;
        double bottom = top + item.ActualHeight;
        double view = sv.ViewportHeight;
        double target = SmoothScroll.Target(sv);
        // Whole rows: the chosen poster's row lands just inside the faded edge, like a wheel notch.
        if (top - EdgeFade < target - 0.5) SmoothScroll.To(sv, top - EdgeFade);
        else if (bottom + EdgeFade > target + view + 0.5) SmoothScroll.To(sv, bottom + EdgeFade - view);
    }

    private void OnGridScrolled(object sender, ScrollChangedEventArgs e)
    {
        UpdateEdgeFade();
    }

    /// <summary>Posters fade out softly at the top and bottom edges only while there's more to scroll to that way.</summary>
    private void UpdateEdgeFade()
    {
        if (_compact || GridScroller is not { } sv || sv.ScrollableHeight <= 0 || GameList.ActualHeight <= 0)
        {
            GameList.OpacityMask = null;
            return;
        }
        double fade = Math.Min(0.2, EdgeFade * 1.4 / GameList.ActualHeight);
        bool above = sv.VerticalOffset > 1, below = sv.VerticalOffset < sv.ScrollableHeight - 1;
        GameList.OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new(above ? Colors.Transparent : Colors.Black, 0),
            new(Colors.Black, above ? fade : 0),
            new(Colors.Black, below ? 1 - fade : 1),
            new(below ? Colors.Transparent : Colors.Black, 1),
        }, 90);
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Refresh();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = SearchBox.Text.Length == 0;
        SearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (IsLoaded) Refresh();
    }

    /// <summary>The search box widens while in use, then shrinks back when empty.</summary>
    private void OnSearchFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        double to = SearchBox.IsKeyboardFocusWithin || SearchBox.Text.Length > 0 ? SearchWidthOpen : SearchWidth;
        SearchArea.BeginAnimation(WidthProperty, new DoubleAnimation(to, Fast) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Enter && GameList.Items.Count > 0)
        {
            FocusList();
            e.Handled = true;
        }
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        AllTab.IsChecked = true;
        FocusList();
    }

    /// <summary>Moves to the next or previous filter (controller View button inside the library).</summary>
    public void CycleFilter(int step)
    {
        if (_detailOpen) return;
        var tabs = new[] { AllTab, FavoritesTab, RecentTab, InstalledTab };
        int current = Array.FindIndex(tabs, t => t.IsChecked == true);
        tabs[(current + step + tabs.Length) % tabs.Length].IsChecked = true;
        FocusList();
    }

    /// <summary>Back: closes the game page, then clears the search, then the filter. Returns false when there was nothing to undo.</summary>
    public bool HandleBack()
    {
        if (_detailOpen)
        {
            CloseDetail();
            return true;
        }
        if (SearchBox.Text.Length > 0)
        {
            SearchBox.Text = "";
            FocusList();
            return true;
        }
        if (AllTab.IsChecked != true)
        {
            AllTab.IsChecked = true;
            FocusList();
            return true;
        }
        return false;
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelected();
                e.Handled = true;
                break;
            case Key.Delete:
                OnRemove(sender, e);
                e.Handled = true;
                break;
            case Key.Escape:
                e.Handled = HandleBack();
                break;
        }
    }

    // ---------------- Sorting and arranging ----------------

    private static readonly StringComparer NameOrder = StringComparer.CurrentCultureIgnoreCase;

    private static IEnumerable<GameEntry> Sorted(IEnumerable<GameEntry> games, LibrarySort sort) => sort switch
    {
        LibrarySort.NameDescending => games.OrderByDescending(g => g.Name, NameOrder),
        LibrarySort.RecentlyPlayed => games.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Name, NameOrder),
        LibrarySort.MostPlayed => games.OrderByDescending(g => g.PlaytimeSeconds).ThenBy(g => g.Name, NameOrder),
        LibrarySort.RecentlyAdded => games.OrderByDescending(g => g.Added).ThenBy(g => g.Name, NameOrder),
        LibrarySort.Custom => games.OrderBy(g => g.SortIndex ?? int.MaxValue).ThenBy(g => g.Name, NameOrder),
        _ => games.OrderBy(g => g.Name, NameOrder),
    };

    private static string SortLabel(LibrarySort sort) => sort switch
    {
        LibrarySort.NameDescending => "Name Z–A",
        LibrarySort.RecentlyPlayed => "Recently played",
        LibrarySort.MostPlayed => "Most played",
        LibrarySort.RecentlyAdded => "Recently added",
        LibrarySort.Custom => "Custom order",
        _ => "Name A–Z",
    };

    private static readonly (LibrarySort Sort, string Glyph)[] SortChoices =
    {
        (LibrarySort.NameAscending, "\uE8CB"), (LibrarySort.NameDescending, "\uE8CB"), (LibrarySort.RecentlyPlayed, "\uE81C"),
        (LibrarySort.MostPlayed, "\uE9D2"), (LibrarySort.RecentlyAdded, "\uE710"), (LibrarySort.Custom, "\uE759"),
    };

    /// <summary>The sort menu: each order on a row, a tick on the current one, and a note that dragging arranges.</summary>
    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        var current = _app.Settings.Current.LibrarySort;
        SortOptions.Children.Clear();
        Button? focus = null;
        foreach (var (sort, glyph) in SortChoices)
        {
            bool on = sort == current;
            var row = new Grid { Width = 206 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12.5, Foreground = Forms.Res(on ? "AccentText" : "Muted"), VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock { Text = SortLabel(sort), Foreground = Forms.Res(on ? "Text" : "TabText"), FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            if (on)
            {
                var tick = new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = Forms.Res("AccentText"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(tick, 2);
                row.Children.Add(tick);
            }
            var button = new Button { Style = Forms.StyleOf("BarButton"), Content = row, Padding = new Thickness(10, 0, 10, 0), MinHeight = 38, HorizontalAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(button, SortLabel(sort));
            var choice = sort;
            button.Click += (_, _) => ChooseSort(choice);
            SortOptions.Children.Add(button);
            if (on) focus = button;
        }
        SortOptions.Children.Add(new Border { Height = 1, Background = Forms.Res("Rim"), Margin = new Thickness(8, 6, 8, 6) });
        SortOptions.Children.Add(new TextBlock
        {
            Text = "Tip: drag a poster to put your games in your own order.", Foreground = Forms.Res("Dim"), FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 210, Margin = new Thickness(10, 0, 10, 6),
        });
        SortOptions.PreviewKeyDown -= OnSortKeys;
        SortOptions.PreviewKeyDown += OnSortKeys;
        SortPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => (focus ?? SortOptions.Children.OfType<Button>().First()).Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnSortKeys(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        SortPopup.IsOpen = false;
    }

    private void OnSortPopupClosed(object? sender, EventArgs e)
    {
        if (SortOptions.IsKeyboardFocusWithin || Keyboard.FocusedElement == null) SortButton.Focus();
    }

    private void ChooseSort(LibrarySort sort)
    {
        SortPopup.IsOpen = false;
        if (_app.Settings.Current.LibrarySort == sort) return;
        _app.Settings.Current.LibrarySort = sort;
        _app.Settings.Save();
        Refresh();
        if (GridScroller is { } sv) SmoothScroll.To(sv, 0);
        if (GameList.Items.Count > 0) GameList.SelectedIndex = 0;
    }

    // Drag a poster onto another to arrange them; the others make room as it passes. Dropping saves the order
    // as "Custom order". Only in All games with no search, where every game is on show.
    private Point _dragFrom;
    private ListBoxItem? _dragItem;
    private GameTile? _dragging;
    private bool _arranged;
    private DateTime _lastDragScroll;

    private bool CanArrange => AllTab.IsChecked == true && SearchBox.Text.Trim().Length == 0 && GameList.ItemsSource is ObservableCollection<GameTile> { Count: > 1 };

    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _dragging != null) return;
        var moved = e.GetPosition(GameList) - _dragFrom;
        if (Math.Abs(moved.X) < 10 && Math.Abs(moved.Y) < 10) return;
        var item = _dragItem;
        _dragItem = null;
        if (!CanArrange || item.DataContext is not GameTile tile)
        {
            if (!CanArrange) Toast.Show("Show All games, with no search, to arrange posters");
            return;
        }
        _pressedSelected = null; // a drag is not a click
        _dragging = tile;
        _arranged = false;
        GameList.SelectedItem = tile;
        FadeDragged();
        try { DragDrop.DoDragDrop(item, new DataObject(typeof(GameTile), tile), DragDropEffects.Move); }
        finally
        {
            _dragging = null;
            foreach (var each in GameList.Items)
                if (GameList.ItemContainerGenerator.ContainerFromItem(each) is UIElement box) box.Opacity = 1;
            if (_arranged && GameList.ItemsSource is ObservableCollection<GameTile> list)
            {
                _app.Settings.Current.LibrarySort = LibrarySort.Custom;
                _app.Settings.Save();
                _app.Library.Reorder(list.Select(t => t.Id).ToList()); // saves, and the page refreshes in the new order
                Toast.Show("Saved your custom order");
            }
        }
    }

    private void FadeDragged()
    {
        if (_dragging != null && GameList.ItemContainerGenerator.ContainerFromItem(_dragging) is UIElement box) box.Opacity = 0.5;
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_dragging == null || GameList.ItemsSource is not ObservableCollection<GameTile> list)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(GameList, d) is ListBoxItem { DataContext: GameTile over } && over != _dragging)
        {
            int from = list.IndexOf(_dragging), to = list.IndexOf(over);
            if (from >= 0 && to >= 0)
            {
                list.Move(from, to);
                _arranged = true;
                GameList.SelectedItem = _dragging;
                Dispatcher.BeginInvoke(FadeDragged, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        // Near the top or bottom edge: glide a row that way, so a poster can travel past the two rows on show.
        if (GridScroller is { } sv && (DateTime.Now - _lastDragScroll).TotalMilliseconds > 550)
        {
            double y = e.GetPosition(GameList).Y;
            int step = y < 70 ? -1 : y > GameList.ActualHeight - 70 ? 1 : 0;
            if (step != 0)
            {
                _lastDragScroll = DateTime.Now;
                SmoothScroll.To(sv, Math.Round(SmoothScroll.Target(sv) / RowStep()) * RowStep() + step * RowStep());
            }
        }
    }

    private void OnListDrop(object sender, DragEventArgs e) => e.Handled = true;

    private ListBoxItem? _pressedSelected;

    /// <summary>
    /// One click chooses a poster (it lifts, and the hero shows it); a click on the poster that's already chosen
    /// opens its page. A double-click does the same, since its second click lands on the chosen poster.
    /// </summary>
    private void OnListPress(object sender, MouseButtonEventArgs e)
    {
        _dragFrom = e.GetPosition(GameList);
        _dragItem = !FromStar(e.OriginalSource) && e.OriginalSource is DependencyObject source
            ? ItemsControl.ContainerFromElement(GameList, source) as ListBoxItem : null;
        _pressedSelected = !FromStar(e.OriginalSource) && e.OriginalSource is DependencyObject d
            && ItemsControl.ContainerFromElement(GameList, d) is ListBoxItem { IsSelected: true } item ? item : null;
    }

    private void OnListRelease(object sender, MouseButtonEventArgs e)
    {
        var pressed = _pressedSelected;
        _pressedSelected = null;
        if (pressed == null || FromStar(e.OriginalSource)) return;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(GameList, d) == pressed)
        {
            e.Handled = true;
            OpenSelected();
        }
    }

    /// <summary>True when a click landed on a poster's favorite star rather than the poster itself.</summary>
    private static bool FromStar(object source)
    {
        for (var d = source as DependencyObject; d is not null and not ListBoxItem;
             d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Button) return true;
        return false;
    }

    /// <summary>The star in a poster's corner: adds the game to favorites or takes it out, without opening it.</summary>
    private void OnTileStar(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not GameTile tile) return;
        bool wasFavorite = tile.Favorite;
        _app.Library.Update(tile.Id, g => g.Favorite = !g.Favorite);
        Toast.Show(wasFavorite ? $"Removed {tile.Name} from favorites" : $"Added {tile.Name} to favorites");
    }

    // ---------------- Game page ----------------

    /// <summary>A or Enter on a poster: the game's page.</summary>
    public void OpenSelected()
    {
        if (Selected is { } g) ShowDetail(g);
    }

    /// <summary>Opens on the poster grid with this game chosen and in view (Home's "View library").</summary>
    public void SelectGame(GameEntry game)
    {
        if (_detailOpen) CloseDetail(refocus: false);
        _selectedId = game.Id;
        // If a filter or search hides it, go back to every game so it can be chosen.
        if (GameList.ItemsSource is not IEnumerable<GameTile> tiles || !tiles.Any(t => t.Id == game.Id))
        {
            SearchBox.Text = "";
            AllTab.IsChecked = true;
        }
        Refresh();
        Dispatcher.BeginInvoke(FocusList, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void ShowDetail(GameEntry game)
    {
        _selectedId = game.Id;
        if (GameList.ItemsSource is IEnumerable<GameTile> tiles && tiles.FirstOrDefault(t => t.Id == game.Id) is { } tile) GameList.SelectedItem = tile;
        _detailOpen = true;
        ShowDetailContent();
        BrowseScroll.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;
        DetailBackdrop.Visibility = Visibility.Visible;
        DetailBackdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(600)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        Motion.Enter(DetailScroll, rise: 20);
        DetailScroll.ScrollToTop();
        DetailView.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Fast));
        Dispatcher.BeginInvoke(() => PlayButton.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CloseDetail(bool refocus = true)
    {
        if (!_detailOpen) return;
        _detailOpen = false;
        Trailer.Show(null); // no video playing behind the library
        DetailScroll.Visibility = Visibility.Collapsed;
        DetailBackdrop.Visibility = Visibility.Collapsed;
        BrowseScroll.Visibility = Visibility.Visible;
        if (refocus) Dispatcher.BeginInvoke(FocusList, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnCloseDetail(object sender, RoutedEventArgs e) => CloseDetail();
    private void OnShowDetail(object sender, RoutedEventArgs e) => OpenSelected();
    private void OnOpenStream(object sender, RoutedEventArgs e) => OpenStreamRequested?.Invoke();

    private bool _hasTrailer;

    /// <summary>
    /// A game with a trailer plays it, with sound and looping, on the right of the title and buttons; the cover stays on
    /// the left. Narrow windows have no room for it, so it stays off there.
    /// </summary>
    /// <remarks>Nothing plays while a game runs; <see cref="TrailerPlayer"/> also pauses whenever OmniDeck isn't in front.</remarks>
    private void ShowTrailer(GameEntry g)
    {
        var source = TrailerPlayer.Parse(g.TrailerUrl);
        _hasTrailer = source != null;
        bool show = _hasTrailer && !_compact;
        TrailerGap.Width = new GridLength(show ? 32 : 0);
        TrailerColumn.Width = show ? new GridLength(1.8, GridUnitType.Star) : new GridLength(0);
        TrailerBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // Never alongside a game: the page refreshes when the game starts, which would otherwise start it again.
        // It comes back by itself once the game closes (the page refreshes then too).
        Trailer.Show(show && _app.Tracker.ActiveGame == null ? source : null);
    }

    private bool _iconArt;

    /// <summary>Poster art fills the left column; icon art moves above the name and gives its room to the video.</summary>
    private void ApplyCoverLayout()
    {
        bool poster = !_compact && !_iconArt;
        DetailCoverColumn.Width = new GridLength(poster ? 300 : 0);
        DetailCoverGap.Width = new GridLength(poster ? 36 : 0);
        DetailCoverBox.Visibility = poster ? Visibility.Visible : Visibility.Collapsed;
        DetailIconHost.Visibility = _iconArt ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Colours the page from the game's art: frosted cards and tiles take its hue, the caption and the glow behind
    /// the video match it. Art with no clear colour (or none) keeps the usual navy and mint.
    /// </summary>
    private void Tint(Color? art)
    {
        var cards = DetailTiles.Children.OfType<Border>().Concat(DetailCards.Children.OfType<Border>()).Append(DetailSessionsCard).ToList();
        var shadows = new[] { TrailerShadow, DetailIconShadow };
        if (art is not { } c)
        {
            foreach (var each in cards) { each.ClearValue(Border.BackgroundProperty); each.ClearValue(Border.BorderBrushProperty); }
            DetailCaption.ClearValue(TextBlock.ForegroundProperty);
            BackdropGlowStop.Color = Theme.A(0x28);
            foreach (var s in shadows) if (s.Effect is System.Windows.Media.Effects.DropShadowEffect fx) { fx.Color = Colors.Black; fx.Opacity = 0.6; }
            return;
        }
        var navy = Color.FromRgb(0x10, 0x17, 0x20);
        var deep = ArtPalette.Tone(c, 0.55, 0.55);
        Brush Frozen(Brush b) { b.Freeze(); return b; }
        var tile = Frozen(new LinearGradientBrush(ArtPalette.Mix(navy, deep, 0.26, 0xD0), ArtPalette.Mix(navy, deep, 0.10, 0xC0), 90));
        var card = Frozen(new LinearGradientBrush(ArtPalette.Mix(navy, deep, 0.18, 0xC8), ArtPalette.Mix(navy, deep, 0.06, 0xC0), 90));
        var rim = Frozen(new SolidColorBrush(ArtPalette.Tone(c, 0.5, 1, 0x30)));
        foreach (var b in cards)
        {
            b.Background = DetailTiles.Children.Contains(b) ? tile : card;
            b.BorderBrush = rim;
        }
        DetailCaption.Foreground = Frozen(new SolidColorBrush(ArtPalette.Tone(c, 0.45, 1)));
        BackdropGlowStop.Color = ArtPalette.Tone(c, 0.7, 0.9, 0x30);
        foreach (var s in shadows)
            if (s.Effect is System.Windows.Media.Effects.DropShadowEffect fx) { fx.Color = ArtPalette.Tone(c, 0.8, 0.6); fx.Opacity = 0.45; }
    }

    /// <summary>The game's art, decoded small (it's blurred anyway) and filling the backdrop. Null without art.</summary>
    private static Brush? Backdrop(GameEntry g)
    {
        if (CoverImages.Load(g.CoverPath, 1, baseWidth: 220) is not { } image) return null;
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
        brush.Freeze();
        return brush;
    }

    private void ShowDetailContent()
    {
        if (Selected is not { } g) return;
        Breadcrumb.Text = g.Name;
        var art = CoverImages.Load(g.CoverPath, g.BannerFraming?.Zoom ?? 1, baseWidth: 600);
        // Program icons and square art get an app-icon tile beside the name; posters keep the tall left column.
        _iconArt = art != null && CoverImages.IsIconShaped(art.PixelWidth, art.PixelHeight) && g.BannerFraming is not { IsDefault: false };
        DetailCover.Background = art == null || _iconArt ? null : CoverImages.Brush(art, g.BannerFraming, CoverCropper.PosterAspect);
        DetailIcon.Background = _iconArt ? CoverImages.Brush(art!, null, 1) : null;
        ApplyCoverLayout();
        BackdropArt.Background = Backdrop(g);
        Tint(art == null ? null : ArtPalette.Dominant(CoverImages.Load(g.CoverPath, 1, baseWidth: 64) ?? art));
        ShowTrailer(g);
        DetailInitials.Text = Initials(g.Name);
        DetailCaption.Text = $"{SourceText(g.Source).ToUpperInvariant()}  /  PC GAME";
        DetailName.Text = g.Name;
        bool running = _app.Tracker.IsRunning(g.Id);
        DetailTagline.Text = running ? "Playing now. It's streaming to your phone if one is connected." : g.LastPlayed == null ? "Your next session starts here." : "Pick up where you left off.";
        DetailMissing.Visibility = g.Installed || g.LaunchUri != null ? Visibility.Collapsed : Visibility.Visible;
        DetailPlaytime.Text = g.PlaytimeSeconds > 0 ? g.PlaytimeText : "None yet";
        DetailLastPlayed.Text = g.LastPlayed == null ? "Not played yet" : g.LastPlayedText;
        int sessions = g.Sessions.Count;
        DetailSessionTotal.Text = sessions == 0 ? "None yet" : sessions == 1 ? "1 session" : $"{sessions} sessions";

        PlayText.Text = running ? "Running" : "Play on PC";
        PlayButton.IsEnabled = !running;
        FavoriteButton.Content = Forms.IconText(g.Favorite ? "\uE735" : "\uE734", "Favorite", 8);
        FavoriteButton.Foreground = Forms.Res(g.Favorite ? "Warning" : "Text");
        System.Windows.Automation.AutomationProperties.SetName(FavoriteButton, g.Favorite ? "Remove from favorites" : "Add to favorites");
        FavoriteButton.ToolTip = g.Favorite ? "Remove from favorites (Y)" : "Add to favorites (Y)";
        ShowConnectLabels();

        ProfileRowHost.Content = ProfileRow(g);
        ManageRowHost.Content = Forms.MenuRow("Edit game", g.LauncherMouseKeyboard ? "Launcher mouse on" : "", EditSelected).Button;
        var remove = new Button { Style = (Style)FindResource("DangerRow"), Content = Forms.IconText("", "Remove from library", 12) };
        System.Windows.Automation.AutomationProperties.SetName(remove, "Remove from library");
        remove.Click += OnRemove;
        RemoveRowHost.Content = remove;

        var shown = g.Sessions.AsEnumerable().Reverse().Take(6).ToList();
        SessionCount.Text = sessions > shown.Count ? $"{shown.Count} of {sessions}" : sessions.ToString();
        SessionCountBadge.Visibility = sessions > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailSessions.Children.Clear();
        if (shown.Count == 0)
        {
            DetailSessions.Children.Add(new TextBlock { Text = "None yet. Sessions appear after you play.", Style = Forms.StyleOf("Hint"), FontSize = 13, Margin = new Thickness(10, 0, 10, 6) });
            return;
        }
        for (int i = 0; i < shown.Count; i++) DetailSessions.Children.Add(SessionRow(shown[i], last: i == shown.Count - 1));
    }

    /// <summary>
    /// The game's stream settings as one row: what it follows, a pill with the resolution and frame rate that
    /// will actually be used, and a chevron into the editor.
    /// </summary>
    private Button ProfileRow(GameEntry g)
    {
        var effective = g.Profile.Clone(); // without its own profile, a game follows the phone
        var parts = new List<string>();
        if (effective.MaxHeight is int h) parts.Add(h >= 2160 ? "Native" : $"{h}p");
        if (effective.Fps is int f) parts.Add($"{f} FPS");
        string pill = parts.Count > 0 ? string.Join(" • ", parts) : "Phone decides";

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new Border
        {
            Background = Forms.Res("AccentSoft"), CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = pill, Foreground = Forms.Res("AccentText"), FontSize = 12, FontWeight = FontWeights.SemiBold },
        });
        right.Children.Add(new TextBlock { Text = "›", Foreground = Forms.Res("Muted"), FontSize = 15, Margin = new Thickness(12, -1, 0, 0), VerticalAlignment = VerticalAlignment.Center });

        string mode = g.Profile.IsEmpty ? "Use global settings" : "Custom for this game";
        if (g.Automation != null) mode += " · own display";
        var label = new TextBlock { Text = mode, Foreground = Forms.Res("Text"), FontSize = 14.5, Margin = new Thickness(0, 11, 14, 11), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var dock = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(label);
        var button = new Button { Style = Forms.StyleOf("MenuRow"), Content = dock, ToolTip = "Change this game's stream settings" };
        System.Windows.Automation.AutomationProperties.SetName(button, $"Stream profile: {mode}, {pill}");
        button.Click += (_, _) => EditSelected();
        return button;
    }

    /// <summary>One past session: a status dot, when it started, and its length in a pill, with a hover highlight.</summary>
    private static Border SessionRow(PlaySession s, bool last)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 7, Height = 7, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = Forms.Res(s.Streamed ? "Accent" : "Dim"),
        };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(dot);
        left.Children.Add(new TextBlock { Text = $"{s.Start:MMM d}, {ClockFormat.Time(s.Start)}", Foreground = Forms.Res("TabText"), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        if (s.Streamed)
        {
            var badge = Forms.Badge("Streamed", Tone.Accent);
            badge.Margin = new Thickness(10, 0, 0, 0);
            left.Children.Add(badge);
        }
        var length = new TextBlock { Text = GameEntry.FormatPlaytime(s.ActiveSeconds), Foreground = Forms.Res("Text"), FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        System.Windows.Documents.Typography.SetNumeralAlignment(length, FontNumeralAlignment.Tabular);
        var pill = new Border
        {
            Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("SoftRim"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center, Child = length,
        };
        var row = new DockPanel();
        DockPanel.SetDock(pill, Dock.Right);
        row.Children.Add(pill);
        row.Children.Add(left);

        var hover = Forms.Res("HoverWash");
        var border = new Border
        {
            Child = row, Padding = new Thickness(10, 9, 10, 9), Background = Brushes.Transparent, CornerRadius = new CornerRadius(8),
            BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
        };
        border.MouseEnter += (_, _) => border.Background = hover;
        border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        return border;
    }

    // ---------------- Actions ----------------

    public void LaunchSelected()
    {
        if (Selected is { } g) Launch(g);
    }

    /// <summary>Starts a game and records it, from the library, Home or the Stream page's "Jump back in" row.</summary>
    public void Launch(GameEntry g)
    {
        Trailer.Show(null); // never play a trailer alongside the game
        if (_app.Tracker.IsRunning(g.Id))
        {
            Toast.Show($"{g.Name} is already running");
            return;
        }
        if (GameLauncher.Launch(g, out string? problem))
        {
            NavSounds.Play(NavSounds.Cue.Launch);
            _app.Tracker.NoteLaunched(g.Id);
            _app.Library.Update(g.Id, e => e.LastPlayed = DateTime.Now);
            Toast.Show($"Starting {g.Name}");
            GameLaunched?.Invoke(g);
        }
        else
        {
            AppLog.Warn(problem!);
            MessageBox.Show(Window.GetWindow(this), problem, "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnPlay(object sender, RoutedEventArgs e) => LaunchSelected();

    public void ToggleFavoriteSelected()
    {
        if (Selected is not { } g) return;
        bool wasFavorite = g.Favorite;
        _app.Library.Update(g.Id, e => e.Favorite = !e.Favorite);
        Toast.Show(wasFavorite ? $"Removed {g.Name} from favorites" : $"Added {g.Name} to favorites");
    }

    private void OnFavorite(object sender, RoutedEventArgs e) => ToggleFavoriteSelected();

    public void EditSelected()
    {
        if (Selected is not { } g) return;
        var editor = new GameEditorWindow(g, _app.Settings.Current.Automation) { Owner = Window.GetWindow(this) };
        bool saved = editor.ShowDialog() == true;
        Dispatcher.BeginInvoke(FocusList, System.Windows.Threading.DispatcherPriority.Input); // back to what opened the editor
        if (!saved || editor.Result is not { } r) return;
        CoverImages.Forget(r.CoverPath);
        // Only the edited fields: playtime may have changed while the editor was open.
        _app.Library.Update(g.Id, e =>
        {
            e.Name = r.Name;
            e.ExePath = r.ExePath;
            e.LauncherPath = r.LauncherPath;
            e.Arguments = r.Arguments;
            e.CoverPath = r.CoverPath;
            e.CoverCrop = r.CoverCrop;
            e.BannerCrop = r.BannerCrop;
            e.TrailerUrl = r.TrailerUrl;
            e.Profile = r.Profile;
            e.Automation = r.Automation;
            e.LauncherMouseKeyboard = r.LauncherMouseKeyboard;
        });
        Toast.Show("Game saved");
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } g) return;
        var answer = MessageBox.Show(Window.GetWindow(this),
            $"Remove {g.Name} from the library? Its playtime and profile are deleted. The game itself stays installed.",
            "Remove game", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        // Scans would find Steam and Epic games again, so those are hidden instead of deleted.
        if (g.Source is GameSource.Steam or GameSource.Epic or GameSource.Folder) _app.Library.Update(g.Id, e => e.Hidden = true);
        else _app.Library.Remove(g.Id);
        _selectedId = null;
        CloseDetail();
        Toast.Show($"Removed {g.Name}");
    }

    private void OnAddGame(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose a game's program" };
        bool picked = dialog.ShowDialog(Window.GetWindow(this)) == true;
        RefocusAfterDialog(sender);
        if (!picked) return;
        var game = LibraryScanner.FromExe(dialog.FileName);
        game.CoverPath = CoverArt.FromExeIcon(game.Id, dialog.FileName);
        if (_app.Library.Snapshot().Any(g => string.Equals(g.ExePath, game.ExePath, StringComparison.OrdinalIgnoreCase) || g.Id == game.Id))
        {
            // No cleanup of the icon: it has the existing entry's file name, so it's that game's cover.
            Toast.Show("That game is already in the library");
            return;
        }
        game.LauncherPath = AskForLauncher(game);
        _app.Library.Merge(new[] { game });
        _selectedId = game.Id;
        AllTab.IsChecked = true;
        Refresh();
        Toast.Show(game.LauncherPath != null ? $"Added {game.Name}. Play opens {Path.GetFileName(game.LauncherPath)} first" : $"Added {game.Name}");
    }

    /// <summary>
    /// If the game's folder has a launcher next to (or above) the program the user picked, offers to start
    /// the game through it. Returns the launcher to use, or null to start the game directly.
    /// </summary>
    private string? AskForLauncher(GameEntry game)
    {
        var launchers = LibraryScanner.FindLaunchers(game.ExePath!);
        if (launchers.Count == 0) return null;
        string first = launchers[0];
        string more = launchers.Count > 1 ? $"\n\n(There are {launchers.Count} launchers there; you can pick another in Edit game.)" : "";
        var answer = MessageBox.Show(Window.GetWindow(this),
            $"{game.Name} has a launcher:\n{first}\n\nStart the game through it when you press Play? OmniDeck still counts playtime from the game itself, not the launcher.{more}",
            "Start through the launcher?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        return answer == MessageBoxResult.Yes ? first : null;
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder where each sub-folder is a game" };
        bool picked = dialog.ShowDialog(Window.GetWindow(this)) == true;
        RefocusAfterDialog(sender);
        if (!picked) return;
        var folders = _app.Settings.Current.ScanFolders;
        if (!folders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
        {
            folders.Add(dialog.FolderName);
            _app.Settings.Save();
        }
        _ = ScanAsync(quiet: false);
    }

    /// <summary>
    /// A Windows file dialog leaves the window without keyboard focus when it closes, so keys (Ctrl+N,
    /// arrows) went nowhere: give it back to the button that opened it, or the posters.
    /// </summary>
    private void RefocusAfterDialog(object sender) => Dispatcher.BeginInvoke(() =>
    {
        Window.GetWindow(this)?.Activate();
        if (sender is UIElement { IsVisible: true } button) button.Focus();
        else FocusList();
    }, System.Windows.Threading.DispatcherPriority.Input);

    private void OnScan(object sender, RoutedEventArgs e) => _ = ScanAsync(quiet: false);

    private async Task ScanAsync(bool quiet)
    {
        if (_scanning) return;
        _scanning = true;
        ScanButton.IsEnabled = false;
        ScanText.Text = "Scanning…";
        Refresh();
        try
        {
            var folders = _app.Settings.Current.ScanFolders.ToArray();
            int added = await Task.Run(() =>
            {
                var found = LibraryScanner.ScanAll(folders);
                foreach (var g in found.Where(g => g.CoverPath == null && g.ExePath != null))
                    g.CoverPath = CoverArt.FromExeIcon(g.Id, g.ExePath!);
                return _app.Library.Merge(found);
            });
            if (added > 0 || !quiet)
            {
                string message = added == 0 ? "Scan finished: no new games" : $"Scan finished: added {added} game{(added == 1 ? "" : "s")}";
                AppLog.Info(message + ".");
                Toast.Show(message);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Scan failed: {ex.Message}");
            Toast.Show("Scan failed. See the log on the Stream page.");
        }
        finally
        {
            _scanning = false;
            ScanButton.IsEnabled = true;
            ScanText.Text = "Scan for games";
            Refresh();
        }
    }
}
