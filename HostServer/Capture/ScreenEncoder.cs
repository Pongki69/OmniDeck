using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Platform;
using RemoteGameStreamer.Host.SecureDesktop;

namespace RemoteGameStreamer.Host.Capture;

public enum GpuEncoder { Nvenc, Amf }

public sealed record CaptureSettings(
    string FfmpegPath, GpuEncoder Encoder, VideoCodec Codec,
    int OutputIndex, int Width, int Height, int Fps, int BitrateMbps, LatencyProfile Profile = LatencyProfile.Balanced, bool TenBit = false);

/// <summary>
/// DXGI Desktop Duplication (FFmpeg ddagrab) into an NVIDIA NVENC or AMD AMF encoder.
/// The game process is never touched: frames come from the Windows desktop compositor.
/// </summary>
public static class EncoderSelector
{
    private static readonly Regex OutputSize = new(@"Opened dxgi output \d+ with dimensions (\d+)x(\d+)", RegexOptions.Compiled);

    public static string EncoderName(GpuEncoder e, VideoCodec c) =>
        (c switch { VideoCodec.H264 => "h264_", VideoCodec.Hevc => "hevc_", _ => "av1_" }) + (e == GpuEncoder.Nvenc ? "nvenc" : "amf");

    /// <summary>
    /// Encoder options tuned for no reordering and no lookahead on each vendor. The profile sets
    /// the rate-control buffer: one frame for the lowest latency, four for steadier quality.
    /// </summary>
    public static string[] EncoderArgs(GpuEncoder e, VideoCodec c, int fps, int bitrateMbps, LatencyProfile profile = LatencyProfile.Balanced, bool tenBit = false)
    {
        string rate = bitrateMbps.ToString(CultureInfo.InvariantCulture) + "M";
        int vbvFrames = profile switch { LatencyProfile.UltraLow => 1, LatencyProfile.HighQuality => 4, _ => 2 };
        string vbv = (bitrateMbps * 1000 * vbvFrames / fps).ToString(CultureInfo.InvariantCulture) + "k";
        // A keyframe is how the phone recovers from unrepairable packet loss.
        int keyframeSeconds = profile == LatencyProfile.HighQuality ? 2 : 1;

        var common = new[]
        {
            "-c:v", EncoderName(e, c), "-rc", "cbr", "-b:v", rate, "-maxrate", rate, "-bufsize", vbv,
            "-g", (fps * keyframeSeconds).ToString(CultureInfo.InvariantCulture), "-bf", "0",
            // AMF H.264 ignores -g for this, so force it explicitly on both vendors.
            "-force_key_frames", $"expr:gte(t,n_forced*{keyframeSeconds})",
        };

        // AV1 encoders take fewer options; a real test encode at startup decides whether it is offered.
        string[] vendor = (e, c) switch
        {
            (GpuEncoder.Nvenc, VideoCodec.Av1) => new[] { "-preset", "p1", "-tune", "ull", "-delay", "0", "-rc-lookahead", "0" },
            (GpuEncoder.Amf, VideoCodec.Av1) => new[] { "-usage", "lowlatency", "-quality", "speed" },
            (GpuEncoder.Nvenc, _) => new[] { "-preset", "p1", "-tune", "ull", "-zerolatency", "1", "-delay", "0", "-rc-lookahead", "0", "-no-scenecut", "1", "-forced-idr", "1" },
            _ => new[] { "-usage", "ultralowlatency", "-quality", "speed", "-latency", "1", "-preanalysis", "0", "-vbaq", "0", "-async_depth", "1", "-forced_idr", "1" },
        };

        // 10-bit: the capture hands over P010 frames; HEVC also needs its Main 10 profile named.
        string[] depth = !tenBit || c == VideoCodec.H264 ? Array.Empty<string>()
            : c == VideoCodec.Hevc ? new[] { "-profile:v", "main10" }
            : e == GpuEncoder.Amf ? new[] { "-bitdepth", "10" } : Array.Empty<string>();

        return common.Concat(vendor).Concat(depth).ToArray();
    }

    public static string CaptureGraph(int outputIndex, int fps, int width, int height, bool tenBit = false) =>
        $"ddagrab=output_idx={outputIndex}:framerate={fps}:output_fmt=bgra:draw_mouse=1," +
        $"hwdownload,format=bgra,scale={width}:{height}:flags=fast_bilinear,format={(tenBit ? "p010le" : "nv12")}";

    public static (int Width, int Height) FitToMaxHeight(int width, int height, int maxHeight)
    {
        if (height > maxHeight)
        {
            width = (int)Math.Round(width * (double)maxHeight / height);
            height = maxHeight;
        }
        return (width & ~1, height & ~1);
    }

    /// <summary>The largest size with the desktop's shape that fits in <paramref name="boxWidth"/> × <paramref name="boxHeight"/>, never larger than the desktop.</summary>
    public static (int Width, int Height) FitToBox(int width, int height, int boxWidth, int boxHeight)
    {
        double scale = Math.Min(1.0, Math.Min(boxWidth / (double)width, boxHeight / (double)height));
        return ((int)Math.Round(width * scale) & ~1, (int)Math.Round(height * scale) & ~1);
    }

    public sealed record Probe(GpuEncoder Encoder, int DesktopWidth, int DesktopHeight);

    /// <summary>
    /// Runs the real capture and encode for a few frames with each candidate and returns
    /// the first that works. A failed NVENC probe on an AMD PC costs about 100 ms.
    /// </summary>
    public static Probe? FindWorkingEncoder(string ffmpeg, VideoCodec codec, int outputIndex, int fps, IEnumerable<GpuEncoder> candidates, Action<string> log)
    {
        foreach (var encoder in candidates)
        {
            var args = new List<string>
            {
                "-hide_banner", "-loglevel", "verbose", "-nostdin", "-f", "lavfi",
                "-i", CaptureGraph(outputIndex, fps, 1280, 720), "-frames:v", "3", "-an",
            };
            args.AddRange(EncoderArgs(encoder, codec, fps, 10));
            args.AddRange(new[] { "-f", "null", "-" });

            var (exit, output) = RunToCompletion(ffmpeg, args, TimeSpan.FromSeconds(20));
            if (exit == 0)
            {
                var m = OutputSize.Match(output);
                if (m.Success) return new Probe(encoder, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
                log($"{EncoderName(encoder, codec)} worked, but FFmpeg did not report the desktop size.");
            }
            else
            {
                string reason = output.Split('\n').FirstOrDefault(l => l.Contains("Cannot ") || l.Contains("Error ") || l.Contains("failed"))?.Trim() ?? $"exit code {exit}";
                log($"{EncoderName(encoder, codec)} unavailable: {reason}");
            }
        }
        return null;
    }

    private static (int Exit, string Output) RunToCompletion(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (-1, "timed out");
        }
        Task.WaitAll(stderr, stdout);
        return (p.ExitCode, stderr.Result);
    }
}

public delegate void EncodedFrame(ReadOnlySpan<byte> annexB, bool keyframe);

public sealed class ScreenEncoder
{
    private readonly CaptureSettings _settings;

    public ScreenEncoder(CaptureSettings settings) => _settings = settings;

    public static string[] BuildArguments(CaptureSettings s, int rtpPort)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "warning", "-nostats", "-nostdin",
            "-f", "lavfi", "-i", EncoderSelector.CaptureGraph(s.OutputIndex, s.Fps, s.Width, s.Height, s.TenBit && s.Codec != VideoCodec.H264),
            "-an", "-fps_mode", "passthrough",
        };
        args.AddRange(EncoderSelector.EncoderArgs(s.Encoder, s.Codec, s.Fps, s.BitrateMbps, s.Profile, s.TenBit));
        // FFmpeg marks AV1-over-RTP experimental because its standard is still a draft.
        if (s.Codec == VideoCodec.Av1) args.AddRange(new[] { "-strict", "experimental" });
        args.AddRange(new[]
        {
            // The RTP muxer has no global header, so both encoders repeat SPS/PPS on every IDR.
            "-flags", "+low_delay", "-flush_packets", "1", "-max_delay", "0",
            "-payload_type", "96", "-f", "rtp", $"udp://127.0.0.1:{rtpPort}?pkt_size=1400",
        });
        return args.ToArray();
    }

    /// <summary>
    /// Runs until cancelled, restarting FFmpeg if capture is lost (for example on a resolution change).
    /// While a UAC prompt or the lock screen has the screen, frames come from the secure desktop helper
    /// instead, if it's installed; the phone just keeps receiving the same stream.
    /// </summary>
    public void Run(EncodedFrame onFrame, CancellationToken token)
    {
        bool toldNoHelper = false;
        while (!token.IsCancellationRequested)
        {
            var helper = SecureDesktopClient.Current;
            if (helper is { SecureActive: true })
            {
                if (helper.IsConnected)
                {
                    toldNoHelper = false;
                    RunThroughHelper(helper, onFrame, token);
                    continue;
                }
                if (!toldNoHelper)
                {
                    AppLog.Warn("A Windows security prompt or the lock screen is showing. Windows hides it from apps; " +
                        "install the Secure Desktop Helper in Settings to see and answer it from your phone. Streaming resumes when it closes.");
                    toldNoHelper = true;
                }
                if (token.WaitHandle.WaitOne(250)) return;
                continue;
            }
            if (toldNoHelper)
            {
                AppLog.Info("The security prompt closed. Streaming the desktop again.");
                toldNoHelper = false;
            }

            RunOnce(onFrame, token, out string lastError, out bool sourceChanged);
            if (token.IsCancellationRequested) return;
            if (sourceChanged || SecureDesktopClient.Current?.SecureActive == true) continue; // not a failure: switch straight away

            AppLog.Warn($"Capture stopped ({lastError}). Restarting...");
            if (token.WaitHandle.WaitOne(1000)) return;
        }
    }

    private static Socket OpenRtpSocket(out int port)
    {
        var rtp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 8 * 1024 * 1024, ReceiveTimeout = 200 };
        rtp.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        port = ((IPEndPoint)rtp.LocalEndPoint!).Port;
        return rtp;
    }

    /// <summary>The helper captures the secure desktop with the same settings and sends RTP to our port.</summary>
    private void RunThroughHelper(SecureDesktopClient helper, EncodedFrame onFrame, CancellationToken token)
    {
        using var rtp = OpenRtpSocket(out int port);
        if (!helper.TryStartCapture(CaptureRequest.From(_settings, port)))
        {
            token.WaitHandle.WaitOne(500);
            return;
        }
        AppLog.Info("A Windows security prompt or the lock screen is showing; streaming it through the Secure Desktop Helper.");

        var depacketizer = new RtpDepacketizer(_settings.Codec);
        var buffer = new byte[4096];
        try
        {
            while (!token.IsCancellationRequested && helper.SecureActive && helper.CaptureRunning)
            {
                int n;
                try { n = rtp.Receive(buffer); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut) { continue; }
                if (depacketizer.Push(buffer.AsSpan(0, n), out var frame, out bool keyframe))
                    onFrame(frame, keyframe);
            }
            if (!token.IsCancellationRequested && helper.SecureActive && !helper.CaptureRunning)
            {
                AppLog.Warn($"The helper stopped capturing the secure desktop ({helper.LastError ?? "no reason given"}). Retrying...");
                token.WaitHandle.WaitOne(1000);
            }
        }
        finally
        {
            helper.StopCapture();
        }
    }

    private void RunOnce(EncodedFrame onFrame, CancellationToken token, out string lastError, out bool sourceChanged)
    {
        sourceChanged = false;
        using var rtp = OpenRtpSocket(out int port);

        var psi = new ProcessStartInfo(_settings.FfmpegPath) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in BuildArguments(_settings, port)) psi.ArgumentList.Add(a);

        using var ffmpeg = Process.Start(psi)!;
        GameFriendly.RunAtNormal(ffmpeg); // never inherit the below-normal priority OmniDeck takes while idle
        string error = "FFmpeg exited";
        ffmpeg.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && !e.Data.Contains("dts")) error = e.Data; };
        ffmpeg.OutputDataReceived += (_, _) => { };
        ffmpeg.BeginErrorReadLine();
        ffmpeg.BeginOutputReadLine();

        var depacketizer = new RtpDepacketizer(_settings.Codec);
        var buffer = new byte[4096];

        long nextDesktopCheck = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // A UAC prompt takes the screen away from this capture; hand over without waiting for FFmpeg to give up.
                if (Environment.TickCount64 >= nextDesktopCheck)
                {
                    nextDesktopCheck = Environment.TickCount64 + 100;
                    if (SecureDesktopClient.Current?.SecureActive == true)
                    {
                        sourceChanged = true;
                        break;
                    }
                }

                int n;
                try { n = rtp.Receive(buffer); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut)
                {
                    if (ffmpeg.HasExited) break;
                    continue;
                }

                if (depacketizer.Push(buffer.AsSpan(0, n), out var frame, out bool keyframe))
                    onFrame(frame, keyframe);
            }
        }
        finally
        {
            try { if (!ffmpeg.HasExited) ffmpeg.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            ffmpeg.WaitForExit(2000);
            lastError = error;
        }
    }
}
