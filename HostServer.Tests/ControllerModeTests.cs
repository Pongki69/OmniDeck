using System.IO;
using System.Windows;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.UI;
using Xunit;

namespace HostServer.Tests;

public class ControllerInputTests
{
    [Fact]
    public void Deadzone_ignores_small_tilts_and_rescales_the_rest()
    {
        Assert.Equal((0.0, 0.0), NavMapper.ApplyDeadzone((short)(0.2 * 32767), 0));
        var (x, y) = NavMapper.ApplyDeadzone(32767, 0);
        Assert.Equal(1, x, 3);
        Assert.Equal(0, y, 3);
        // Just past the deadzone starts near zero instead of jumping.
        var (justPast, _) = NavMapper.ApplyDeadzone((short)(0.25 * 32767), 0);
        Assert.InRange(justPast, 0.01, 0.06);
    }

    [Fact]
    public void A_slight_stick_drift_does_not_move_focus()
    {
        var n = new NavMapper();
        Assert.Empty(n.Update(PadButtons.None, (short)(0.18 * 32767), (short)(0.1 * 32767), 0));
        Assert.Equal(new[] { NavCommand.Right }, n.Update(PadButtons.None, (short)(0.5 * 32767), 0, 20));
    }

    [Fact]
    public void Held_direction_repeats_after_300_ms_then_every_90_ms()
    {
        var n = new NavMapper();
        var fired = new List<long>();
        for (long t = 0; t <= 2000; t += 1)
            if (n.Update(PadButtons.DpadDown, 0, 0, t).Contains(NavCommand.Down)) fired.Add(t);

        Assert.Equal(300, NavMapper.FirstRepeatMs);
        Assert.Equal(90, NavMapper.FastestRepeatMs);
        Assert.Equal(0, fired[0]);
        Assert.Equal(NavMapper.FirstRepeatMs, fired[1]);
        var gaps = fired.Zip(fired.Skip(1), (a, b) => b - a).Skip(1).ToList();
        Assert.All(gaps, g => Assert.Equal(NavMapper.FastestRepeatMs, g));
    }

    [Fact]
    public void Xbox_button_tap_opens_the_quick_menu_and_blocks_menu_input_while_held()
    {
        var n = new NavMapper();
        Assert.Empty(n.Update(PadButtons.Guide, 0, 0, 0));
        // A, the d-pad and the bumpers belong to desktop mouse mode while Guide is held.
        Assert.Empty(n.Update(PadButtons.Guide | PadButtons.A | PadButtons.DpadDown, 0, 0, 50));
        Assert.Empty(n.Update(PadButtons.None, 0, 0, 100)); // not a clean tap any more

        Assert.Empty(n.Update(PadButtons.Guide, 0, 0, 200));
        Assert.Equal(new[] { NavCommand.Guide }, n.Update(PadButtons.None, 0, 0, 300));

        // Held too long: not a tap.
        n.Update(PadButtons.Guide, 0, 0, 400);
        Assert.Empty(n.Update(PadButtons.None, 0, 0, 400 + NavMapper.TapMaxMs + 1));
    }

    [Fact]
    public void View_and_Menu_taps_fire_on_release_but_not_as_part_of_a_chord()
    {
        var n = new NavMapper();
        Assert.Empty(n.Update(PadButtons.Back, 0, 0, 0));
        Assert.Equal(new[] { NavCommand.View }, n.Update(PadButtons.None, 0, 0, 120));

        Assert.Empty(n.Update(PadButtons.Start, 0, 0, 200));
        Assert.Equal(new[] { NavCommand.Menu }, n.Update(PadButtons.None, 0, 0, 300));

        // View + RB is the overlay chord: no View tap when it's let go.
        n.Update(PadButtons.Back, 0, 0, 400);
        n.Update(PadButtons.Back | PadButtons.RightShoulder, 0, 0, 450);
        Assert.Empty(n.Update(PadButtons.None, 0, 0, 500));

        // A long hold isn't a tap either.
        n.Update(PadButtons.Start, 0, 0, 600);
        Assert.Empty(n.Update(PadButtons.None, 0, 0, 600 + NavMapper.TapMaxMs + 50));
    }

    [Fact]
    public void While_the_stick_pans_a_cover_only_the_dpad_moves_focus()
    {
        var n = new NavMapper { StickNavigates = false };
        Assert.Empty(n.Update(PadButtons.None, 30000, 0, 0));
        Assert.Equal(new[] { NavCommand.Left }, n.Update(PadButtons.DpadLeft, 30000, 0, 50));
    }

    [Fact]
    public void Connection_changes_count_only_after_300_ms()
    {
        var d = new PresenceDebouncer();
        Assert.Null(d.Update(true, 0));
        Assert.Null(d.Update(true, 200));
        Assert.True(d.Update(true, 300));
        // A 100 ms dropout (cable wiggle) is ignored.
        Assert.Null(d.Update(false, 400));
        Assert.Null(d.Update(false, 500));
        Assert.Null(d.Update(true, 520));
        Assert.Null(d.Update(false, 600));
        Assert.Null(d.Update(false, 850));
        Assert.False(d.Update(false, 900));
        Assert.False(d.Connected);
    }

    [Fact]
    public void Old_settings_with_controller_navigation_off_mean_controller_mode_off()
    {
        Assert.Equal(ControllerUiMode.Auto, new HostSettings().EffectiveControllerMode);
        Assert.Equal(ControllerUiMode.Off, new HostSettings { ControllerNavigation = false, ControllerMode = ControllerUiMode.On }.EffectiveControllerMode);
        Assert.Equal(ControllerUiMode.On, new HostSettings { ControllerMode = ControllerUiMode.On }.EffectiveControllerMode);
    }

    [Fact]
    public void Navigation_sounds_are_valid_short_wavs()
    {
        byte[] wav = NavSounds.Tone(880, 1320, 0.05, 0.14);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        Assert.Equal(44 + (int)(44100 * 0.05) * 2, wav.Length);
    }
}

public class SpatialFocusTests
{
    // A 3 × 2 grid of 100 × 150 tiles with 16 px gaps.
    private static readonly Rect[] Grid = Enumerable.Range(0, 6)
        .Select(i => new Rect(i % 3 * 116, i / 3 * 166, 100, 150)).ToArray();

    /// <summary>Index of the tile focus moves to from tile <paramref name="from"/>, or −1.</summary>
    private static int Next(int from, NavDirection d)
    {
        var others = Enumerable.Range(0, Grid.Length).Where(j => j != from).ToList();
        int pick = SpatialFocus.Pick(Grid[from], d, others.Select(j => Grid[j]).ToList());
        return pick < 0 ? -1 : others[pick];
    }

    [Fact]
    public void Moves_through_a_grid_like_a_console_menu()
    {
        Assert.Equal(1, Next(0, NavDirection.Right));
        Assert.Equal(3, Next(0, NavDirection.Down));
        Assert.Equal(4, Next(1, NavDirection.Down));
        Assert.Equal(1, Next(4, NavDirection.Up));
        Assert.Equal(4, Next(5, NavDirection.Left));
        Assert.Equal(-1, Next(2, NavDirection.Right)); // nothing further right
        Assert.Equal(-1, Next(0, NavDirection.Up));
    }

    [Fact]
    public void Prefers_the_target_in_line_over_a_nearer_diagonal_one()
    {
        var from = new Rect(0, 0, 300, 40);
        var candidates = new[]
        {
            new Rect(320, 60, 200, 40), // closer, but off to the side
            new Rect(0, 140, 300, 40),  // further, straight below
        };
        Assert.Equal(1, SpatialFocus.Pick(from, NavDirection.Down, candidates));
    }

    [Fact]
    public void Crosses_from_a_narrow_column_to_the_wide_one_beside_it()
    {
        // Left column of chips; right column has a button level with the second chip.
        var chip = new Rect(0, 100, 300, 40);
        var candidates = new[] { new Rect(340, 0, 120, 32), new Rect(340, 104, 120, 32), new Rect(340, 400, 120, 32) };
        Assert.Equal(1, SpatialFocus.Pick(chip, NavDirection.Right, candidates));
    }
}

public class LayoutMathTests
{
    [Theory]
    [InlineData(1000, 12, true, 6)]   // 6 fit and divide 12
    [InlineData(800, 12, true, 4)]    // 5 fit, but 5 + 5 + 2 is ragged: use 4
    [InlineData(800, 12, false, 5)]
    [InlineData(800, 7, true, 5)]     // a prime count can't split evenly: widest fit
    [InlineData(300, 12, true, 2)]
    [InlineData(100, 12, true, 1)]
    public void Tiles_choose_columns_that_fill_every_row(double width, int count, bool even, int expected) =>
        Assert.Equal(expected, AdaptiveTilePanel.ColumnsFor(width, minItemWidth: 138, spacing: 8, maxColumns: 6, count, even));

    [Fact]
    public void Default_crop_fills_the_frame_like_cover()
    {
        // A wide 200 × 100 picture in a 2:3 poster: full height, a centred third of the width.
        var (x, y, w, h) = CoverCrop.Viewbox(200, 100, null, 2.0 / 3.0);
        Assert.Equal(1, h, 6);
        Assert.Equal(1.0 / 3.0, w, 6);
        Assert.Equal(1.0 / 3.0, x, 6);
        Assert.Equal(0, y, 6);
    }

    [Fact]
    public void Zoom_shrinks_the_view_and_the_edges_are_clamped()
    {
        var (_, _, w, h) = CoverCrop.Viewbox(100, 150, new CoverCrop { Zoom = 2 }, 2.0 / 3.0);
        Assert.Equal(0.5, w, 6);
        Assert.Equal(0.5, h, 6);

        // Asking for the far top-left corner stops at the picture's edge, never past it.
        var (x, y, _, _) = CoverCrop.Viewbox(100, 150, new CoverCrop { X = 0, Y = 0, Zoom = 2 }, 2.0 / 3.0);
        Assert.Equal(0, x, 6);
        Assert.Equal(0, y, 6);

        // Garbage values (a hand-edited file) fall back to safe defaults.
        var safe = CoverCrop.Viewbox(100, 150, new CoverCrop { X = double.NaN, Zoom = 99 }, 2.0 / 3.0);
        Assert.Equal(1 / CoverCrop.MaxZoom, safe.Width, 6);
        Assert.InRange(safe.X, 0, 1 - safe.Width);
    }

    [Fact]
    public void The_same_crop_fits_the_banner_too()
    {
        // The grid (2:3) and the details banner (1.65:1) show the same centre of interest.
        var crop = new CoverCrop { X = 0.3, Y = 0.4, Zoom = 1.5 };
        var poster = CoverCrop.Viewbox(1000, 1000, crop, 2.0 / 3.0);
        var banner = CoverCrop.Viewbox(1000, 1000, crop, 1.65);
        Assert.Equal(0.3, poster.X + poster.Width / 2, 6);
        Assert.Equal(0.4, banner.Y + banner.Height / 2, 6);
    }

    [Fact]
    public void Cover_framing_is_saved_with_the_game()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omnideck-library-{Guid.NewGuid():N}.json");
        try
        {
            var lib = new GameLibrary(path);
            lib.Add(new GameEntry { Id = "exe:x", Name = "X", CoverPath = @"C:\covers\x.png", CoverCrop = new CoverCrop { X = 0.25, Y = 0.7, Zoom = 2.5 } });
            var crop = new GameLibrary(path).Find("exe:x")!.CoverCrop!;
            Assert.Equal(0.25, crop.X);
            Assert.Equal(0.7, crop.Y);
            Assert.Equal(2.5, crop.Zoom);
            Assert.False(crop.IsDefault);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Custom_order_is_saved_and_unlisted_games_go_after()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omnideck-library-{Guid.NewGuid():N}.json");
        try
        {
            var lib = new GameLibrary(path);
            foreach (var id in new[] { "a", "b", "c", "hidden" }) lib.Add(new GameEntry { Id = id, Name = id });
            lib.Reorder(new[] { "c", "a", "b" });
            var order = new GameLibrary(path).Snapshot().OrderBy(g => g.SortIndex).Select(g => g.Id).ToArray();
            Assert.Equal(new[] { "c", "a", "b", "hidden" }, order);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class ExclusiveInputTests
{
    [Fact]
    public void An_idle_pad_with_a_little_stick_drift_counts_as_neutral()
    {
        var idle = new RemoteGameStreamer.Host.Network.ControllerStatePacket { ThumbLX = 1200, ThumbRY = -3000, LeftTrigger = 5 };
        Assert.True(RemoteGameStreamer.Host.Driver.VirtualPadManager.IsNeutral(idle));
    }

    [Theory]
    [InlineData(1, 0, 0)]       // a button
    [InlineData(0, 20000, 0)]   // a stick pushed
    [InlineData(0, 0, 200)]     // a trigger pulled
    public void Any_real_controller_input_is_not_neutral(ushort buttons, short stick, byte trigger)
    {
        var p = new RemoteGameStreamer.Host.Network.ControllerStatePacket { Buttons = buttons, ThumbLX = stick, RightTrigger = trigger };
        Assert.False(RemoteGameStreamer.Host.Driver.VirtualPadManager.IsNeutral(p));
    }
}
