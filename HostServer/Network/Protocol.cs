using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteGameStreamer.Host.Network;

/// <summary>
/// Wire format shared with the client (Protocol.kt). All integers little-endian.
/// Every datagram starts with: 'O' 'D' type version.
/// </summary>
public static class Protocol
{
    public const byte Magic0 = (byte)'O';
    public const byte Magic1 = (byte)'D';
    public const byte Version = 1;

    public const byte TypeHello = 0x01;
    public const byte TypeWelcome = 0x02;
    public const byte TypeInput = 0x03;
    public const byte TypeBye = 0x04;
    public const byte TypeKeyboard = 0x05;
    public const byte TypeKeyboardAck = 0x06;
    public const byte TypeKeyRequest = 0x07;
    public const byte TypeKeyReply = 0x08;
    public const byte TypeSecureHello = 0x09;
    public const byte TypeLookup = 0x0A;
    public const byte TypeLookupReply = 0x0B;
    public const byte TypePing = 0x0C;
    public const byte TypePong = 0x0D;
    public const byte TypePrefs = 0x0E;      // phone -> PC: shared preferences, sent once after connecting
    public const byte TypePrefsReply = 0x0F; // PC -> phone: the preferences both should now use
    public const byte TypeVideo = 0x10;
    public const byte TypeAudio = 0x11;
    public const byte TypeSealed = 0x20;
    /// <summary>Sealed video and audio in single-socket mode, so the phone can tell them apart on one socket. Part of the authenticated header.</summary>
    public const byte TypeSealedVideo = 0x21;
    public const byte TypeSealedAudio = 0x22;
    public const byte TypeInputMode = 0x12;    // phone -> PC: controller and mouse together, or one at a time
    public const byte TypeInputModeAck = 0x13; // PC -> phone: the mode now in use

    public const int HeaderSize = 4;
    public const int HelloSize = 20;   // hdr | pin u32 | videoPort u16 | audioPort u16 (0 = no sound) | maxHeight u16 | fps u8 | bitrateMbps low u8 | codec u8 | profile u8 | bitrateMbps high u8 | features u8
    public const int WelcomeSize = 20; // hdr | status u8 | codec u8 | fps u8 | flags u8 (bit 0 mouse, bits 1-2 playback hint, bit 3 extended keys) | token u32 | w u16 | h u16 | sampleRate u32

    /// <summary>Hello features bit: the phone understands the playback hint in the Welcome flags.</summary>
    public const byte FeaturePlaybackHint = 0x01;

    /// <summary>Hello features bit: the phone can send the extended keys and modifier flags below.</summary>
    public const byte FeatureExtendedKeys = 0x02;

    /// <summary>Hello features bit: the phone states which button confirms (bit <see cref="FeatureConfirmWithB"/>). Older phones leave both clear.</summary>
    public const byte FeatureConfirmChoice = 0x04;

    /// <summary>Hello features bit, with <see cref="FeatureConfirmChoice"/>: B confirms and A goes back.</summary>
    public const byte FeatureConfirmWithB = 0x08;

    /// <summary>
    /// Hello features bit: send video and audio back on the socket this hello came from (the PC's port 9050),
    /// instead of to the phone's separate video and audio ports. Needed through routers; older phones leave it clear.
    /// </summary>
    public const byte FeatureSingleSocket = 0x10;

    /// <summary>Welcome flags bit: this PC types extended keys and modifier combos (only set for phones that asked).</summary>
    public const byte WelcomeExtendedKeys = 0x08;

    /// <summary>Welcome flags bit: this PC states its confirm button (bit <see cref="WelcomeConfirmWithB"/>), so the phone's setting follows it.</summary>
    public const byte WelcomeConfirmChoice = 0x10;
    public const byte WelcomeConfirmWithB = 0x20;

    /// <summary>Welcome flags bit: this PC took single-socket mode, so video and audio come from port 9050 as TypeSealedVideo / TypeSealedAudio.</summary>
    public const byte WelcomeSingleSocket = 0x40;

    /// <summary>Welcome playback hint: 0 leave the phone's setting, 1 smooth, 2 lowest latency.</summary>
    public const byte PlaybackHintNone = 0;
    public const byte PlaybackHintSmooth = 1;
    public const byte PlaybackHintLowestLatency = 2;
    public const int InputSize = 12 + ControllerStatePacket.Size; // hdr | token u32 | seq u32 | body
    public const int ByeSize = 8;      // hdr | token u32
    public const int KeyboardHeaderSize = 14; // hdr | token u32 | id u32 | key u8 | modifiers u8 (0 from older phones) | UTF-16LE text
    public const int MaxKeyboardChars = 256;
    public const int KeyboardAckSize = 9;     // hdr | id u32 | accepted u8
    public const int KeyReplySize = 69;       // hdr | host public key
    public const int KeyRequestSize = 69;     // hdr | padding, as large as the reply so this can't amplify spoofed traffic
    public const int SecureHelloSize = 105;   // hdr | client public key | encrypted Hello | tag
    public const int SecureHelloPasswordSize = SecureHelloSize + PcAccess.ProofSize; // hdr | client public key | encrypted (Hello | password key) | tag

    /// <summary>
    /// Optional, right after the Hello inside the encryption: customWidth u16 | customHeight u16 | reserved u32.
    /// Sent only by phones asking for a resolution of their own, so older PCs never see it.
    /// </summary>
    public const int HelloExtraSize = 8;
    public const int SecureHelloExtraSize = SecureHelloSize + HelloExtraSize;
    public const int SecureHelloExtraPasswordSize = SecureHelloPasswordSize + HelloExtraSize;
    public const int LookupSize = 40;         // hdr | id u32 (0 = any PC) | zero padding, as large as the reply
    public const int LookupReplySize = 40;    // hdr | id u32 | flags u8 | name length u8 | name UTF-8 (up to 30 bytes) | padding
    public const int MaxLookupName = 30;
    /// <summary>Lookup reply flags bit: this PC has an access password, so the phone may connect without the PIN.</summary>
    public const byte LookupHasPassword = 0x01;
    /// <summary>The PIN a phone sends when it signs in with the password instead (no real PIN is this large).</summary>
    public const uint PasswordPin = uint.MaxValue;
    public const int SealedHeaderSize = 12;   // hdr | counter u64
    public const int PingSize = 12;           // hdr | token u32 | id u32
    public const int PongSize = 8;            // hdr | id u32
    public const int PrefsSize = 10;          // hdr | token u32 | theme u8 | flags u8
    public const int PrefsReplySize = 6;      // hdr | theme u8 | reserved u8
    public const int InputModeSize = 9;       // hdr | token u32 | mode u8
    public const int InputModeAckSize = 5;    // hdr | mode u8
    /// <summary>Input mode: mouse or keyboard unplugs the virtual controller (the default), or both stay connected.</summary>
    public const byte InputModeOneAtATime = 0, InputModeTogether = 1;
    /// <summary>Prefs flag: the phone's theme was changed on the phone since the last sync, so the PC adopts it.</summary>
    public const byte PrefsThemeChanged = 0x01;
    /// <summary>Prefs flags from newer phones: the performance overlay is on, and playback is smooth (valid with <see cref="PrefsHasOptions"/>).</summary>
    public const byte PrefsOverlayOn = 0x02, PrefsHasOptions = 0x04, PrefsSmoothPlayback = 0x08;

    public const byte KeyNone = 0;
    public const byte KeyBackspace = 1;
    public const byte KeyTab = 2;
    public const byte KeyEnter = 3;
    // Extended keys, sent only by phones that set FeatureExtendedKeys. Older PCs ignore them.
    public const byte KeyEscape = 4;
    public const byte KeyHome = 5;
    public const byte KeyEnd = 6;
    public const byte KeyInsert = 7;
    public const byte KeyDelete = 8;
    public const byte KeyPageUp = 9;
    public const byte KeyPageDown = 10;
    public const byte KeyPrintScreen = 11;
    public const byte KeyScrollLock = 12;
    public const byte KeyPause = 13;
    public const byte KeyMenu = 14;
    public const byte KeyLeft = 15;
    public const byte KeyUp = 16;
    public const byte KeyRight = 17;
    public const byte KeyDown = 18;
    public const byte KeySpace = 19;
    public const byte KeyF1 = 20; // F1 to F12 are 20 to 31
    public const byte KeyF12 = 31;

    /// <summary>Modifier flags in the keyboard message's second key byte: held only for that one key.</summary>
    public const byte ModCtrl = 0x01, ModAlt = 0x02, ModShift = 0x04, ModWin = 0x08;

    public const byte CodecDefault = 0;
    public const byte CodecH264 = 1;
    public const byte CodecHevc = 2;
    public const byte CodecAv1 = 3;
    /// <summary>HEVC and AV1 in 10 bits per colour (less banding in skies and dark scenes). The Welcome still says HEVC or AV1.</summary>
    public const byte CodecHevc10 = 4;
    public const byte CodecAv1_10 = 5;

    public enum WelcomeStatus : byte { Ok = 0, BadPin = 1, Busy = 2, Locked = 3 }

    public static byte[] BuildLookup(uint id)
    {
        var d = new byte[LookupSize];
        WriteHeader(d, TypeLookup);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), id);
        return d;
    }

    public static uint ReadLookup(ReadOnlySpan<byte> d) => BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);

    public static byte[] BuildLookupReply(uint id, string name, bool hasPassword)
    {
        var d = new byte[LookupReplySize];
        WriteHeader(d, TypeLookupReply);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), id);
        d[8] = hasPassword ? LookupHasPassword : (byte)0;
        // Whole characters only, so the phone never shows half of one.
        var bytes = Encoding.UTF8.GetBytes(name);
        int length = Math.Min(bytes.Length, MaxLookupName);
        while (length > 0 && length < bytes.Length && (bytes[length] & 0xC0) == 0x80) length--;
        d[9] = (byte)length;
        bytes.AsSpan(0, length).CopyTo(d.AsSpan(10));
        return d;
    }

    public static bool HasHeader(ReadOnlySpan<byte> d) =>
        d.Length >= HeaderSize && d[0] == Magic0 && d[1] == Magic1 && d[3] == Version;

    public static void WriteHeader(Span<byte> d, byte type)
    {
        d[0] = Magic0;
        d[1] = Magic1;
        d[2] = type;
        d[3] = Version;
    }

    /// <summary>For MaxHeight, Fps, BitrateMbps and Codec, 0 means "use the host's default".</summary>
    /// <param name="CustomWidth">With <paramref name="CustomHeight"/>: the box the picture must fit, from the hello's extra bytes. 0 = none.</param>
    public readonly record struct Hello(uint Pin, ushort VideoPort, ushort AudioPort, ushort MaxHeight, byte Fps, ushort BitrateMbps, byte Codec, byte Profile = 0, byte Features = 0,
        ushort CustomWidth = 0, ushort CustomHeight = 0)
    {
        public bool AcceptsPlaybackHint => (Features & FeaturePlaybackHint) != 0;
        public bool SendsExtendedKeys => (Features & FeatureExtendedKeys) != 0;

        /// <summary>The phone's confirm-button setting: true = B confirms, false = A; null from phones that don't say.</summary>
        public bool WantsSingleSocket => (Features & FeatureSingleSocket) != 0;
        public bool? ConfirmWithB => (Features & FeatureConfirmChoice) == 0 ? null : (Features & FeatureConfirmWithB) != 0;
    }

    public static Hello ReadHello(ReadOnlySpan<byte> d) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
        BinaryPrimitives.ReadUInt16LittleEndian(d[8..]),
        BinaryPrimitives.ReadUInt16LittleEndian(d[10..]),
        BinaryPrimitives.ReadUInt16LittleEndian(d[12..]),
        d[14],
        (ushort)(d[15] | d[18] << 8), // bitrate: low byte, high byte in what used to be reserved
        d[16],
        d[17],
        d[19], // features: always 0 from phones before v1.1
        d.Length >= HelloSize + HelloExtraSize ? BinaryPrimitives.ReadUInt16LittleEndian(d[HelloSize..]) : (ushort)0,
        d.Length >= HelloSize + HelloExtraSize ? BinaryPrimitives.ReadUInt16LittleEndian(d[(HelloSize + 2)..]) : (ushort)0);

    public static byte[] BuildWelcome(WelcomeStatus status, uint token, StreamParameters p)
    {
        var d = new byte[WelcomeSize];
        WriteHeader(d, TypeWelcome);
        d[4] = (byte)status;
        d[5] = (byte)p.Codec;
        d[6] = (byte)p.Fps;
        // Old phones test this byte for "== 1", so the hint bits are only ever set for phones that asked for them.
        d[7] = (byte)((p.MouseEnabled ? 1 : 0) | (p.PlaybackHint & 0x03) << 1 | (p.ExtendedKeys ? WelcomeExtendedKeys : 0)
            | (p.ConfirmWithB is bool withB ? WelcomeConfirmChoice | (withB ? WelcomeConfirmWithB : 0) : 0)
            | (p.SingleSocket ? WelcomeSingleSocket : 0));
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(8), token);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(12), (ushort)p.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(14), (ushort)p.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(16), (uint)p.AudioSampleRate);
        return d;
    }

    public static uint ReadToken(ReadOnlySpan<byte> d) => BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
    public static uint ReadSeq(ReadOnlySpan<byte> d) => BinaryPrimitives.ReadUInt32LittleEndian(d[8..]);

    public static byte[] BuildKeyReply(ReadOnlySpan<byte> hostPublic)
    {
        var d = new byte[KeyReplySize];
        WriteHeader(d, TypeKeyReply);
        hostPublic.CopyTo(d.AsSpan(HeaderSize));
        return d;
    }

    public static bool IsValidKeyboard(ReadOnlySpan<byte> d)
    {
        int textBytes = d.Length - KeyboardHeaderSize;
        return textBytes >= 0 && textBytes <= MaxKeyboardChars * 2 && textBytes % 2 == 0;
    }

    public static byte ReadKeyboardKey(ReadOnlySpan<byte> d) => d[12];
    public static byte ReadKeyboardModifiers(ReadOnlySpan<byte> d) => (byte)(d[13] & (ModCtrl | ModAlt | ModShift | ModWin));
    public static string ReadKeyboardText(ReadOnlySpan<byte> d) => Encoding.Unicode.GetString(d[KeyboardHeaderSize..]);

    public static byte[] BuildKeyboardAck(uint id, bool accepted)
    {
        var d = new byte[KeyboardAckSize];
        WriteHeader(d, TypeKeyboardAck);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), id);
        d[8] = accepted ? (byte)1 : (byte)0;
        return d;
    }

    /** Echoes a ping's id straight back, so the phone can time the round trip. */
    public static byte[] BuildPong(uint id)
    {
        var d = new byte[PongSize];
        WriteHeader(d, TypePong);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), id);
        return d;
    }

    /// <summary>The phone's shared preferences: its theme colour (index into the shared list) and whether it changed there.</summary>
    /// <param name="Overlay">The phone's performance overlay; null from phones that don't say.</param>
    /// <param name="SmoothPlayback">The phone's playback setting; null from phones that don't say.</param>
    /// <summary>
    /// Prefs flags from phones that keep the PC's overlay apart from their own: bit 4 says so, bit 6 asks for the
    /// PC's overlay to be set, and bit 5 is its value. Without bit 6 the PC's overlay is left as it is.
    /// </summary>
    public const byte PrefsSeparateOverlays = 0x10;
    public const byte PrefsPcOverlayOn = 0x20;
    public const byte PrefsSetPcOverlay = 0x40;

    /// <param name="SeparateOverlays">The phone has its own overlay switch and one for the PC. Older phones had a
    /// single switch, which the PC copied (<paramref name="Overlay"/>).</param>
    /// <param name="PcOverlay">With <paramref name="SeparateOverlays"/>: the PC's overlay as set on the phone, or null to leave it.</param>
    public readonly record struct Prefs(uint Token, byte Theme, bool ThemeChanged, bool? Overlay = null, bool? SmoothPlayback = null,
        bool SeparateOverlays = false, bool? PcOverlay = null)
    {
        /// <summary>What the PC's own overlay should become: null leaves it alone.</summary>
        public bool? PcOverlayWanted => SeparateOverlays ? PcOverlay : Overlay;
    }

    public static byte[] BuildPrefs(uint token, byte theme, bool themeChanged, bool? overlay = null, bool? smoothPlayback = null, bool separate = false, bool? pcOverlay = null)
    {
        var d = new byte[PrefsSize];
        WriteHeader(d, TypePrefs);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), token);
        d[8] = theme;
        int flags = themeChanged ? PrefsThemeChanged : 0;
        if (overlay is bool on && smoothPlayback is bool smooth)
            flags |= PrefsHasOptions | (on ? PrefsOverlayOn : 0) | (smooth ? PrefsSmoothPlayback : 0);
        if (separate) flags |= PrefsSeparateOverlays | (pcOverlay is bool pc ? PrefsSetPcOverlay | (pc ? PrefsPcOverlayOn : 0) : 0);
        d[9] = (byte)flags;
        return d;
    }

    public static Prefs ReadPrefs(ReadOnlySpan<byte> d)
    {
        bool options = (d[9] & PrefsHasOptions) != 0;
        return new(BinaryPrimitives.ReadUInt32LittleEndian(d[4..]), d[8], (d[9] & PrefsThemeChanged) != 0,
            options ? (d[9] & PrefsOverlayOn) != 0 : null, options ? (d[9] & PrefsSmoothPlayback) != 0 : null,
            (d[9] & PrefsSeparateOverlays) != 0,
            (d[9] & PrefsSeparateOverlays) != 0 && (d[9] & PrefsSetPcOverlay) != 0 ? (d[9] & PrefsPcOverlayOn) != 0 : null);
    }

    /// <summary>The phone's input mode: true keeps the virtual controller connected while its mouse and keyboard are used.</summary>
    public static (uint Token, bool Together) ReadInputMode(ReadOnlySpan<byte> d) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(d[4..]), d[8] == InputModeTogether);

    public static byte[] BuildInputMode(uint token, bool together)
    {
        var d = new byte[InputModeSize];
        WriteHeader(d, TypeInputMode);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(4), token);
        d[8] = together ? InputModeTogether : InputModeOneAtATime;
        return d;
    }

    public static byte[] BuildInputModeAck(bool together)
    {
        var d = new byte[InputModeAckSize];
        WriteHeader(d, TypeInputModeAck);
        d[4] = together ? InputModeTogether : InputModeOneAtATime;
        return d;
    }

    public static byte[] BuildPrefsReply(byte theme)
    {
        var d = new byte[PrefsReplySize];
        WriteHeader(d, TypePrefsReply);
        d[4] = theme;
        return d;
    }

    public static ControllerStatePacket ReadControllerState(ReadOnlySpan<byte> inputDatagram) =>
        MemoryMarshal.Read<ControllerStatePacket>(inputDatagram[12..]);
}

public enum VideoCodec : byte { H264 = 0, Hevc = 1, Av1 = 2 }

/// <summary>The streaming mode chosen on the phone. Changes the encoder buffer and keyframe spacing.</summary>
public enum LatencyProfile : byte { Balanced = 0, UltraLow = 1, HighQuality = 2 }

public sealed record StreamParameters(VideoCodec Codec, int Width, int Height, int Fps, int AudioSampleRate, bool MouseEnabled = false, int BitrateMbps = 30, int RequestedFps = 60, LatencyProfile Profile = LatencyProfile.Balanced, VideoCodec RequestedCodec = VideoCodec.H264, byte PlaybackHint = 0, int OutputIndex = -1, bool ExtendedKeys = false, bool? ConfirmWithB = null, bool SingleSocket = false, bool TenBit = false);
