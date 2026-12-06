using System.Windows;
using System.Windows.Media;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// A tiny line chart of the last <see cref="Capacity"/> readings. Missing readings leave a gap; with
/// no data at all it draws a dashed baseline so the tile keeps its shape.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.SlateBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    /// <summary>Fixed top of the scale (100 for percentages). Null scales to the highest reading.</summary>
    public double? Max { get; set; }

    public int Capacity { get; set; } = 60;

    private readonly Queue<double> _values = new();
    private static readonly Pen Baseline = MakeBaseline();

    private static Pen MakeBaseline()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x39, 0x46)), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
        pen.Freeze();
        return pen;
    }

    public void Push(double? value)
    {
        _values.Enqueue(value is double v && double.IsFinite(v) ? v : double.NaN);
        while (_values.Count > Capacity) _values.Dequeue();
        InvalidateVisual();
    }

    public void Clear()
    {
        _values.Clear();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 120 : availableSize.Width, 32);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // keeps hit testing consistent

        var values = _values.ToArray();
        if (!values.Any(double.IsFinite))
        {
            dc.DrawLine(Baseline, new Point(0, h - 1), new Point(w, h - 1));
            return;
        }

        double top = Max ?? values.Where(double.IsFinite).Max();
        if (top <= 0) top = 1;
        double step = w / Math.Max(1, Capacity - 1);
        double x0 = w - step * (values.Length - 1); // newest reading on the right edge

        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var lc = line.Open())
        using (var fc = fill.Open())
        {
            bool open = false;
            double segmentStart = 0, lastX = 0;
            for (int i = 0; i < values.Length; i++)
            {
                double x = x0 + i * step;
                if (!double.IsFinite(values[i]))
                {
                    if (open) { fc.LineTo(new Point(lastX, h), false, false); fc.LineTo(new Point(segmentStart, h), false, false); }
                    open = false;
                    continue;
                }
                double y = h - 2 - Math.Clamp(values[i] / top, 0, 1) * (h - 4);
                var p = new Point(x, y);
                if (!open)
                {
                    lc.BeginFigure(p, false, false);
                    fc.BeginFigure(new Point(x, h), true, true);
                    fc.LineTo(p, false, false);
                    segmentStart = x;
                    open = true;
                }
                else
                {
                    lc.LineTo(p, true, true);
                    fc.LineTo(p, false, false);
                }
                lastX = x;
            }
            if (open) { fc.LineTo(new Point(lastX, h), false, false); fc.LineTo(new Point(segmentStart, h), false, false); }
        }
        line.Freeze();
        fill.Freeze();

        var area = Stroke.CloneCurrentValue();
        area.Opacity = 0.14;
        area.Freeze();
        dc.DrawGeometry(area, null, fill);
        dc.DrawGeometry(null, new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round }, line);
    }
}
