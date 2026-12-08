using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using RemoteGameStreamer.Host;
using RemoteGameStreamer.Host.Capture;
using RemoteGameStreamer.Host.Driver;
using RemoteGameStreamer.Host.Network;
using Xunit;

namespace HostServer.Tests;

internal sealed class RecordingPad : IPadSink
{
    public List<ControllerStatePacket> Packets { get; } = new();
    public int Neutralized { get; private set; }
    public List<(string Text, byte Key)> Typed { get; } = new();
    public bool KeyboardAllowed { get; set; } = true;
    public void ProcessInputPacket(ControllerStatePacket packet) => Packets.Add(packet);
    public void Neutralize() => Neutralized++;

    public byte LastModifiers { get; private set; }

    public bool TypeText(string text, byte key, byte modifiers = 0)
    {
        LastModifiers = modifiers;
        if (KeyboardAllowed) Typed.Add((text, key));
        return KeyboardAllowed;
    }
}

public class ProtocolTests
{
    // Same bytes are asserted by ProtocolTest.kt on the client.
    private const string GoldenInput = "4F44030178563412020000000102FF803412CDAB00801027F0D800FE03";

    private static byte[] Hex(string s) => Convert.FromHexString(s);

    [Fact]
    public void Struct_is_17_bytes() => Assert.Equal(17, Marshal.SizeOf<ControllerStatePacket>());

    [Fact]
    public void Golden_hello_decodes()
    {
        var d = Hex("4F44010140E2010028A029A038043C1E02000000");
        Assert.Equal(Protocol.HelloSize, d.Length);
        Assert.Equal(new Protocol.Hello(123456, 41000, 41001, 1080, 60, 30, Protocol.CodecHevc), Protocol.ReadHello(d));
    }

    [Fact]
    public void Bitrate_above_255_uses_the_high_byte()
    {
        var d = Hex("4F44010140E2010028A029A038043C2C02000100"); // 0x012C = 300 Mbps
        Assert.Equal(300, Protocol.ReadHello(d).BitrateMbps);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void Welcome_reports_whether_mouse_input_is_allowed(bool enabled, byte expected)
    {
        var p = new StreamParameters(VideoCodec.H264, 1920, 1080, 60, 48000, enabled);
        Assert.Equal(expected, Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, 1, p)[7]);
    }

    [Fact]
    public void Golden_input_decodes()
    {
        var d = Hex(GoldenInput);
        Assert.Equal(Protocol.InputSize, d.Length);
        Assert.Equal(0x12345678u, Protocol.ReadToken(d));
        Assert.Equal(2u, Protocol.ReadSeq(d));

        var p = Protocol.ReadControllerState(d);
        Assert.Equal(0x0201, p.Buttons);
        Assert.Equal(255, p.LeftTrigger);
        Assert.Equal(128, p.RightTrigger);
        Assert.Equal(0x1234, p.ThumbLX);
        Assert.Equal(unchecked((short)0xABCD), p.ThumbLY);
        Assert.Equal(short.MinValue, p.ThumbRX);
        Assert.Equal(10000, p.ThumbRY);
        Assert.Equal(-10000, p.MouseDeltaX);
        Assert.Equal(-512, p.MouseDeltaY);
        Assert.Equal(3, p.MouseButtons);
    }

    // Same bytes are asserted by ProtocolTest.kt on the client.
    [Fact]
    public void Golden_keyboard_decodes()
    {
        var d = Hex("4F440501785634120700000003004100E900");
        Assert.True(Protocol.IsValidKeyboard(d));
        Assert.Equal(0x12345678u, Protocol.ReadToken(d));
        Assert.Equal(7u, Protocol.ReadSeq(d));
        Assert.Equal(Protocol.KeyEnter, Protocol.ReadKeyboardKey(d));
        Assert.Equal("Aé", Protocol.ReadKeyboardText(d));
    }

    [Fact]
    public void Golden_keyboard_ack_matches_client() =>
        Assert.Equal(Hex("4F4406010700000001"), Protocol.BuildKeyboardAck(7, true));

    [Theory]
    [InlineData(13, false)]
    [InlineData(14, true)]
    [InlineData(15, false)]
    [InlineData(14 + 512, true)]
    [InlineData(14 + 514, false)]
    public void Keyboard_length_is_checked(int length, bool valid) =>
        Assert.Equal(valid, Protocol.IsValidKeyboard(new byte[length]));
}

public class AppUpdaterTests
{
    // A throwaway key. The signature was made with the same openssl command the release workflow uses.
    private static readonly byte[] TestPublicKey = Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEkCTprukpbRFqvYHUquhLagodLwqV11dsgB0/ibfQzN+ILnS34BUqzhHnMekqOzJMxXGOaq58CVfuazn60AlWZg==");
    private static readonly byte[] TestSignature = Convert.FromBase64String("MEQCIDz3Npey8KMNk/VAj4OzSwObI9O/Tj2pcPlfdp/FQ01LAiARnEWDY0WnlES5L+l9bERJZdxlESIS365ptWw1OJdjtA==");
    private const string Prefix = "https://github.com/Pongki69/OmniDeck/releases/download/v1.2.3/";

    private static string Release(string tag = "v1.2.3", bool prerelease = false, string prefix = Prefix) => $$"""
        {"tag_name":"{{tag}}","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},"assets":[
          {"name":"OmniDeck-windows.zip","browser_download_url":"{{prefix}}OmniDeck-windows.zip"},
          {"name":"OmniDeck-windows.zip.sig","browser_download_url":"{{prefix}}OmniDeck-windows.zip.sig"}]}
        """;

    private static MemoryStream Text(string s) => new(System.Text.Encoding.ASCII.GetBytes(s));

    [Fact]
    public void Openssl_signature_is_accepted() =>
        Assert.True(AppUpdater.VerifySignature(Text("omnideck update"), TestSignature, TestPublicKey));

    [Fact]
    public void Changed_content_is_rejected() =>
        Assert.False(AppUpdater.VerifySignature(Text("omnideck updatE"), TestSignature, TestPublicKey));

    [Fact]
    public void Garbage_signature_is_rejected() =>
        Assert.False(AppUpdater.VerifySignature(Text("omnideck update"), new byte[] { 1, 2, 3 }, TestPublicKey));

    [Fact]
    public void Newer_release_is_offered()
    {
        var r = AppUpdater.ParseRelease(Release(), new Version(1, 2, 2))!;
        Assert.Equal(new Version(1, 2, 3), r.Version);
        Assert.Equal(Prefix + "OmniDeck-windows.zip", r.ZipUrl);
        Assert.Equal(Prefix + "OmniDeck-windows.zip.sig", r.SignatureUrl);
    }

    [Theory]
    [InlineData(1, 2, 3)]
    [InlineData(1, 3, 0)]
    [InlineData(2, 0, 0)]
    public void Same_or_older_release_is_not_offered(int major, int minor, int patch) =>
        Assert.Null(AppUpdater.ParseRelease(Release(), new Version(major, minor, patch, 0)));

    [Fact]
    public void Prereleases_are_not_offered() =>
        Assert.Null(AppUpdater.ParseRelease(Release(prerelease: true), new Version(1, 0, 0)));

    [Fact]
    public void Downloads_from_anywhere_else_are_not_offered() =>
        Assert.Null(AppUpdater.ParseRelease(Release(prefix: "https://example.com/"), new Version(1, 0, 0)));

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("v1.2")]
    [InlineData("v1.2.3.4")]
    [InlineData("latest")]
    public void Malformed_tags_are_not_offered(string tag) =>
        Assert.Null(AppUpdater.ParseRelease(Release(tag), new Version(0, 0, 1)));

    [Fact]
    public void Copy_replaces_files_and_keeps_subfolders()
    {
        string root = Path.Combine(Path.GetTempPath(), $"omnideck-test-{Guid.NewGuid():N}");
        string source = Path.Combine(root, "new"), target = Path.Combine(root, "old");
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, "OmniDeck.exe"), "new");
            File.WriteAllText(Path.Combine(source, "sub", "lib.dll"), "lib");
            File.WriteAllText(Path.Combine(target, "OmniDeck.exe"), "old");

            AppUpdater.CopyApplication(source, target);

            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "OmniDeck.exe")));
            Assert.Equal("lib", File.ReadAllText(Path.Combine(target, "sub", "lib.dll")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public class SecureTransportTests
{
    // Generated independently with Node's crypto module. The same values are asserted by ProtocolTest.kt.
    private const string ClientPublic = "040217E617F0B6443928278F96999E69A23A4F2C152BDF6D6CDF66E5B80282D4ED194A7DEBCB97712D2DDA3CA85AA8765A56F45FC758599652F2897C65306E5794";
    private const string HostPublic = "04D65A93977CAA3D1B081852FF57A79E465F1660577304BAEAD505DD3A48589CF350185E895372DF6221EA3A137557E473FDDB6755F05BD507C3C533FCE9C91285";
    private const string GoldenSecureHello = "4F440901" + ClientPublic + "93C932B6D50F8C6C0EC2981ECBA93CAEFAED192B466707D1CC174731D1EC65846BDBC60C";
    private const string GoldenSealedBye = "4F44200101000000000000007C501143F62F97E45E6D40442FA0340A68A2DFDE8D21510A";
    private const uint Pin = 123456;

    private static readonly IPEndPoint Phone = new(IPAddress.Parse("192.168.1.50"), 40000);
    private static readonly IPEndPoint Other = new(IPAddress.Parse("192.168.1.99"), 40000);
    private static readonly StreamParameters Params = new(VideoCodec.H264, 1920, 1080, 60, 48000);

    private static HostIdentity GoldenHost() => HostIdentity.FromPrivateKey(Convert.FromHexString(new string('2', 64)));

    private static (SecureTransport Transport, SessionManager Sessions, RecordingPad Pad) Host()
    {
        var pad = new RecordingPad();
        var sessions = new SessionManager(pad, Pin, Params);
        return (new SecureTransport(GoldenHost(), sessions), sessions, pad);
    }

    private static SessionKeys ClientKeys() =>
        new(ClientSecret(), Convert.FromHexString(ClientPublic), Convert.FromHexString(HostPublic));

    private static byte[] ClientSecret()
    {
        var client = HostIdentity.FromPrivateKey(Convert.FromHexString(new string('1', 64)));
        using var host = GoldenHost().Key.PublicKey;
        return client.Key.DeriveRawSecretAgreement(host);
    }

    private static byte[] Welcome(SessionKeys client, byte[] sealedWelcome) => client.Control.Open(sealedWelcome)!;

    // ---------------- Single-socket mode ----------------

    [Fact]
    public void Single_socket_phones_get_media_on_the_hello_socket_and_the_welcome_says_so()
    {
        var pad = new RecordingPad();
        var sessions = new SessionManager(pad, Pin, Params);
        var hello = Convert.FromHexString("4F44010140E2010028A029A038043C1E02000013"); // features 0x13: single socket
        Assert.True(Protocol.ReadHello(hello).WantsSingleSocket);
        var welcome = sessions.HandleDatagram(hello, Phone, 0)!;

        Assert.Equal(Protocol.WelcomeSingleSocket, welcome[7] & Protocol.WelcomeSingleSocket);
        var s = sessions.Current!;
        Assert.True(s.Parameters.SingleSocket);
        Assert.Equal(Phone, s.Video);
        Assert.Equal(Phone, s.Audio);
    }

    [Fact]
    public void Older_phones_keep_their_separate_ports()
    {
        var sessions = new SessionManager(new RecordingPad(), Pin, Params);
        var welcome = sessions.HandleDatagram(Convert.FromHexString("4F44010140E2010028A029A038043C1E02000003"), Phone, 0)!;
        Assert.Equal(0, welcome[7] & Protocol.WelcomeSingleSocket);
        var s = sessions.Current!;
        Assert.False(s.Parameters.SingleSocket);
        Assert.Equal(new IPEndPoint(Phone.Address, 41000), s.Video);
        Assert.Equal(new IPEndPoint(Phone.Address, 41001), s.Audio);
    }

    [Fact]
    public void Single_socket_without_sound_keeps_audio_off()
    {
        var sessions = new SessionManager(new RecordingPad(), Pin, Params);
        sessions.HandleDatagram(Convert.FromHexString("4F44010140E2010028A0000038043C1E02000013"), Phone, 0); // audio port 0
        Assert.Equal(0, sessions.Current!.Audio.Port);
    }

    [Fact]
    public void Media_goes_out_from_the_shared_socket_marked_and_authenticated()
    {
        // Real sockets on loopback: the PC's port-9050 socket and a phone that has only one socket.
        using var pcSocket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
        pcSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var phone = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
        phone.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        phone.ReceiveTimeout = 2000;
        var phoneEnd = (IPEndPoint)phone.LocalEndPoint!;

        var hostKeys = new SessionKeys(ClientSecret(), Convert.FromHexString(ClientPublic), Convert.FromHexString(HostPublic));
        var phoneKeys = ClientKeys();
        var session = new SessionInfo(phoneEnd, phoneEnd, phoneEnd, 1, Params with { SingleSocket = true });
        using var sender = new MediaSender(session, 60, hostKeys, pcSocket);

        sender.SendFrame(new byte[300], keyframe: true);
        sender.SendAudio(new byte[960]);

        var buffer = new byte[4096];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        var seen = new HashSet<byte>();
        for (int i = 0; i < 16 && seen.Count < 2; i++) // a keyframe is several shards (with repair shards), then the audio
        {
            int n = phone.ReceiveFrom(buffer, ref from);
            Assert.Equal(((IPEndPoint)pcSocket.LocalEndPoint!).Port, ((IPEndPoint)from).Port); // from 9050's socket, not a new one
            var d = buffer.AsSpan(0, n).ToArray();
            seen.Add(d[2]);
            var cipher = d[2] == Protocol.TypeSealedVideo ? phoneKeys.Video : phoneKeys.Audio;
            Assert.NotNull(cipher.Open(d));
            d[2] = Protocol.TypeSealed; // the lane type is authenticated: relabelling it breaks the packet
            Assert.Null(cipher.Open(d));
        }
        Assert.Equal(new HashSet<byte> { Protocol.TypeSealedVideo, Protocol.TypeSealedAudio }, seen);
    }

    // ---------------- PC ID lookup and access password ----------------

    private const uint DeviceId = 482_913_075;

    private static (SecureTransport Transport, SessionManager Sessions) HostWithAccess(byte[]? passwordKey)
    {
        var (t, s, _) = Host();
        t.Access = () => new AccessInfo(DeviceId, "GAMING-PC", passwordKey);
        return (t, s);
    }

    /// <summary>The phone's hello with the password key after it (PIN field = PasswordPin), encrypted like the phone does.</summary>
    private static byte[] PasswordHello(byte[] proof)
    {
        var hello = Convert.FromHexString("4F440101FFFFFFFF28A029A038043C1E02000003");
        var prefix = Convert.FromHexString("4F440901" + ClientPublic);
        var plain = hello.Concat(proof).ToArray();
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new System.Security.Cryptography.AesGcm(ClientKeys().HelloKey, 16);
        aes.Encrypt(new byte[12], plain, cipher, tag, prefix);
        return prefix.Concat(cipher).Concat(tag).ToArray();
    }

    private static byte[] Sealed(byte[] plain)
    {
        var prefix = Convert.FromHexString("4F440901" + ClientPublic);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new System.Security.Cryptography.AesGcm(ClientKeys().HelloKey, 16);
        aes.Encrypt(new byte[12], plain, cipher, tag, prefix);
        return prefix.Concat(cipher).Concat(tag).ToArray();
    }

    private static readonly byte[] PinHelloPlain = Convert.FromHexString("4F44010140E2010028A029A038043C1E02000003"); // PIN 123456

    [Fact]
    public void With_a_password_set_the_right_pin_is_refused_and_only_the_password_connects()
    {
        var key = PcAccess.Derive("correct horse", DeviceId);
        var (t, s) = HostWithAccess(key);
        s.PasswordRequired = () => true;
        var reply = t.HandleDatagram(Sealed(PinHelloPlain), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.BadPin, Welcome(ClientKeys(), reply)[4]);
        Assert.Null(s.Current);

        reply = t.HandleDatagram(PasswordHello(key), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, Welcome(ClientKeys(), reply)[4]);
    }

    [Fact]
    public void A_custom_resolution_with_the_password_reaches_the_session()
    {
        var key = PcAccess.Derive("correct horse", DeviceId);
        var (t, s) = HostWithAccess(key);
        var extra = new byte[Protocol.HelloExtraSize];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(extra, 2400);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), 1080);
        var plain = Convert.FromHexString("4F440101FFFFFFFF28A029A038043C1E02000003").Concat(extra).Concat(key).ToArray();
        var hello = Sealed(plain);
        Assert.Equal(Protocol.SecureHelloExtraPasswordSize, hello.Length);
        var reply = t.HandleDatagram(hello, Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, Welcome(ClientKeys(), reply)[4]);

        var (open, openSessions) = HostWithAccess(null); // the extra alone, with the PIN
        reply = open.HandleDatagram(Sealed(PinHelloPlain.Concat(extra).ToArray()), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, Welcome(ClientKeys(), reply)[4]);
    }

    [Fact]
    public void Password_key_derivation_matches_the_phone() =>
        // The same value is asserted by AccessKeyTest.kt.
        Assert.Equal("04B538AF9BBDF8C8E585834EA1A72E10CCFBF0D8A4387E64DBBBCA791E1407A4", Convert.ToHexString(PcAccess.Derive("correct horse", DeviceId)));

    [Fact]
    public void The_right_password_connects_without_the_pin()
    {
        var key = PcAccess.Derive("correct horse", DeviceId);
        var (t, s) = HostWithAccess(key);
        var hello = PasswordHello(key);
        Assert.Equal(Protocol.SecureHelloPasswordSize, hello.Length);
        var reply = t.HandleDatagram(hello, Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, Welcome(ClientKeys(), reply)[4]);
        Assert.NotNull(s.Current);
    }

    [Fact]
    public void A_wrong_password_or_no_password_set_is_refused()
    {
        var (t, s) = HostWithAccess(PcAccess.Derive("correct horse", DeviceId));
        var reply = t.HandleDatagram(PasswordHello(PcAccess.Derive("wrong horse", DeviceId)), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.BadPin, Welcome(ClientKeys(), reply)[4]);
        Assert.Null(s.Current);

        var (open, openSessions) = HostWithAccess(null); // no password on this PC: only the PIN works
        reply = open.HandleDatagram(PasswordHello(new byte[PcAccess.ProofSize]), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.BadPin, Welcome(ClientKeys(), reply)[4]);
        Assert.Null(openSessions.Current);
    }

    [Fact]
    public void Lookup_answers_its_own_id_or_any_but_only_on_the_local_network()
    {
        var (t, _) = HostWithAccess(new byte[PcAccess.ProofSize]);
        var reply = t.HandleDatagram(Protocol.BuildLookup(DeviceId), Phone, 0)!;
        // The phone parses these exact bytes (ProtocolTest.kt).
        Assert.Equal("4F440B0133ABC81C0109" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes("GAMING-PC")) + new string('0', 2 * (30 - 9)), Convert.ToHexString(reply));
        Assert.NotNull(t.HandleDatagram(Protocol.BuildLookup(0), Phone, 0));
        Assert.Null(t.HandleDatagram(Protocol.BuildLookup(DeviceId + 1), Phone, 0));
        Assert.Null(t.HandleDatagram(Protocol.BuildLookup(DeviceId), new IPEndPoint(IPAddress.Parse("8.8.8.8"), 40000), 0));
        Assert.Null(t.HandleDatagram(Protocol.BuildLookup(DeviceId).AsSpan(0, 8), Phone, 0)); // must be padded
        Assert.NotNull(t.HandleDatagram(Protocol.BuildLookup(DeviceId), new IPEndPoint(IPAddress.Parse("100.101.102.103"), 40000), 0)); // Tailscale
    }

    [Fact]
    public void Lookup_names_are_cut_on_whole_characters()
    {
        var reply = Protocol.BuildLookupReply(1, new string('é', 20), false); // 2 bytes each: 30 bytes fit 15
        Assert.Equal(30, reply[9]);
        Assert.Equal(new string('é', 15), System.Text.Encoding.UTF8.GetString(reply, 10, reply[9]));
        Assert.Equal("482 913 075", PcAccess.Format(DeviceId));
    }

    [Fact]
    public void Public_key_derivation_matches_the_other_implementations() =>
        Assert.Equal(HostPublic, Convert.ToHexString(GoldenHost().PublicKey));

    [Fact]
    public void Key_request_returns_the_public_key_and_must_be_padded()
    {
        var (t, _, _) = Host();
        var request = new byte[Protocol.KeyRequestSize];
        Protocol.WriteHeader(request, Protocol.TypeKeyRequest);

        var reply = t.HandleDatagram(request, Phone, 0)!;
        Assert.Equal(Protocol.TypeKeyReply, reply[2]);
        Assert.Equal(HostPublic, Convert.ToHexString(reply.AsSpan(4)));
        Assert.Null(t.HandleDatagram(request.AsSpan(0, 4), Phone, 0));
    }

    [Fact]
    public void Golden_handshake_starts_a_session_with_matching_keys()
    {
        var (t, s, _) = Host();
        var reply = t.HandleDatagram(Convert.FromHexString(GoldenSecureHello), Phone, 0)!;

        Assert.NotNull(s.Current);
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, Welcome(ClientKeys(), reply)[4]);
    }

    [Fact]
    public void Lost_welcome_can_be_retried_without_replacing_the_session()
    {
        var (t, s, _) = Host();
        var hello = Convert.FromHexString(GoldenSecureHello);
        var client = ClientKeys();

        t.HandleDatagram(hello, Phone, 0);
        var session = s.Current;
        var again = Welcome(client, t.HandleDatagram(hello, Phone, 1)!);

        Assert.Same(session, s.Current);
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, again[4]);
    }

    [Fact]
    public void Golden_sealed_message_decrypts_and_reaches_the_session()
    {
        var (t, s, _) = Host();
        var hello = Convert.FromHexString(GoldenSecureHello);
        t.HandleDatagram(hello, Phone, 0);
        Assert.Equal("4F44040178563412", Convert.ToHexString(ClientKeys().ClientToHost.Open(Convert.FromHexString(GoldenSealedBye))!));

        Assert.NotNull(s.Current);
    }

    private static byte[] SealedInput(SessionKeys client, uint token, uint seq)
    {
        var d = new byte[Protocol.InputSize];
        Protocol.WriteHeader(d, Protocol.TypeInput);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), token);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), seq);
        return client.ClientToHost.Seal(d);
    }

    private static (SecureTransport T, RecordingPad Pad, SessionKeys Client, uint Token) Connected()
    {
        var (t, _, pad) = Host();
        var client = ClientKeys();
        var welcome = Welcome(client, t.HandleDatagram(Convert.FromHexString(GoldenSecureHello), Phone, 0)!);
        return (t, pad, client, BinaryPrimitives.ReadUInt32LittleEndian(welcome.AsSpan(8)));
    }

    [Fact]
    public void Encrypted_input_reaches_the_controller()
    {
        var (t, pad, client, token) = Connected();
        t.HandleDatagram(SealedInput(client, token, 1), Phone, 1);
        Assert.Single(pad.Packets);
    }

    [Fact]
    public void Tampered_input_is_dropped()
    {
        var (t, pad, client, token) = Connected();
        var d = SealedInput(client, token, 1);
        d[20] ^= 1;
        Assert.Null(t.HandleDatagram(d, Phone, 1));
        Assert.Empty(pad.Packets);
    }

    [Fact]
    public void Encrypted_input_from_another_address_is_dropped()
    {
        var (t, pad, client, token) = Connected();
        Assert.Null(t.HandleDatagram(SealedInput(client, token, 1), Other, 1));
        Assert.Empty(pad.Packets);
    }

    [Fact]
    public void Unencrypted_input_and_hello_are_ignored()
    {
        var (t, pad, _, token) = Connected();
        var plain = new byte[Protocol.InputSize];
        Protocol.WriteHeader(plain, Protocol.TypeInput);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(4), token);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(8), 1);

        Assert.Null(t.HandleDatagram(plain, Phone, 1));
        Assert.Empty(pad.Packets);

        var (fresh, sessions, _) = Host();
        var hello = Convert.FromHexString("4F44010140E2010028A029A038043C1E02000000");
        Assert.Null(fresh.HandleDatagram(hello, Phone, 0));
        Assert.Null(sessions.Current);
    }

    [Fact]
    public void Handshake_replayed_from_another_address_is_dropped()
    {
        var (t, s, _) = Host();
        var hello = Convert.FromHexString(GoldenSecureHello);
        t.HandleDatagram(hello, Phone, 0);
        var session = s.Current;

        Assert.Null(t.HandleDatagram(hello, Other, 1));
        Assert.Same(session, s.Current);
    }

    [Fact]
    public void Wrong_pin_stays_rejected_through_encryption()
    {
        var pad = new RecordingPad();
        var sessions = new SessionManager(pad, 999999, Params);
        var t = new SecureTransport(GoldenHost(), sessions);

        var reply = t.HandleDatagram(Convert.FromHexString(GoldenSecureHello), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.BadPin, Welcome(ClientKeys(), reply)[4]);
        Assert.Null(sessions.Current);
    }

    [Fact]
    public void Identity_survives_being_saved_and_reloaded()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omnideck-test-{Guid.NewGuid():N}.bin");
        try
        {
            var first = HostIdentity.LoadOrCreate(path);
            Assert.Equal(first.PublicKey, HostIdentity.LoadOrCreate(path).PublicKey);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class SessionTests
{
    private const uint Pin = 123456;
    private static readonly StreamParameters Params = new(VideoCodec.H264, 1920, 1080, 60, 48000);
    private static readonly IPEndPoint Phone = new(IPAddress.Parse("192.168.1.50"), 40000);

    private static byte[] Hello(uint pin, ushort video = 41000, ushort audio = 41001)
    {
        var d = new byte[Protocol.HelloSize];
        Protocol.WriteHeader(d, Protocol.TypeHello);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), pin);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(8), video);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(10), audio);
        return d;
    }

    private static byte[] Input(uint token, uint seq, ushort buttons = 1)
    {
        var d = new byte[Protocol.InputSize];
        Protocol.WriteHeader(d, Protocol.TypeInput);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), token);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), seq);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(12), buttons);
        return d;
    }

    private static uint Connect(SessionManager s)
    {
        var w = s.HandleDatagram(Hello(Pin), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, w[4]);
        return BinaryPrimitives.ReadUInt32LittleEndian(w.AsSpan(8));
    }

    private static byte[] Keyboard(uint token, uint id, string text, byte key = Protocol.KeyNone, byte modifiers = 0)
    {
        var d = new byte[Protocol.KeyboardHeaderSize + text.Length * 2];
        Protocol.WriteHeader(d, Protocol.TypeKeyboard);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), token);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), id);
        d[12] = key;
        d[13] = modifiers;
        System.Text.Encoding.Unicode.GetBytes(text, d.AsSpan(Protocol.KeyboardHeaderSize));
        return d;
    }

    [Fact]
    public void Ping_is_answered_only_for_the_connected_phone()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        uint token = Connect(s);
        var ping = new byte[Protocol.PingSize];
        Protocol.WriteHeader(ping, Protocol.TypePing);
        BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(4), token);
        BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(8), 42);

        Assert.Equal(Protocol.BuildPong(42), s.HandleDatagram(ping, Phone, 1));
        Assert.Null(s.HandleDatagram(ping, new IPEndPoint(IPAddress.Parse("192.168.1.99"), 40000), 1));
    }

    [Fact]
    public void Prefs_bytes_match_the_phone()
    {
        // Same bytes as the phone's ProtocolTest: token 0x1CC8AB33, theme 2 (Violet), changed on the phone.
        Assert.Equal(Convert.FromHexString("4F440E0133ABC81C0201"), Protocol.BuildPrefs(0x1CC8AB33, 2, true));
        Assert.Equal(Convert.FromHexString("4F440F010500"), Protocol.BuildPrefsReply(5));
        var read = Protocol.ReadPrefs(Protocol.BuildPrefs(7, 3, false));
        Assert.Equal((7u, (byte)3, false), (read.Token, read.Theme, read.ThemeChanged));
    }

    [Fact]
    public void Prefs_carry_the_phone_overlay_and_playback_when_it_sends_them()
    {
        // Same bytes as the phone's ProtocolTest: overlay on, smooth playback, theme not changed.
        Assert.Equal(Convert.FromHexString("4F440E0133ABC81C030E"), Protocol.BuildPrefs(0x1CC8AB33, 3, false, overlay: true, smoothPlayback: true));
        var read = Protocol.ReadPrefs(Convert.FromHexString("4F440E0133ABC81C0305"));
        Assert.Equal((true, (bool?)false, (bool?)false), (read.ThemeChanged, read.Overlay, read.SmoothPlayback));
        // Older phones send neither, so the PC leaves its own overlay alone.
        var old = Protocol.ReadPrefs(Convert.FromHexString("4F440E0133ABC81C0301"));
        Assert.Null(old.Overlay);
        Assert.Null(old.SmoothPlayback);
    }

    [Fact]
    public void Prefs_are_answered_only_for_the_connected_phone()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        Protocol.Prefs? seen = null;
        s.PrefsHandler = p => { seen = p; return p.ThemeChanged ? p.Theme : (byte)4; };
        uint token = Connect(s);

        Assert.Equal(Protocol.BuildPrefsReply(1), s.HandleDatagram(Protocol.BuildPrefs(token, 1, true), Phone, 1));
        Assert.Equal(Protocol.BuildPrefsReply(4), s.HandleDatagram(Protocol.BuildPrefs(token, 1, false), Phone, 1));
        seen = null;
        Assert.Null(s.HandleDatagram(Protocol.BuildPrefs(token + 1, 1, true), Phone, 1));
        Assert.Null(s.HandleDatagram(Protocol.BuildPrefs(token, 1, true), new IPEndPoint(IPAddress.Parse("192.168.1.99"), 40000), 1));
        Assert.Null(seen);
    }

    [Fact]
    public void Input_mode_from_the_session_phone_is_applied_and_acknowledged()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        bool? seen = null;
        s.InputModeHandler = together => seen = together;
        uint token = Connect(s);

        Assert.Equal(Convert.FromHexString("4F44120144332211" + "01"), Protocol.BuildInputMode(0x11223344, true));
        Assert.Equal(Protocol.BuildInputModeAck(true), s.HandleDatagram(Protocol.BuildInputMode(token, true), Phone, 1));
        Assert.True(seen);
        Assert.Equal(Protocol.BuildInputModeAck(false), s.HandleDatagram(Protocol.BuildInputMode(token, false), Phone, 1));
        Assert.False(seen);
        seen = null;
        Assert.Null(s.HandleDatagram(Protocol.BuildInputMode(token + 1, true), Phone, 1));
        Assert.Null(s.HandleDatagram(Protocol.BuildInputMode(token, true), new IPEndPoint(IPAddress.Parse("192.168.1.99"), 40000), 1));
        Assert.Null(seen);
    }

    [Fact]
    public void Prefs_without_a_handler_get_no_reply()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        uint token = Connect(s);
        Assert.Null(s.HandleDatagram(Protocol.BuildPrefs(token, 1, true), Phone, 1));
    }

    [Fact]
    public void Keyboard_modifiers_reach_the_pad_and_unknown_bits_are_dropped()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, Params);
        uint token = Connect(s);

        s.HandleDatagram(Keyboard(token, 1, "c", Protocol.KeyNone, (byte)(Protocol.ModCtrl | 0xF0)), Phone, 1);

        Assert.Equal(("c", Protocol.KeyNone), pad.Typed[0]);
        Assert.Equal(Protocol.ModCtrl, pad.LastModifiers);
    }
    [Fact]
    public void Resent_keyboard_message_is_typed_once_and_acknowledged_each_time()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, Params);
        uint token = Connect(s);

        var first = s.HandleDatagram(Keyboard(token, 1, "abc"), Phone, 1);
        var again = s.HandleDatagram(Keyboard(token, 1, "abc"), Phone, 2);

        Assert.Equal(Protocol.BuildKeyboardAck(1, true), first);
        Assert.Equal(first, again);
        Assert.Single(pad.Typed);
        Assert.Equal(("abc", Protocol.KeyNone), pad.Typed[0]);
    }

    [Fact]
    public void Keyboard_from_a_stranger_or_with_a_wrong_token_is_ignored()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, Params);
        uint token = Connect(s);

        Assert.Null(s.HandleDatagram(Keyboard(token + 1, 1, "x"), Phone, 1));
        Assert.Null(s.HandleDatagram(Keyboard(token, 1, "x"), new IPEndPoint(IPAddress.Parse("192.168.1.99"), 40000), 1));
        Assert.Empty(pad.Typed);
    }

    [Fact]
    public void Keyboard_is_refused_when_the_pc_has_it_turned_off()
    {
        var pad = new RecordingPad { KeyboardAllowed = false };
        var s = new SessionManager(pad, Pin, Params);
        uint token = Connect(s);

        Assert.Equal(Protocol.BuildKeyboardAck(1, false), s.HandleDatagram(Keyboard(token, 1, "x"), Phone, 1));
        Assert.Empty(pad.Typed);
    }

    [Fact]
    public void Wrong_pin_is_rejected_and_starts_no_session()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        var w = s.HandleDatagram(Hello(1), Phone, 0)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.BadPin, w[4]);
        Assert.Null(s.Current);
    }

    [Fact]
    public void Repeated_wrong_pins_lock_out_even_the_right_pin()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        for (int i = 0; i < SessionManager.MaxPinFailures; i++) s.HandleDatagram(Hello(1), Phone, 0);

        Assert.Equal((byte)Protocol.WelcomeStatus.Locked, s.HandleDatagram(Hello(Pin), Phone, 100)![4]);
        Assert.Equal((byte)Protocol.WelcomeStatus.Ok, s.HandleDatagram(Hello(Pin), Phone, SessionManager.LockoutMs + 1)![4]);
    }

    [Fact]
    public void Input_with_wrong_token_or_source_is_ignored()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, Params);
        uint token = Connect(s);

        s.HandleDatagram(Input(token + 1, 1), Phone, 1);
        s.HandleDatagram(Input(token, 1), new IPEndPoint(IPAddress.Parse("192.168.1.99"), 40000), 1);
        Assert.Empty(pad.Packets);

        s.HandleDatagram(Input(token, 1), Phone, 1);
        Assert.Single(pad.Packets);
    }

    [Fact]
    public void Out_of_order_packets_are_dropped()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, Params);
        uint token = Connect(s);

        s.HandleDatagram(Input(token, 5, 1), Phone, 1);
        s.HandleDatagram(Input(token, 4, 2), Phone, 2);
        s.HandleDatagram(Input(token, 5, 2), Phone, 2);
        s.HandleDatagram(Input(token, 6, 4), Phone, 3);

        Assert.Equal(new ushort[] { 1, 4 }, pad.Packets.Select(p => p.Buttons));
    }

    [Fact]
    public void Silence_releases_inputs_once_then_ends_the_session()
    {
        var pad = new RecordingPad();
        var s = new SessionManager(pad, Pin, Params);
        SessionInfo? ended = null;
        s.SessionEnded += x => ended = x;
        uint token = Connect(s);
        s.HandleDatagram(Input(token, 1), Phone, 10);

        s.Tick(10 + SessionManager.InputTimeoutMs - 1);
        Assert.Equal(0, pad.Neutralized);

        s.Tick(10 + SessionManager.InputTimeoutMs);
        s.Tick(10 + SessionManager.InputTimeoutMs + 50);
        Assert.Equal(1, pad.Neutralized);
        Assert.Null(ended);

        s.Tick(10 + SessionManager.SessionTimeoutMs);
        Assert.NotNull(ended);
        Assert.Null(s.Current);
    }

    [Fact]
    public void Second_phone_is_busy_and_retried_hello_keeps_the_token()
    {
        var s = new SessionManager(new RecordingPad(), Pin, Params);
        int started = 0;
        s.SessionStarted += _ => started++;
        uint token = Connect(s);

        var again = s.HandleDatagram(Hello(Pin), Phone, 5)!;
        Assert.Equal(token, BinaryPrimitives.ReadUInt32LittleEndian(again.AsSpan(8)));
        Assert.Equal(1, started);

        var other = s.HandleDatagram(Hello(Pin), new IPEndPoint(IPAddress.Parse("192.168.1.77"), 1), 6)!;
        Assert.Equal((byte)Protocol.WelcomeStatus.Busy, other[4]);
    }
}

public class StreamNegotiatorTests
{
    private static readonly StreamDefaults D = new(VideoCodec.H264, 1080, 60, 30, 2560, 1440, HevcAvailable: true, 48000, MouseEnabled: false);

    private static Protocol.Hello Req(ushort maxHeight = 0, byte fps = 0, ushort bitrate = 0, byte codec = 0) => new(1, 2, 3, maxHeight, fps, bitrate, codec);

    [Fact]
    public void Zero_means_host_defaults()
    {
        var p = StreamNegotiator.Negotiate(Req(), D);
        Assert.Equal((1920, 1080, 60, 30, VideoCodec.H264), (p.Width, p.Height, p.Fps, p.BitrateMbps, p.Codec));
    }

    [Fact]
    public void Phone_settings_are_applied()
    {
        var p = StreamNegotiator.Negotiate(Req(720, 120, 15, Protocol.CodecHevc), D);
        Assert.Equal((1280, 720, 120, 15, VideoCodec.Hevc), (p.Width, p.Height, p.Fps, p.BitrateMbps, p.Codec));
    }

    [Fact]
    public void Frame_rate_is_limited_by_the_monitor_but_remembers_the_request()
    {
        var p = StreamNegotiator.Negotiate(Req(fps: 120), D with { DisplayHz = 60 });
        Assert.Equal((60, 120), (p.Fps, p.RequestedFps));
        Assert.Equal(120, StreamNegotiator.Negotiate(Req(fps: 120), D with { DisplayHz = 180 }).Fps);
    }

    [Fact]
    public void Address_list_prefers_home_network_and_drops_unusable()
    {
        var ranked = HostEngine.RankAddresses(new[] { "100.98.169.120", "169.254.1.1", "192.168.0.200" }.Select(IPAddress.Parse)).ToArray();
        Assert.Equal(new[] { new PcAddress("192.168.0.200", false), new PcAddress("100.98.169.120", true) }, ranked);
    }

    [Fact]
    public void Never_upscales_past_the_desktop()
    {
        var p = StreamNegotiator.Negotiate(Req(2160), D);
        Assert.Equal((2560, 1440), (p.Width, p.Height));
    }

    [Fact]
    public void Out_of_range_requests_are_clamped()
    {
        var p = StreamNegotiator.Negotiate(Req(100, 255, 5000), D);
        Assert.Equal((640, 360, 240, 1000), (p.Width, p.Height, p.Fps, p.BitrateMbps));
    }

    [Fact]
    public void Frame_rates_up_to_240_and_bitrates_up_to_a_gigabit_pass_through()
    {
        var p = StreamNegotiator.Negotiate(Req(1080, 240, 1000), D);
        Assert.Equal((240, 1000), (p.Fps, p.BitrateMbps));
    }

    [Theory]
    [InlineData(2400, 1080, 1920, 1080)] // a phone-shaped box: the 16:9 picture fits by height
    [InlineData(1280, 1024, 1280, 720)]  // a squarer box: fits by width
    [InlineData(5000, 3000, 2560, 1440)] // never enlarged past the desktop
    public void A_custom_resolution_keeps_the_pictures_shape_inside_it(int w, int h, int expectedW, int expectedH)
    {
        var p = StreamNegotiator.Negotiate(Req(720) with { CustomWidth = (ushort)w, CustomHeight = (ushort)h }, D);
        Assert.Equal((expectedW, expectedH), (p.Width, p.Height));
    }

    [Fact]
    public void The_custom_resolution_rides_after_the_hello_and_before_the_password()
    {
        var d = new byte[Protocol.HelloSize + Protocol.HelloExtraSize];
        Protocol.WriteHeader(d, Protocol.TypeHello);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(Protocol.HelloSize), 2400);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(Protocol.HelloSize + 2), 1080);
        var hello = Protocol.ReadHello(d);
        Assert.Equal((2400, 1080), ((int)hello.CustomWidth, (int)hello.CustomHeight));
        Assert.Equal(0, Protocol.ReadHello(d.AsSpan(0, Protocol.HelloSize)).CustomWidth);
    }

    [Theory]
    [InlineData(Protocol.CodecHevc10, true, true, VideoCodec.Hevc, true)]
    [InlineData(Protocol.CodecAv1_10, true, true, VideoCodec.Av1, true)]
    [InlineData(Protocol.CodecHevc10, false, false, VideoCodec.H264, false)] // H.264 fallback is 8-bit
    [InlineData(Protocol.CodecHevc, true, true, VideoCodec.Hevc, false)]
    public void Ten_bit_codecs_ask_for_hevc_or_av1_in_ten_bits(byte codec, bool hevc, bool av1, VideoCodec expected, bool tenBit)
    {
        var p = StreamNegotiator.Negotiate(Req(codec: codec), D with { HevcAvailable = hevc, Av1Available = av1 });
        Assert.Equal((expected, tenBit), (p.Codec, p.TenBit));
    }

    [Fact]
    public void Ten_bit_capture_hands_the_encoder_p010_and_names_main10()
    {
        var args = ScreenEncoder.BuildArguments(new CaptureSettings("ffmpeg", GpuEncoder.Amf, VideoCodec.Hevc, 0, 1920, 1080, 60, 30, TenBit: true), 5000);
        Assert.Contains(args, a => a.Contains("format=p010le"));
        Assert.Contains("main10", args);
        var av1 = ScreenEncoder.BuildArguments(new CaptureSettings("ffmpeg", GpuEncoder.Amf, VideoCodec.Av1, 0, 1920, 1080, 60, 30, TenBit: true), 5000);
        Assert.Contains("-bitdepth", av1);
    }

    [Fact]
    public void Hevc_falls_back_when_the_gpu_cannot_encode_it()
    {
        var p = StreamNegotiator.Negotiate(Req(codec: Protocol.CodecHevc), D with { HevcAvailable = false });
        Assert.Equal(VideoCodec.H264, p.Codec);
    }

    [Theory]
    [InlineData(true, true, VideoCodec.Av1)]
    [InlineData(false, true, VideoCodec.Hevc)]
    [InlineData(false, false, VideoCodec.H264)]
    public void Av1_falls_back_to_the_best_codec_the_gpu_has(bool av1, bool hevc, VideoCodec expected)
    {
        var p = StreamNegotiator.Negotiate(Req(codec: Protocol.CodecAv1), D with { Av1Available = av1, HevcAvailable = hevc });
        Assert.Equal(expected, p.Codec);
        Assert.Equal(VideoCodec.Av1, p.RequestedCodec);
    }

    [Theory]
    [InlineData(0, LatencyProfile.Balanced)]
    [InlineData(1, LatencyProfile.UltraLow)]
    [InlineData(2, LatencyProfile.HighQuality)]
    [InlineData(9, LatencyProfile.Balanced)]
    public void Streaming_mode_comes_from_the_phone(byte wire, LatencyProfile expected) =>
        Assert.Equal(expected, StreamNegotiator.Negotiate(Req() with { Profile = wire }, D).Profile);
}

public class MouseEdgeTests
{
    [Theory]
    [InlineData(0, 1, MouseEdges.LeftDown)]
    [InlineData(1, 1, 0u)]
    [InlineData(1, 0, MouseEdges.LeftUp)]
    [InlineData(0, 2, MouseEdges.RightDown)]
    [InlineData(2, 0, MouseEdges.RightUp)]
    [InlineData(1, 2, MouseEdges.LeftUp | MouseEdges.RightDown)]
    public void Only_changes_produce_events(byte previous, byte current, uint expected) =>
        Assert.Equal(expected, MouseEdges.Flags(previous, current));
}

public class PacketizerTests
{
    private static List<byte[]> Shards(byte[] frame, int payload)
    {
        var list = new List<byte[]>();
        new VideoPacketizer(payload).Packetize(frame, 7, true, d => list.Add(d.ToArray()));
        return list;
    }

    private static int Index(byte[] s) => BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(12));

    [Fact]
    public void Golden_shards_match_the_client_tests()
    {
        var frame = Enumerable.Range(1, 10).Select(i => (byte)i).ToArray();
        var hex = Shards(frame, 4).Select(Convert.ToHexString).ToArray();
        Assert.Equal(new[]
        {
            "4F441001070000000A00000000000300010001020304",
            "4F441001070000000A00000001000300010005060708",
            "4F441001070000000A000000020003000100090A",
            "4F441001070000000A0000000300030003000D0E040C",
        }, hex);
    }

    [Fact]
    public void Shard_count_matches_prediction()
    {
        var frame = new byte[1000];
        Assert.Equal(VideoPacketizer.ShardCount(frame.Length, 100), Shards(frame, 100).Count);
    }

    [Fact]
    public void Any_single_loss_in_a_group_is_recoverable_by_xor()
    {
        var frame = new byte[730];
        new Random(1).NextBytes(frame);
        const int payload = 100;

        var shards = Shards(frame, payload);
        int dataShards = 8;
        var group = shards.Where(s => Index(s) < dataShards).ToList();
        var parity = shards.Single(s => Index(s) == dataShards);

        for (int lost = 0; lost < dataShards; lost++)
        {
            var rebuilt = new byte[payload];
            parity.AsSpan(VideoPacketizer.HeaderSize).CopyTo(rebuilt);
            foreach (var s in group.Where(x => Index(x) != lost))
            {
                var body = s.AsSpan(VideoPacketizer.HeaderSize);
                for (int i = 0; i < body.Length; i++) rebuilt[i] ^= body[i];
            }
            int len = Math.Min(payload, frame.Length - lost * payload);
            Assert.True(rebuilt.AsSpan(0, len).SequenceEqual(frame.AsSpan(lost * payload, len)), $"shard {lost}");
        }
    }
}

public class RtpDepacketizerTests
{
    private static byte[] Rtp(ushort seq, bool marker, params byte[] payload)
    {
        var d = new byte[12 + payload.Length];
        d[0] = 0x80;
        d[1] = (byte)(96 | (marker ? 0x80 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(2), seq);
        payload.CopyTo(d, 12);
        return d;
    }

    [Fact]
    public void Single_nal_and_fu_a_rebuild_annexb()
    {
        var r = new RtpDepacketizer(VideoCodec.H264);
        Assert.False(r.Push(Rtp(1, false, 0x67, 1, 2), out _, out _));                 // SPS
        Assert.False(r.Push(Rtp(2, false, 0x7C, 0x85, 0xAA), out _, out _));           // FU-A start, IDR, NRI=3
        Assert.True(r.Push(Rtp(3, true, 0x7C, 0x45, 0xBB), out var f, out bool key));  // FU-A end, marker

        Assert.True(key);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x67, 1, 2, 0, 0, 0, 1, 0x65, 0xAA, 0xBB }, f.ToArray());
    }

    [Fact]
    public void Stap_a_is_expanded()
    {
        var r = new RtpDepacketizer(VideoCodec.H264);
        Assert.True(r.Push(Rtp(1, true, 0x78, 0, 2, 0x67, 9, 0, 2, 0x68, 8), out var f, out _));
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x67, 9, 0, 0, 0, 1, 0x68, 8 }, f.ToArray());
    }

    [Fact]
    public void Hevc_fragment_restores_the_two_byte_header()
    {
        var r = new RtpDepacketizer(VideoCodec.Hevc);
        // FU indicator type 49, layer/tid byte 0x01, FU header start + type 19 (IDR).
        Assert.False(r.Push(Rtp(1, false, 49 << 1, 0x01, 0x80 | 19, 0xAA), out _, out _));
        Assert.True(r.Push(Rtp(2, true, 49 << 1, 0x01, 0x40 | 19, 0xBB), out var f, out bool key));
        Assert.True(key);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 19 << 1, 0x01, 0xAA, 0xBB }, f.ToArray());
    }

    [Fact]
    public void Sequence_gap_drops_the_frame_and_later_frames_recover()
    {
        var r = new RtpDepacketizer(VideoCodec.H264);
        Assert.False(r.Push(Rtp(1, false, 0x41, 1), out _, out _));
        Assert.False(r.Push(Rtp(3, true, 0x41, 2), out _, out _));
        Assert.Equal(1, r.DroppedFrames);
        Assert.True(r.Push(Rtp(4, true, 0x41, 3), out _, out _));
    }

    [Fact]
    public void Rtcp_is_ignored()
    {
        var r = new RtpDepacketizer(VideoCodec.H264);
        var sr = new byte[28]; sr[0] = 0x80; sr[1] = 200;
        Assert.False(r.Push(sr, out _, out _));
    }

    // AV1: aggregation header bits are Z(0x80) Y(0x40) W(0x30) N(0x08). OBU type 1 = sequence header, 6 = frame.

    [Fact]
    public void Av1_obu_gets_a_size_field_and_a_temporal_delimiter()
    {
        var r = new RtpDepacketizer(VideoCodec.Av1);
        Assert.True(r.Push(Rtp(1, true, 0x18, 0x08, 0x01, 0x02), out var f, out bool key)); // W=1, N, sequence header
        Assert.True(key);
        Assert.Equal(new byte[] { 0x12, 0x00, 0x0A, 0x02, 0x01, 0x02 }, f.ToArray());
    }

    [Fact]
    public void Av1_obu_split_across_packets_is_joined()
    {
        var r = new RtpDepacketizer(VideoCodec.Av1);
        Assert.False(r.Push(Rtp(1, false, 0x50, 0x30, 0xAA), out _, out _)); // Y, W=1: frame OBU starts
        Assert.True(r.Push(Rtp(2, true, 0x90, 0xBB), out var f, out bool key)); // Z, W=1: and ends
        Assert.False(key);
        Assert.Equal(new byte[] { 0x12, 0x00, 0x32, 0x02, 0xAA, 0xBB }, f.ToArray());
    }

    [Fact]
    public void Av1_length_prefixed_elements_are_all_kept()
    {
        var r = new RtpDepacketizer(VideoCodec.Av1);
        // W=0: every element has a length. A sequence header (2 bytes) then a frame (2 bytes).
        Assert.True(r.Push(Rtp(1, true, 0x00, 0x02, 0x08, 0x05, 0x02, 0x30, 0x06), out var f, out bool key));
        Assert.True(key);
        Assert.Equal(new byte[] { 0x12, 0x00, 0x0A, 0x01, 0x05, 0x32, 0x01, 0x06 }, f.ToArray());
    }

    [Fact]
    public void Av1_missing_first_fragment_drops_the_frame()
    {
        var r = new RtpDepacketizer(VideoCodec.Av1);
        Assert.False(r.Push(Rtp(1, true, 0x90, 0xBB), out _, out _)); // continuation with nothing before it
        Assert.True(r.Push(Rtp(2, true, 0x10, 0x30, 0x01), out _, out _)); // next frame is fine
    }

    [Theory]
    [InlineData(0)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(300_000)]
    public void Leb128_round_trips(int value)
    {
        Span<byte> d = stackalloc byte[8];
        int n = RtpDepacketizer.WriteLeb128(d, value);
        Assert.True(RtpDepacketizer.TryReadLeb128(d[..n], out int back, out int used));
        Assert.Equal((value, n), (back, used));
    }

    /// <summary>
    /// End to end with FFmpeg's software AV1 encoder: its real RTP output, split into small packets,
    /// must rebuild into a stream FFmpeg decodes without errors. Skipped when FFmpeg isn't in .tools.
    /// </summary>
    [Fact]
    public void Real_av1_rtp_from_ffmpeg_rebuilds_into_a_decodable_stream()
    {
        string? ffmpeg = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && ffmpeg == null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, ".tools", "ffmpeg", "bin", "ffmpeg.exe");
            if (File.Exists(candidate)) ffmpeg = candidate;
        }
        if (ffmpeg == null) return;

        using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
            System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp) { ReceiveBufferSize = 8 << 20, ReceiveTimeout = 4000 };
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)socket.LocalEndPoint!).Port;

        var encode = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=30", "-frames:v", "30",
                     "-c:v", "libsvtav1", "-preset", "12", "-g", "15", "-strict", "experimental", "-payload_type", "96",
                     "-f", "rtp", $"udp://127.0.0.1:{port}?pkt_size=500" })
            encode.ArgumentList.Add(a);

        var frames = new List<byte[]>();
        var depacketizer = new RtpDepacketizer(VideoCodec.Av1);
        using (var process = System.Diagnostics.Process.Start(encode)!)
        {
            var buffer = new byte[4096];
            try
            {
                while (true)
                {
                    int n = socket.Receive(buffer);
                    if (depacketizer.Push(buffer.AsSpan(0, n), out var frame, out _)) frames.Add(frame.ToArray());
                    if (process.HasExited) socket.ReceiveTimeout = 500;
                }
            }
            catch (System.Net.Sockets.SocketException) { /* stream finished */ }
            process.WaitForExit(10_000);
        }

        Assert.True(frames.Count >= 28, $"only {frames.Count} frames rebuilt");
        Assert.Equal(0, depacketizer.DroppedFrames);

        string obuFile = Path.Combine(Path.GetTempPath(), $"omnideck-av1-{Guid.NewGuid():N}.obu");
        try
        {
            File.WriteAllBytes(obuFile, frames.SelectMany(f => f).ToArray());
            var decode = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-f", "obu", "-i", obuFile, "-f", "framemd5", "-" })
                decode.ArgumentList.Add(a);
            using var process = System.Diagnostics.Process.Start(decode)!;
            string stdout = "";
            var stdoutReader = new Thread(() => stdout = process.StandardOutput.ReadToEnd());
            stdoutReader.Start();
            string errors = process.StandardError.ReadToEnd();
            process.WaitForExit(20_000);
            stdoutReader.Join();
            int decoded = stdout.Split('\n').Count(l => l.Length > 0 && l[0] != '#');

            Assert.Equal("", errors.Trim());
            Assert.Equal(frames.Count, decoded);
        }
        finally
        {
            File.Delete(obuFile);
        }
    }
}

public class EncoderArgsTests
{
    [Theory]
    [InlineData(GpuEncoder.Nvenc, VideoCodec.H264, "h264_nvenc")]
    [InlineData(GpuEncoder.Nvenc, VideoCodec.Hevc, "hevc_nvenc")]
    [InlineData(GpuEncoder.Amf, VideoCodec.H264, "h264_amf")]
    [InlineData(GpuEncoder.Amf, VideoCodec.Hevc, "hevc_amf")]
    [InlineData(GpuEncoder.Nvenc, VideoCodec.Av1, "av1_nvenc")]
    [InlineData(GpuEncoder.Amf, VideoCodec.Av1, "av1_amf")]
    public void Vendor_encoder_is_selected_without_b_frames(GpuEncoder e, VideoCodec c, string expected)
    {
        var args = EncoderSelector.EncoderArgs(e, c, 60, 30);
        Assert.Equal(expected, args[Array.IndexOf(args, "-c:v") + 1]);
        Assert.Equal("0", args[Array.IndexOf(args, "-bf") + 1]);
        Assert.Equal("cbr", args[Array.IndexOf(args, "-rc") + 1]);
    }

    [Theory]
    [InlineData(LatencyProfile.UltraLow, "500k", "60")]
    [InlineData(LatencyProfile.Balanced, "1000k", "60")]
    [InlineData(LatencyProfile.HighQuality, "2000k", "120")]
    public void Streaming_mode_sets_buffer_and_keyframe_spacing(LatencyProfile profile, string bufsize, string gop)
    {
        var args = EncoderSelector.EncoderArgs(GpuEncoder.Nvenc, VideoCodec.H264, 60, 30, profile);
        Assert.Equal(bufsize, args[Array.IndexOf(args, "-bufsize") + 1]);
        Assert.Equal(gop, args[Array.IndexOf(args, "-g") + 1]);
    }

    [Fact]
    public void Av1_stream_allows_ffmpegs_experimental_rtp_packetizer()
    {
        var args = ScreenEncoder.BuildArguments(new CaptureSettings("ffmpeg", GpuEncoder.Nvenc, VideoCodec.Av1, 0, 1920, 1080, 60, 30), 5000);
        Assert.Equal("experimental", args[Array.IndexOf(args, "-strict") + 1]);
        var h264 = ScreenEncoder.BuildArguments(new CaptureSettings("ffmpeg", GpuEncoder.Nvenc, VideoCodec.H264, 0, 1920, 1080, 60, 30), 5000);
        Assert.DoesNotContain("-strict", h264);
    }

    [Theory]
    [InlineData(2560, 1440, 1080, 1920, 1080)]
    [InlineData(3840, 2160, 1080, 1920, 1080)]
    [InlineData(1920, 1080, 1080, 1920, 1080)]
    [InlineData(3440, 1440, 1080, 2580, 1080)]
    [InlineData(1366, 767, 1080, 1366, 766)]
    public void Output_size_is_even_and_capped(int w, int h, int max, int ew, int eh) =>
        Assert.Equal((ew, eh), EncoderSelector.FitToMaxHeight(w, h, max));
}

public class StereoResamplerTests
{
    private static byte[] Tone(int frames, Func<int, short> sample)
    {
        var d = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(d.AsSpan(i * 4), sample(i));
            BinaryPrimitives.WriteInt16LittleEndian(d.AsSpan(i * 4 + 2), sample(i));
        }
        return d;
    }

    [Fact]
    public void Output_length_follows_the_rate_change_across_many_buffers()
    {
        var r = new StereoResampler(44100, 48000);
        var output = new byte[StereoResampler.MaxOutputBytes(441 * 4, 44100, 48000)];
        int totalFrames = 0;
        for (int i = 0; i < 100; i++) totalFrames += r.Process(Tone(441, _ => 1000), output) / 4; // 1 s of 44.1 kHz
        Assert.InRange(totalFrames, 47_990, 48_010);
    }

    [Fact]
    public void Joins_between_buffers_have_no_jump()
    {
        // A slow ramp split across buffers must stay a smooth ramp: no step larger than the slope.
        var r = new StereoResampler(44100, 48000);
        var all = new List<short>();
        var output = new byte[4096];
        for (int b = 0; b < 10; b++)
        {
            int start = b * 100;
            int n = r.Process(Tone(100, i => (short)((start + i) * 10)), output);
            for (int i = 0; i < n; i += 4) all.Add(BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(i)));
        }
        for (int i = 1; i < all.Count; i++) Assert.InRange(all[i] - all[i - 1], 0, 11);
    }
}

public class AudioConverterTests
{
    [Fact]
    public void Float_stereo_converts_and_clips()
    {
        var src = new byte[8];
        BitConverter.TryWriteBytes(src.AsSpan(0), 0.5f);
        BitConverter.TryWriteBytes(src.AsSpan(4), -2f);
        var dst = new byte[4];

        Assert.Equal(4, AudioConverter.ToStereo16(src, 2, 32, true, dst));
        Assert.Equal(16384, BitConverter.ToInt16(dst, 0));
        Assert.Equal(-32767, BitConverter.ToInt16(dst, 2));
    }

    [Fact]
    public void Surround_center_reaches_both_ears()
    {
        var src = new byte[24];
        BitConverter.TryWriteBytes(src.AsSpan(8), 1f); // center channel only
        var dst = new byte[4];

        AudioConverter.ToStereo16(src, 6, 32, true, dst);
        Assert.Equal(BitConverter.ToInt16(dst, 0), BitConverter.ToInt16(dst, 2));
        Assert.True(BitConverter.ToInt16(dst, 0) > 10000);
    }
}

public class SecretVaultTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [Fact]
    public void Protected_secrets_read_back_and_are_not_stored_plain()
    {
        string stored = RemoteGameStreamer.Host.Settings.SecretVault.Protect(Key);
        Assert.StartsWith("dpapi1:", stored);
        Assert.DoesNotContain(Convert.ToBase64String(Key), stored);
        Assert.Equal(Key, RemoteGameStreamer.Host.Settings.SecretVault.Unprotect(stored));
        Assert.False(RemoteGameStreamer.Host.Settings.SecretVault.NeedsUpgrade(stored));
    }

    [Fact]
    public void Older_plain_values_still_work_and_upgrade_without_loss()
    {
        string old = Convert.ToBase64String(Key);
        Assert.Equal(Key, RemoteGameStreamer.Host.Settings.SecretVault.Unprotect(old));
        Assert.True(RemoteGameStreamer.Host.Settings.SecretVault.NeedsUpgrade(old));
        string upgraded = RemoteGameStreamer.Host.Settings.SecretVault.Upgrade(old)!;
        Assert.Equal(Key, RemoteGameStreamer.Host.Settings.SecretVault.Unprotect(upgraded));
        Assert.Null(RemoteGameStreamer.Host.Settings.SecretVault.Upgrade(upgraded)); // already protected: nothing to do
    }

    [Fact]
    public void Damaged_or_missing_values_read_as_no_secret()
    {
        Assert.Null(RemoteGameStreamer.Host.Settings.SecretVault.Unprotect(null));
        Assert.Null(RemoteGameStreamer.Host.Settings.SecretVault.Unprotect("dpapi1:AAAA"));
        Assert.Null(RemoteGameStreamer.Host.Settings.SecretVault.Unprotect("not base64 !"));
        Assert.Null(RemoteGameStreamer.Host.Settings.SecretVault.Upgrade("not base64 !")); // unreadable: left alone, never replaced
    }
}
