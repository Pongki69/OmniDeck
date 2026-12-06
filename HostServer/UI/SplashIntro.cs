using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The intro that plays when OmniDeck opens, building the logo the way the brand sheet shows it:
/// 01 a construction grid and the O's circles draw on; 02 the D's outline follows, with guide arrows;
/// 03 the shapes fill in faintly; 04 they go solid, the play triangle pops in and arrows orbit the joint;
/// 05 the mark slides aside as "OMNI DECK" streaks in; 06 the divider and tagline complete the lockup.
/// About five seconds, with its own soundtrack (<see cref="NavSounds.Cue.Intro"/>); any key, click or controller button skips it.
/// </summary>
public sealed class SplashIntro : Grid
{
    private const double CanvasWidth = 1040, CanvasHeight = 460;
    private const double MarkLeft = 115, MarkTop = 90, DividerLeft = 525, WordLeft = 572;
    private const double CenterShift = (CanvasWidth - BrandLogo.MarkWidth) / 2 - MarkLeft; // mark centred during the build
    private const double End = 4.7, FadeOut = 0.5;

    private readonly Canvas _stage = new() { Width = CanvasWidth, Height = CanvasHeight };
    private bool _finished, _skipping;
    private Window? _window;

    /// <summary>Raised once the intro has faded out (played through or skipped). Remove it then.</summary>
    public event Action? Finished;

    public SplashIntro()
    {
        Focusable = false;
        Cursor = Cursors.Arrow;
        var page = ((SolidColorBrush)Forms.Res("Page")).Color;
        Background = new SolidColorBrush(page);
        // A soft pool of the accent behind the logo.
        Children.Add(new Border
        {
            Background = new RadialGradientBrush(Theme.A(0x22), Theme.A(0)) { RadiusX = 0.45, RadiusY = 0.55 },
            IsHitTestVisible = false,
        });
        Children.Add(new Viewbox { Child = _stage, Margin = new Thickness(60), MaxWidth = 1100, Stretch = Stretch.Uniform });
        Build();
        MouseDown += (_, e) => { e.Handled = true; Skip(); };
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window != null) _window.PreviewKeyDown += OnKey;
        };
    }

    private readonly List<Action> _start = new();

    /// <summary>Starts the intro. Call once, after it's in the window.</summary>
    public void Play()
    {
        foreach (var start in _start) start();
        NavSounds.Play(NavSounds.Cue.Intro); // its own soundtrack, timed to the picture
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(FadeOut)) { BeginTime = TimeSpan.FromSeconds(End), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => Finish();
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Fades out now.</summary>
    public void Skip()
    {
        if (_skipping || _finished) return;
        _skipping = true;
        NavSounds.Stop();
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromSeconds(0.25));
        fade.Completed += (_, _) => Finish();
        BeginAnimation(OpacityProperty, fade);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true; // the key that skips the intro doesn't also act on the page underneath
        Skip();
    }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (_window != null) _window.PreviewKeyDown -= OnKey;
        IsHitTestVisible = false;
        Finished?.Invoke();
    }

    // ---------------- The scene ----------------

    private void Build()
    {
        var text = ((SolidColorBrush)Forms.Res("Text")).Color;
        var shift = new TranslateTransform(CenterShift, 0);
        var mark = new Canvas { Width = BrandLogo.MarkWidth, Height = BrandLogo.MarkHeight, RenderTransform = shift };
        Canvas.SetLeft(mark, MarkLeft);
        Canvas.SetTop(mark, MarkTop);
        _stage.Children.Add(mark);

        // 01 · construction grid on the mark's own lines, and the O's circles
        var grid = new Canvas { Opacity = 0 };
        var gridPen = new SolidColorBrush(Color.FromArgb(0x30, text.R, text.G, text.B));
        foreach (double y in new[] { 0.0, 42, 100, 158, 200 })
            grid.Children.Add(new Line { X1 = -70, X2 = 462, Y1 = y, Y2 = y, Stroke = gridPen, StrokeThickness = 1, StrokeDashArray = { 4, 4 } });
        foreach (double x in new[] { 0.0, 100, 166, 207, 261, 361 })
            grid.Children.Add(new Line { X1 = x, X2 = x, Y1 = -40, Y2 = 240, Stroke = gridPen, StrokeThickness = 1, StrokeDashArray = { 4, 4 } });
        mark.Children.Add(grid);
        Keys(grid, OpacityProperty, (0, 0), (0.4, 1), (1.9, 1), (2.4, 0));

        var guide = Outline(new EllipseGeometry(BrandLogo.OCenter, 114, 114), Theme.A(0x80), 1.2, 0.1, 0.7);
        mark.Children.Add(guide);
        var outlines = new Canvas();
        mark.Children.Add(outlines);
        outlines.Children.Add(Outline(new EllipseGeometry(BrandLogo.OCenter, BrandLogo.Outer, BrandLogo.Outer), text, 2, 0.2, 0.8));
        outlines.Children.Add(Outline(new EllipseGeometry(BrandLogo.OCenter, BrandLogo.Inner, BrandLogo.Inner), text, 2, 0.35, 0.9));

        // 02 · the D's body and counter, with guide arrows
        outlines.Children.Add(Outline(BrandLogo.DBody(), text, 2, 0.6, 1.25));
        Keys(outlines, OpacityProperty, (1.6, 1), (2.15, 0));
        Keys(guide, OpacityProperty, (1.9, 1), (2.3, 0));

        var arrows = new Canvas { Opacity = 0, RenderTransform = new TranslateTransform() };
        foreach (double y in new[] { 20.0, 100, 180 })
            arrows.Children.Add(Arrow(new Point(430, y), 26, Color.FromArgb(0x90, text.R, text.G, text.B)));
        mark.Children.Add(arrows);
        Keys(arrows, OpacityProperty, (0.8, 0), (1.0, 1), (1.5, 1), (1.8, 0));
        Keys(arrows.RenderTransform, TranslateTransform.XProperty, (0.8, -10), (1.8, 16));

        // 03 / 04 · the shapes fill in, then the ribbon and play triangle fold in with arrows orbiting the joint
        var parts = BrandLogo.Parts(glow: true);
        var body = parts.Body;
        body.Opacity = 0;
        mark.Children.Add(body);
        Keys(body, OpacityProperty, (1.15, 0), (1.45, 0.22), (1.7, 0.22), (2.1, 1));

        // The ribbon sweeps up the ring from the bottom with a soft leading edge, rather than appearing at once.
        var lead = new GradientStop(Colors.Black, 0);
        var edge = new GradientStop(Colors.Transparent, 0);
        parts.Ribbon.OpacityMask = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0), GradientStops = { lead, edge } };
        mark.Children.Add(parts.Ribbon);
        var sweep = new CubicEase { EasingMode = EasingMode.EaseOut };
        Keys(lead, GradientStop.OffsetProperty, sweep, (1.75, -0.35), (2.35, 1));
        Keys(edge, GradientStop.OffsetProperty, sweep, (1.75, 0), (2.35, 1.35));

        var accent = parts.Play;
        var playScale = new ScaleTransform(0, 0, BrandLogo.Joint.X, BrandLogo.Joint.Y);
        var playTurn = new RotateTransform(-25, BrandLogo.Joint.X, BrandLogo.Joint.Y);
        accent.RenderTransform = new TransformGroup { Children = { playScale, playTurn } };
        mark.Children.Add(accent);
        var pop = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut };
        Keys(playScale, ScaleTransform.ScaleXProperty, pop, (2.05, 0), (2.45, 1));
        Keys(playScale, ScaleTransform.ScaleYProperty, pop, (2.05, 0), (2.45, 1));
        Keys(playTurn, RotateTransform.AngleProperty, new CubicEase { EasingMode = EasingMode.EaseOut }, (2.05, -25), (2.5, 0));
        if (accent.Effect is DropShadowEffect glow) Keys(glow, DropShadowEffect.BlurRadiusProperty, (2.2, 20), (2.8, 60), (3.5, 26));

        // Once it's all in place, the light starts travelling over the ribbon.
        mark.Children.Add(parts.Shimmer);
        Keys(parts.Shimmer, OpacityProperty, (2.6, 0), (3.0, 1));

        var orbitTurn = new RotateTransform(0, BrandLogo.Joint.X, 100);
        var orbit = new Canvas { Opacity = 0, RenderTransform = orbitTurn };
        var hub = new Point(BrandLogo.Joint.X, 100);
        orbit.Children.Add(OrbitArc(hub, 140, 200, 320, Theme.A(0xC0)));
        orbit.Children.Add(OrbitArc(hub, 140, 20, 140, Theme.A(0xC0)));
        orbit.Children.Add(OrbitArc(hub, 76, 300, 400, Theme.A(0xE0)));
        orbit.Children.Add(OrbitArc(hub, 76, 120, 220, Theme.A(0xE0)));
        mark.Children.Add(orbit);
        Keys(orbit, OpacityProperty, (1.75, 0), (2.05, 0.9), (2.7, 0.9), (3.05, 0));
        Keys(orbitTurn, RotateTransform.AngleProperty, new CubicEase { EasingMode = EasingMode.EaseOut }, (1.75, -40), (3.05, 160));

        // 05 · the mark slides into place while the wordmark streaks in
        Keys(shift, TranslateTransform.XProperty, new CubicEase { EasingMode = EasingMode.EaseInOut }, (2.4, CenterShift), (3.1, 0));

        var word = BrandLogo.Wordmark(87);
        var wordShift = new TranslateTransform(70, 0);
        word.RenderTransform = wordShift;
        word.Opacity = 0;
        Canvas.SetLeft(word, WordLeft);
        Canvas.SetTop(word, MarkTop);
        _stage.Children.Add(word);
        Keys(word, OpacityProperty, (2.65, 0), (3.1, 1));
        Keys(wordShift, TranslateTransform.XProperty, new QuinticEase { EasingMode = EasingMode.EaseOut }, (2.65, 70), (3.2, 0));

        for (int i = 0; i < 4; i++)
        {
            double y = MarkTop + 30 + i * 46, start = 2.5 + i * 0.06;
            var streak = new Canvas { Opacity = 0, RenderTransform = new TranslateTransform() };
            streak.Children.Add(new Line { X1 = 0, X2 = 70, Y1 = 0, Y2 = 0, StrokeThickness = 2, Stroke = new LinearGradientBrush(Theme.A(0), Theme.A(0xD0), 0) });
            streak.Children.Add(Arrow(new Point(74, 0), 0, Theme.A(0xD0)));
            Canvas.SetLeft(streak, DividerLeft - 40 - i % 2 * 30);
            Canvas.SetTop(streak, y);
            _stage.Children.Add(streak);
            Keys(streak, OpacityProperty, (start, 0), (start + 0.1, 1), (start + 0.45, 0));
            Keys(streak.RenderTransform, TranslateTransform.XProperty, new CubicEase { EasingMode = EasingMode.EaseOut }, (start, -150), (start + 0.5, 190));
        }

        // 06 · divider and tagline complete the lockup
        var divider = new Rectangle
        {
            Width = 2, Height = BrandLogo.MarkHeight, Fill = new SolidColorBrush(Color.FromArgb(0x70, text.R, text.G, text.B)),
            RenderTransform = new ScaleTransform(1, 0, 1, BrandLogo.MarkHeight / 2),
        };
        Canvas.SetLeft(divider, DividerLeft);
        Canvas.SetTop(divider, MarkTop);
        _stage.Children.Add(divider);
        Keys(divider.RenderTransform, ScaleTransform.ScaleYProperty, new CubicEase { EasingMode = EasingMode.EaseOut }, (2.95, 0), (3.4, 1));

        var tagline = BrandLogo.Tagline(22);
        var taglineHost = new Grid { Width = CanvasWidth, Opacity = 0, RenderTransform = new TranslateTransform(0, 12), Children = { tagline } };
        Canvas.SetTop(taglineHost, MarkTop + BrandLogo.MarkHeight + 52);
        _stage.Children.Add(taglineHost);
        Keys(taglineHost, OpacityProperty, (3.25, 0), (3.75, 1));
        Keys(taglineHost.RenderTransform, TranslateTransform.YProperty, new CubicEase { EasingMode = EasingMode.EaseOut }, (3.25, 12), (3.8, 0));

        // The whole scene settles in slightly, so nothing is ever quite still.
        var settle = new ScaleTransform(0.96, 0.96, CanvasWidth / 2, CanvasHeight / 2);
        _stage.RenderTransform = settle;
        Keys(settle, ScaleTransform.ScaleXProperty, new SineEase { EasingMode = EasingMode.EaseOut }, (0, 0.96), (End, 1));
        Keys(settle, ScaleTransform.ScaleYProperty, new SineEase { EasingMode = EasingMode.EaseOut }, (0, 0.96), (End, 1));
    }

    /// <summary>A stroked outline that draws itself on between <paramref name="from"/> and <paramref name="to"/> seconds.</summary>
    private Path Outline(Geometry geometry, Color color, double thickness, double from, double to)
    {
        double units = BrandLogo.Length(geometry) / thickness; // dash lengths are in stroke widths
        var path = new Path
        {
            Data = geometry, Stroke = new SolidColorBrush(color), StrokeThickness = thickness,
            StrokeDashArray = new DoubleCollection { units, units }, StrokeDashOffset = units, StrokeDashCap = PenLineCap.Round,
        };
        Keys(path, Shape.StrokeDashOffsetProperty, new CubicEase { EasingMode = EasingMode.EaseInOut }, (from, units), (to, 0));
        return path;
    }

    /// <summary>A small arrow: a shaft of <paramref name="shaft"/> units ending in a head at <paramref name="tip"/>.</summary>
    private static Path Arrow(Point tip, double shaft, Color color) => new()
    {
        Data = Geometry.Parse(FormattableString.Invariant($"M{tip.X - shaft - 2},{tip.Y} L{tip.X},{tip.Y} M{tip.X - 9},{tip.Y - 6} L{tip.X},{tip.Y} L{tip.X - 9},{tip.Y + 6}")),
        Stroke = new SolidColorBrush(color), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
    };

    /// <summary>An arc around <paramref name="c"/> from one angle to another (degrees, clockwise) with an arrowhead at its end.</summary>
    private static Path OrbitArc(Point c, double r, double fromDeg, double toDeg, Color color)
    {
        Point At(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        Point a = At(fromDeg), b = At(toDeg);
        double tangent = (toDeg + 90) * Math.PI / 180; // direction of travel at the end
        Point back = new(b.X - 10 * Math.Cos(tangent), b.Y - 10 * Math.Sin(tangent));
        Vector side = new(-Math.Sin(tangent) * 6, Math.Cos(tangent) * 6);
        bool large = toDeg - fromDeg > 180;
        string data = FormattableString.Invariant(
            $"M{a.X},{a.Y} A{r},{r} 0 {(large ? 1 : 0)} 1 {b.X},{b.Y} M{back.X + side.X},{back.Y + side.Y} L{b.X},{b.Y} L{back.X - side.X},{back.Y - side.Y}");
        return new Path
        {
            Data = Geometry.Parse(data), Stroke = new SolidColorBrush(color), StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
    }

    private void Keys(DependencyObject target, DependencyProperty property, params (double T, double V)[] keys) =>
        Keys(target, property, new CubicEase { EasingMode = EasingMode.EaseInOut }, keys);

    /// <summary>
    /// Animates <paramref name="property"/> through (seconds, value) keys from the moment <see cref="Play"/> is
    /// called. The property starts at the first key's value, so nothing shows before its turn.
    /// </summary>
    private void Keys(DependencyObject target, DependencyProperty property, IEasingFunction ease, params (double T, double V)[] keys)
    {
        target.SetValue(property, keys[0].V);
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(keys[0].V, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        foreach (var (t, v) in keys)
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(v, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t)), ease));
        _start.Add(() => ((IAnimatable)target).BeginAnimation(property, anim));
    }
}
