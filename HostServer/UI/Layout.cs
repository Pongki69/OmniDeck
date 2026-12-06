using System.Windows;
using System.Windows.Controls;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Auto-fill grid: as many columns as fit at <see cref="MinItemWidth"/>, then every item stretches to
/// share the leftover width, like CSS <c>repeat(auto-fill, minmax(min, 1fr))</c>. Never scrolls sideways.
/// </summary>
public sealed class AdaptiveTilePanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(AdaptiveTilePanel),
        new FrameworkPropertyMetadata(165.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(AdaptiveTilePanel),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(AdaptiveTilePanel),
        new FrameworkPropertyMetadata(int.MaxValue, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Prefer a column count that fills every row (12 tiles: 6, 4, 3 or 2 across, never 5 + 5 + 2).</summary>
    public static readonly DependencyProperty EvenRowsProperty = DependencyProperty.Register(
        nameof(EvenRows), typeof(bool), typeof(AdaptiveTilePanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool EvenRows { get => (bool)GetValue(EvenRowsProperty); set => SetValue(EvenRowsProperty, value); }
    public double MinItemWidth { get => (double)GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    private int _columns = 1;
    private double _itemWidth;
    private readonly List<double> _rowHeights = new();

    /// <summary>Columns used by the last layout pass; handy for paging with a controller.</summary>
    public int Columns => _columns;

    protected override Size MeasureOverride(Size available)
    {
        int count = InternalChildren.Count;
        double width = double.IsInfinity(available.Width)
            ? Math.Max(1, Math.Min(count, MaxColumns)) * (MinItemWidth + Spacing) - Spacing
            : available.Width;
        _columns = ColumnsFor(width, MinItemWidth, Spacing, MaxColumns, count, EvenRows);
        _itemWidth = Math.Max(0, (width - Spacing * (_columns - 1)) / _columns);

        _rowHeights.Clear();
        for (int i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(_itemWidth, double.PositiveInfinity));
            int row = i / _columns;
            if (row == _rowHeights.Count) _rowHeights.Add(0);
            _rowHeights[row] = Math.Max(_rowHeights[row], child.DesiredSize.Height);
        }
        double height = _rowHeights.Sum() + Spacing * Math.Max(0, _rowHeights.Count - 1);
        return new Size(width, height);
    }

    /// <summary>How many columns fit; with <paramref name="evenRows"/>, the largest of those that divides the count.</summary>
    public static int ColumnsFor(double width, double minItemWidth, double spacing, int maxColumns, int count, bool evenRows)
    {
        int columns = Math.Clamp((int)Math.Floor((width + spacing) / (minItemWidth + spacing)), 1, Math.Max(1, maxColumns));
        if (!evenRows || count <= columns) return columns;
        for (int c = columns; c > 1; c--)
            if (count % c == 0) return c;
        return columns; // a prime count: no even split, so use the widest fit
    }

    protected override Size ArrangeOverride(Size final)
    {
        double y = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int row = i / _columns, col = i % _columns;
            if (col == 0 && row > 0) y += _rowHeights[row - 1] + Spacing;
            double x = col * (_itemWidth + Spacing);
            InternalChildren[i].Arrange(new Rect(x, y, _itemWidth, row < _rowHeights.Count ? _rowHeights[row] : 0));
        }
        return final;
    }
}

/// <summary>Takes the width it's given and sets its height to width × <see cref="Ratio"/> (1.5 = a 2:3 poster).</summary>
public sealed class AspectRatioBox : Decorator
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(AspectRatioBox),
        new FrameworkPropertyMetadata(1.5, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Ratio { get => (double)GetValue(RatioProperty); set => SetValue(RatioProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        double w = double.IsInfinity(constraint.Width) ? 165 : constraint.Width;
        var size = new Size(w, w * Ratio);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = new Size(arrangeSize.Width, arrangeSize.Width * Ratio);
        Child?.Arrange(new Rect(size));
        return size;
    }
}

/// <summary>
/// A settings row: label and description on the left, a fixed-width control on the right. When the
/// row is narrower than <see cref="StackBelow"/>, the control moves under the text instead of clipping.
/// </summary>
public sealed class SettingRow : Panel
{
    public static readonly DependencyProperty ControlWidthProperty = DependencyProperty.Register(
        nameof(ControlWidth), typeof(double), typeof(SettingRow),
        new FrameworkPropertyMetadata(280.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Width of the control column. The control fills it unless it's narrower and right-aligned (a switch).</summary>
    public double ControlWidth { get => (double)GetValue(ControlWidthProperty); set => SetValue(ControlWidthProperty, value); }

    public double StackBelow { get; set; } = 560;
    public double Gap { get; set; } = 24;

    private bool Stacked(double width) => width < StackBelow;

    private UIElement? Text => InternalChildren.Count > 0 ? InternalChildren[0] : null;
    private UIElement? Control => InternalChildren.Count > 1 ? InternalChildren[1] : null;

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? StackBelow + 200 : available.Width;
        if (Stacked(width))
        {
            Text?.Measure(new Size(width, double.PositiveInfinity));
            Control?.Measure(new Size(width, double.PositiveInfinity));
            double h = (Text?.DesiredSize.Height ?? 0) + (Control != null ? 8 + Control.DesiredSize.Height : 0);
            return new Size(width, h);
        }
        double controlWidth = Math.Min(ControlWidth, width / 2);
        Text?.Measure(new Size(Math.Max(0, width - controlWidth - Gap), double.PositiveInfinity));
        Control?.Measure(new Size(controlWidth, double.PositiveInfinity));
        return new Size(width, Math.Max(Text?.DesiredSize.Height ?? 0, Control?.DesiredSize.Height ?? 0));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double width = final.Width;
        if (Stacked(width))
        {
            double th = Text?.DesiredSize.Height ?? 0;
            Text?.Arrange(new Rect(0, 0, width, th));
            if (Control is FrameworkElement c)
            {
                double cw = c.HorizontalAlignment == HorizontalAlignment.Stretch ? Math.Min(width, ControlWidth) : c.DesiredSize.Width;
                Control.Arrange(new Rect(0, th + 8, cw, c.DesiredSize.Height));
            }
            return final;
        }
        double controlWidth = Math.Min(ControlWidth, width / 2);
        Text?.Arrange(new Rect(0, 0, Math.Max(0, width - controlWidth - Gap), Text.DesiredSize.Height));
        if (Control is FrameworkElement fe)
        {
            double cw = fe.HorizontalAlignment == HorizontalAlignment.Stretch ? controlWidth : Math.Min(controlWidth, fe.DesiredSize.Width);
            Control.Arrange(new Rect(width - cw, 0, cw, fe.DesiredSize.Height));
        }
        return final;
    }
}

/// <summary>Short confirmations ("Copied") shown by the main window. Pages raise them without knowing the window.</summary>
public static class Toast
{
    public static event Action<string>? Requested;

    public static void Show(string message) => Requested?.Invoke(message);

    /// <summary>Copies text and confirms it. The clipboard can be briefly locked by another app, so that's reported instead of crashing.</summary>
    public static bool Copy(string? text, string what)
    {
        if (string.IsNullOrEmpty(text) || text is "—" or "------") return false;
        try
        {
            Clipboard.SetText(text);
            Show($"{what} copied");
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Show("Couldn't copy. Another app is using the clipboard; try again.");
            return false;
        }
    }
}
