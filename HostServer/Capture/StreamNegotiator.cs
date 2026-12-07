using RemoteGameStreamer.Host.Network;

namespace RemoteGameStreamer.Host.Capture;

/// <summary>Host-side values used when the phone leaves a setting at 0, plus what this PC can do.</summary>
public sealed record StreamDefaults(
    VideoCodec Codec, int MaxHeight, int Fps, int BitrateMbps,
    int DesktopWidth, int DesktopHeight, bool HevcAvailable, int AudioSampleRate, bool MouseEnabled, int DisplayHz = 0,
    bool Av1Available = false);

/// <summary>Turns the phone's requested settings into what will actually be streamed.</summary>
public static class StreamNegotiator
{
    public const int MaxBitrateMbps = 1000;
    public const int MaxFps = 240;

    public static StreamParameters Negotiate(Protocol.Hello hello, StreamDefaults d)
    {
        int requestedFps = hello.Fps == 0 ? d.Fps : Math.Clamp((int)hello.Fps, 1, MaxFps);
        // Desktop capture only gets new frames at the monitor's refresh rate.
        int fps = d.DisplayHz > 0 ? Math.Min(requestedFps, d.DisplayHz) : requestedFps;
        int bitrate = hello.BitrateMbps == 0 ? d.BitrateMbps : Math.Clamp((int)hello.BitrateMbps, 2, MaxBitrateMbps);
        int maxHeight = hello.MaxHeight == 0 ? d.MaxHeight : Math.Clamp((int)hello.MaxHeight, 360, 2160);

        VideoCodec requested = hello.Codec switch
        {
            Protocol.CodecH264 => VideoCodec.H264,
            Protocol.CodecHevc or Protocol.CodecHevc10 => VideoCodec.Hevc,
            Protocol.CodecAv1 or Protocol.CodecAv1_10 => VideoCodec.Av1,
            _ => d.Codec,
        };
        // Fall back to the best codec this GPU can encode: AV1, then HEVC, then H.264.
        VideoCodec codec = requested switch
        {
            VideoCodec.Av1 when d.Av1Available => VideoCodec.Av1,
            VideoCodec.Av1 or VideoCodec.Hevc when d.HevcAvailable => VideoCodec.Hevc,
            VideoCodec.Hevc or VideoCodec.Av1 => VideoCodec.H264,
            _ => requested,
        };
        var profile = Enum.IsDefined(typeof(LatencyProfile), hello.Profile) ? (LatencyProfile)hello.Profile : LatencyProfile.Balanced;

        // A resolution of the phone's own: the picture keeps its shape and fits inside it (never stretched or enlarged).
        var (width, height) = hello is { CustomWidth: >= 320, CustomHeight: >= 240 }
            ? EncoderSelector.FitToBox(d.DesktopWidth, d.DesktopHeight, Math.Min((int)hello.CustomWidth, 7680), Math.Min((int)hello.CustomHeight, 4320))
            : EncoderSelector.FitToMaxHeight(d.DesktopWidth, d.DesktopHeight, maxHeight);
        // 10 bits only where the encoder has it: HEVC and AV1. A fallback to H.264 goes back to 8 bits.
        bool tenBit = hello.Codec is Protocol.CodecHevc10 or Protocol.CodecAv1_10 && codec != VideoCodec.H264;
        return new StreamParameters(codec, width, height, fps, d.AudioSampleRate, d.MouseEnabled, bitrate, requestedFps, profile, requested, TenBit: tenBit);
    }
}
