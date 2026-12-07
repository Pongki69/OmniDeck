using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Profiles;

/// <summary>The phone's request after a stream profile was applied, plus notes worth logging.</summary>
public sealed record ResolvedRequest(Protocol.Hello Hello, byte PlaybackHint, IReadOnlyList<string> Notes);

/// <summary>
/// Applies a stream profile (game profile over global profile) to what the phone asked for.
/// The result goes through the normal <see cref="Capture.StreamNegotiator"/>, so all the usual
/// limits (monitor refresh rate, GPU codec support, bitrate ceiling) still apply.
/// </summary>
public static class ProfileResolver
{
    public static ResolvedRequest Apply(Protocol.Hello hello, StreamProfile? profile)
    {
        var notes = new List<string>();
        if (profile == null || profile.IsEmpty) return new ResolvedRequest(hello, Protocol.PlaybackHintNone, notes);

        var h = hello;
        if (profile.MaxHeight is int height) h = h with { MaxHeight = (ushort)Math.Clamp(height, 360, 2160) };
        if (profile.Fps is int fps) h = h with { Fps = (byte)Math.Clamp(fps, 1, Capture.StreamNegotiator.MaxFps) };
        if (profile.BitrateMbps is int mbps) h = h with { BitrateMbps = (ushort)Math.Clamp(mbps, 2, Capture.StreamNegotiator.MaxBitrateMbps) };

        if (profile.Codec is VideoCodec wanted)
        {
            // The phone only asks for codecs it can decode, so a profile may step down
            // (AV1 → HEVC → H.264) but never up past what this phone requested.
            VideoCodec? asked = FromWire(hello.Codec);
            if (asked == null || Rank(wanted) <= Rank(asked.Value)) h = h with { Codec = wanted == asked ? hello.Codec : ToWire(wanted) }; // keeps 10-bit
            else notes.Add($"The profile asks for {Name(wanted)}, but this phone requested {Name(asked.Value)}, so {Name(asked.Value)} is kept.");
        }

        byte hint = Protocol.PlaybackHintNone;
        if (profile.Playback is PlaybackMode mode && mode != PlaybackMode.PhoneDecides)
        {
            if (hello.AcceptsPlaybackHint)
                hint = mode == PlaybackMode.Smooth ? Protocol.PlaybackHintSmooth : Protocol.PlaybackHintLowestLatency;
            else
                notes.Add("This phone app is too old to take the profile's playback mode. Update OmniDeck on the phone.");
        }

        return new ResolvedRequest(h, hint, notes);
    }

    public static int Rank(VideoCodec c) => c switch { VideoCodec.Av1 => 2, VideoCodec.Hevc => 1, _ => 0 };

    public static string Name(VideoCodec c) => c switch { VideoCodec.Av1 => "AV1", VideoCodec.Hevc => "HEVC", _ => "H.264" };

    private static VideoCodec? FromWire(byte codec) => codec switch
    {
        Protocol.CodecH264 => VideoCodec.H264,
        Protocol.CodecHevc or Protocol.CodecHevc10 => VideoCodec.Hevc,
        Protocol.CodecAv1 or Protocol.CodecAv1_10 => VideoCodec.Av1,
        _ => null,
    };

    private static byte ToWire(VideoCodec c) => c switch
    {
        VideoCodec.Hevc => Protocol.CodecHevc,
        VideoCodec.Av1 => Protocol.CodecAv1,
        _ => Protocol.CodecH264,
    };
}
