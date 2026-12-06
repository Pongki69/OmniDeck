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
    public const byte TypePing = 0x0C;
    public const byte TypePong = 0x0D;
    public const byte TypeVideo = 0x10;
    public const byte TypeAudio = 0x11;
    public const byte TypeSealed = 0x20;

    public const int HeaderSize = 4;
    public const int HelloSize = 20;   // hdr | pin u32 | videoPort u16 | audioPort u16 (0 = no sound) | maxHeight u16 | fps u8 | bitrateMbps low u8 | codec u8 | profile u8 | bitrateMbps high u8 | features u8
    public const int WelcomeSize = 20; // hdr | status u8 | codec u8 | fps u8 | flags u8 (bit 0 mouse, bits 1-2 playback hint, bit 3 extended keys) | token u32 | w u16 | h u16 | sampleRate u32

    /// <summary>Hello features bit: the phone understands the playback hint in the Welcome flags.</summary>
    public const byte FeaturePlaybackHint = 0x01;

    /// <summary>Hello features bit: the phone can send the extended keys and modifier flags below.</summary>
    public const byte FeatureExtendedKeys = 0x02;

    /// <summary>Welcome flags bit: this PC types extended keys and modifier combos (only set for phones that asked).</summary>
    public const byte WelcomeExtendedKeys = 0x08;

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
    public const int SealedHeaderSize = 12;   // hdr | counter u64
    public const int PingSize = 12;           // hdr | token u32 | id u32
    public const int PongSize = 8;            // hdr | id u32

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

    public enum WelcomeStatus : byte { Ok = 0, BadPin = 1, Busy = 2, Locked = 3 }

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
    public readonly record struct Hello(uint Pin, ushort VideoPort, ushort AudioPort, ushort MaxHeight, byte Fps, ushort BitrateMbps, byte Codec, byte Profile = 0, byte Features = 0)
    {
        public bool AcceptsPlaybackHint => (Features & FeaturePlaybackHint) != 0;
        public bool SendsExtendedKeys => (Features & FeatureExtendedKeys) != 0;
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
        d[19]); // features: always 0 from phones before v1.1

    public static byte[] BuildWelcome(WelcomeStatus status, uint token, StreamParameters p)
    {
        var d = new byte[WelcomeSize];
        WriteHeader(d, TypeWelcome);
        d[4] = (byte)status;
        d[5] = (byte)p.Codec;
        d[6] = (byte)p.Fps;
        // Old phones test this byte for "== 1", so the hint bits are only ever set for phones that asked for them.
        d[7] = (byte)((p.MouseEnabled ? 1 : 0) | (p.PlaybackHint & 0x03) << 1 | (p.ExtendedKeys ? WelcomeExtendedKeys : 0));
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

    public static ControllerStatePacket ReadControllerState(ReadOnlySpan<byte> inputDatagram) =>
        MemoryMarshal.Read<ControllerStatePacket>(inputDatagram[12..]);
}

public enum VideoCodec : byte { H264 = 0, Hevc = 1, Av1 = 2 }

/// <summary>The streaming mode chosen on the phone. Changes the encoder buffer and keyframe spacing.</summary>
public enum LatencyProfile : byte { Balanced = 0, UltraLow = 1, HighQuality = 2 }

public sealed record StreamParameters(VideoCodec Codec, int Width, int Height, int Fps, int AudioSampleRate, bool MouseEnabled = false, int BitrateMbps = 30, int RequestedFps = 60, LatencyProfile Profile = LatencyProfile.Balanced, VideoCodec RequestedCodec = VideoCodec.H264, byte PlaybackHint = 0, int OutputIndex = -1, bool ExtendedKeys = false);
