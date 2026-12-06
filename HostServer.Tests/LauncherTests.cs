using System.IO;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.UI;
using Xunit;

namespace HostServer.Tests;

public sealed class LauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "omnideck-launcher-" + Guid.NewGuid().ToString("N"));

    public LauncherTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Touch(string relative, int bytes = 1)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void Play_starts_the_launcher_when_one_is_set_and_the_game_otherwise()
    {
        string game = Touch(@"Foo\bin\Foo.exe"), launcher = Touch(@"Foo\FooLauncher.exe");
        var entry = new GameEntry { Name = "Foo", ExePath = game, Arguments = "-windowed" };

        Assert.Equal(game, GameLauncher.StartInfo(entry, out _)!.FileName);

        entry.LauncherPath = launcher;
        var start = GameLauncher.StartInfo(entry, out string? problem);
        Assert.Null(problem);
        Assert.Equal(launcher, start!.FileName);
        Assert.Equal(Path.GetDirectoryName(launcher), start.WorkingDirectory);
        Assert.Equal("-windowed", start.Arguments);
    }

    [Fact]
    public void A_missing_launcher_is_reported_instead_of_silently_starting_the_game()
    {
        var entry = new GameEntry { Name = "Foo", ExePath = Touch(@"Foo\Foo.exe"), LauncherPath = Path.Combine(_root, @"Foo\Gone.exe") };
        Assert.Null(GameLauncher.StartInfo(entry, out string? problem));
        Assert.Contains("Gone.exe", problem);
    }

    [Fact]
    public void A_store_link_still_wins_over_a_launcher_program()
    {
        var entry = new GameEntry { Name = "Bar", LaunchUri = "steam://rungameid/570", LauncherPath = Touch("x.exe") };
        Assert.Equal("steam://rungameid/570", GameLauncher.StartInfo(entry, out _)!.FileName);
    }

    [Fact]
    public void The_launcher_never_counts_as_the_game_even_inside_its_folder()
    {
        var entry = new GameEntry { ExePath = @"C:\Games\Foo\bin\Foo.exe", InstallDir = @"C:\Games\Foo", LauncherPath = @"C:\Games\Foo\Launcher.exe" };
        Assert.False(PlaytimeTracker.Matches(entry, @"c:\games\foo\LAUNCHER.exe"));
        Assert.True(PlaytimeTracker.Matches(entry, @"C:\Games\Foo\bin\Foo.exe"));
        Assert.True(PlaytimeTracker.Matches(entry, @"C:\Games\Foo\bin\Foo-Shipping.exe")); // other programs in the folder still do
    }

    [Fact]
    public void Launchers_are_found_beside_and_above_the_game_nearest_first()
    {
        string game = Touch(@"Foo\bin\x64\Foo.exe");
        string near = Touch(@"Foo\bin\x64\CrashLauncher.exe"); // "crash" is never a launcher
        string top = Touch(@"Foo\FooLauncher.exe");
        string mid = Touch(@"Foo\bin\Launch.exe");
        Touch(@"Foo\Uninstall Launcher.exe");
        Touch(@"Foo\Readme.exe");

        Assert.Equal(new[] { mid, top }, LibraryScanner.FindLaunchers(game));
        Assert.DoesNotContain(near, LibraryScanner.FindLaunchers(game));
    }

    [Fact]
    public void Picking_the_launcher_itself_offers_no_other_launcher_than_its_neighbours()
    {
        string launcher = Touch(@"A\B\C\Foo\Launcher.exe"); // deep enough that the search stays inside the test folder
        Assert.Empty(LibraryScanner.FindLaunchers(launcher));
    }

    [Fact]
    public void Folder_scans_pick_the_game_over_a_bigger_launcher()
    {
        string game = Touch(@"Quux\Game.exe", bytes: 10);
        Touch(@"Quux\GameLauncher.exe", bytes: 5000);
        Assert.Equal(game, LibraryScanner.BestExe(Path.Combine(_root, "Quux")));
    }
}

public class NavSoundTests
{
    [Theory]
    [InlineData(NavSounds.Cue.Move)]
    [InlineData(NavSounds.Cue.Select)]
    [InlineData(NavSounds.Cue.Back)]
    [InlineData(NavSounds.Cue.Edge)]
    [InlineData(NavSounds.Cue.Page)]
    [InlineData(NavSounds.Cue.Launch)]
    [InlineData(NavSounds.Cue.Hover)]
    [InlineData(NavSounds.Cue.Tick)]
    [InlineData(NavSounds.Cue.Adjust)]
    public void Every_cue_is_a_valid_short_wav_that_scales_with_volume(NavSounds.Cue cue)
    {
        byte[] full = NavSounds.Render(cue, 1), half = NavSounds.Render(cue, 0.5), off = NavSounds.Render(cue, 0);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(full, 0, 4));
        Assert.Equal(full.Length - 8, BitConverter.ToInt32(full, 4));
        Assert.InRange(full.Length, 44 + 44100 * 2 * 0.025, 44 + 44100 * 2 * 1.2); // 25 ms to 1.2 s

        int peakFull = Peak(full), peakHalf = Peak(half);
        Assert.InRange(peakFull, 1000, short.MaxValue / 4); // audible, but well under game audio
        Assert.InRange(peakHalf, peakFull / 2 - 2, peakFull / 2 + 2);
        Assert.Equal(0, Peak(off));
    }

    [Fact]
    public void Each_way_sounds_different_up_higher_than_down()
    {
        Assert.True(NavSounds.PitchFor(NavSounds.Way.Up) > NavSounds.PitchFor(NavSounds.Way.Right));
        Assert.True(NavSounds.PitchFor(NavSounds.Way.Right) > NavSounds.PitchFor(NavSounds.Way.Left));
        Assert.True(NavSounds.PitchFor(NavSounds.Way.Left) > NavSounds.PitchFor(NavSounds.Way.Down));
        byte[] up = NavSounds.Render(NavSounds.Cue.Move, 1, NavSounds.PitchFor(NavSounds.Way.Up));
        byte[] down = NavSounds.Render(NavSounds.Cue.Move, 1, NavSounds.PitchFor(NavSounds.Way.Down));
        Assert.False(up.AsSpan().SequenceEqual(down));
    }

    [Fact]
    public void The_constant_sounds_are_the_quietest()
    {
        int hover = Peak(NavSounds.Render(NavSounds.Cue.Hover, 1)), move = Peak(NavSounds.Render(NavSounds.Cue.Move, 1));
        int tick = Peak(NavSounds.Render(NavSounds.Cue.Tick, 1)), select = Peak(NavSounds.Render(NavSounds.Cue.Select, 1));
        Assert.True(hover < move && move < select && tick < select);
    }

    [Fact]
    public void The_intro_soundtrack_lasts_as_long_as_the_intro_and_rings_out_to_silence()
    {
        byte[] wav = NavSounds.Render(NavSounds.Cue.Intro, 1);
        Assert.Equal(44 + (int)(44100 * 5.0) * 2, wav.Length);
        int lastSample = BitConverter.ToInt16(wav, wav.Length - 2);
        Assert.InRange(Math.Abs(lastSample), 0, 30); // faded out, no click when it stops
        Assert.InRange(Peak(wav), 5000, short.MaxValue / 3);
    }

    [Fact]
    public void Sounds_are_on_by_default_at_a_normal_level()
    {
        var s = new HostSettings();
        Assert.True(s.NavigationSounds);
        Assert.Equal(70, s.NavigationSoundVolume);
    }

    private static int Peak(byte[] wav)
    {
        int peak = 0;
        for (int i = 44; i + 1 < wav.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, i)));
        return peak;
    }
}
