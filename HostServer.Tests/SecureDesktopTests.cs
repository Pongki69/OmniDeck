using System.Runtime.InteropServices;
using RemoteGameStreamer.Host.Capture;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.SecureDesktop;
using Xunit;

namespace HostServer.Tests;

public class HelperProtocolTests
{
    [Fact]
    public async Task Agent_pipe_can_report_a_desktop_change_while_it_waits_for_a_request()
    {
        string name = "OmniDeck.Test." + Guid.NewGuid().ToString("N");
        using var server = DesktopAgent.CreateServerPipe(name);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        var accept = Task.Run(server.WaitForConnection);
        client.Connect(2000);
        await accept;

        // The agent sits in a blocking read for OmniDeck's next request...
        var pendingRead = Task.Run(() => server.Read(new byte[16], 0, 16));
        await Task.Delay(100);

        // ...while its desktop watcher writes. On a synchronous pipe this write never finished.
        var write = Task.Run(() => { server.Write(new byte[] { 1, 2, 3 }); server.Flush(); });
        Assert.Same(write, await Task.WhenAny(write, Task.Delay(2000)));

        var got = new byte[3];
        Assert.Equal(3, await client.ReadAsync(got));
        client.Write(new byte[] { 9 });
        Assert.Equal(1, await pendingRead.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    private static CaptureRequest Good() => new(GpuEncoder.Nvenc, VideoCodec.H264, 0, 1920, 1080, 60, 30, LatencyProfile.Balanced, 50000);

    [Fact]
    public void Messages_round_trip_with_input_events()
    {
        var message = new HelperMessage
        {
            Type = HelperMessage.Input,
            Events = new[] { InjectedInput.Key(0x41, 0x1E, 0), InjectedInput.Mouse(5, -3, InjectedInput.MouseMove) },
        };
        var back = HelperProtocol.Parse(HelperProtocol.Serialize(message));
        Assert.NotNull(back);
        Assert.Equal(HelperMessage.Input, back!.Type);
        Assert.Equal(message.Events, back.Events);
    }

    [Fact]
    public void Capture_request_round_trips()
    {
        var back = HelperProtocol.Parse(HelperProtocol.Serialize(new HelperMessage { Type = HelperMessage.Capture, Request = Good() }));
        Assert.Equal(Good(), back!.Request);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"type\":")]
    public void Malformed_lines_are_ignored(string? line) => Assert.Null(HelperProtocol.Parse(line));

    [Fact]
    public void Oversized_lines_are_ignored() =>
        Assert.Null(HelperProtocol.Parse("{\"type\":\"input\",\"error\":\"" + new string('x', HelperProtocol.MaxLineBytes) + "\"}"));

    [Theory]
    [InlineData("Default", false)]
    [InlineData("default", false)]
    [InlineData("Winlogon", true)]
    [InlineData("Screen-saver", true)]
    [InlineData(null, true)]
    public void Anything_but_the_default_desktop_is_secure(string? name, bool secure) =>
        Assert.Equal(secure, HelperMessage.IsSecure(name));

    [Fact]
    public void A_sensible_capture_request_is_accepted() => Assert.Null(Good().Problem);

    [Fact]
    public void Capture_requests_out_of_range_are_refused()
    {
        Assert.NotNull((Good() with { Width = 1921 }).Problem);
        Assert.NotNull((Good() with { Height = 99999 }).Problem);
        Assert.NotNull((Good() with { Fps = 0 }).Problem);
        Assert.NotNull((Good() with { BitrateMbps = 5000 }).Problem);
        Assert.NotNull((Good() with { Port = 80 }).Problem);
        Assert.NotNull((Good() with { OutputIndex = -1 }).Problem);
        Assert.NotNull((Good() with { Encoder = (GpuEncoder)9 }).Problem);
        Assert.NotNull((Good() with { Codec = (VideoCodec)9 }).Problem);
    }

    [Fact]
    public void Helper_capture_uses_the_same_ffmpeg_command_and_only_loopback()
    {
        var settings = Good().ToSettings(@"C:\Program Files\OmniDeck Secure Desktop Helper\ffmpeg.exe");
        var args = ScreenEncoder.BuildArguments(settings, 50000);
        Assert.Equal("udp://127.0.0.1:50000?pkt_size=1400", args[^1]);
        Assert.Equal(CaptureRequest.From(settings, 50000), Good());
    }

    [Theory]
    [InlineData("plain")]
    [InlineData(@"C:\Program Files\OmniDeck\ffmpeg.exe")]
    [InlineData("ddagrab=output_idx=0:framerate=60,hwdownload")]
    [InlineData("say \"hi\"")]
    [InlineData(@"ends with backslash\")]
    [InlineData(@"two\\ then quote""")]
    [InlineData("")]
    public void Command_line_quoting_survives_windows_parsing(string arg)
    {
        string line = CommandLine.Join(new[] { "prog.exe", arg, "next" });
        Assert.Equal(new[] { "prog.exe", arg, "next" }, Split(line));
    }

    private static string[] Split(string commandLine)
    {
        IntPtr argv = CommandLineToArgvW(commandLine, out int count);
        try
        {
            var result = new string[count];
            for (int i = 0; i < count; i++) result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!;
            return result;
        }
        finally
        {
            LocalFree(argv);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [Fact]
    public void Trust_needs_the_same_path_and_both_hashes()
    {
        var approved = new TrustedClient(@"C:\Users\a\OmniDeck\OmniDeck.exe", "AA", "BB");
        Assert.True(approved.Matches(approved with { ExePath = @"c:\users\A\omnideck\OMNIDECK.EXE", ExeSha256 = "aa" }));
        Assert.False(approved.Matches(approved with { ExeSha256 = "AB" }));
        Assert.False(approved.Matches(approved with { DllSha256 = "BC" }));
        Assert.False(approved.Matches(approved with { ExePath = @"C:\Temp\OmniDeck.exe" }));
        Assert.False(approved.Matches(null));
    }

    [Fact]
    public void Describing_a_program_hashes_it_and_its_dll()
    {
        string dir = Path.Combine(Path.GetTempPath(), "omnideck-trust-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, "OmniDeck.exe");
            File.WriteAllText(exe, "exe");
            File.WriteAllText(Path.Combine(dir, "OmniDeck.dll"), "dll");
            var first = TrustedClient.Describe(exe)!;
            Assert.True(first.Matches(TrustedClient.Describe(exe)));

            File.WriteAllText(Path.Combine(dir, "OmniDeck.dll"), "swapped");
            Assert.False(first.Matches(TrustedClient.Describe(exe)));
            Assert.Null(TrustedClient.Describe(Path.Combine(dir, "missing.exe")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

public class KeyMapTests
{
    private static ushort Scan(ushort vk) => (ushort)(vk + 1000);

    [Fact]
    public void Ctrl_c_presses_and_releases_in_order()
    {
        var strokes = KeyMap.Combo(Protocol.ModCtrl, 0x43, extended: false, Scan);
        Assert.Equal(new[]
        {
            InjectedInput.Key(KeyMap.VkControl, Scan(KeyMap.VkControl), 0),
            InjectedInput.Key(0x43, Scan(0x43), 0),
            InjectedInput.Key(0x43, Scan(0x43), InjectedInput.KeyUp),
            InjectedInput.Key(KeyMap.VkControl, Scan(KeyMap.VkControl), InjectedInput.KeyUp),
        }, strokes);
    }

    [Fact]
    public void Every_modifier_pressed_is_released_in_reverse()
    {
        byte all = Protocol.ModCtrl | Protocol.ModAlt | Protocol.ModShift | Protocol.ModWin;
        var strokes = KeyMap.Combo(all, 0x2E, extended: true, Scan);
        var downs = strokes.Where(s => (s.Flags & InjectedInput.KeyUp) == 0).Select(s => s.Vk).ToList();
        var ups = strokes.Where(s => (s.Flags & InjectedInput.KeyUp) != 0).Select(s => s.Vk).ToList();
        Assert.Equal(new ushort[] { KeyMap.VkControl, KeyMap.VkAlt, KeyMap.VkShift, KeyMap.VkWin, 0x2E }, downs);
        Assert.Equal(new ushort[] { 0x2E, KeyMap.VkWin, KeyMap.VkShift, KeyMap.VkAlt, KeyMap.VkControl }, ups);
        Assert.All(strokes.Where(s => s.Vk is 0x2E or KeyMap.VkWin), s => Assert.True((s.Flags & InjectedInput.KeyExtended) != 0));
    }

    [Fact]
    public void Win_alone_taps_just_the_modifier()
    {
        var strokes = KeyMap.Combo(Protocol.ModWin, 0, extended: false, Scan);
        Assert.Equal(2, strokes.Count);
        Assert.Equal(KeyMap.VkWin, strokes[0].Vk);
        Assert.Equal(InjectedInput.KeyExtended | InjectedInput.KeyUp, strokes[1].Flags);
    }

    [Theory]
    [InlineData(Protocol.KeyEscape, 0x1B, false)]
    [InlineData(Protocol.KeyHome, 0x24, true)]
    [InlineData(Protocol.KeyPageDown, 0x22, true)]
    [InlineData(Protocol.KeyPrintScreen, 0x2C, true)]
    [InlineData(Protocol.KeyLeft, 0x25, true)]
    [InlineData(Protocol.KeyF1, 0x70, false)]
    [InlineData(Protocol.KeyF12, 0x7B, false)]
    [InlineData(Protocol.KeyEnter, 0x0D, false)]
    public void Phone_keys_map_to_windows_keys(byte key, int vk, bool extended) =>
        Assert.Equal(((ushort)vk, extended), KeyMap.ForKey(key));

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    [InlineData(255)]
    public void Unknown_keys_do_nothing(byte key) => Assert.Null(KeyMap.ForKey(key));

    [Fact]
    public void Text_skips_control_characters_and_types_unicode()
    {
        var strokes = KeyMap.Text("a\u0007é");
        Assert.Equal(4, strokes.Count);
        Assert.All(strokes, s => Assert.True((s.Flags & InjectedInput.KeyUnicode) != 0));
        Assert.Equal('é', (char)strokes[2].Scan);
    }

    [Fact]
    public void Only_documented_input_flags_are_valid()
    {
        Assert.True(InjectedInput.Key(0x41, 0, InjectedInput.KeyUp).IsValid);
        Assert.False(InjectedInput.Key(0x41, 0, 0x100).IsValid);
        Assert.True(InjectedInput.Mouse(10, 10, InjectedInput.MouseMove).IsValid);
        Assert.False(InjectedInput.Mouse(0, 0, 0x8000).IsValid); // absolute moves aren't allowed through the helper
        Assert.False(InjectedInput.Mouse(40000, 0, InjectedInput.MouseMove).IsValid);
    }

    // Same bytes as ProtocolTest.kt on the phone.
    [Fact]
    public void Golden_hello_from_a_new_phone_asks_for_extended_keys()
    {
        var hello = Protocol.ReadHello(Convert.FromHexString("4F44010140E2010028A029A038043C1E02000003"));
        Assert.True(hello.SendsExtendedKeys);
        Assert.False(Protocol.ReadHello(Convert.FromHexString("4F44010140E2010028A029A038043C1E02000001")).SendsExtendedKeys);
    }

    [Fact]
    public void Golden_keyboard_with_modifiers_decodes()
    {
        var d = Convert.FromHexString("4F44050178563412070000000805");
        Assert.True(Protocol.IsValidKeyboard(d));
        Assert.Equal(Protocol.KeyDelete, Protocol.ReadKeyboardKey(d));
        Assert.Equal(Protocol.ModCtrl | Protocol.ModShift, Protocol.ReadKeyboardModifiers(d));
        Assert.Equal("", Protocol.ReadKeyboardText(d));
    }

    [Fact]
    public void Extended_keys_are_announced_only_when_the_phone_asked()
    {
        var p = new StreamParameters(VideoCodec.H264, 1280, 720, 60, 48000);
        Assert.Equal(0, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p)[7] & Protocol.WelcomeExtendedKeys);
        Assert.Equal(Protocol.WelcomeExtendedKeys, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p with { ExtendedKeys = true })[7] & Protocol.WelcomeExtendedKeys);
    }
}
