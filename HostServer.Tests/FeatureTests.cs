using System.IO;
using System.Net;
using RemoteGameStreamer.Host;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Profiles;
using RemoteGameStreamer.Host.Settings;
using Xunit;

namespace HostServer.Tests;

public class PlaybackHintProtocolTests
{
    private static byte[] HelloBytes(byte features)
    {
        var d = new byte[Protocol.HelloSize];
        Protocol.WriteHeader(d, Protocol.TypeHello);
        d[14] = 60;
        d[16] = Protocol.CodecHevc;
        d[19] = features;
        return d;
    }

    [Fact]
    public void Old_phones_send_no_features_and_newer_ones_ask_for_the_hint()
    {
        Assert.False(Protocol.ReadHello(HelloBytes(0)).AcceptsPlaybackHint);
        Assert.True(Protocol.ReadHello(HelloBytes(Protocol.FeaturePlaybackHint)).AcceptsPlaybackHint);
    }

    [Fact]
    public void Welcome_flags_keep_mouse_in_bit_zero_and_hint_in_bits_one_and_two()
    {
        var p = new StreamParameters(VideoCodec.H264, 1920, 1080, 60, 48000, MouseEnabled: true, PlaybackHint: Protocol.PlaybackHintLowestLatency);
        Assert.Equal(0b101, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p)[7]);
        // Without a hint the byte is exactly what old phones expect ("== 1" for mouse on).
        Assert.Equal(1, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p with { PlaybackHint = 0 })[7]);
    }
}

public class ProfileTests
{
    private static Protocol.Hello Hello(byte codec = Protocol.CodecAv1, byte features = Protocol.FeaturePlaybackHint) =>
        new(1, 2, 3, 1080, 60, 30, codec, 0, features);

    [Fact]
    public void Empty_profile_leaves_the_phone_request_alone()
    {
        var r = ProfileResolver.Apply(Hello(), new StreamProfile());
        Assert.Equal(Hello(), r.Hello);
        Assert.Equal(Protocol.PlaybackHintNone, r.PlaybackHint);
    }

    [Fact]
    public void Game_profile_overrides_and_falls_back_to_global()
    {
        var global = new StreamProfile { Fps = 120, BitrateMbps = 80 };
        var game = new StreamProfile { BitrateMbps = 150, MaxHeight = 1440 };
        var r = ProfileResolver.Apply(Hello(), game.Over(global));
        Assert.Equal(120, r.Hello.Fps);
        Assert.Equal(150, r.Hello.BitrateMbps);
        Assert.Equal(1440, r.Hello.MaxHeight);
    }

    [Fact]
    public void Codec_only_steps_down_from_what_the_phone_can_decode()
    {
        var down = ProfileResolver.Apply(Hello(Protocol.CodecAv1), new StreamProfile { Codec = VideoCodec.Hevc });
        Assert.Equal(Protocol.CodecHevc, down.Hello.Codec);

        var up = ProfileResolver.Apply(Hello(Protocol.CodecH264), new StreamProfile { Codec = VideoCodec.Av1 });
        Assert.Equal(Protocol.CodecH264, up.Hello.Codec);
        Assert.Single(up.Notes);
    }

    [Fact]
    public void Playback_hint_is_sent_only_to_phones_that_understand_it()
    {
        var profile = new StreamProfile { Playback = PlaybackMode.Smooth };
        Assert.Equal(Protocol.PlaybackHintSmooth, ProfileResolver.Apply(Hello(), profile).PlaybackHint);

        var old = ProfileResolver.Apply(Hello(features: 0), profile);
        Assert.Equal(Protocol.PlaybackHintNone, old.PlaybackHint);
        Assert.Single(old.Notes);
    }

    [Fact]
    public void Values_are_clamped_to_what_the_host_supports()
    {
        var r = ProfileResolver.Apply(Hello(), new StreamProfile { Fps = 500, BitrateMbps = 9000, MaxHeight = 100 });
        Assert.Equal(240, r.Hello.Fps);
        Assert.Equal(1000, r.Hello.BitrateMbps);
        Assert.Equal(360, r.Hello.MaxHeight);
    }
}

public class PlaytimeTests
{
    private static readonly DateTime T0 = new(2026, 12, 5, 20, 0, 0);
    private static readonly TrackingRules Rules = new() { PauseWhenIdle = true, PauseWhenUnfocused = true };

    private static GameObservation[] Running(bool focused = true) => new[] { new GameObservation("g", focused) };

    [Fact]
    public void Counts_focused_play_and_closes_the_session_when_the_game_stops()
    {
        var acc = new PlaytimeAccumulator();
        Assert.Equal(new[] { "g" }, acc.Tick(T0, Running(), false, false, Rules).Started);
        for (int i = 1; i <= 10; i++) acc.Tick(T0.AddSeconds(3 * i), Running(), false, i == 5, Rules);

        var (ended, _) = acc.Tick(T0.AddSeconds(33), Array.Empty<GameObservation>(), false, false, Rules);
        var session = Assert.Single(ended).Session;
        Assert.Equal(30, session.ActiveSeconds);
        Assert.True(session.Streamed);
        Assert.Equal(T0, session.Start);
    }

    [Fact]
    public void Unfocused_idle_and_long_gaps_are_not_counted()
    {
        var acc = new PlaytimeAccumulator();
        acc.Tick(T0, Running(), false, false, Rules);
        acc.Tick(T0.AddSeconds(3), Running(focused: false), false, false, Rules); // in the background
        acc.Tick(T0.AddSeconds(6), Running(), idle: true, false, Rules);           // nobody playing
        acc.Tick(T0.AddMinutes(30), Running(), false, false, Rules);              // PC was asleep
        acc.Tick(T0.AddMinutes(30).AddSeconds(3), Running(), false, false, Rules); // counted: 3 s

        var session = Assert.Single(acc.CloseAll()).Session;
        Assert.Equal(3, session.ActiveSeconds);
    }

    [Fact]
    public void Pause_rules_can_be_turned_off()
    {
        var acc = new PlaytimeAccumulator();
        var rules = new TrackingRules { PauseWhenIdle = false, PauseWhenUnfocused = false };
        acc.Tick(T0, Running(false), true, false, rules);
        acc.Tick(T0.AddSeconds(5), Running(false), true, false, rules);
        Assert.Equal(5, Assert.Single(acc.CloseAll()).Session.ActiveSeconds);
    }

    [Fact]
    public void Process_matching_uses_the_program_or_the_install_folder()
    {
        var exe = new GameEntry { ExePath = @"C:\Games\Foo\foo.exe" };
        Assert.True(PlaytimeTracker.Matches(exe, @"c:\games\foo\FOO.exe"));
        Assert.False(PlaytimeTracker.Matches(exe, @"C:\Games\Foo\crash.exe"));

        var steam = new GameEntry { InstallDir = @"D:\Steam\steamapps\common\Bar" };
        Assert.True(PlaytimeTracker.Matches(steam, @"D:\Steam\steamapps\common\Bar\bin\bar.exe"));
        Assert.False(PlaytimeTracker.Matches(steam, @"D:\Steam\steamapps\common\BarTwo\bar.exe"));
    }
}

public class ControllerTests
{
    private static readonly ChordSettings Chords = new();

    [Fact]
    public void Chord_fires_once_after_its_hold_time_and_only_on_an_exact_match()
    {
        var d = new ChordDetector();
        var combo = PadButtons.Back | PadButtons.Start;
        Assert.Null(d.Update(combo, 0, Chords));
        Assert.Null(d.Update(combo, 300, Chords));
        Assert.Equal(ChordAction.ShowLibrary, d.Update(combo, 600, Chords));
        Assert.Null(d.Update(combo, 900, Chords)); // no repeat while still held

        var e = new ChordDetector();
        e.Update(combo | PadButtons.A, 0, Chords);
        Assert.Null(e.Update(combo | PadButtons.A, 1000, Chords)); // extra button: not this chord
    }

    [Fact]
    public void Ending_the_stream_needs_the_long_hold()
    {
        var d = new ChordDetector();
        var all = PadButtons.Back | PadButtons.Start | PadButtons.LeftShoulder | PadButtons.RightShoulder;
        d.Update(all, 0, Chords);
        Assert.Null(d.Update(all, 1000, Chords));
        Assert.Equal(ChordAction.EndStream, d.Update(all, 1600, Chords));
    }

    [Fact]
    public void Navigation_presses_once_repeats_when_held_and_ignores_chords()
    {
        var n = new NavMapper();
        Assert.Equal(new[] { NavCommand.Down }, n.Update(PadButtons.DpadDown, 0, 0, 0));
        Assert.Empty(n.Update(PadButtons.DpadDown, 0, 0, 200));
        Assert.Equal(new[] { NavCommand.Down }, n.Update(PadButtons.DpadDown, 0, 0, 450));
        Assert.Equal(new[] { NavCommand.Accept }, n.Update(PadButtons.A, 0, 0, 500));
        Assert.Empty(n.Update(PadButtons.A, 0, 0, 520));
        Assert.Equal(new[] { NavCommand.Right }, n.Update(PadButtons.None, 30000, 0, 600)); // left stick
        Assert.Empty(n.Update(PadButtons.Back | PadButtons.RightShoulder, 0, 0, 700));
    }
}

public class LibraryTests
{
    private const string LibraryFolders = """
        "libraryfolders"
        {
            "0" { "path" "C:\\Program Files (x86)\\Steam" "apps" { "570" "123" } }
            "1" { "path" "D:\\SteamLibrary" }
        }
        """;

    [Fact]
    public void Reads_steam_library_folders_and_manifests()
    {
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, LibraryScanner.VdfValues(LibraryFolders, "path"));

        var game = LibraryScanner.ParseSteamManifest("""
            "AppState" { "appid" "570" "name" "Dota 2" "installdir" "dota 2 beta" "UserConfig" { "name" "ignored" } }
            """, @"D:\SteamLibrary\steamapps")!;
        Assert.Equal("steam:570", game.Id);
        Assert.Equal("Dota 2", game.Name);
        Assert.Equal("steam://rungameid/570", game.LaunchUri);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\dota 2 beta", game.InstallDir);

        Assert.Null(LibraryScanner.ParseSteamManifest("""
            "AppState" { "appid" "228980" "name" "Steamworks Common Redistributables" "installdir" "Steamworks Shared" }
            """, "x"));
    }

    [Fact]
    public void Reads_epic_manifests_and_skips_add_ons()
    {
        var game = LibraryScanner.ParseEpicManifest("""
            { "DisplayName": "Fortnite", "InstallLocation": "C:\\Epic\\Fortnite", "LaunchExecutable": "FortniteGame\\Binaries\\Win64\\FortniteLauncher.exe",
              "AppName": "Fortnite", "CatalogNamespace": "fn", "CatalogItemId": "abc", "AppCategories": ["public", "games"] }
            """)!;
        Assert.Equal("epic:Fortnite", game.Id);
        Assert.Equal(@"C:\Epic\Fortnite\FortniteGame\Binaries\Win64\FortniteLauncher.exe", game.ExePath);
        Assert.StartsWith("com.epicgames.launcher://apps/fn%3Aabc%3AFortnite", game.LaunchUri);

        Assert.Null(LibraryScanner.ParseEpicManifest("""
            { "DisplayName": "Skin pack", "InstallLocation": "C:\\x", "AppName": "dlc", "AppCategories": ["addons"] }
            """));
    }

    [Fact]
    public void Library_survives_rescans_and_reloads()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omnideck-library-{Guid.NewGuid():N}.json");
        try
        {
            var lib = new GameLibrary(path);
            Assert.Equal(1, lib.Merge(new[] { new GameEntry { Id = "steam:1", Name = "A", InstallDir = @"C:\A" } }));
            lib.Update("steam:1", g => { g.Favorite = true; g.Profile.Fps = 120; });
            lib.RecordSession("steam:1", new PlaySession { Start = DateTime.Now.AddHours(-1), End = DateTime.Now, ActiveSeconds = 3000 });

            // A rescan finds the same game again: nothing is duplicated or reset.
            Assert.Equal(0, lib.Merge(new[] { new GameEntry { Id = "steam:1", Name = "A (renamed)", InstallDir = @"C:\A" } }));

            var reloaded = new GameLibrary(path).Find("steam:1")!;
            Assert.True(reloaded.Favorite);
            Assert.Equal(120, reloaded.Profile.Fps);
            Assert.Equal(3000, reloaded.PlaytimeSeconds);
            Assert.Single(reloaded.Sessions);
            Assert.Equal("A", reloaded.Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_damaged_library_file_is_kept_aside_and_an_empty_library_used()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omnideck-library-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ not json");
            Assert.Empty(new GameLibrary(path).Snapshot());
            Assert.True(File.Exists(path + ".broken"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".broken");
        }
    }

    [Fact]
    public void Settings_round_trip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omnideck-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path);
            store.Current.DefaultProfile.Codec = VideoCodec.Hevc;
            store.Current.Automation.Audio = AudioAction.MutePc;
            store.Current.Chords.EndStream = PadButtons.None;
            store.Save();

            var loaded = SettingsStore.Load(path);
            Assert.Equal(VideoCodec.Hevc, loaded.DefaultProfile.Codec);
            Assert.Equal(AudioAction.MutePc, loaded.Automation.Audio);
            Assert.Equal(PadButtons.None, loaded.Chords.EndStream);
            Assert.Null(loaded.DefaultProfile.Fps);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class AutomationTests
{
    private static readonly DisplayMode[] Modes =
    {
        new(1920, 1080, 60), new(1920, 1080, 120), new(1920, 1080, 144), new(2560, 1440, 60),
    };

    [Fact]
    public void Picks_the_requested_refresh_rate_or_the_nearest_below()
    {
        Assert.Equal(new DisplayMode(1920, 1080, 120), DisplayControl.BestMatch(Modes, 1920, 1080, 120, 60));
        Assert.Equal(new DisplayMode(1920, 1080, 120), DisplayControl.BestMatch(Modes, 1920, 1080, 130, 60));
        Assert.Equal(new DisplayMode(1920, 1080, 144), DisplayControl.BestMatch(Modes, 1920, 1080, 0, 144)); // keep current
        Assert.Equal(new DisplayMode(2560, 1440, 60), DisplayControl.BestMatch(Modes, 2560, 1440, 30, 60));  // lowest offered
        Assert.Null(DisplayControl.BestMatch(Modes, 2400, 1080, 60, 60));
    }
}

public class EndStreamTests
{
    private const uint Pin = 4321;

    [Fact]
    public void The_pc_can_end_the_stream_and_inputs_are_released()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, new StreamParameters(VideoCodec.H264, 1280, 720, 60, 48000));
        SessionInfo? ended = null;
        s.SessionEnded += x => ended = x;

        var d = new byte[Protocol.HelloSize];
        Protocol.WriteHeader(d, Protocol.TypeHello);
        BitConverter.GetBytes(Pin).CopyTo(d, 4);
        BitConverter.GetBytes((ushort)41000).CopyTo(d, 8);
        s.HandleDatagram(d, new IPEndPoint(IPAddress.Parse("192.168.1.50"), 50000), 0);

        Assert.Equal(0, s.SilenceMs(0));
        Assert.True(s.EndCurrent());
        Assert.NotNull(ended);
        Assert.Null(s.Current);
        Assert.Null(s.SilenceMs(10));
        Assert.True(pad.Neutralized > 0);
        Assert.False(s.EndCurrent());
    }
}
