using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Glides a <see cref="ScrollViewer"/> to an offset. ScrollViewer's own offset can't be animated, so this
/// animates an attached value and scrolls to it on every frame; a new target simply retargets the glide.
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached(
        "Offset", typeof(double), typeof(SmoothScroll), new PropertyMetadata(0.0, (d, e) => ((ScrollViewer)d).ScrollToVerticalOffset((double)e.NewValue)));

    private static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(double?), typeof(SmoothScroll), new PropertyMetadata(null));

    /// <summary>Where the glide in progress ends, or the current offset when there is none.</summary>
    public static double Target(ScrollViewer sv) => (double?)sv.GetValue(TargetProperty) ?? sv.VerticalOffset;

    public static void To(ScrollViewer sv, double offset, int durationMs = 320)
    {
        offset = Math.Clamp(offset, 0, sv.ScrollableHeight);
        if (Math.Abs(offset - Target(sv)) < 0.5 && sv.GetValue(TargetProperty) != null) return;
        if (!Motion.Enabled || durationMs <= 0)
        {
            Stop(sv);
            sv.ScrollToVerticalOffset(offset);
            return;
        }
        sv.SetValue(TargetProperty, offset);
        var glide = new DoubleAnimation(sv.VerticalOffset, offset, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        glide.Completed += (_, _) =>
        {
            if (sv.GetValue(TargetProperty) is double t && Math.Abs(t - offset) < 0.5) sv.SetValue(TargetProperty, null);
        };
        sv.BeginAnimation(OffsetProperty, glide, HandoffBehavior.SnapshotAndReplace);
    }

    // ---- Sideways, for shelves that scroll left and right ----

    public static readonly DependencyProperty HorizontalOffsetProperty = DependencyProperty.RegisterAttached(
        "HorizontalOffset", typeof(double), typeof(SmoothScroll), new PropertyMetadata(0.0, (d, e) => ((ScrollViewer)d).ScrollToHorizontalOffset((double)e.NewValue)));

    private static readonly DependencyProperty HorizontalTargetProperty = DependencyProperty.RegisterAttached(
        "HorizontalTarget", typeof(double?), typeof(SmoothScroll), new PropertyMetadata(null));

    public static double HorizontalTarget(ScrollViewer sv) => (double?)sv.GetValue(HorizontalTargetProperty) ?? sv.HorizontalOffset;

    public static void ToHorizontal(ScrollViewer sv, double offset, int durationMs = 360)
    {
        offset = Math.Clamp(offset, 0, sv.ScrollableWidth);
        if (Math.Abs(offset - HorizontalTarget(sv)) < 0.5 && sv.GetValue(HorizontalTargetProperty) != null) return;
        if (!Motion.Enabled || durationMs <= 0)
        {
            sv.BeginAnimation(HorizontalOffsetProperty, null);
            sv.SetValue(HorizontalTargetProperty, null);
            sv.ScrollToHorizontalOffset(offset);
            return;
        }
        sv.SetValue(HorizontalTargetProperty, offset);
        var glide = new DoubleAnimation(sv.HorizontalOffset, offset, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        glide.Completed += (_, _) =>
        {
            if (sv.GetValue(HorizontalTargetProperty) is double t && Math.Abs(t - offset) < 0.5) sv.SetValue(HorizontalTargetProperty, null);
        };
        sv.BeginAnimation(HorizontalOffsetProperty, glide, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Ends a glide where it is (the user took over, with a touchpad or the scrollbar).</summary>
    public static void Stop(ScrollViewer sv)
    {
        sv.BeginAnimation(OffsetProperty, null);
        sv.SetValue(TargetProperty, null);
    }

    /// <summary>Ends a sideways glide and puts the shelf at an offset straight away.</summary>
    public static void JumpHorizontal(ScrollViewer sv, double offset)
    {
        sv.BeginAnimation(HorizontalOffsetProperty, null);
        sv.SetValue(HorizontalTargetProperty, null);
        sv.ScrollToHorizontalOffset(Math.Max(0, offset));
    }

    /// <summary>The ScrollViewer inside a control's template, such as a ListBox's.</summary>
    public static ScrollViewer? Find(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
