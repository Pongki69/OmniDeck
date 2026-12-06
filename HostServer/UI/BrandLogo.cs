using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The OmniDeck logo (brand sheet, panel 06), drawn as vectors so it is sharp at any size and follows the theme
/// colour. The mark is an O beside a stemless D: the D's bars end in diagonal cuts that leave a slit beside
/// the O top and bottom, so the O itself reads as the D's stem. Where the two meet, a green ribbon crosses
/// the ring and ends in a two-tone play triangle pointing into the D. "OMNI DECK" is drawn as geometric
/// letters too (no font needed), the K glowing in the accent where its arms meet.
///
/// Mark grid, 361 × 200 (measured off the brand sheet): the O is centred at 100,100 (radius 100, hole 58);
/// the D's bars are 42 thick and its bowl is centred at 261,100 (radius 100, inner 58).
/// </summary>
public static class BrandLogo
{
    public const double MarkWidth = 361, MarkHeight = 200;
    public const double Outer = 100, Inner = 58;

    public static readonly Point OCenter = new(100, 100);
    /// <summary>Where the ribbon and play triangle sit: the centre of the joint between the O and the D.</summary>
    public static readonly Point Joint = new(214, 101);

    // ---------------- Geometry ----------------

    public static Geometry ORing() =>
        new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(OCenter, Outer, Outer), new EllipseGeometry(OCenter, Inner, Inner));

    /// <summary>
    /// The stemless D: the top bar from its diagonal cut (166,0 → 207,42), round the bowl, and back along the
    /// bottom bar to its mirrored cut (207,158 → 166,200).
    /// </summary>
    public static Geometry DBody() => Geometry.Parse("M166,0 L261,0 A100,100 0 0 1 261,200 L166,200 L207,158 L261,158 A58,58 0 0 0 261,42 L207,42 Z");

    /// <summary>Everything drawn in the main colour: the O and the D.</summary>
    public static Geometry Body() => new CombinedGeometry(GeometryCombineMode.Union, ORing(), DBody());

    /// <summary>
    /// The ribbon's soft back: a tapering swoosh that sweeps up the O's right side (clipped to the ring), shaded
    /// across its width and fading out along the ring so it melts into it rather than sitting on it as a block.
    /// </summary>
    public static Geometry RibbonBack() => Geometry.Parse("M118,194 C142,160 166,104 182,52 L198,52 C184,106 166,158 150,198 Z");

    /// <summary>The ribbon's lit front edge: a slim curved strip rising from the ring to the play triangle.</summary>
    public static Geometry RibbonFront() => Geometry.Parse("M186,52 L198,52 C192,92 184,130 172,164 C168,166 164,167 160,168 C172,130 181,92 186,52 Z");

    /// <summary>The play triangle's two facets: lit above the fold, shaded below it.</summary>
    public static Geometry PlayUpper() => Geometry.Parse("M196,52 L247,101 L190,101 Z");
    public static Geometry PlayLower() => Geometry.Parse("M190,101 L247,101 L182,152 Z");

    /// <summary>A figure's outline length, for drawing it on with a moving dash.</summary>
    public static double Length(Geometry g)
    {
        double total = 0;
        foreach (var figure in g.GetFlattenedPathGeometry(0.25, ToleranceType.Absolute).Figures)
        {
            Point last = figure.StartPoint, first = figure.StartPoint;
            foreach (var segment in figure.Segments)
            {
                var points = segment switch
                {
                    PolyLineSegment p => p.Points.ToArray(),
                    LineSegment l => new[] { l.Point },
                    _ => Array.Empty<Point>(),
                };
                foreach (var p in points)
                {
                    total += (p - last).Length;
                    last = p;
                }
            }
            if (figure.IsClosed) total += (first - last).Length;
        }
        return total;
    }

    // ---------------- Colours ----------------

    private static Color TextColor => ((SolidColorBrush)Forms.Res("Text")).Color;

    private static Brush Gradient(Color from, Color to, Point start, Point end)
    {
        var b = new LinearGradientBrush(from, to, start, end);
        b.Freeze();
        return b;
    }

    // ---------------- The mark ----------------

    /// <summary>The finished mark, scaled to <paramref name="height"/>, with its light gently moving.</summary>
    public static FrameworkElement Mark(double height, bool glow = false)
    {
        var parts = Parts(glow);
        var canvas = new Canvas { Width = MarkWidth, Height = MarkHeight, Children = { parts.Body, parts.Ribbon, parts.Play, parts.Shimmer } };
        return new Viewbox { Height = height, Width = height * MarkWidth / MarkHeight, Child = canvas, IsHitTestVisible = false };
    }

    /// <summary>The mark's layers, so the intro can bring each in on its own.</summary>
    /// <param name="Body">The O and D in the main colour, with a soft accent glow breathing on the ring.</param>
    /// <param name="Ribbon">The green ribbon over the ring: soft-edged and fading, never one flat chunk.</param>
    /// <param name="Play">The two-tone play triangle (glowing when asked).</param>
    /// <param name="Shimmer">A light that sweeps up the ribbon and across the triangle every few seconds.</param>
    public sealed record MarkParts(Canvas Body, Canvas Ribbon, Canvas Play, Canvas Shimmer);

    public static MarkParts Parts(bool glow = false)
    {
        var a = Theme.Accent;
        var body = new Canvas { Width = MarkWidth, Height = MarkHeight };
        body.Children.Add(new Path { Data = Body(), Fill = Forms.Res("Text") });
        // The ring picks up the ribbon's colour around the joint: several soft stops, no hard edge, breathing slowly.
        var sheen = new RadialGradientBrush
        {
            Center = new Point(0.78, 0.68), GradientOrigin = new Point(0.8, 0.62), RadiusX = 0.5, RadiusY = 0.58,
            GradientStops =
            {
                new GradientStop(Theme.A(0x80), 0),
                new GradientStop(Theme.A(0x48), 0.35),
                new GradientStop(Theme.A(0x18), 0.7),
                new GradientStop(Theme.A(0), 1),
            },
        };
        sheen.Freeze();
        var sheenPath = new Path { Data = ORing(), Fill = sheen };
        body.Children.Add(sheenPath);
        Loop(sheenPath, UIElement.OpacityProperty, 3.2, (0, 0.65), (1, 1), (2, 0.65));

        // The ribbon: shaded across its width (soft on the outside, lit where it turns), fading out down the ring.
        var ribbon = new Canvas { Width = MarkWidth, Height = MarkHeight };
        var fadeDown = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = { new GradientStop(Colors.Black, 0), new GradientStop(Colors.Black, 0.45), new GradientStop(Color.FromArgb(0x60, 0, 0, 0), 0.8), new GradientStop(Colors.Transparent, 1) },
        };
        fadeDown.Freeze();
        var across = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(Theme.A(0), 0),
                new GradientStop(WithAlpha(Theme.Shade(0.35), 0x90), 0.3),
                new GradientStop(WithAlpha(Theme.Shade(0.6), 0xD8), 0.65),
                new GradientStop(WithAlpha(a, 0xF0), 1),
            },
        };
        across.Freeze();
        ribbon.Children.Add(new Path { Data = RibbonBack(), Clip = ORing(), Fill = across, OpacityMask = fadeDown });
        var front = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop(Theme.Mix(a, Colors.White, 0.3), 0),
                new GradientStop(a, 0.35),
                new GradientStop(WithAlpha(Theme.Shade(0.4), 0xB0), 0.8),
                new GradientStop(Theme.A(0), 1),
            },
        };
        front.Freeze();
        ribbon.Children.Add(new Path { Data = RibbonFront(), Fill = front });

        var play = new Canvas { Width = MarkWidth, Height = MarkHeight };
        play.Children.Add(new Path { Data = PlayUpper(), Fill = Gradient(Theme.Mix(a, Colors.White, 0.25), a, new Point(0, 0), new Point(1, 1)) });
        play.Children.Add(new Path { Data = PlayLower(), Fill = Gradient(Theme.Shade(0.2), Theme.Shade(0.55), new Point(0, 0), new Point(0.6, 1)) });
        if (glow) play.Effect = new DropShadowEffect { Color = a, BlurRadius = 26, ShadowDepth = 0, Opacity = 0.7 };

        // A band of light that travels up the ribbon and over the triangle, then rests.
        var band = new TranslateTransform(-1.2, 1.2);
        var light = new LinearGradientBrush
        {
            StartPoint = new Point(0, 1), EndPoint = new Point(1, 0),
            RelativeTransform = band,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.35),
                new GradientStop(Color.FromArgb(0x90, 255, 255, 255), 0.5),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65),
            },
        };
        var lit = new CombinedGeometry(GeometryCombineMode.Union,
            new CombinedGeometry(GeometryCombineMode.Intersect, RibbonBack(), ORing()),
            new CombinedGeometry(GeometryCombineMode.Union, RibbonFront(), new CombinedGeometry(GeometryCombineMode.Union, PlayUpper(), PlayLower())));
        var shimmer = new Canvas { Width = MarkWidth, Height = MarkHeight, Children = { new Path { Data = lit, Fill = light, OpacityMask = fadeDown } } };
        Loop(band, TranslateTransform.XProperty, 4.5, (0, -1.2), (1.4, 1.2), (4.5, 1.2));
        Loop(band, TranslateTransform.YProperty, 4.5, (0, 1.2), (1.4, -1.2), (4.5, -1.2));
        return new MarkParts(body, ribbon, play, shimmer);
    }

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    /// <summary>A gentle endless animation through (fraction of the cycle, value) keys, at a light frame rate.</summary>
    private static void Loop(IAnimatable target, DependencyProperty property, double seconds, params (double At, double Value)[] keys)
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), RepeatBehavior = RepeatBehavior.Forever };
        double span = keys[^1].At;
        foreach (var (at, value) in keys)
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * (span > 1 ? at / span : at))),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
        Timeline.SetDesiredFrameRate(anim, 30);
        Motion.Forever(target, property, anim);
    }

    // ---------------- The wordmark ----------------

    // Geometric capitals on a 100-unit cap height with 20-unit strokes. Each entry: width, shape.
    private static readonly Dictionary<char, (double Width, string Data)> Letters = new()
    {
        ['O'] = (104, "M52,0 A52,50 0 1 1 51.99,0 Z M52,20 A32,30 0 1 0 52.01,20 Z"),
        ['M'] = (118, "M0,100 L0,0 L22,0 L59,60 L96,0 L118,0 L118,100 L98,100 L98,38 L67,88 L51,88 L20,38 L20,100 Z"),
        ['N'] = (98, "M0,100 L0,0 L20,0 L78,66 L78,0 L98,0 L98,100 L78,100 L20,34 L20,100 Z"),
        ['I'] = (20, "M0,0 L20,0 L20,100 L0,100 Z"),
        ['D'] = (96, "M0,0 L46,0 A50,50 0 0 1 46,100 L0,100 Z M20,20 L20,80 L46,80 A30,30 0 0 0 46,20 Z"),
        ['E'] = (84, "M0,0 L82,0 L82,19 L20,19 L20,41 L74,41 L74,59 L20,59 L20,81 L84,81 L84,100 L0,100 Z"),
        ['C'] = (98, "M95.1,22 A52,50 0 1 0 95.1,78 L78.5,66.8 A32,30 0 1 1 78.5,33.2 Z"),
        ['K'] = (98, "M0,0 L20,0 L20,46 L68,0 L96,0 L44,50.6 L98,100 L70,100 L30,64.3 L20,74 L20,100 L0,100 Z"),
    };
    private const double LetterGap = 14, LineGap = 30;

    /// <summary>"OMNI" over "DECK" as vector letters, <paramref name="size"/> pixels tall per line; the K's arms are in the accent.</summary>
    public static Canvas Wordmark(double size)
    {
        var canvas = new Canvas();
        double scale = size / 100;
        double width = Math.Max(Place(canvas, "OMNI", 0), Place(canvas, "DECK", 100 + LineGap));
        canvas.Width = width;
        canvas.Height = 200 + LineGap;
        canvas.LayoutTransform = new ScaleTransform(scale, scale);
        return canvas;
    }

    private static double Place(Canvas canvas, string word, double top)
    {
        double x = 0;
        foreach (char c in word)
        {
            var (width, data) = Letters[c];
            var letter = new Path { Data = Geometry.Parse(data), Fill = Forms.Res("Text") };
            Canvas.SetLeft(letter, x);
            Canvas.SetTop(letter, top);
            canvas.Children.Add(letter);
            if (c == 'K')
            {
                // The accent glows out of the joint where the arms meet the stem, fading along the arms.
                var glow = new RadialGradientBrush
                {
                    Center = new Point(0.42, 0.56), GradientOrigin = new Point(0.42, 0.56), RadiusX = 0.55, RadiusY = 0.5,
                    GradientStops =
                    {
                        new GradientStop(Theme.Mix(Theme.Accent, Colors.White, 0.1), 0),
                        new GradientStop(Theme.Accent, 0.35),
                        new GradientStop(Theme.A(0), 1),
                    },
                };
                glow.Freeze();
                var arms = new Path { Data = Geometry.Parse(data), Fill = glow, Clip = new RectangleGeometry(new Rect(20, 0, 80, 100)) };
                Canvas.SetLeft(arms, x);
                Canvas.SetTop(arms, top);
                canvas.Children.Add(arms);
            }
            x += width + LetterGap;
        }
        return x - LetterGap;
    }

    /// <summary>"STREAM • PLAY • ANYWHERE", widely spaced, with accent dots.</summary>
    public static TextBlock Tagline(double size)
    {
        var t = new TextBlock { FontFamily = new FontFamily("Century Gothic, Bahnschrift, Segoe UI"), FontSize = size, Foreground = Forms.Res("Muted"), HorizontalAlignment = HorizontalAlignment.Center };
        string[] words = { "STREAM", "PLAY", "ANYWHERE" };
        for (int i = 0; i < words.Length; i++)
        {
            if (i > 0) t.Inlines.Add(new System.Windows.Documents.Run("     •     ") { Foreground = Forms.Res("Accent") });
            t.Inlines.Add(new System.Windows.Documents.Run(Spaced(words[i])));
        }
        return t;
    }

    /// <summary>Letter spacing for TextBlock, which has none of its own: hair spaces between letters.</summary>
    private static string Spaced(string word) => string.Join("  ", word.ToCharArray());
}
