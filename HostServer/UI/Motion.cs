using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// The app's motion: pages glide in, cards lift under the pointer or controller focus, the hero art drifts
/// and live dots breathe. Everything is short and eased, and all of it is skipped when Windows' "Animation
/// effects" setting is off.
/// </summary>
public static class Motion
{
    private static readonly IEasingFunction Out = Frozen(new QuinticEase { EasingMode = EasingMode.EaseOut });
    private static readonly IEasingFunction Soft = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static IEasingFunction Frozen(EasingFunctionBase e)
    {
        e.Freeze();
        return e;
    }

    /// <summary>
    /// WPF draws animations at 60 frames a second unless told otherwise. Matching the monitor (120, 144 or 165 Hz)
    /// is what makes glides look fluid on fast screens. Called once at start-up.
    /// </summary>
    public static void UseDisplayRate()
    {
        int hz = Math.Clamp(DisplayRate(), 60, 240);
        try
        {
            Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata { DefaultValue = hz });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Already set: keep whatever rate is in place.
        }
    }

    private static int DisplayRate()
    {
        var mode = new DevMode { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettings(null, -1, ref mode) && mode.dmDisplayFrequency > 1 ? mode.dmDisplayFrequency : 60;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? device, int mode, ref DevMode devMode);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct DevMode
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    // Every endless animation, so they can all stop while the window is hidden in the notification area.
    // A hidden window still ticks its animations at the display rate, which costs CPU for nothing.
    private static readonly List<WeakReference<AnimationClock>> Loops = new();
    private static bool _suspended;

    /// <summary>Starts an endless animation that <see cref="Suspend"/> can pause. Use for anything with RepeatBehavior.Forever.</summary>
    public static void Forever(IAnimatable target, DependencyProperty property, AnimationTimeline animation)
    {
        var clock = animation.CreateClock();
        target.ApplyAnimationClock(property, clock);
        if (_suspended) clock.Controller?.Pause();
        lock (Loops)
        {
            Loops.RemoveAll(w => !w.TryGetTarget(out _));
            Loops.Add(new WeakReference<AnimationClock>(clock));
        }
    }

    /// <summary>Pauses (true) or resumes (false) every endless animation.</summary>
    public static void Suspend(bool suspend)
    {
        if (_suspended == suspend) return;
        _suspended = suspend;
        lock (Loops)
        {
            Loops.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var weak in Loops)
            {
                if (!weak.TryGetTarget(out var clock) || clock.Controller is not { } controller) continue;
                if (suspend) controller.Pause();
                else controller.Resume();
            }
        }
    }

    /// <summary>False when the user turned animations off in Windows (Accessibility â Visual effects).</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>The scale and offset an element animates, shared so a lifted card can also glide in.</summary>
    private static (ScaleTransform Scale, TranslateTransform Shift) Parts(FrameworkElement e)
    {
        if (e.RenderTransform is TransformGroup { Children: [ScaleTransform s, TranslateTransform t] }) return (s, t);
        var scale = new ScaleTransform();
        var shift = new TranslateTransform();
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        e.RenderTransform = new TransformGroup { Children = { scale, shift } };
        return (scale, shift);
    }

    /// <summary>
    /// A page or panel arriving: fades in while rising a few pixels and settling from 98.5% size. While it
    /// moves it is drawn once into a GPU bitmap and slid as a picture, so even a page full of text and covers
    /// glides at the monitor's frame rate instead of being re-laid out every frame.
    /// </summary>
    public static void Enter(FrameworkElement element, double rise = 16, int delayMs = 0, int durationMs = 420)
    {
        if (!Enabled)
        {
            element.Opacity = 1;
            return;
        }
        var (scale, shift) = Parts(element);
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var length = TimeSpan.FromMilliseconds(durationMs);
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs * 0.7)) { BeginTime = begin, EasingFunction = Soft };
        var rise2 = new DoubleAnimation(rise, 0, length) { BeginTime = begin, EasingFunction = Out };
        var grow = new DoubleAnimation(0.985, 1, length) { BeginTime = begin, EasingFunction = Out };

        bool cached = element.CacheMode == null;
        if (cached) element.CacheMode = new BitmapCache { SnapsToDevicePixels = true };
        rise2.Completed += (_, _) =>
        {
            if (cached && element.CacheMode is BitmapCache) element.CacheMode = null; // back to crisp ClearType text
        };

        element.Opacity = 0;
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.YProperty, rise2);
        Forever(scale, ScaleTransform.ScaleXProperty, grow);
        Forever(scale, ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>Children of a panel arrive one after another.</summary>
    public static void Stagger(Panel panel, int stepMs = 45, int startMs = 60)
    {
        int i = 0;
        foreach (UIElement child in panel.Children)
            if (child is FrameworkElement f && f.Visibility == Visibility.Visible)
                Enter(f, rise: 14, delayMs: startMs + stepMs * i++, durationMs: 460);
    }

    /// <summary>Grows a bar's width from nothing to <paramref name="width"/> (horizontal ranking bars).</summary>
    public static void GrowWidth(FrameworkElement bar, double width, int delayMs = 0)
    {
        if (!Enabled)
        {
            bar.BeginAnimation(FrameworkElement.WidthProperty, null);
            bar.Width = width;
            return;
        }
        bar.Width = width;
        bar.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(0, width, TimeSpan.FromMilliseconds(620))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = Out, FillBehavior = FillBehavior.Stop,
        });
    }

    /// <summary>Moves something along X and to a new width with an ease, or at once when <paramref name="animate"/> is false.</summary>
    public static void SlideTo(FrameworkElement element, TranslateTransform shift, double x, double width, bool animate)
    {
        if (!animate || !Enabled || element.ActualWidth <= 0)
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            element.BeginAnimation(FrameworkElement.WidthProperty, null);
            shift.X = x;
            element.Width = width;
            return;
        }
        var ease = Out; // long, soft landing: no bounce, no snap
        var duration = TimeSpan.FromMilliseconds(460);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, duration) { EasingFunction = ease });
        element.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(width, duration) { EasingFunction = ease });
    }

    /// <summary>Hero art: a slow push in and out, so the front page never looks frozen.</summary>
    public static void Drift(ScaleTransform scale)
    {
        if (!Enabled) return;
        var grow = new DoubleAnimation(1, 1.07, TimeSpan.FromSeconds(22))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>A status dot that gently breathes while something is waiting or live; <paramref name="on"/> false stops it.</summary>
    public static void Breathe(UIElement dot, bool on)
    {
        if (!on || !Enabled)
        {
            dot.BeginAnimation(UIElement.OpacityProperty, null);
            dot.Opacity = 1;
            return;
        }
        if (dot.HasAnimatedProperties) return; // already breathing
        Forever(dot, UIElement.OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(1.1))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
    }

    /// <summary>A radar ping: each ring grows out of the centre and fades, the second half a beat behind. <paramref name="on"/> false stops it.</summary>
    public static void Radar(bool on, params FrameworkElement[] rings)
    {
        for (int i = 0; i < rings.Length; i++)
        {
            var ring = rings[i];
            if (ring.RenderTransform is not ScaleTransform scale) continue;
            if (!on || !Enabled)
            {
                ring.BeginAnimation(UIElement.OpacityProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                ring.Opacity = 0;
                continue;
            }
            if (ring.HasAnimatedProperties) continue; // already pinging
            var period = TimeSpan.FromSeconds(2.2);
            var offset = TimeSpan.FromSeconds(2.2 * i / rings.Length);
            var grow = new DoubleAnimation(0.25, 1, period) { BeginTime = offset, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = Soft };
            Forever(scale, ScaleTransform.ScaleXProperty, grow);
            Forever(scale, ScaleTransform.ScaleYProperty, grow);
            Forever(ring, UIElement.OpacityProperty, new DoubleAnimation(0.8, 0, period) { BeginTime = offset, RepeatBehavior = RepeatBehavior.Forever });
        }
    }

    /// <summary>
    /// A card that lifts a little (scale 1.02, up 3 px) while the pointer is over it or it has focus, and settles back after.
    /// </summary>
    public static void Lift(FrameworkElement card, double to = 1.02)
    {
        var (scale, shift) = Parts(card);
        void Update()
        {
            double target = card.IsMouseOver || card.IsKeyboardFocusWithin ? to : 1;
            if (!Enabled)
            {
                scale.ScaleX = scale.ScaleY = target;
                shift.Y = target > 1 ? -3 : 0;
                return;
            }
            var length = TimeSpan.FromMilliseconds(target > 1 ? 260 : 360);
            var a = new DoubleAnimation(target, length) { EasingFunction = Out };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(target > 1 ? -3 : 0, length) { EasingFunction = Out });
        }
        card.MouseEnter += (_, _) => Update();
        card.MouseLeave += (_, _) => Update();
        card.IsKeyboardFocusWithinChanged += (_, _) => Update();
    }
}
