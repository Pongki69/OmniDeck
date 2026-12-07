using System.Windows;
using System.Windows.Media;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;
using RemoteGameStreamer.Host.UI;
using Xunit;

namespace HostServer.Tests;

public class OverlayTextTests
{
    private static TelemetrySnapshot Snapshot(double? cpuWatts = 88, double? gpuWatts = 241) => new(
        new HardwareReading(45, 62, new[] { new GpuReading("AMD Radeon RX 9070 XT", "AMD", 97, 71, gpuWatts) }, cpuWatts),
        "Cyberpunk 2077", new FrameStats(144, 6.94, 12.1), "", null);

    [Fact]
    public void Everything_on_shows_fps_frametime_usage_temperature_and_power()
    {
        string text = TelemetryOverlay.Format(Snapshot(), new OverlayItems());
        Assert.Contains("144 FPS", text);
        Assert.Contains("6.9 ms frametime", text);
        Assert.Matches(@"CPU\s+45%\s+62°C\s+88 W", text);
        Assert.Matches(@"GPU\s+97%\s+71°C\s+241 W\s+AMD", text);
    }

    [Fact]
    public void Switched_off_readings_disappear_and_a_line_with_nothing_left_goes()
    {
        var items = new OverlayItems { Fps = false, CpuUsage = false, CpuTemperature = false, CpuPower = false, GpuTemperature = false };
        string text = TelemetryOverlay.Format(Snapshot(), items);
        Assert.DoesNotContain("FPS", text);
        Assert.Contains("frametime", text);
        Assert.DoesNotContain("CPU", text);
        Assert.DoesNotContain("°C", text);
        Assert.Contains("241 W", text);
    }

    [Fact]
    public void Power_a_sensor_cant_read_shows_a_dash_not_a_guess()
    {
        string text = TelemetryOverlay.Format(Snapshot(cpuWatts: null), new OverlayItems());
        Assert.Matches(@"CPU.*— W", text);
    }

    [Fact]
    public void All_off_means_no_text()
    {
        var none = new OverlayItems { Fps = false, FrameTime = false, CpuUsage = false, CpuTemperature = false, CpuPower = false, GpuUsage = false, GpuTemperature = false, GpuPower = false, Stream = false };
        Assert.Equal("", TelemetryOverlay.Format(Snapshot(), none));
    }
}

public class ThemeTests
{
    [Fact]
    public void Mint_keeps_the_original_look()
    {
        var t = Theme.Tokens(ThemeColor.Mint);
        Assert.Equal(Color.FromRgb(0x78, 0xF0, 0xC8), t["Accent"]);
        Assert.Equal(Color.FromArgb(0x24, 0x78, 0xF0, 0xC8), t["AccentSoft"]);
    }

    [Theory]
    [InlineData(ThemeColor.Mint)]
    [InlineData(ThemeColor.Sky)]
    [InlineData(ThemeColor.Violet)]
    [InlineData(ThemeColor.Rose)]
    [InlineData(ThemeColor.Coral)]
    [InlineData(ThemeColor.Gold)]
    [InlineData(ThemeColor.Lime)]
    public void Every_theme_keeps_text_readable_on_the_accent_and_on_dark_cards(ThemeColor theme)
    {
        var t = Theme.Tokens(theme);
        Assert.True(Contrast(t["Accent"], t["OnAccent"]) >= 7, "text on accent buttons");
        Assert.True(Contrast(t["AccentText"], Color.FromRgb(0x14, 0x1E, 0x29)) >= 4.5, "accent text on cards");
        Assert.True(Luminance(t["AccentContainer"]) < 0.06, "the container stays a dark surface");
    }

    [Fact]
    public void Apply_recolours_every_accent_resource_including_the_see_through_ones()
    {
        var r = new ResourceDictionary
        {
            ["Accent"] = new SolidColorBrush(Colors.Black),
            ["AccentB40"] = new SolidColorBrush(Colors.Black),
            ["AccentC1C"] = Colors.Black,
            ["Accentuate"] = "left alone",
        };
        try
        {
            Theme.Apply(r, ThemeColor.Violet);
            var violet = Theme.Base(ThemeColor.Violet);
            Assert.Equal(violet, ((SolidColorBrush)r["Accent"]).Color);
            Assert.Equal(Color.FromArgb(0x40, violet.R, violet.G, violet.B), ((SolidColorBrush)r["AccentB40"]).Color);
            Assert.Equal(Color.FromArgb(0x1C, violet.R, violet.G, violet.B), (Color)r["AccentC1C"]);
            Assert.Equal("left alone", r["Accentuate"]);
            Assert.Equal(violet, Theme.A(0xFF));
        }
        finally
        {
            Theme.Apply(new ResourceDictionary(), ThemeColor.Mint); // other tests expect the default accent
        }
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v) => v / 255.0 <= 0.03928 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}

public class ConfirmButtonTests
{
    [Fact]
    public void Swapping_makes_B_accept_and_A_go_back()
    {
        try
        {
            ConfirmButtons.Swapped = false;
            var nav = new NavMapper();
            Assert.Contains(NavCommand.Accept, nav.Update(PadButtons.A, 0, 0, 0));
            nav.Update(PadButtons.None, 0, 0, 100);

            ConfirmButtons.Swapped = true;
            Assert.Equal("B", ConfirmButtons.AcceptGlyph);
            Assert.Contains(NavCommand.Accept, nav.Update(PadButtons.B, 0, 0, 200));
            nav.Update(PadButtons.None, 0, 0, 300);
            Assert.Contains(NavCommand.Back, nav.Update(PadButtons.A, 0, 0, 400));
        }
        finally { ConfirmButtons.Swapped = false; }
    }

    [Theory]
    [InlineData(0x03, null)]          // a phone from before the setting: the PC keeps its own
    [InlineData(0x07, false)]         // says A confirms
    [InlineData(0x0F, true)]          // says B confirms
    public void The_phone_says_which_button_confirms(byte features, bool? expected)
    {
        var hello = Protocol.ReadHello(Convert.FromHexString("4F44010140E2010028A029A038043C1E020000" + features.ToString("X2")));
        Assert.Equal(expected, hello.ConfirmWithB);
    }

    [Fact]
    public void WelcomeTellsThePhoneThePcsConfirmButton()
    {
        var p = new StreamParameters(VideoCodec.H264, 1920, 1080, 60, 48000, MouseEnabled: true);
        Assert.Equal(0x01, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p)[7]);                         // not stated: unchanged for old phones
        Assert.Equal(0x11, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p with { ConfirmWithB = false })[7]); // the phone reads 11 as A
        Assert.Equal(0x31, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p with { ConfirmWithB = true })[7]);  // and 31 as B
    }
}

public class SeparateOverlayPrefsTests
{
    [Fact]
    public void Older_phones_have_one_overlay_switch_which_the_pc_copies()
    {
        var p = Protocol.ReadPrefs(Protocol.BuildPrefs(7, 0, false, overlay: true, smoothPlayback: false));
        Assert.False(p.SeparateOverlays);
        Assert.True(p.PcOverlayWanted);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, null)] // "leave the PC's overlay as it is"
    public void Newer_phones_set_the_pcs_overlay_on_its_own_or_leave_it(bool? pcOverlay, bool? expected)
    {
        var p = Protocol.ReadPrefs(Protocol.BuildPrefs(7, 0, false, overlay: true, smoothPlayback: true, separate: true, pcOverlay: pcOverlay));
        Assert.True(p.SeparateOverlays);
        Assert.Equal(expected, p.PcOverlayWanted);
        Assert.True(p.Overlay); // the phone's own overlay is still reported, but no longer copied
    }

    [Fact]
    public void Separate_overlay_bits_match_the_phone() =>
        // Phone ProtocolTest pins the same byte: has options | smooth | separate | set PC overlay | PC overlay on.
        Assert.Equal(0x04 | 0x08 | 0x10 | 0x40 | 0x20, Protocol.BuildPrefs(1, 0, false, false, true, true, true)[9]);
}
