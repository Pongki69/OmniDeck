using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// "Buy me a coffee": the donation QR code as a modal over the app. A gold cup, a line on why, the code on white
/// (so phones scan it), three short steps, and Done. Esc, Done, the X or a click on the dimmed page closes it.
/// </summary>
public sealed class DonateSheet : Border
{
    public Button CloseButton { get; }

    public DonateSheet(Action close)
    {
        var gold = Forms.Res("Warning");

        var cup = new Border
        {
            Width = 60, Height = 60, CornerRadius = new CornerRadius(30), HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xF5, 0xC2, 0x6B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x4D, 0xF5, 0xC2, 0x6B)), BorderThickness = new Thickness(1),
            Child = Coffee(gold, 26),
        };
        var title = new TextBlock
        {
            Text = "Buy me a coffee", Foreground = Forms.Res("Text"), FontSize = 24, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0),
        };
        var text = new TextBlock
        {
            Text = "OmniDeck is free. If it makes your games better, a coffee keeps new features coming.",
            Foreground = Forms.Res("Muted"), FontSize = 13.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            LineHeight = 20, MaxWidth = 330, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
        };

        var qr = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/donate-qr.png")), Width = 240, Height = 240 };
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(qr, "Donation QR code");
        var qrCard = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(18), Padding = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0), Child = qr,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 0, Opacity = 0.35, Color = Color.FromRgb(0xF5, 0xC2, 0x6B) },
        };

        var steps = new UniformGrid { Columns = 3, Margin = new Thickness(0, 22, 0, 0) };
        steps.Children.Add(Step("1", "Open GCash or\nyour bank app"));
        steps.Children.Add(Step("2", "Scan the\ncode above"));
        steps.Children.Add(Step("3", "Send any\namount"));

        CloseButton = new Button
        {
            Style = Forms.StyleOf("Primary"), Content = "Done", MinWidth = 160, MinHeight = 44, FontSize = 14.5,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0),
        };
        CloseButton.Click += (_, _) => close();
        var thanks = new TextBlock
        {
            Text = "Thank you for playing with OmniDeck.", Foreground = Forms.Res("Dim"), FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0),
        };

        var x = new Button
        {
            Style = Forms.StyleOf("Ghost"), Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -14, -22, 0), ToolTip = "Close",
            Content = new TextBlock { Text = "\uE711", FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 12, Foreground = Forms.Res("Muted") },
        };
        AutomationProperties.SetName(x, "Close");
        x.Click += (_, _) => close();

        var body = new StackPanel { Children = { cup, title, text, qrCard, steps, CloseButton, thanks } };
        Width = 440;
        Background = Forms.Res("Card");
        BorderBrush = Forms.Res("RimStrong");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(24);
        Padding = new Thickness(36, 30, 36, 24);
        Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Direction = 270, Opacity = 0.6, Color = Colors.Black };
        Child = new Grid { Children = { body, x } };
        AutomationProperties.SetName(this, "Buy me a coffee");

        // Opens with a short rise and settle, so it reads as coming forward over the page.
        RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        RenderTransform = scale;
        Loaded += (_, _) =>
        {
            if (!Motion.Enabled) return;
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        };
    }

    /// <summary>The coffee cup from App.xaml, stroked in a colour at a size.</summary>
    public static FrameworkElement Coffee(Brush stroke, double size) => new Path
    {
        Data = (Geometry)Application.Current.FindResource("CoffeeGeometry"), Stroke = stroke, StrokeThickness = 1.8,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        Stretch = Stretch.Uniform, Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private static FrameworkElement Step(string number, string text)
    {
        var badge = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center,
            Background = Forms.Res("CardRaised"), BorderBrush = Forms.Res("Rim"), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = number, Foreground = Forms.Res("Warning"), FontSize = 12, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var label = new TextBlock
        {
            Text = text, Foreground = Forms.Res("Muted"), FontSize = 12, TextAlignment = TextAlignment.Center, LineHeight = 16,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
        };
        return new StackPanel { Children = { badge, label } };
    }
}
