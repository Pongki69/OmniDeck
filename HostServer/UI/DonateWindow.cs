using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RemoteGameStreamer.Host.UI;

/// <summary>The donation QR code, nothing else: scan it with GCash or any InstaPay banking app.</summary>
public sealed class DonateWindow : Window
{
    private DonateWindow()
    {
        Title = "Support OmniDeck";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Forms.Res("Page");

        var qr = new Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/Assets/donate-qr.png")),
            Width = 360,
            Height = 360,
            Margin = new Thickness(28),
        };
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.HighQuality);
        Content = qr;
        AutomationProperties.SetName(qr, "Donation QR code");
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public static void Open(Window? owner)
    {
        var window = new DonateWindow();
        if (owner is { IsVisible: true }) window.Owner = owner;
        window.ShowDialog();
    }
}
