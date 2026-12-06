using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;
using Xunit;

namespace HostServer.Tests;

public class DesktopMouseTests
{
    private const uint LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;

    [Fact]
    public void Does_nothing_without_the_Xbox_button_or_when_not_allowed()
    {
        var m = new DesktopMouseMapper();
        Assert.True(m.Update(PadButtons.None, 1, 0, 0, 1, 0.1, allowed: true).IsEmpty);
        Assert.True(m.Update(PadButtons.Guide, 1, 0, 0, 1, 0.1, allowed: false).IsEmpty);
        Assert.False(m.Active);
    }

    [Fact]
    public void Right_stick_moves_the_cursor_with_a_squared_response()
    {
        var m = new DesktopMouseMapper();
        var full = m.Update(PadButtons.Guide, 1, 0, 0, 0, 0.1, allowed: true);
        var move = Assert.Single(full.Events);
        Assert.Equal(InjectedInput.MouseMove, move.Flags);
        Assert.Equal((int)(DesktopMouseMapper.MaxSpeed * 0.1), move.Dx);
        Assert.Equal(0, move.Dy);

        // Half tilt is a quarter of the speed; stick up moves the cursor up (negative Y).
        var half = new DesktopMouseMapper().Update(PadButtons.Guide, 0, 0.5, 0, 0, 0.1, allowed: true);
        Assert.Equal(-(int)(DesktopMouseMapper.MaxSpeed * 0.25 * 0.1), Assert.Single(half.Events).Dy);
        Assert.True(m.Active);
        Assert.True(m.UsedThisHold);
    }

    [Fact]
    public void Tiny_moves_add_up_instead_of_being_lost()
    {
        var m = new DesktopMouseMapper();
        int total = 0;
        for (int i = 0; i < 100; i++)
            total += m.Update(PadButtons.Guide, 0.1, 0, 0, 0, 0.01, allowed: true).Events.Sum(e => e.Dx);
        Assert.InRange(total, 13, 15); // 1500 px/s × 0.01 tilt² × 1 s = 15 px
    }

    [Fact]
    public void Triggers_click_with_hysteresis_and_letting_go_of_Guide_releases_them()
    {
        var m = new DesktopMouseMapper();
        Assert.Equal(LeftDown, Assert.Single(m.Update(PadButtons.Guide, 0, 0, 0, 0.6, 0.016, true).Events).Flags);
        Assert.True(m.Update(PadButtons.Guide, 0, 0, 0, 0.4, 0.016, true).IsEmpty); // between thresholds: still held
        Assert.Equal(LeftUp, Assert.Single(m.Update(PadButtons.Guide, 0, 0, 0, 0.1, 0.016, true).Events).Flags);

        Assert.Equal(RightDown, Assert.Single(m.Update(PadButtons.Guide, 0, 0, 0.9, 0, 0.016, true).Events).Flags);
        // Guide let go mid-click (or a game came to the front): the button is released, never left down.
        Assert.Equal(RightUp, Assert.Single(m.Update(PadButtons.None, 0, 0, 0.9, 0, 0.016, true).Events).Flags);
        Assert.False(m.Active);
    }

    [Fact]
    public void X_toggles_the_keyboard_once_per_press()
    {
        var m = new DesktopMouseMapper();
        Assert.True(m.Update(PadButtons.Guide | PadButtons.X, 0, 0, 0, 0, 0.016, true).ToggleKeyboard);
        Assert.False(m.Update(PadButtons.Guide | PadButtons.X, 0, 0, 0, 0, 0.016, true).ToggleKeyboard);
        Assert.False(m.Update(PadButtons.Guide, 0, 0, 0, 0, 0.016, true).ToggleKeyboard);
        Assert.True(m.Update(PadButtons.Guide | PadButtons.X, 0, 0, 0, 0, 0.016, true).ToggleKeyboard);
    }

    [Fact]
    public void Only_valid_mouse_events_are_produced()
    {
        var m = new DesktopMouseMapper();
        var all = new List<InjectedInput>();
        all.AddRange(m.Update(PadButtons.Guide, 1, 1, 1, 1, 0.1, true).Events);
        all.AddRange(m.Update(PadButtons.None, 0, 0, 0, 0, 0.1, true).Events);
        Assert.NotEmpty(all);
        Assert.All(all, e => Assert.True(e.IsValid && !e.IsKey));
    }
}

public class QualityPresetTests
{
    [Fact]
    public void Each_preset_is_detected_after_it_is_applied_and_keeps_the_codec()
    {
        foreach (var preset in QualityPresets.Cycle)
        {
            var p = new StreamProfile { Codec = VideoCodecForTest };
            QualityPresets.Apply(p, preset);
            Assert.Equal(preset, QualityPresets.Detect(p));
            Assert.Equal(VideoCodecForTest, p.Codec);
        }
    }

    private static readonly RemoteGameStreamer.Host.Network.VideoCodec? VideoCodecForTest = RemoteGameStreamer.Host.Network.VideoCodec.Hevc;

    [Fact]
    public void Low_latency_60_is_1080p_60_with_lowest_latency_playback()
    {
        var p = new StreamProfile();
        QualityPresets.Apply(p, QualityPreset.LowLatency60);
        Assert.Equal(1080, p.MaxHeight);
        Assert.Equal(60, p.Fps);
        Assert.Equal(PlaybackMode.LowestLatency, p.Playback);
    }

    [Fact]
    public void A_hand_made_profile_is_custom_and_cycling_starts_over()
    {
        var p = new StreamProfile { BitrateMbps = 42 };
        Assert.Equal(QualityPreset.Custom, QualityPresets.Detect(p));
        Assert.Equal(QualityPreset.PhoneDecides, QualityPresets.Next(QualityPreset.Custom));
        Assert.Equal(QualityPreset.PhoneDecides, QualityPresets.Next(QualityPreset.HighBitrate));
        Assert.Equal(QualityPreset.HighBitrate, QualityPresets.Next(QualityPreset.PhoneDecides, -1));
    }
}

public class LauncherInputTests
{
    private static readonly DateTime T0 = new(2026, 12, 5, 20, 0, 0);

    [Fact]
    public void On_for_the_launcher_off_in_game_and_back_when_the_game_closes()
    {
        var l = new LauncherInput();
        Assert.True(l.Launched("g", wantsLauncherInput: true, currentlyAllowed: false, T0));
        Assert.Equal("g", l.Waiting);
        Assert.False(l.GameStarted("g"));
        Assert.Null(l.Waiting);
        Assert.Null(l.GameStarted("g")); // already in game
        Assert.False(l.GameStopped("g")); // was off before
    }

    [Fact]
    public void Games_without_the_option_and_other_games_are_left_alone()
    {
        var l = new LauncherInput();
        Assert.Null(l.Launched("g", wantsLauncherInput: false, currentlyAllowed: false, T0));
        Assert.True(l.Launched("h", true, currentlyAllowed: true, T0));
        Assert.Null(l.GameStarted("other"));
        Assert.Null(l.GameStopped("other"));
        Assert.True(l.GameStopped("h")); // restores "on"
    }

    [Fact]
    public void A_launcher_that_never_starts_the_game_times_out()
    {
        var l = new LauncherInput();
        l.Launched("g", true, false, T0);
        Assert.Null(l.Tick(T0 + LauncherInput.Timeout - TimeSpan.FromSeconds(1)));
        Assert.False(l.Tick(T0 + LauncherInput.Timeout));
        Assert.Null(l.GameStarted("g"));
    }

    [Fact]
    public void The_users_own_choice_wins()
    {
        var l = new LauncherInput();
        l.Launched("g", true, false, T0);
        l.Forget();
        Assert.Null(l.GameStarted("g"));
        Assert.Null(l.GameStopped("g"));
    }
}

public class PadSnapshotTests
{
    [Fact]
    public void Stick_noise_below_one_percent_does_not_count_as_a_change()
    {
        var a = new PadSnapshot(true, PadButtons.A, 0.5, 0, 0, 0, 0, 0);
        Assert.True(a.LooksLike(a with { LeftX = 0.505 }));
        Assert.False(a.LooksLike(a with { LeftX = 0.52 }));
        Assert.False(a.LooksLike(a with { Buttons = PadButtons.B }));
        Assert.False(a.LooksLike(PadSnapshot.Disconnected));
    }
}

public class IconCoverTests
{
    [Fact]
    public void Square_pictures_get_the_icon_treatment_and_posters_do_not()
    {
        Assert.True(RemoteGameStreamer.Host.UI.CoverImages.IsIconShaped(256, 256));
        Assert.True(RemoteGameStreamer.Host.UI.CoverImages.IsIconShaped(300, 260));
        Assert.False(RemoteGameStreamer.Host.UI.CoverImages.IsIconShaped(600, 900)); // 2:3 poster
        Assert.False(RemoteGameStreamer.Host.UI.CoverImages.IsIconShaped(1920, 620)); // wide banner
        Assert.False(RemoteGameStreamer.Host.UI.CoverImages.IsIconShaped(0, 0));
    }

    [Fact]
    public void Transparent_margins_are_found_so_every_icon_fills_the_same_space()
    {
        // 8 × 8, see-through except a 3 × 2 block at (2, 4).
        var pixels = new byte[8 * 8 * 4];
        for (int y = 4; y < 6; y++)
            for (int x = 2; x < 5; x++)
                pixels[(y * 8 + x) * 4 + 3] = 255;
        var b = RemoteGameStreamer.Host.UI.CoverImages.OpaqueBounds(pixels, 8, 8);
        Assert.Equal(new System.Windows.Int32Rect(2, 4, 3, 2), b);
        Assert.Null(RemoteGameStreamer.Host.UI.CoverImages.OpaqueBounds(new byte[4 * 4 * 4], 4, 4));
    }
}
