using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The phone app's controller screen, on the PC: a photo of an Xbox controller beside a rotating "Xbox inputs"
/// wheel. Turn the wheel (scroll, drag, arrow keys or the d-pad) or click an input, and a mint ring slides to it
/// on the controller; bumpers and triggers switch to the top view. Pressing a real button lights it and turns the
/// wheel to it, so the same screen is also the button tester.
/// </summary>
public sealed class ControllerMap : Grid
{
    /// <summary>One input: where it sits on the front photo (0–1), and what lights it.</summary>
    private sealed record Spot(string Label, double X, double Y, PadButtons Button = PadButtons.None, Func<PadSnapshot, bool>? Analog = null);

    // Positions copied from the phone app (ControllerMappingPreview.kt) so both screens point at the same places.
    private static readonly Spot[] Spots =
    {
        new("LT  Left trigger", .24, .095, Analog: s => s.LeftTrigger > .1),
        new("LB  Left bumper", .245, .135, PadButtons.LeftShoulder),
        new("Left stick", .239, .337, PadButtons.LeftThumb, s => Math.Abs(s.LeftX) > .3 || Math.Abs(s.LeftY) > .3),
        new("View", .433, .35, PadButtons.Back),
        new("D-pad  ↑", .367, .52, PadButtons.DpadUp),
        new("D-pad  ←", .315, .58, PadButtons.DpadLeft),
        new("D-pad  →", .418, .58, PadButtons.DpadRight),
        new("D-pad  ↓", .367, .64, PadButtons.DpadDown),
        new("RT  Right trigger", .76, .095, Analog: s => s.RightTrigger > .1),
        new("RB  Right bumper", .755, .135, PadButtons.RightShoulder),
        new("Xbox Guide", .50, .235, PadButtons.Guide),
        new("Y  Button", .765, .24, PadButtons.Y),
        new("X  Button", .695, .335, PadButtons.X),
        new("Menu", .568, .35, PadButtons.Start),
        new("B  Button", .832, .345, PadButtons.B),
        new("A  Button", .765, .45, PadButtons.A),
        new("Right stick", .63, .56, PadButtons.RightThumb, s => Math.Abs(s.RightX) > .3 || Math.Abs(s.RightY) > .3),
    };

    private const double PhotoAspect = 1536.0 / 1024.0;
    private const double ItemStep = 46;

    private readonly Grid _photo = new(); // not clipped: the glow may spill past the photo
    private readonly Image _front = new() { Stretch = Stretch.Uniform };
    private readonly Image _top = new() { Stretch = Stretch.Uniform, Opacity = 0 };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Ellipse _glow = new() { IsHitTestVisible = false };
    private readonly Border _ring = new() { BorderBrush = Forms.Res("Accent"), BorderThickness = new Thickness(2.5), IsHitTestVisible = false };
    private readonly TranslateTransform _ringAt = new();
    private readonly Dictionary<int, Ellipse> _pressed = new();
    private readonly Canvas _wheel = new() { ClipToBounds = true, Background = Brushes.Transparent, Focusable = true, Cursor = Cursors.SizeNS };
    private readonly Border[] _items;
    private readonly TextBlock _caption = new() { Foreground = Forms.Res("Text"), FontSize = 16, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _signal = new() { FontSize = 11.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 0) };
    private int _selected = Array.FindIndex(Spots, s => s.Label == "A  Button");
    private double _wheelPos;
    private bool _topView;
    private Point? _dragFrom;
    private double _dragStartPos;
    private PadButtons _lastButtons;

    /// <summary>Wheel position in items, animated; whole numbers centre an item.</summary>
    private static readonly DependencyProperty WheelPosProperty = DependencyProperty.Register(
        "WheelPos", typeof(double), typeof(ControllerMap), new PropertyMetadata(0.0, (d, e) => ((ControllerMap)d).OnWheelPos((double)e.NewValue)));

    public ControllerMap()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });

        // ---- The photo, faded into the card at the edges (the pictures carry their own dark studio backdrop) ----
        _front.Source = Load("controller-front.png");
        _top.Source = Load("controller-top.png");
        RenderOptions.SetBitmapScalingMode(_front, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_top, BitmapScalingMode.HighQuality);
        var fade = new RadialGradientBrush { RadiusX = 0.62, RadiusY = 0.66, GradientStops = { new GradientStop(Colors.Black, 0.72), new GradientStop(Colors.Transparent, 1) } };
        fade.Freeze();
        var pictures = new Grid { OpacityMask = fade, Children = { _front, _top } };
        _ring.RenderTransform = _ringAt;
        _glow.RenderTransform = new TranslateTransform();
        _overlay.Children.Add(_glow);
        _overlay.Children.Add(_ring);
        _photo.Children.Add(pictures);
        _photo.Children.Add(_overlay);
        var box = new AspectRatioBox { Ratio = 1 / PhotoAspect, Child = _photo, MaxWidth = 620 };
        _photo.SizeChanged += (_, _) => PlaceRing(animate: false);

        var left = new DockPanel();
        var status = new StackPanel { Margin = new Thickness(4, 10, 0, 0) };
        status.Children.Add(_caption);
        status.Children.Add(_signal);
        DockPanel.SetDock(status, Dock.Bottom);
        left.Children.Add(status);
        left.Children.Add(box);
        Children.Add(left);

        // ---- The wheel ----
        _items = Spots.Select(WheelItem).ToArray();
        foreach (var item in _items) _wheel.Children.Add(item);
        _wheel.SizeChanged += (_, _) => OnWheelPos(_wheelPos);
        _wheel.MouseWheel += (_, e) =>
        {
            Step(e.Delta > 0 ? -1 : 1);
            e.Handled = true;
        };
        _wheel.MouseLeftButtonDown += OnDragStart;
        _wheel.MouseMove += OnDrag;
        _wheel.MouseLeftButtonUp += OnDragEnd;
        _wheel.KeyDown += OnKey;
        _wheel.GotKeyboardFocus += (_, _) => Highlight();
        _wheel.LostKeyboardFocus += (_, _) => Highlight();
        System.Windows.Automation.AutomationProperties.SetName(_wheel, "Xbox inputs. Up and down turn the wheel.");

        var panel = new Border
        {
            Background = Forms.Res("Recessed"), BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20),
            Padding = new Thickness(12, 12, 12, 10), MinHeight = 340,
        };
        var wheelDock = new DockPanel();
        var head = new TextBlock { Text = "XBOX INPUTS", Style = Forms.StyleOf("Caption"), Margin = new Thickness(4, 0, 0, 8) };
        var foot = new TextBlock { Text = "SCROLL OR DRAG TO ROTATE", Foreground = Forms.Res("Dim"), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 8, 0, 0) };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        wheelDock.Children.Add(head);
        wheelDock.Children.Add(foot);
        wheelDock.Children.Add(_wheel);
        panel.Child = wheelDock;
        SetColumn(panel, 2);
        Children.Add(panel);

        _wheelPos = _selected;
        SetValue(WheelPosProperty, (double)_selected);
        Select(_selected, animateWheel: false);
        Show(PadSnapshot.Disconnected);
    }

    private static BitmapImage? Load(string name)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri($"pack://application:,,,/Assets/{name}");
            image.DecodePixelWidth = 1240; // sharp at the largest size shown, half the memory of the full picture
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private Border WheelItem(Spot spot, int index)
    {
        var label = new TextBlock { Text = spot.Label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var icon = Icon(spot);
        icon.Margin = new Thickness(0, 0, 10, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } };
        var item = new Border
        {
            Height = ItemStep - 8, CornerRadius = new CornerRadius((ItemStep - 8) / 2), BorderThickness = new Thickness(1), Padding = new Thickness(12, 0, 12, 0),
            Child = row, Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(),
        };
        item.Tag = index;
        return item;
    }

    private static string FaceLetter(Spot spot) =>
        spot.Button switch { PadButtons.A => "A", PadButtons.B => "B", PadButtons.X => "X", PadButtons.Y => "Y", _ => "" };

    /// <summary>A small badge: the face buttons in their Xbox colours, a shape for everything else.</summary>
    private static FrameworkElement Icon(Spot spot)
    {
        string letter = FaceLetter(spot);
        if (letter.Length > 0) return PadGlyphs.Chip(letter);
        string text = spot.Label switch
        {
            var l when l.StartsWith("LT") => "LT",
            var l when l.StartsWith("RT") => "RT",
            var l when l.StartsWith("LB") => "LB",
            var l when l.StartsWith("RB") => "RB",
            var l when l.StartsWith("Left stick") => "LS",
            var l when l.StartsWith("Right stick") => "RS",
            var l when l.StartsWith("D-pad") => "✛",
            "View" => "⧉",
            "Menu" => "≡",
            _ => "⊗",
        };
        return new Border
        {
            MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Forms.Res("TabText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    // ---------------- Wheel ----------------

    /// <summary>The wheel loops, like the phone's: after the last input comes the first again.</summary>
    private static int Wrap(double i) => (int)(((Math.Round(i) % Spots.Length) + Spots.Length) % Spots.Length);

    private void Step(int by) => Select(Wrap(_selected + by));

    private void Select(int index, bool animateWheel = true)
    {
        _selected = index;
        // Turn the short way round to the item, from wherever the wheel is now.
        double delta = index - Wrap(_wheelPos);
        delta -= Spots.Length * Math.Round(delta / Spots.Length);
        double target = Math.Round(_wheelPos) + delta;
        if (animateWheel && Motion.Enabled)
            BeginAnimation(WheelPosProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(380)) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            BeginAnimation(WheelPosProperty, null);
            SetValue(WheelPosProperty, target);
        }
        var spot = Spots[index];
        _caption.Text = spot.Label.Replace("  ", " · ");
        bool top = IsShoulder(spot);
        if (top != _topView)
        {
            _topView = top;
            var d = TimeSpan.FromMilliseconds(420);
            _top.BeginAnimation(OpacityProperty, new DoubleAnimation(top ? 1 : 0, d) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
            _front.BeginAnimation(OpacityProperty, new DoubleAnimation(top ? 0 : 1, d) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
            foreach (var (i, p) in _pressed) p.Visibility = IsShoulder(Spots[i]) == top ? Visibility.Visible : Visibility.Hidden;
        }
        PlaceRing(animate: true);
        Highlight();
    }

    private void OnWheelPos(double pos)
    {
        _wheelPos = pos;
        double w = _wheel.ActualWidth, h = _wheel.ActualHeight;
        if (w <= 0 || h <= 0) return;
        for (int i = 0; i < _items.Length; i++)
        {
            double offset = i - pos;
            offset -= Spots.Length * Math.Round(offset / Spots.Length); // nearest copy round the loop
            double depth = Math.Abs(offset);
            var item = _items[i];
            item.Visibility = depth > 4 ? Visibility.Hidden : Visibility.Visible;
            double scale = 1 - Math.Min(depth, 4) * .08;
            item.Width = w * .96;
            // A slight curve, as if the list were printed on a turning drum.
            Canvas.SetLeft(item, (w - item.Width) / 2 + Math.Sin(offset * .43) * w * .04);
            Canvas.SetTop(item, h / 2 + offset * ItemStep * (1 - Math.Min(depth, 4) * .03) - item.Height / 2);
            var s = (ScaleTransform)item.RenderTransform;
            s.ScaleX = s.ScaleY = scale;
            item.Opacity = Math.Max(.25, 1 - depth * .2);
            Panel.SetZIndex(item, 100 - (int)(depth * 10));
        }
    }

    private void Highlight()
    {
        for (int i = 0; i < _items.Length; i++)
        {
            bool on = i == _selected;
            var item = _items[i];
            item.Background = Forms.Res(on ? "AccentContainer" : "CardRaised");
            item.BorderBrush = on ? Forms.Res(_wheel.IsKeyboardFocused ? "AccentHover" : "Accent") : Forms.Res("Rim");
            item.BorderThickness = new Thickness(on && _wheel.IsKeyboardFocused ? 2 : 1);
            if (item.Child is StackPanel { Children: [_, TextBlock label] })
            {
                label.Foreground = Forms.Res(on ? "Text" : "TabText");
                label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        _wheel.Focus();
        _dragFrom = e.GetPosition(_wheel);
        _dragStartPos = _wheelPos;
        _wheel.CaptureMouse();
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not Point from || e.LeftButton != MouseButtonState.Pressed) return;
        double pos = _dragStartPos - (e.GetPosition(_wheel).Y - from.Y) / ItemStep;
        BeginAnimation(WheelPosProperty, null);
        SetValue(WheelPosProperty, pos);
        int nearest = Wrap(pos);
        if (nearest != _selected)
        {
            _selected = nearest;
            _caption.Text = Spots[nearest].Label.Replace("  ", " · ");
            Highlight();
        }
    }

    private void OnDragEnd(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(_wheel);
        _wheel.ReleaseMouseCapture();
        bool moved = _dragFrom is Point from && Math.Abs(at.Y - from.Y) >= 4;
        _dragFrom = null;
        if (moved)
        {
            Select(Wrap(_wheelPos)); // settle on the nearest input
            return;
        }
        // A click picks the item under the pointer (the wheel holds the mouse while pressed, so items never see it).
        for (var d = _wheel.InputHitTest(at) as DependencyObject; d != null && d != _wheel; d = VisualTreeHelper.GetParent(d))
            if (d is Border { Tag: int index }) { Select(index); return; }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        int by = e.Key switch { Key.Up => -1, Key.Down => 1, Key.PageUp => -4, Key.PageDown => 4, _ => 0 };
        if (by == 0) return;
        Select(Wrap(_selected + by));
        e.Handled = true;
    }

    // ---------------- Photo ----------------

    private static bool IsShoulder(Spot s) => s.Label.StartsWith("LT") || s.Label.StartsWith("RT") || s.Label.StartsWith("LB") || s.Label.StartsWith("RB");

    /// <summary>Where the ring sits for an input, and its size, in pixels over the photo.</summary>
    private (Point Centre, Size Size, double Corner) RingFor(Spot s)
    {
        double w = _photo.ActualWidth, h = _photo.ActualHeight, m = Math.Min(w, h);
        if (IsShoulder(s))
        {
            // Top view, measured on the picture itself (1536×1024): each trigger fin and bumper bar.
            bool left = s.Label[0] == 'L', bumper = s.Label[1] == 'B';
            var c = bumper
                ? new Point((left ? .229 : .771) * w, .198 * h)
                : new Point((left ? .209 : .785) * w, .082 * h);
            var size = bumper ? new Size(w * .222, h * .1) : new Size(w * .122, h * .158);
            return (c, size, Math.Min(size.Width, size.Height) * .42);
        }
        double r = s.Label switch
        {
            var l when l.Contains("stick") => m * .09,
            var l when l.StartsWith("D-pad") => m * .052,
            var l when l.EndsWith("Button") => m * .047,
            _ => m * .038,
        };
        return (new Point(s.X * w, s.Y * h), new Size(r * 2, r * 2), r);
    }

    private void PlaceRing(bool animate)
    {
        if (_photo.ActualWidth <= 0) return;
        var (c, size, corner) = RingFor(Spots[_selected]);
        _ring.Width = size.Width;
        _ring.Height = size.Height;
        _ring.CornerRadius = new CornerRadius(corner);
        double glow = Math.Max(size.Width, size.Height) * 1.9;
        _glow.Width = _glow.Height = glow;
        // The highlight takes the input's own colour: green for A, red for B, blue for X, yellow for Y; mint otherwise.
        var tint = PadGlyphs.FaceColor(FaceLetter(Spots[_selected])) ?? Color.FromRgb(0x78, 0xF0, 0xC8);
        Color A(byte alpha) => Color.FromArgb(alpha, tint.R, tint.G, tint.B);
        _glow.Fill = new RadialGradientBrush(new GradientStopCollection { new(A(0x73), 0), new(A(0x32), .55), new(A(0), 1) });
        var light = Color.FromRgb((byte)Math.Min(255, tint.R + 70), (byte)Math.Min(255, tint.G + 70), (byte)Math.Min(255, tint.B + 70));
        _ring.BorderBrush = new LinearGradientBrush(light, tint, 90);
        _ring.Background = new LinearGradientBrush(A(0x30), A(0x08), 90);
        double x = c.X - size.Width / 2, y = c.Y - size.Height / 2;
        var glowAt = (TranslateTransform)_glow.RenderTransform;
        if (animate && Motion.Enabled)
        {
            var d = TimeSpan.FromMilliseconds(320);
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            _ringAt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, d) { EasingFunction = ease });
            _ringAt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, d) { EasingFunction = ease });
            glowAt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(c.X - glow / 2, d) { EasingFunction = ease });
            glowAt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(c.Y - glow / 2, d) { EasingFunction = ease });
        }
        else
        {
            _ringAt.BeginAnimation(TranslateTransform.XProperty, null);
            _ringAt.BeginAnimation(TranslateTransform.YProperty, null);
            glowAt.BeginAnimation(TranslateTransform.XProperty, null);
            glowAt.BeginAnimation(TranslateTransform.YProperty, null);
            _ringAt.X = x;
            _ringAt.Y = y;
            glowAt.X = c.X - glow / 2;
            glowAt.Y = c.Y - glow / 2;
        }
        foreach (var (i, dot) in _pressed) PlacePressed(i, dot);
    }

    // ---------------- Live input ----------------

    /// <summary>
    /// Lights every input being pressed, and turns the wheel to a button the moment it goes down, so pressing
    /// a button shows you which one it is. Call on the UI thread.
    /// </summary>
    public void Show(PadSnapshot s)
    {
        for (int i = 0; i < Spots.Length; i++)
        {
            var spot = Spots[i];
            bool on = s.Connected && ((spot.Button != PadButtons.None && (s.Buttons & spot.Button) != 0) || (spot.Analog?.Invoke(s) ?? false));
            if (on && !_pressed.ContainsKey(i))
            {
                var dot = new Ellipse { Stroke = Forms.Res("AccentHover"), StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x78, 0xF0, 0xC8)), IsHitTestVisible = false };
                _pressed[i] = dot;
                _overlay.Children.Add(dot);
                PlacePressed(i, dot);
                dot.Visibility = _topView != IsShoulder(spot) ? Visibility.Hidden : Visibility.Visible;
            }
            else if (!on && _pressed.Remove(i, out var gone)) _overlay.Children.Remove(gone);
        }

        var down = s.Buttons & ~_lastButtons;
        _lastButtons = s.Buttons;
        int newly = Array.FindIndex(Spots, x => x.Button != PadButtons.None && (down & x.Button) != 0);
        if (s.Connected && newly >= 0 && newly != _selected) Select(newly);

        bool live = s.Connected && (s.Buttons != PadButtons.None || Math.Abs(s.LeftX) > .1 || Math.Abs(s.LeftY) > .1 || Math.Abs(s.RightX) > .1 ||
                                    Math.Abs(s.RightY) > .1 || s.LeftTrigger > .05 || s.RightTrigger > .05);
        _signal.Text = !s.Connected ? "NO CONTROLLER · CONNECT ONE OR PAIR YOUR PHONE" : live ? "INPUT LIVE" : "CONTROLLER READY · PRESS ANY BUTTON";
        _signal.Foreground = Forms.Res(!s.Connected ? "Dim" : "AccentText");
    }

    private void PlacePressed(int index, Ellipse dot)
    {
        if (_photo.ActualWidth <= 0) return;
        var (c, size, _) = RingFor(Spots[index]);
        double d = Math.Min(size.Width, size.Height);
        dot.Width = dot.Height = d;
        Canvas.SetLeft(dot, c.X - d / 2);
        Canvas.SetTop(dot, c.Y - d / 2);
    }
}
