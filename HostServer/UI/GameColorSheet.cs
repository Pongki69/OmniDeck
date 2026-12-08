using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The Stats chart's colours, one per game: pick a game on the left, then drag in the colour square and along the
/// hue bar, tap a swatch, or type a hex code or RGB values. Nothing changes on the page until Save.
/// </summary>
public sealed class GameColorSheet : Border
{
    /// <summary>A game in the list: its colour now, the one it gets without a choice of its own, and whether it has one.</summary>
    public sealed record Item(string Id, string Name, Color Current, Color Default, bool Custom);

    private static readonly Color[] Swatches =
    {
        Color.FromRgb(0x5E, 0xE6, 0xB8), Color.FromRgb(0x5B, 0x9D, 0xFF), Color.FromRgb(0xB4, 0x8C, 0xFF), Color.FromRgb(0xFF, 0x6B, 0x9A),
        Color.FromRgb(0xFF, 0x7A, 0x45), Color.FromRgb(0xFF, 0xB5, 0x47), Color.FromRgb(0xF5, 0xE6, 0x63), Color.FromRgb(0x9B, 0xE1, 0x5D),
        Color.FromRgb(0x4F, 0xD1, 0xC5), Color.FromRgb(0x00, 0xB0, 0x50), Color.FromRgb(0xE5, 0x48, 0x4D), Color.FromRgb(0xF2, 0xF4, 0xF8),
    };

    private const double SquareWidth = 300, SquareHeight = 200, HueHeight = 14;

    private readonly List<Item> _items;
    /// <summary>Edits so far: a colour, or null to go back to the default.</summary>
    private readonly Dictionary<string, Color?> _pending = new();
    private readonly Dictionary<string, (Button Row, Border Dot)> _rows = new();
    private string _selected;
    private double _h, _s, _v;
    private bool _updating;

    private readonly Grid _square;
    private readonly Border _hueFill = new() { CornerRadius = new CornerRadius(10) };
    private readonly Canvas _squareCanvas = new() { Width = SquareWidth, Height = SquareHeight, Background = Brushes.Transparent, Cursor = Cursors.Cross };
    private readonly Ellipse _squareThumb;
    private readonly Canvas _hueCanvas = new() { Height = 22, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    private readonly Ellipse _hueThumb;
    private readonly TextBox _hex = Field(96);
    private readonly TextBox _r = Field(60), _g = Field(60), _b = Field(60);
    private readonly Border _newSwatch = new(), _currentSwatch = new();
    private readonly Border _sampleBar = new() { Height = 14, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left, Width = 150 };
    private readonly TextBlock _editing = new() { Foreground = Forms.Res("Text"), FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _reset;

    public Button SaveButton { get; }

    /// <param name="save">Gets every game whose colour changed: its new colour, or null for the default.</param>
    public GameColorSheet(IReadOnlyList<Item> games, string? select, Action<IReadOnlyDictionary<string, Color?>> save, Action close)
    {
        _items = games.ToList();
        _selected = _items.Any(i => i.Id == select) ? select! : _items[0].Id;

        // ---- Left: the games ----
        var list = new StackPanel();
        foreach (var item in _items)
        {
            var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1) };
            var name = new TextBlock { Text = item.Name, Foreground = Forms.Res("Text"), FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var content = new DockPanel();
            DockPanel.SetDock(dot, Dock.Left);
            content.Children.Add(dot);
            content.Children.Add(name);
            var row = new Button { Style = Forms.StyleOf("MenuRow"), Content = content, Padding = new Thickness(12, 9, 12, 9), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 2), BorderThickness = new Thickness(1) };
            AutomationProperties.SetName(row, item.Name);
            string id = item.Id;
            row.Click += (_, _) => Pick(id);
            _rows[id] = (row, dot);
            list.Children.Add(row);
        }
        var listScroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 400, Focusable = false };
        var left = new DockPanel { Width = 230, Margin = new Thickness(0, 0, 24, 0) };
        var gamesCaption = Caption("GAMES");
        DockPanel.SetDock(gamesCaption, Dock.Top);
        left.Children.Add(gamesCaption);
        left.Children.Add(listScroll);

        // ---- Right: the picker ----
        // The square: the hue at full strength, washed toward white on the left and toward black at the bottom.
        // The colours are clipped to rounded corners; the handle sits above them unclipped, so it shows whole at the edges.
        var colours = new Grid { Width = SquareWidth, Height = SquareHeight, Clip = new RectangleGeometry(new Rect(0, 0, SquareWidth, SquareHeight), 10, 10) };
        colours.Children.Add(_hueFill);
        colours.Children.Add(new Border { Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 0) });
        colours.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        colours.Children.Add(new Border { CornerRadius = new CornerRadius(10), BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1) });
        _squareThumb = Thumb(18);
        _squareCanvas.Children.Add(_squareThumb);
        _square = new Grid { Width = SquareWidth, Height = SquareHeight, Children = { colours, _squareCanvas } };
        var squareFrame = new Border { Child = _square, HorizontalAlignment = HorizontalAlignment.Left };
        Drag(_squareCanvas, p =>
        {
            _s = Math.Clamp(p.X / SquareWidth, 0, 1);
            _v = 1 - Math.Clamp(p.Y / SquareHeight, 0, 1);
            Changed(fromHsv: true);
        });

        // The hue bar, under the square.
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
        var hueBar = new Border { Height = HueHeight, CornerRadius = new CornerRadius(HueHeight / 2), Background = rainbow, Width = SquareWidth, Margin = new Thickness(0, 4, 0, 0), BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1) };
        _hueThumb = Thumb(20);
        _hueCanvas.Width = SquareWidth;
        _hueCanvas.Children.Add(hueBar);
        _hueCanvas.Children.Add(_hueThumb);
        Drag(_hueCanvas, p =>
        {
            _h = Math.Clamp(p.X / SquareWidth, 0, 0.9999) * 360;
            Changed(fromHsv: true);
        });
        var hueHost = new Border { Margin = new Thickness(0, 14, 0, 0), Child = _hueCanvas, HorizontalAlignment = HorizontalAlignment.Left };

        // Quick picks.
        var swatches = new System.Windows.Controls.Primitives.UniformGrid { Columns = Swatches.Length, Width = SquareWidth + 4, Margin = new Thickness(-2, 14, 0, 0) };
        foreach (var c in Swatches)
        {
            var chip = new Button
            {
                Width = 23, Height = 23, MinWidth = 0, MinHeight = 0, Margin = new Thickness(0), Cursor = Cursors.Hand, ToolTip = HexColor.Format(c),
                Template = SwatchTemplate(), Background = new SolidColorBrush(c),
            };
            AutomationProperties.SetName(chip, "Colour " + HexColor.Format(c));
            var color = c;
            chip.Click += (_, _) => SetColor(color);
            swatches.Children.Add(chip);
        }

        // Typed values.
        var fields = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        fields.Children.Add(Labeled("HEX", _hex, 0));
        fields.Children.Add(Labeled("R", _r, 12));
        fields.Children.Add(Labeled("G", _g, 8));
        fields.Children.Add(Labeled("B", _b, 8));
        foreach (var box in new[] { _hex, _r, _g, _b })
        {
            box.TextChanged += (_, _) => FromFields(box);
            box.LostKeyboardFocus += (_, _) => ShowFields(); // tidy what was typed ("3af" becomes "#33AAFF")
        }

        var picker = new StackPanel { Children = { squareFrame, hueHost, swatches, fields } };

        // Beside the picker: what is being edited, Current against New, and how its bar will look.
        _currentSwatch.Height = _newSwatch.Height = 56;
        _currentSwatch.CornerRadius = new CornerRadius(12, 0, 0, 12);
        _newSwatch.CornerRadius = new CornerRadius(0, 12, 12, 0);
        var compare = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        compare.ColumnDefinitions.Add(new ColumnDefinition());
        compare.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_newSwatch, 1);
        compare.Children.Add(_currentSwatch);
        compare.Children.Add(_newSwatch);
        var compareLabels = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        compareLabels.ColumnDefinitions.Add(new ColumnDefinition());
        compareLabels.ColumnDefinitions.Add(new ColumnDefinition());
        var currentLabel = new TextBlock { Text = "Current", Foreground = Forms.Res("Muted"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
        var newLabel = new TextBlock { Text = "New", Foreground = Forms.Res("Text"), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(newLabel, 1);
        compareLabels.Children.Add(currentLabel);
        compareLabels.Children.Add(newLabel);

        var sampleTrack = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        sampleTrack.Children.Add(new Border { Height = 14, CornerRadius = new CornerRadius(7), Background = Forms.Res("CardRaised"), Opacity = 0.6 });
        sampleTrack.Children.Add(_sampleBar);

        _reset = new Button { Style = Forms.StyleOf("Ghost"), Content = Forms.IconText("", "Use the default"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-12, 14, 0, 0) };
        _reset.Click += (_, _) => ResetSelected();

        var side = new StackPanel
        {
            Width = 210, Margin = new Thickness(22, 0, 0, 0),
            Children = { Caption("EDITING"), _editing, compare, compareLabels, Caption("IN THE RANKING", top: 18), sampleTrack, _reset },
        };

        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { picker, side } };
        var rightWrap = new StackPanel { Children = { Caption("COLOUR"), right } };

        var columns = new DockPanel();
        DockPanel.SetDock(left, Dock.Left);
        columns.Children.Add(left);
        columns.Children.Add(rightWrap);

        // ---- Header and footer ----
        var title = new TextBlock { Text = "Chart colours", Foreground = Forms.Res("Text"), FontSize = 24, FontWeight = FontWeights.SemiBold };
        var subtitle = new TextBlock { Text = "Pick a game, then drag to choose its colour. The chart, legend and ranking use it.", Foreground = Forms.Res("Muted"), FontSize = 13.5, Margin = new Thickness(0, 6, 0, 22) };
        var x = new Button
        {
            Style = Forms.StyleOf("Ghost"), Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -14, -22, 0), ToolTip = "Close",
            Content = new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 12, Foreground = Forms.Res("Muted") },
        };
        AutomationProperties.SetName(x, "Close");
        x.Click += (_, _) => close();

        var cancel = new Button { Style = Forms.StyleOf("Action"), Content = "Cancel", MinWidth = 110, Margin = new Thickness(0, 0, 10, 0) };
        cancel.Click += (_, _) => close();
        SaveButton = new Button { Style = Forms.StyleOf("Primary"), Content = "Save colours", MinWidth = 140 };
        SaveButton.Click += (_, _) =>
        {
            var changed = _pending.Where(kv => _items.First(i => i.Id == kv.Key) is var item && (kv.Value is { } c ? !item.Custom || c != item.Current : item.Custom))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            close();
            if (changed.Count > 0) save(changed);
        };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 26, 0, 0), Children = { cancel, SaveButton } };

        var body = new StackPanel { Children = { title, subtitle, columns, footer } };
        Background = Forms.Res("Card");
        BorderBrush = Forms.Res("RimStrong");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(24);
        Padding = new Thickness(36, 30, 36, 26);
        Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Direction = 270, Opacity = 0.6, Color = Colors.Black };
        Child = new Grid { Children = { body, x } };
        AutomationProperties.SetName(this, "Chart colours");

        RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        RenderTransform = scale;
        Loaded += (_, _) =>
        {
            if (!Motion.Enabled) return;
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        };

        foreach (var item in _items) _rows[item.Id].Dot.Background = new SolidColorBrush(item.Current);
        Pick(_selected);
    }

    /// <summary>The row to focus first: the game being edited.</summary>
    public Button FirstFocus => _rows[_selected].Row;

    // ---------------- Editing ----------------

    private Item SelectedItem => _items.First(i => i.Id == _selected);

    private Color EditedColor(Item item) => _pending.TryGetValue(item.Id, out var c) ? c ?? item.Default : item.Current;

    private void Pick(string id)
    {
        _selected = id;
        foreach (var (key, (row, _)) in _rows)
        {
            bool on = key == id;
            row.BorderBrush = on ? Forms.Res("Accent") : Brushes.Transparent;
            row.Background = on ? Forms.Res("AccentSoft") : Brushes.Transparent;
        }
        var item = SelectedItem;
        _editing.Text = item.Name;
        _currentSwatch.Background = new SolidColorBrush(item.Current);
        LoadColor(EditedColor(item));
    }

    private void ResetSelected()
    {
        // Null rather than the default's colour, so the game keeps following the theme and its rank.
        var item = SelectedItem;
        _pending[item.Id] = null;
        LoadColor(item.Default);
    }

    /// <summary>A colour from a swatch: it moves the square and hue bar too.</summary>
    private void SetColor(Color c)
    {
        _pending[_selected] = c;
        LoadColor(c);
    }

    private void LoadColor(Color c)
    {
        (_h, _s, _v) = ToHsv(c);
        _updating = true;
        ShowFields(c);
        _updating = false;
        ShowPicker();
        ShowEdited(c);
    }

    /// <summary>The square or hue bar moved.</summary>
    private void Changed(bool fromHsv)
    {
        var c = FromHsv(_h, _s, _v);
        _pending[_selected] = c;
        if (fromHsv)
        {
            _updating = true;
            ShowFields(c);
            _updating = false;
        }
        ShowPicker();
        ShowEdited(c);
    }

    private void FromFields(TextBox source)
    {
        if (_updating) return;
        Color c;
        if (source == _hex)
        {
            if (!HexColor.TryParse(_hex.Text, out c)) return;
        }
        else
        {
            if (!byte.TryParse(_r.Text, out byte r) || !byte.TryParse(_g.Text, out byte g) || !byte.TryParse(_b.Text, out byte b)) return;
            c = Color.FromRgb(r, g, b);
        }
        (_h, _s, _v) = ToHsv(c, keepHue: _h);
        _pending[_selected] = c;
        _updating = true;
        if (source == _hex) ShowRgb(c);
        else _hex.Text = HexColor.Format(c);
        _updating = false;
        ShowPicker();
        ShowEdited(c);
    }

    private void ShowFields() => ShowFields(FromHsv(_h, _s, _v));

    private void ShowFields(Color c)
    {
        bool was = _updating;
        _updating = true;
        _hex.Text = HexColor.Format(c);
        ShowRgb(c);
        _updating = was;
    }

    private void ShowRgb(Color c)
    {
        _r.Text = c.R.ToString(CultureInfo.InvariantCulture);
        _g.Text = c.G.ToString(CultureInfo.InvariantCulture);
        _b.Text = c.B.ToString(CultureInfo.InvariantCulture);
    }

    private void ShowPicker()
    {
        _hueFill.Background = new SolidColorBrush(FromHsv(_h, 1, 1));
        Canvas.SetLeft(_squareThumb, _s * SquareWidth - _squareThumb.Width / 2);
        Canvas.SetTop(_squareThumb, (1 - _v) * SquareHeight - _squareThumb.Height / 2);
        _squareThumb.Fill = new SolidColorBrush(FromHsv(_h, _s, _v));
        Canvas.SetLeft(_hueThumb, _h / 360 * SquareWidth - _hueThumb.Width / 2);
        Canvas.SetTop(_hueThumb, (_hueCanvas.Height - _hueThumb.Height) / 2);
        _hueThumb.Fill = new SolidColorBrush(FromHsv(_h, 1, 1));
    }

    /// <summary>The New swatch, the sample bar and the game's dot in the list follow the colour as it changes.</summary>
    private void ShowEdited(Color c)
    {
        _newSwatch.Background = new SolidColorBrush(c);
        _sampleBar.Background = new LinearGradientBrush(Theme.Mix(c, Colors.Black, 0.12), c, 0);
        _sampleBar.Effect = new DropShadowEffect { Color = c, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.35 };
        _rows[_selected].Dot.Background = new SolidColorBrush(c);
        _reset.IsEnabled = _pending.TryGetValue(_selected, out var p) ? p != null : SelectedItem.Custom;
    }

    // ---------------- Pieces ----------------

    /// <summary>Follows the mouse while the button is held, from the first press on.</summary>
    private static void Drag(FrameworkElement area, Action<Point> moved)
    {
        area.MouseLeftButtonDown += (_, e) =>
        {
            area.CaptureMouse();
            moved(e.GetPosition(area));
            e.Handled = true;
        };
        area.MouseMove += (_, e) => { if (area.IsMouseCaptured) moved(e.GetPosition(area)); };
        area.MouseLeftButtonUp += (_, _) => area.ReleaseMouseCapture();
    }

    private static Ellipse Thumb(double size) => new()
    {
        Width = size, Height = size, Stroke = Brushes.White, StrokeThickness = 3, IsHitTestVisible = false,
        Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.7, Color = Colors.Black },
    };

    private static TextBox Field(double width) => new()
    {
        Width = width, MinWidth = 0, FontSize = 13.5, VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(4, 0, 4, 0), MaxLength = 7,
    };

    private static FrameworkElement Labeled(string label, TextBox box, double left)
    {
        AutomationProperties.SetName(box, label);
        return new StackPanel
        {
            Margin = new Thickness(left, 0, 0, 0),
            Children = { new TextBlock { Text = label, Foreground = Forms.Res("Dim"), FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(2, 0, 0, 4) }, box },
        };
    }

    private static TextBlock Caption(string text, double top = 0) => new()
    {
        Text = text, Foreground = Forms.Res("Dim"), FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(2, top, 0, 10),
    };

    /// <summary>A round colour chip with a light ring on hover and focus.</summary>
    private static ControlTemplate SwatchTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.Name = "Ring";
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
        ring.SetValue(Border.PaddingProperty, new Thickness(2));
        var fill = new FrameworkElementFactory(typeof(Border));
        fill.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        fill.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        ring.AppendChild(fill);
        t.VisualTree = ring;
        foreach (var trigger in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var on = new Trigger { Property = trigger, Value = true };
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.White, "Ring"));
            t.Triggers.Add(on);
        }
        return t;
    }

    // ---------------- Colour maths ----------------

    /// <summary>Hue 0–360, saturation and value 0–1.</summary>
    public static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = (h % 360) switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        static byte B(double d) => (byte)Math.Round(Math.Clamp(d, 0, 1) * 255);
        return Color.FromRgb(B(r + m), B(g + m), B(b + m));
    }

    /// <param name="keepHue">For greys (no hue of their own): the hue to keep, so the bar doesn't jump to red.</param>
    public static (double H, double S, double V) ToHsv(Color c, double keepHue = 0)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = keepHue;
        if (d > 0)
        {
            if (max == r) h = 60 * ((g - b) / d % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }
        return (h, max == 0 ? 0 : d / max, max);
    }
}
