using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Library;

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
        HeroCover.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 1 || Math.Abs(e.PreviousSize.Height - e.NewSize.Height) > 1) ShowHero();
        };
        _app.Library.Changed += () => Dispatcher.BeginInvoke(Refresh);
        _app.Tracker.GameRunningChanged += (_, _) => Dispatcher.BeginInvoke(Refresh);
        Loaded += (_, _) =>
        {
            Refresh();
            if (_app.Library.Snapshot().Count == 0) _ = ScanAsync(quiet: true); // first run: find games straight away
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                FocusSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ShowAddTools();
                e.Handled = true;
            }
        };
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
        if (_detailOpen && Selected is { } open) ShowTrailer(open); // the trailer only fits in wide windows
        HeroColumn.Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(3.4, GridUnitType.Star);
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
        QuickPairPin.Text = p.Pin;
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

        games = FavoritesTab.IsChecked == true ? games.Where(g => g.Favorite).OrderBy(g => g.Name)
            : RecentTab.IsChecked == true ? games.Where(g => g.LastPlayed != null).OrderByDescending(g => g.LastPlayed).Take(RecentCount)
            : InstalledTab.IsChecked == true ? games.Where(g => g.Installed).OrderBy(g => g.Name)
            : games.OrderByDescending(g => g.Favorite).ThenBy(g => g.Name);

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
        GameList.ItemsSource = tiles;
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
        if (g == null)
        {
            HeroCaption.Text = "WELCOME TO OMNIDECK";
            HeroTitle.Text = "Your games, one shelf.";
            HeroMeta.Text = "Scan for games or add one to get started.";
            HeroCover.Background = null;
            HeroPlayText.Text = "Play on PC";
            return;
        }
        bool running = _app.Tracker.IsRunning(g.Id);
        HeroCaption.Text = running ? "PLAYING NOW" : g.LastPlayed == null ? "READY FOR YOUR NEXT ADVENTURE" : "JUMP BACK IN";
        HeroTitle.Text = g.Name;
        HeroMeta.Text = MetaLine(g);
        HeroPlayText.Text = running ? "Running" : "Play on PC";
        double w = HeroCover.ActualWidth, h = HeroCover.ActualHeight;
        HeroCover.Background = w > 0 && h > 0 ? CoverImages.Brush(g.CoverPath, g.BannerFraming, w / h, baseWidth: 900) : null;
    }

    private static string MetaLine(GameEntry g)
    {
        string played = g.PlaytimeSeconds > 0 ? $"{g.PlaytimeText} played · {g.LastPlayedText}" : "Not played yet";
        return $"{played} · {SourceText(g.Source)}";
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
        Dispatcher.BeginInvoke(() => SpatialFocus.Focus(AddGameButton), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Search and the add buttons stay out of sight, as in the mockup, until they're asked for.</summary>
    private void ShowTools()
    {
        if (ToolsRow.Visibility == Visibility.Visible) return;
        ToolsRow.Visibility = Visibility.Visible;
        Motion.Enter(ToolsRow, rise: 10, durationMs: 240);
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
        if (GameList.SelectedItem is GameTile t) _selectedId = t.Id;
        ShowHero();
    }

    /// <summary>The poster grid sits in the page's scroller: pass the wheel up to it.</summary>
    private void OnListWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        BrowseScroll.ScrollToVerticalOffset(BrowseScroll.VerticalOffset - e.Delta);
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

    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (FromStar(e.OriginalSource)) return;
        if (e.ClickCount == 1 && e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(GameList, d) is ListBoxItem item && item.IsSelected && item.IsKeyboardFocusWithin)
            OpenSelected(); // a second click on the chosen poster opens its page
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FromStar(e.OriginalSource)) return;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(GameList, d) is ListBoxItem) LaunchSelected();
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
    private void ShowTrailer(GameEntry g)
    {
        var source = TrailerPlayer.Parse(g.TrailerUrl);
        _hasTrailer = source != null;
        bool show = _hasTrailer && !_compact;
        TrailerGap.Width = new GridLength(show ? 32 : 0);
        TrailerColumn.Width = show ? new GridLength(1.8, GridUnitType.Star) : new GridLength(0);
        TrailerBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Trailer.Show(show ? source : null);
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
        left.Children.Add(new TextBlock { Text = s.Start.ToString("MMM d, HH:mm"), Foreground = Forms.Res("TabText"), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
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
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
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
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var folders = _app.Settings.Current.ScanFolders;
        if (!folders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
        {
            folders.Add(dialog.FolderName);
            _app.Settings.Save();
        }
        _ = ScanAsync(quiet: false);
    }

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
