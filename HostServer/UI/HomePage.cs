using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.UI;

/// <summary>What the pairing cards show: where to connect, the PIN, and the server's state.</summary>
/// <param name="PasswordOnly">This PC has an access password, so phones sign in with it and the PIN isn't used.</param>
public sealed record PairingInfo(string? Address, string? VpnAddress, string Pin, bool Serving, bool Streaming, string Status, string? DeviceId = null, bool PasswordOnly = false);

/// <summary>
/// Home: the console's front page. A hero for the game you're most likely to play next, the pairing
/// card with the PIN, and a shelf of games ("Recently played", or "Ready for a first play").
/// </summary>
public sealed class HomePage : UserControl
{
    /// <summary>Cards on show at once in a wide window; the shelf scrolls sideways, one card at a time, to the rest.</summary>
    private const int ShelfSize = 3;
    private const int ShelfMax = 12;
    private const double ShelfGap = 14;
    /// <summary>With at least this much height for the shelf, cards turn into posters: art on top, name below, more of them across.</summary>
    private const double PosterRoom = 300;
    /// <summary>Height of a poster card's text under its art.</summary>
    private const double PosterText = 112;
    /// <summary>Largest art a poster gets, so icons stay crisp and a big screen shows more games rather than bigger ones.</summary>
    private const double PosterArtMax = 330;

    private readonly AppServices _app;
    private readonly Grid _top = new();
    private readonly Border _hero, _pair;
    private readonly TextBlock _heroKicker = Kicker(""), _heroTitle, _heroText, _heroMeta;
    private readonly Border _heroCover = new() { CornerRadius = new CornerRadius(14) };
    private readonly TextBlock _heroInitials = new() { Foreground = Forms.Res("Dim"), FontSize = 44, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _heroArt;
    private readonly Grid _heroGrid = new();
    private readonly ScaleTransform _heroDrift = new();
    private readonly Button _heroOpen, _heroLibrary;
    private readonly TextBlock _heroOpenText = new() { Text = "Open game", FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _pairDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _pairStatus = Kicker(""), _pairTitle, _pairAddress, _pairPin, _pairHint;
    private readonly TextBlock _pairId = new() { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly Border _pairIdBox;
    private string? _deviceId;
    private readonly StackPanel _pinBlock = new() { Margin = new Thickness(0, 18, 0, 0) };
    private readonly TextBlock _shelfTitle = new() { Foreground = Forms.Res("Text"), FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _viewAllText = new() { FontSize = 14 };
    private readonly StackPanel _shelf = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _shelfScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false, CanContentScroll = false, Padding = new Thickness(0, 6, 0, 10), Margin = new Thickness(0, -6, 0, -10),
    };
    private readonly Button _shelfBack, _shelfNext;
    private readonly ScrollViewer _pageScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private const double ShelfCardHeight = 150;

    /// <summary>A shelf card's picture, re-framed whenever the card changes size.</summary>
    private sealed class ShelfArt
    {
        public required Grid Box { get; init; }
        public required Border Cover { get; init; }
        public required GameEntry Game { get; init; }
        public required TextBlock Name { get; init; }
        public required FrameworkElement Text { get; init; }
        public required Border[] Corners { get; init; }
        private double _w = -1, _h = -1;

        /// <summary>Side by side: square art at the usual height; taller cards get wider art (up to 55% of the card) and a bigger name.</summary>
        public void Size(double cardWidth, double height)
        {
            double artWidth = double.IsNaN(cardWidth) ? height : Math.Min(Math.Max(height, ShelfCardHeight), Math.Floor(cardWidth * 0.55));
            Arrange(poster: false, artWidth, height);
            Name.FontSize = height >= 220 ? 18 : 16;
        }

        /// <summary>Poster: the art across the top of the card, the name and details under it.</summary>
        public void Poster(double width, double artHeight)
        {
            Arrange(poster: true, width, artHeight);
            Name.FontSize = 17;
        }

        private void Arrange(bool poster, double artWidth, double artHeight)
        {
            DockPanel.SetDock(Box, poster ? Dock.Top : Dock.Left);
            var corner = poster ? new CornerRadius(10, 10, 0, 0) : new CornerRadius(10, 0, 0, 10);
            foreach (var each in Corners) each.CornerRadius = corner;
            Text.Margin = poster ? new Thickness(16, 12, 16, 14) : new Thickness(18, 16, 16, 16);
            Text.VerticalAlignment = poster ? VerticalAlignment.Top : VerticalAlignment.Center;
            Box.Width = artWidth;
            Box.Height = artHeight;
            if (Math.Abs(artWidth - _w) < 1 && Math.Abs(artHeight - _h) < 1) return;
            _w = artWidth;
            _h = artHeight;
            Cover.Background = CoverImages.Brush(Game.CoverPath, Game.CoverCrop, artWidth / artHeight, baseWidth: Math.Max(260, (int)artWidth * 2));
        }
    }
    private GameEntry? _heroGame;
    private bool _compact;

    /// <summary>Open the library, optionally on one game's page.</summary>
    public event Action<GameEntry?>? OpenLibraryRequested;
    /// <summary>The library's poster grid, with this game chosen (not its page).</summary>
    public event Action<GameEntry?>? ShowInLibraryRequested;
    public event Action? OpenStreamRequested;

    public HomePage(AppServices app)
    {
        _app = app;
        Focusable = false;

        // Headline
        var headline = new DockPanel { Margin = new Thickness(0, 6, 0, 24) };
        var tagline = new TextBlock { Text = "PC gaming. Anywhere at home.", Foreground = Forms.Res("Muted"), FontSize = 15, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 0, 5) };
        DockPanel.SetDock(tagline, Dock.Right);
        headline.Children.Add(tagline);
        headline.Children.Add(new TextBlock { Text = "Your next adventure starts here.", Foreground = Forms.Res("Text"), FontSize = 30, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });

        // Hero: text on the left, cover on the right, in a card with the accent edge (it's the "selected" thing on the page).
        _heroTitle = new TextBlock { Foreground = Forms.Res("Text"), FontSize = 40, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), LineHeight = 46, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 140, TextTrimming = TextTrimming.CharacterEllipsis };
        _heroText = new TextBlock { Foreground = Forms.Res("Muted"), FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        _heroMeta = new TextBlock { Foreground = Forms.Res("Dim"), FontSize = 13, Margin = new Thickness(0, 18, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _heroOpen = new Button { Style = Forms.StyleOf("Primary"), MinHeight = 46, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0, 0, 10, 8), Content = Forms.Horizontal(PadGlyphs.PadOnly(PadGlyphs.LiveChip(true, OnAccentGlyph)), _heroOpenText) };
        ((FrameworkElement)((StackPanel)_heroOpen.Content).Children[0]).Margin = new Thickness(0, 0, 10, 0);
        _heroOpen.Click += (_, _) => OpenHero();
        System.Windows.Automation.AutomationProperties.SetName(_heroOpen, "Open game");
        _heroLibrary = new Button { MinHeight = 46, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0, 0, 0, 8), Content = new TextBlock { Text = "View library", FontSize = 14.5 } };
        _heroLibrary.Click += (_, _) => ShowInLibraryRequested?.Invoke(_heroGame);
        var heroButtons = new WrapPanel { Margin = new Thickness(0, 24, 0, 0) };
        heroButtons.Children.Add(_heroOpen);
        heroButtons.Children.Add(_heroLibrary);
        var heroTextPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var e in new UIElement[] { _heroKicker, _heroTitle, _heroText, heroButtons, _heroMeta }) heroTextPanel.Children.Add(e);

        // Art fills the right of the card edge to edge and fades into the text; it drifts slowly, like a console's hero.
        _heroArt = new Grid { ClipToBounds = true };
        _heroArt.Children.Add(new Border { Background = Placeholder(), Child = _heroInitials });
        _heroCover.CornerRadius = new CornerRadius(0);
        _heroCover.RenderTransformOrigin = new Point(0.5, 0.5);
        _heroCover.RenderTransform = _heroDrift;
        _heroArt.Children.Add(_heroCover);
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        fade.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0.38));
        _heroArt.OpacityMask = fade;
        _heroArt.SizeChanged += (_, _) => ShowHeroCover();
        heroTextPanel.Margin = new Thickness(36, 32, 12, 32);
        _heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        _heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        Grid.SetColumn(_heroArt, 1);
        _heroGrid.Children.Add(_heroArt);
        _heroGrid.Children.Add(heroTextPanel);
        _hero = new Border
        {
            Background = Forms.Res("Card"), BorderBrush = Forms.Res("Accent"), BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(18), MinHeight = 380, Child = _heroGrid,
        };
        // Clip the art to the card's rounded corners.
        _hero.SizeChanged += (_, e) => _heroGrid.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, e.NewSize.Width - 4), Math.Max(0, e.NewSize.Height - 4)), 16, 16);
        // No slow zoom on the art: on large screens it read as the picture throbbing.

        // Pairing card (teal)
        _pairTitle = new TextBlock { Text = "Your PC, untethered.", Foreground = Forms.Res("Text"), FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        _pairAddress = new TextBlock { Foreground = Forms.Res("Muted"), FontSize = 13, Margin = new Thickness(0, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };

        // The PC ID, the way to find this PC from the phone: big and white straight on the card (no box), with a quiet
        // "Copy" link beside it, so it's the first thing read after the title.
        // An icon button (Windows' copy glyph, two pages). A tick replaces it for a moment once it's copied.
        const string CopyGlyph = "", DoneGlyph = "";
        var copyIcon = new TextBlock
        {
            Text = CopyGlyph, FontFamily = (FontFamily)Application.Current.Resources["Icons"], FontSize = 18,
            Foreground = Forms.Res("AccentText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var copyId = new Button
        {
            Style = Forms.StyleOf("Ghost"), Content = copyIcon, Width = 42, Height = 42, Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 2, 0, 0), ToolTip = "Copy the PC ID",
        };
        System.Windows.Automation.AutomationProperties.SetName(copyId, "Copy the PC ID");
        var copiedTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        copiedTimer.Tick += (_, _) => { copiedTimer.Stop(); copyIcon.Text = CopyGlyph; };
        copyId.Click += (_, _) =>
        {
            if (!Toast.Copy(_deviceId?.Replace(" ", ""), "PC ID")) return;
            copyIcon.Text = DoneGlyph;
            copiedTimer.Stop();
            copiedTimer.Start();
        };
        var idLine = Forms.Horizontal(_pairId, copyId);
        idLine.VerticalAlignment = VerticalAlignment.Center;
        _pairId.Margin = new Thickness(0, 2, 0, 0);
        _pairId.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.White, BlurRadius = 18, ShadowDepth = 0, Opacity = .18, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        var idStack = new StackPanel();
        idStack.Children.Add(Kicker("YOUR PC ID"));
        idStack.Children.Add(idLine);
        _pairIdBox = new Border { Margin = new Thickness(0, 18, 0, 0), Child = idStack };
        _pairPin = new TextBlock { Foreground = Forms.Res("AccentText"), FontSize = 36, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 0) };
        _pairHint = new TextBlock { Text = "Same Wi-Fi, or Tailscale on both devices.", Foreground = Forms.Res("Muted"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        _pinBlock.Children.Add(Kicker("PAIRING PIN"));
        _pinBlock.Children.Add(_pairPin);
        var connect = new Button { MinHeight = 44, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0, 18, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            Content = Forms.Horizontal(new TextBlock { Text = "Connect phone", FontSize = 14 }, new TextBlock { Text = "  →", FontSize = 14, Foreground = Forms.Res("AccentText") }) };
        connect.Click += (_, _) => OpenStreamRequested?.Invoke();
        System.Windows.Automation.AutomationProperties.SetName(connect, "Connect phone");
        var statusRow = Forms.Horizontal(_pairDot, _pairStatus);
        var pairStack = new StackPanel();
        _pinBlock.Margin = new Thickness(0, 16, 0, 0);
        foreach (var e in new UIElement[] { statusRow, _pairTitle, _pairIdBox, _pairAddress, _pinBlock, connect, _pairHint }) pairStack.Children.Add(e);
        _pair = new Border
        {
            // Depth: lit from the top left and deepening towards the bottom right, an edge that catches the light at
            // the top, a mint glow in the corner and a faint phone in the background.
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0x20, 0x42, 0x44), 0), new(Color.FromRgb(0x17, 0x31, 0x36), .5), new(Color.FromRgb(0x10, 0x22, 0x2A), 1),
            }, new Point(0, 0), new Point(1, 1)),
            BorderBrush = new LinearGradientBrush(Theme.A(0x66), Theme.A(0x14), 90),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Child = PairLayers(pairStack),
        };
        _pairPin.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Theme.Accent, BlurRadius = 26, ShadowDepth = 0, Opacity = .45, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };

        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) });
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star), MinWidth = 340 });
        _top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(_pair, 2);
        _top.Children.Add(_hero);
        _top.Children.Add(_pair);

        // Shelf
        var viewAll = new Button { Style = Forms.StyleOf("Ghost"), Padding = new Thickness(10, 6, 10, 6), Content = Forms.Horizontal(_viewAllText, new TextBlock { Text = "  →", FontSize = 14, Foreground = Forms.Res("AccentText") }) };
        viewAll.Click += (_, _) => OpenLibraryRequested?.Invoke(null);
        System.Windows.Automation.AutomationProperties.SetName(viewAll, "View all games");
        var shelfHead = new DockPanel { Margin = new Thickness(0, 30, 0, 14) };
        DockPanel.SetDock(viewAll, Dock.Right);
        shelfHead.Children.Add(viewAll);
        // ‹ › step the shelf one card at a time (the mouse wheel over it does too).
        _shelfBack = ShelfArrow("\uE76B", "Previous games", -1);
        _shelfNext = ShelfArrow("\uE76C", "More games", 1);
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        arrows.Children.Add(_shelfBack);
        arrows.Children.Add(_shelfNext);
        DockPanel.SetDock(arrows, Dock.Right);
        shelfHead.Children.Add(arrows);
        shelfHead.Children.Add(_shelfTitle);
        _shelfScroll.Content = _shelf;
        _shelfScroll.SizeChanged += (_, _) => SizeShelf();
        _shelfScroll.ScrollChanged += (_, _) => UpdateShelfEdges();
        _shelfScroll.PreviewMouseWheel += OnShelfWheel;
        _shelf.AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler(OnShelfCardIntoView));

        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 24) };
        page.Children.Add(headline);
        page.Children.Add(_top);
        page.Children.Add(shelfHead);
        page.Children.Add(_shelfScroll);
        _pageScroll.Content = page;
        Content = _pageScroll;
        _pageScroll.SizeChanged += (_, _) => Dispatcher.BeginInvoke(SizeShelf, System.Windows.Threading.DispatcherPriority.Loaded);

        _app.Library.Changed += () => Dispatcher.BeginInvoke(Refresh);
        _app.Tracker.GameRunningChanged += (_, _) => Dispatcher.BeginInvoke(Refresh);
        Loaded += (_, _) => Refresh();
        ShowPairing(new PairingInfo(null, null, "--- ---", false, false, "Starting"));
    }

    private static TextBlock Kicker(string text) => new() { Text = text, Foreground = Forms.Res("AccentText"), FontSize = 11.5, FontWeight = FontWeights.Bold };

    private static Brush Placeholder() => new LinearGradientBrush(Color.FromRgb(0x1F, 0x2B, 0x38), Color.FromRgb(0x14, 0x1E, 0x29), 45);

    /// <summary>The pairing card's content over its glow, watermark and top highlight, clipped to the card's corners.</summary>
    private static Grid PairLayers(UIElement content)
    {
        var layers = new Grid();
        layers.Children.Add(new Border
        {
            Background = new RadialGradientBrush(Theme.A(0x38), Theme.A(0))
            {
                Center = new Point(.92, .05), GradientOrigin = new Point(.92, .05), RadiusX = .75, RadiusY = .7,
            },
        });
        layers.Children.Add(new TextBlock
        {
            Text = "", FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 190,
            Foreground = new SolidColorBrush(Theme.A(0x10)), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -18, -34),
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(-14),
        });
        // A thin light along the top edge, as if the card catches light from above.
        layers.Children.Add(new Border
        {
            Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 0, 24, 0), IsHitTestVisible = false,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 255, 255, 255), 0), new(Color.FromArgb(0x40, 255, 255, 255), .5), new(Color.FromArgb(0, 255, 255, 255), 1),
            }, 0),
        });
        if (content is FrameworkElement fe) fe.Margin = new Thickness(30, 28, 30, 28);
        layers.Children.Add(content);
        layers.SizeChanged += (_, e) => layers.Clip = new RectangleGeometry(new Rect(e.NewSize), 17, 17);
        return layers;
    }

    private static Border OnAccentGlyph(string button) => new()
    {
        Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Forms.Res("OnAccent"), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = button, Foreground = Forms.Res("Accent"), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) },
    };

    private static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    private static string SourceText(GameSource source) => source switch
    {
        GameSource.Steam => "Steam",
        GameSource.Epic => "Epic Games",
        GameSource.Folder => "Found in a folder",
        _ => "Added manually",
    };

    // ---------------- Layout ----------------

    /// <summary>Narrow windows stack the pairing card under the hero, hide the hero art and show the shelf as one column.</summary>
    public void SetCompact(bool compact)
    {
        _compact = compact;
        _top.ColumnDefinitions[0].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(7, GridUnitType.Star);
        _top.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 22);
        _top.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(4, GridUnitType.Star);
        _top.ColumnDefinitions[2].MinWidth = compact ? 0 : 340;
        Grid.SetColumn(_pair, compact ? 0 : 2);
        Grid.SetRow(_pair, compact ? 1 : 0);
        _pair.Margin = compact ? new Thickness(0, 22, 0, 0) : new Thickness(0);
        // Narrow: the art sits faintly behind the text instead of beside it.
        Grid.SetColumn(_heroArt, compact ? 0 : 1);
        Grid.SetColumnSpan(_heroArt, compact ? 2 : 1);
        _heroArt.Opacity = compact ? 0.3 : 1;
        _shelf.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
        _shelfScroll.HorizontalScrollBarVisibility = compact ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        Refresh();
    }

    /// <summary>The hero, pairing card and shelf arrive one after another when Home is opened.</summary>
    public void PlayEntrance()
    {
        if (!IsLoaded) return;
        Motion.Stagger(_top, stepMs: 80, startMs: 40);
        Motion.Stagger(_shelf, stepMs: 60, startMs: 180);
    }

    public void FocusHero()
    {
        if (IsVisible) SpatialFocus.Focus(_heroOpen.IsEnabled ? _heroOpen : _heroLibrary);
    }

    // ---------------- Content ----------------

    public void ShowPairing(PairingInfo p)
    {
        _pairStatus.Text = p.Streaming ? "STREAMING" : p.Serving ? "WAITING FOR PHONE" : p.Status.ToUpperInvariant();
        _pairStatus.Foreground = Forms.Res(p.Streaming ? "AccentText" : p.Serving ? "Warning" : "Muted");
        _pairDot.Fill = Forms.Res(p.Streaming ? "Accent" : p.Serving ? "Warning" : "Dim");
        _pairTitle.Text = p.Streaming ? "Your phone is connected." : "Your PC, untethered.";
        _deviceId = p.DeviceId;
        _pairId.Text = p.DeviceId ?? "--- --- ---";
        _pairIdBox.Visibility = p.DeviceId != null ? Visibility.Visible : Visibility.Collapsed;
        _pairAddress.Text = p.Address == null ? "The server isn't running."
            : "Address " + (p.VpnAddress != null ? $"{p.Address}  ·  VPN {p.VpnAddress}" : p.Address);
        _pairPin.Text = p.PasswordOnly ? "Password" : p.Pin;
        if (_pinBlock.Children[0] is TextBlock kicker) kicker.Text = p.PasswordOnly ? "SIGN IN WITH" : "PAIRING PIN";
        _pinBlock.Visibility = p.Serving ? Visibility.Visible : Visibility.Collapsed;
        _pairHint.Text = p.Streaming ? "Start a game and it plays on your phone." : "Same Wi-Fi, or Tailscale on both devices.";
    }

    private void Refresh()
    {
        var games = _app.Library.Snapshot().Where(g => !g.Hidden).ToList();
        var played = games.Where(g => g.LastPlayed != null).OrderByDescending(g => g.LastPlayed).ToList();
        var active = _app.Tracker.ActiveGame;
        _heroGame = active ?? played.FirstOrDefault() ?? games.OrderByDescending(g => g.Favorite).ThenByDescending(g => g.Added).FirstOrDefault();
        ShowHero(_heroGame, active != null && _heroGame?.Id == active.Id);

        var shelf = (played.Count > 0 ? played : games.OrderByDescending(g => g.Added).ToList())
            .Where(g => g.Id != _heroGame?.Id).ToList();
        // After the played games, the rest of the library, so the shelf has something to scroll through.
        if (played.Count > 0) shelf.AddRange(games.Where(g => g.LastPlayed == null && g.Id != _heroGame?.Id).OrderByDescending(g => g.Added));
        shelf = shelf.Take(ShelfMax).ToList();
        if (shelf.Count == 0 && _heroGame != null) shelf.Add(_heroGame);
        _shelfTitle.Text = played.Count > 0 ? "Recently played" : "Ready for a first play";
        _viewAllText.Text = games.Count == 1 ? "View your game" : $"View all {games.Count} games";
        _shelf.Children.Clear();
        foreach (var g in shelf) _shelf.Children.Add(ShelfCard(g));
        SmoothScroll.JumpHorizontal(_shelfScroll, 0); // a new list starts at its first card
        _shelfScroll.Visibility = shelf.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SizeShelf();
    }

    private void ShowHero(GameEntry? g, bool running)
    {
        _heroOpen.IsEnabled = g != null;
        if (g == null)
        {
            _heroKicker.Text = "WELCOME TO OMNIDECK";
            _heroTitle.Text = "Build your shelf.";
            _heroText.Text = "Scan for Steam and Epic Games installs, or add a game yourself, in the Library.";
            _heroMeta.Text = "";
            _heroCover.Background = null;
            _heroInitials.Text = "";
            return;
        }
        _heroKicker.Text = running ? "PLAYING NOW" : g.LastPlayed != null ? "JUMP BACK IN" : "FROM YOUR LIBRARY";
        _heroTitle.Text = g.Name;
        _heroText.Text = running ? "It's running on your PC. Connect your phone to play it anywhere."
            : g.LastPlayed != null ? "Pick up right where you left off." : "A new world is waiting. Make the first move.";
        _heroOpenText.Text = "Open game";
        _heroMeta.Text = (g.PlaytimeSeconds > 0 ? $"{g.PlaytimeText} played · {g.LastPlayedText}" : "Not played yet") + " · " + SourceText(g.Source);
        ShowHeroCover();
        _heroInitials.Text = Initials(g.Name);
    }

    /// <summary>The hero art, framed for the space it has (it changes shape with the window).</summary>
    private void ShowHeroCover()
    {
        double w = _heroArt.ActualWidth, h = _heroArt.ActualHeight;
        _heroCover.Background = _heroGame != null && w > 0 && h > 0
            ? CoverImages.Brush(_heroGame.CoverPath, _heroGame.BannerFraming, w / h, baseWidth: 900)
            : null;
    }

    private void OpenHero()
    {
        if (_heroGame != null) OpenLibraryRequested?.Invoke(_heroGame);
    }

    /// <summary>A shelf card: cover on the left with its source tag, text and "Open game" on the right.</summary>
    // ---------------- Shelf scrolling ----------------

    private Button ShelfArrow(string glyph, string name, int step)
    {
        var button = new Button
        {
            Style = Forms.StyleOf("Ghost"), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(2, 0, 2, 0),
            Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13 },
            ToolTip = name,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => StepShelf(step);
        return button;
    }

    /// <summary>Width of one card plus the gap after it: the distance one step moves.</summary>
    private double ShelfStep => _shelf.Children.Count > 0 && _shelf.Children[0] is FrameworkElement { ActualWidth: > 0 } first ? first.ActualWidth + ShelfGap : 300;

    /// <summary>Wide windows: three cards fill the row exactly; the rest wait off to the right.</summary>
    private void SizeShelf()
    {
        // ActualWidth, not ViewportWidth: during a resize the viewport still has the old size.
        double view = _shelfScroll.ActualWidth;
        double width = _compact || view <= 0 ? double.NaN : Math.Floor((view - ShelfGap * (ShelfSize - 1)) / ShelfSize);
        // The height left below the cards on this screen, which the shelf grows to fill.
        double room = ShelfCardHeight;
        int firstCard = (int)Math.Round(SmoothScroll.HorizontalTarget(_shelfScroll) / ShelfStep);
        if (!_compact && _pageScroll.ViewportHeight > 0 && _shelfScroll.IsVisible && _shelfScroll.Parent is UIElement page)
        {
            double top = _shelfScroll.TranslatePoint(new Point(0, 0), page).Y + 6; // the scroller's own top padding
            room = Math.Floor(_pageScroll.ViewportHeight - top - 24 /* page bottom margin */ - 10);
        }
        // Lots of height (a big screen, full screen): posters, as many across as fit with art no bigger than
        // PosterArtMax, so the space fills with more games instead of a few giant icons.
        bool poster = !double.IsNaN(width) && room >= PosterRoom;
        double artHeight = 0;
        if (poster)
        {
            double artRoom = room - PosterText;
            double target = Math.Min(artRoom, PosterArtMax);
            int across = Math.Max(ShelfSize + 1, (int)Math.Round((view + ShelfGap) / (target + ShelfGap)));
            width = Math.Floor((view - ShelfGap * (across - 1)) / across);
            artHeight = Math.Floor(Math.Min(artRoom, width * 1.25)); // up to a little taller than square, to fill the height
        }
        double height = Math.Clamp(room, ShelfCardHeight, PosterRoom);
        foreach (FrameworkElement card in _shelf.Children)
        {
            card.Width = width;
            if (card.Tag is not ShelfArt art) continue;
            if (poster) art.Poster(width, artHeight);
            else art.Size(double.IsNaN(width) ? double.NaN : width, height);
        }
        // New card widths: keep the same card first in line, lined up with the left edge, rather than part-way across one.
        if (!double.IsNaN(width)) SmoothScroll.JumpHorizontal(_shelfScroll, firstCard * (width + ShelfGap));
        UpdateShelfEdges();
    }

    private void StepShelf(int cards)
    {
        double step = ShelfStep;
        double from = Math.Round(SmoothScroll.HorizontalTarget(_shelfScroll) / step) * step;
        SmoothScroll.ToHorizontal(_shelfScroll, from + cards * step);
    }

    /// <summary>The wheel over the shelf glides it one card per notch, while there's more that way; then the page scrolls.</summary>
    private void OnShelfWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_compact || _shelfScroll.ScrollableWidth <= 0) return;
        int cards = e.Delta < 0 ? 1 : -1;
        double target = SmoothScroll.HorizontalTarget(_shelfScroll);
        if (cards > 0 && target >= _shelfScroll.ScrollableWidth - 0.5 || cards < 0 && target <= 0.5) return;
        e.Handled = true;
        StepShelf(cards);
    }

    /// <summary>Arrow keys or a controller onto a card off to the side: glide it into view instead of jumping.</summary>
    private void OnShelfCardIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_compact || e.TargetObject is not FrameworkElement target || _shelfScroll.ScrollableWidth <= 0) return;
        var card = _shelf.Children.OfType<FrameworkElement>().FirstOrDefault(c => c == target || c.IsAncestorOf(target));
        if (card == null) return;
        e.Handled = true;
        double left = card.TransformToAncestor(_shelf).Transform(new Point(0, 0)).X;
        double view = _shelfScroll.ViewportWidth, offset = SmoothScroll.HorizontalTarget(_shelfScroll);
        if (left < offset) SmoothScroll.ToHorizontal(_shelfScroll, left);
        else if (left + card.ActualWidth > offset + view) SmoothScroll.ToHorizontal(_shelfScroll, left + card.ActualWidth - view);
    }

    /// <summary>Cards fade at an edge only while there's more to see that way; the arrows show only when there's somewhere to go.</summary>
    private void UpdateShelfEdges()
    {
        bool scrolls = !_compact && _shelfScroll.ScrollableWidth > 1;
        bool before = scrolls && _shelfScroll.HorizontalOffset > 1, after = scrolls && _shelfScroll.HorizontalOffset < _shelfScroll.ScrollableWidth - 1;
        _shelfBack.Visibility = _shelfNext.Visibility = scrolls ? Visibility.Visible : Visibility.Collapsed;
        _shelfBack.IsEnabled = before;
        _shelfNext.IsEnabled = after;
        if (!scrolls || _shelfScroll.ActualWidth <= 0)
        {
            _shelfScroll.OpacityMask = null;
            return;
        }
        double fade = Math.Min(0.12, 48 / _shelfScroll.ActualWidth);
        _shelfScroll.OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new(before ? Colors.Transparent : Colors.Black, 0),
            new(Colors.Black, before ? fade : 0),
            new(Colors.Black, after ? 1 - fade : 1),
            new(after ? Colors.Transparent : Colors.Black, 1),
        }, 0);
    }

    private Button ShelfCard(GameEntry g)
    {
        bool running = _app.Tracker.IsRunning(g.Id);
        var cover = CoverImages.Brush(g.CoverPath, g.CoverCrop, 1.0, baseWidth: 260); // square: icons fill it edge to edge
        var art = new Grid { Width = ShelfCardHeight, Height = ShelfCardHeight };
        var placeholder = new Border { CornerRadius = new CornerRadius(10, 0, 0, 10), Background = Placeholder(),
            Child = new TextBlock { Text = Initials(g.Name), Foreground = Forms.Res("Dim"), FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        art.Children.Add(placeholder);
        var coverBorder = new Border { CornerRadius = new CornerRadius(10, 0, 0, 10), Background = cover };
        art.Children.Add(coverBorder);
        art.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x0B, 0x10, 0x17)), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(7), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = g.Source switch { GameSource.Steam => "STEAM", GameSource.Epic => "EPIC", GameSource.Folder => "FOLDER", _ => "MANUAL" }, Foreground = Forms.Res("TabText"), FontSize = 9.5, FontWeight = FontWeights.Bold },
        });

        var text = new StackPanel { Margin = new Thickness(18, 16, 16, 16), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "PC GAME", Foreground = Forms.Res("Dim"), FontSize = 11, FontWeight = FontWeights.Bold });
        var name = new TextBlock { Text = g.Name, Foreground = Forms.Res("Text"), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        text.Children.Add(name);
        text.Children.Add(new TextBlock
        {
            Text = running ? "Running now" : g.LastPlayed == null ? "Not played yet" : g.LastPlayedText,
            Foreground = Forms.Res(running ? "AccentText" : "Muted"), FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(Forms.Horizontal(new TextBlock { Text = "Open game", Foreground = Forms.Res("AccentText"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 0) },
            new TextBlock { Text = "  →", Foreground = Forms.Res("AccentText"), FontSize = 13.5, Margin = new Thickness(0, 14, 0, 0) }));

        var row = new DockPanel { MinHeight = 150 };
        DockPanel.SetDock(art, Dock.Left);
        row.Children.Add(art);
        row.Children.Add(text);
        var card = new Button
        {
            Style = Forms.StyleOf("Action"), Background = Forms.Res("Card"), Content = row, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = _compact ? new Thickness(0, 0, 0, ShelfGap) : new Thickness(0, 0, ShelfGap, 0),
            ToolTip = $"Open {g.Name}",
            Tag = new ShelfArt { Box = art, Cover = coverBorder, Game = g, Name = name, Text = text, Corners = [placeholder, coverBorder] },
        };
        System.Windows.Automation.AutomationProperties.SetName(card, $"Open {g.Name}");
        card.Click += (_, _) => OpenLibraryRequested?.Invoke(g);
        Motion.Lift(card);
        return card;
    }
}
