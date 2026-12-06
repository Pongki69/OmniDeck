using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace RemoteGameStreamer.Host.UI;

public enum NavDirection { Up, Down, Left, Right }

/// <summary>
/// Moves focus to whatever is visually next in a direction, the way a TV or console menu does, instead
/// of following tab order. Works across cards, grids and columns without any per-page wiring.
/// </summary>
public static class SpatialFocus
{
    /// <summary>Space kept around a newly focused control when it's scrolled into view.</summary>
    public const double ScrollMargin = 32;

    private const double OutOfBeam = 1_000_000;

    /// <summary>
    /// Picks the best target from <paramref name="candidates"/> (all in one coordinate space), or −1.
    /// A target must lie in the direction of travel. Targets in line with the current one come first,
    /// so a tile straight below beats a closer one diagonally across; then nearer wins.
    /// </summary>
    public static int Pick(Rect from, NavDirection direction, IReadOnlyList<Rect> candidates)
    {
        const double Slack = 2; // touching or 1–2 px overlapping edges still count as "beyond"
        Point center = Center(from);
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            Rect r = candidates[i];
            Point c = Center(r);
            double primary, offAxis, centerOffset;
            switch (direction)
            {
                case NavDirection.Right:
                    if (r.Left < from.Right - Slack && !(c.X > center.X + 1 && r.Right > from.Right + Slack)) continue;
                    primary = Math.Max(0, r.Left - from.Right);
                    offAxis = Gap(r.Top, r.Bottom, from.Top, from.Bottom);
                    centerOffset = Math.Abs(c.Y - center.Y);
                    break;
                case NavDirection.Left:
                    if (r.Right > from.Left + Slack && !(c.X < center.X - 1 && r.Left < from.Left - Slack)) continue;
                    primary = Math.Max(0, from.Left - r.Right);
                    offAxis = Gap(r.Top, r.Bottom, from.Top, from.Bottom);
                    centerOffset = Math.Abs(c.Y - center.Y);
                    break;
                case NavDirection.Down:
                    if (r.Top < from.Bottom - Slack && !(c.Y > center.Y + 1 && r.Bottom > from.Bottom + Slack)) continue;
                    primary = Math.Max(0, r.Top - from.Bottom);
                    offAxis = Gap(r.Left, r.Right, from.Left, from.Right);
                    centerOffset = Math.Abs(c.X - center.X);
                    break;
                default:
                    if (r.Bottom > from.Top + Slack && !(c.Y < center.Y - 1 && r.Top < from.Top - Slack)) continue;
                    primary = Math.Max(0, from.Top - r.Bottom);
                    offAxis = Gap(r.Left, r.Right, from.Left, from.Right);
                    centerOffset = Math.Abs(c.X - center.X);
                    break;
            }
            // Anything overlapping the path of travel (the "beam") beats anything outside it, however near.
            // After that, out-of-line distance costs double, and the best-centred target breaks ties.
            double score = (offAxis > 0 ? OutOfBeam : 0) + primary + offAxis * 2 + centerOffset * 0.05;
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        return best;
    }

    /// <summary>Distance between two ranges on one axis; 0 when they overlap.</summary>
    private static double Gap(double aStart, double aEnd, double bStart, double bEnd) =>
        aEnd < bStart ? bStart - aEnd : bEnd < aStart ? aStart - bEnd : 0;

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>Moves focus from <paramref name="current"/> inside <paramref name="scope"/>. False when nothing lies that way.</summary>
    public static bool Move(FrameworkElement scope, FrameworkElement? current, NavDirection direction)
    {
        var targets = Candidates(scope);
        if (targets.Count == 0) return false;
        if (current == null || !scope.IsAncestorOf(current))
            return Focus(targets.OrderBy(t => Bounds(t, scope).Top).ThenBy(t => Bounds(t, scope).Left).First());

        Rect from = Bounds(current, scope);
        var others = targets.Where(t => t != current && !t.IsAncestorOf(current) && !current.IsAncestorOf(t)).ToList();
        int pick = Pick(from, direction, others.Select(t => Bounds(t, scope)).ToList());
        return pick >= 0 && Focus(others[pick]);
    }

    /// <summary>The first focusable control in reading order, for when nothing has focus yet.</summary>
    public static FrameworkElement? First(FrameworkElement scope) =>
        Candidates(scope).OrderBy(t => Math.Round(Bounds(t, scope).Top / 8)).ThenBy(t => Bounds(t, scope).Left).FirstOrDefault();

    public static bool Focus(FrameworkElement target)
    {
        if (!target.Focus()) return false;
        BringIntoView(target);
        return true;
    }

    /// <summary>Scrolls so the control and a little space around it are visible.</summary>
    public static void BringIntoView(FrameworkElement target) =>
        target.BringIntoView(new Rect(-ScrollMargin, -ScrollMargin, target.ActualWidth + ScrollMargin * 2, target.ActualHeight + ScrollMargin * 2));

    /// <summary>Every control a controller can land on: focusable, enabled, visible, and not a template part.</summary>
    public static List<FrameworkElement> Candidates(DependencyObject scope)
    {
        var found = new List<FrameworkElement>();
        Collect(scope, found, isRoot: true);
        return found;
    }

    private static void Collect(DependencyObject node, List<FrameworkElement> found, bool isRoot)
    {
        if (node is UIElement { IsVisible: false }) return;
        if (!isRoot && node is FrameworkElement fe && IsTarget(fe))
        {
            found.Add(fe);
            return; // a button's content or a text box's insides aren't separate stops
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            Collect(VisualTreeHelper.GetChild(node, i), found, isRoot: false);
    }

    private static bool IsTarget(FrameworkElement e)
    {
        if (!e.Focusable || !e.IsEnabled || e.ActualWidth < 1 || e.ActualHeight < 1) return false;
        if (e is ScrollViewer or ScrollBar or Thumb or RepeatButton or ListBox or Window) return false;
        if (e is Control { IsTabStop: false }) return false;
        // Parts inside a control's template (a combo box's toggle, a text box's scroller) belong to that control.
        if (e.TemplatedParent is Control && e is not ListBoxItem and not ComboBoxItem) return false;
        return true;
    }

    public static Rect Bounds(FrameworkElement element, Visual root)
    {
        try
        {
            return element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty; // not under the root any more
        }
    }

    public static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match) return match;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    /// <summary>Left/Right on a value control changes its value instead of moving away. Returns true if it did.</summary>
    public static bool StepValue(object? focused, int step)
    {
        switch (focused)
        {
            case ComboBox { IsDropDownOpen: false, Items.Count: > 0 } combo:
                int index = Math.Clamp(combo.SelectedIndex + step, 0, combo.Items.Count - 1);
                if (index == combo.SelectedIndex) return true; // at the end: stay put rather than jump away
                combo.SelectedIndex = index;
                return true;
            case Slider slider:
                slider.Value = Math.Clamp(slider.Value + step * slider.SmallChange, slider.Minimum, slider.Maximum);
                return true;
            case FrameworkElement row when GetStepper(row) is { } stepper:
                stepper(step);
                return true;
            case TextBox box when GetStep(box) is > 0 and var size && double.TryParse(box.Text, out double number):
                box.Text = (number + step * size).ToString(System.Globalization.CultureInfo.CurrentCulture);
                box.CaretIndex = box.Text.Length;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Marks a text box as numeric: controller Left/Right add or subtract this much.</summary>
    public static readonly DependencyProperty StepProperty = DependencyProperty.RegisterAttached(
        "Step", typeof(double), typeof(SpatialFocus), new PropertyMetadata(0.0));

    public static double GetStep(DependencyObject d) => (double)d.GetValue(StepProperty);
    public static void SetStep(DependencyObject d, double value) => d.SetValue(StepProperty, value);

    /// <summary>Marks a value row (such as "Frame rate ... 60 FPS") whose value Left/Right step through.</summary>
    public static readonly DependencyProperty StepperProperty = DependencyProperty.RegisterAttached(
        "Stepper", typeof(Action<int>), typeof(SpatialFocus), new PropertyMetadata(null));

    public static Action<int>? GetStepper(DependencyObject d) => (Action<int>?)d.GetValue(StepperProperty);
    public static void SetStepper(DependencyObject d, Action<int>? value) => d.SetValue(StepperProperty, value);
}
