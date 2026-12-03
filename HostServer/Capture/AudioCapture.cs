using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RemoteGameStreamer.Host.Capture;

/// <summary>Converts WASAPI buffers to interleaved stereo s16le. No resampling: the phone plays at the device's rate.</summary>
public static class AudioConverter
{
    public static int ToStereo16(ReadOnlySpan<byte> src, int channels, int bits, bool isFloat, Span<byte> dst)
    {
        int bytesPerSample = bits / 8;
        int frames = src.Length / (bytesPerSample * channels);
        Span<float> frame = stackalloc float[Math.Min(channels, 8)];

        for (int f = 0; f < frames; f++)
        {
            var s = src.Slice(f * bytesPerSample * channels, bytesPerSample * channels);
            for (int c = 0; c < frame.Length; c++) frame[c] = ReadSample(s[(c * bytesPerSample)..], bits, isFloat);

            float l, r;
            if (channels == 1) { l = r = frame[0]; }
            else if (channels >= 6)
            {
                // FL FR C LFE BL BR (and SL SR for 7.1)
                float rearL = frame[4], rearR = frame[5];
                if (channels >= 8) { rearL = (rearL + frame[6]) * 0.5f; rearR = (rearR + frame[7]) * 0.5f; }
                l = 0.5f * frame[0] + 0.35f * frame[2] + 0.35f * rearL;
                r = 0.5f * frame[1] + 0.35f * frame[2] + 0.35f * rearR;
            }
            else { l = frame[0]; r = frame[1]; }

            WriteS16(dst[(f * 4)..], l);
            WriteS16(dst[(f * 4 + 2)..], r);
        }
        return frames * 4;
    }

    private static float ReadSample(ReadOnlySpan<byte> s, int bits, bool isFloat)
    {
        if (isFloat) return BitConverter.ToSingle(s);
        return bits switch
        {
            16 => BitConverter.ToInt16(s) / 32768f,
            24 => (s[0] << 8 | s[1] << 16 | s[2] << 24) / 2147483648f,
            32 => BitConverter.ToInt32(s) / 2147483648f,
            _ => 0f,
        };
    }

    private static void WriteS16(Span<byte> d, float v)
    {
        int sample = (int)MathF.Round(Math.Clamp(v, -1f, 1f) * 32767f);
        d[0] = (byte)sample;
        d[1] = (byte)(sample >> 8);
    }
}

/// <summary>
/// Linear resampler for interleaved stereo s16le, keeping its position across buffers so there
/// are no clicks at the joins. Lets the phone always play 48 kHz whatever the PC device uses.
/// </summary>
public sealed class StereoResampler
{
    private readonly double _step;
    private double _position = -1; // in input frames; -1 is the last frame of the previous buffer
    private short _prevL, _prevR;
    private bool _hasPrev;

    public StereoResampler(int inputRate, int outputRate) => _step = (double)inputRate / outputRate;

    public static int MaxOutputBytes(int inputBytes, int inputRate, int outputRate) =>
        (int)((long)inputBytes / 4 * outputRate / inputRate + 2) * 4;

    public int Process(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int frames = input.Length / 4;
        if (frames == 0) return 0;
        if (!_hasPrev) { _prevL = Read(input, 0, 0); _prevR = Read(input, 0, 1); _hasPrev = true; }

        int written = 0;
        // Each output sample sits between input frames i0 and i0+1, so stop before the last frame;
        // the gap after it is finished at the start of the next buffer, using it as "previous".
        while (_position < frames - 1 && written + 4 <= output.Length)
        {
            int i0 = (int)Math.Floor(_position);
            double t = _position - i0;
            for (int c = 0; c < 2; c++)
            {
                double a = i0 < 0 ? (c == 0 ? _prevL : _prevR) : Read(input, i0, c);
                double b = Read(input, i0 + 1, c);
                short v = (short)Math.Round(a + (b - a) * t);
                output[written + c * 2] = (byte)v;
                output[written + c * 2 + 1] = (byte)(v >> 8);
            }
            written += 4;
            _position += _step;
        }
        _prevL = Read(input, frames - 1, 0);
        _prevR = Read(input, frames - 1, 1);
        _position -= frames;
        return written;
    }

    private static short Read(ReadOnlySpan<byte> d, int frame, int channel) =>
        BitConverter.ToInt16(d[(frame * 4 + channel * 2)..]);
}

/// <summary>Loopback capture of one output device, converted to 48 kHz stereo s16le.</summary>
public sealed class AudioCapture : IDisposable
{
    public const int OutputRate = 48000;

    private readonly WasapiLoopbackCapture _capture;
    private readonly bool _isFloat;
    private readonly StereoResampler? _resampler;
    private byte[] _converted = new byte[64 * 1024];
    private byte[] _resampled = new byte[64 * 1024];
    public Action<ReadOnlyMemory<byte>>? OnPcm;

    public AudioCapture(MMDevice device)
    {
        _capture = new WasapiLoopbackCapture(device);
        var f = _capture.WaveFormat;
        var standard = f is WaveFormatExtensible e ? e.ToStandardWaveFormat() : f;
        _isFloat = standard.Encoding == WaveFormatEncoding.IeeeFloat;
        if (f.SampleRate != OutputRate) _resampler = new StereoResampler(f.SampleRate, OutputRate);
        _capture.DataAvailable += OnData;
    }

    public void Start() => _capture.StartRecording();
    public void Stop()
    {
        if (_capture.CaptureState == CaptureState.Capturing) _capture.StopRecording();
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        var f = _capture.WaveFormat;
        int needed = e.BytesRecorded / Math.Max(1, f.BlockAlign) * 4;
        if (needed > _converted.Length) _converted = new byte[needed];
        int n = AudioConverter.ToStereo16(e.Buffer.AsSpan(0, e.BytesRecorded), f.Channels, f.BitsPerSample, _isFloat, _converted);
        if (_resampler == null)
        {
            OnPcm?.Invoke(_converted.AsMemory(0, n));
            return;
        }
        int max = StereoResampler.MaxOutputBytes(n, f.SampleRate, OutputRate);
        if (max > _resampled.Length) _resampled = new byte[max];
        int m = _resampler.Process(_converted.AsSpan(0, n), _resampled);
        OnPcm?.Invoke(_resampled.AsMemory(0, m));
    }

    public void Dispose()
    {
        Stop();
        _capture.Dispose();
    }
}

/// <summary>
/// Keeps sound capture running whatever the audio hardware does: it starts when a phone connects,
/// follows Windows when the default output changes (headphones plugged in or out), and tries
/// again on the next connection if there was no output device at all.
/// </summary>
public sealed class AudioSource : IDisposable, NAudio.CoreAudioApi.Interfaces.IMMNotificationClient
{
    private readonly object _lock = new();
    private readonly MMDeviceEnumerator _devices = new();
    private AudioCapture? _capture;
    private bool _warned;
    private bool _disposed;

    public Action<ReadOnlyMemory<byte>>? OnPcm;

    public AudioSource() => _devices.RegisterEndpointNotificationCallback(this);

    /// <summary>Starts capture if it isn't running. Called each time a phone connects.</summary>
    public void EnsureStarted()
    {
        lock (_lock)
        {
            if (_capture == null && !_disposed) OpenLocked();
        }
    }

    private void OpenLocked()
    {
        try
        {
            var device = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var capture = new AudioCapture(device) { OnPcm = pcm => OnPcm?.Invoke(pcm) };
            capture.Start();
            _capture = capture;
            _warned = false;
            AppLog.Info($"Sound: streaming what plays on {device.FriendlyName}.");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            if (!_warned)
                AppLog.Warn("No speakers or headphones are set up in Windows, so there's no sound to stream. Plug some in and sound starts by itself.");
            _warned = true;
        }
    }

    private void Restart()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _capture?.Dispose();
            _capture = null;
            OpenLocked();
        }
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        // Restarted off Windows' notification thread, which must not be blocked.
        if (flow == DataFlow.Render && role == Role.Multimedia) ThreadPool.QueueUserWorkItem(_ => Restart());
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _capture?.Dispose();
            _capture = null;
        }
        try { _devices.UnregisterEndpointNotificationCallback(this); } catch (System.Runtime.InteropServices.COMException) { }
        _devices.Dispose();
    }
}
