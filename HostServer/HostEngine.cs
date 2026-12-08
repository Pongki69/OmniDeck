using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Nefarius.ViGEm.Client.Exceptions;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.Capture;
using RemoteGameStreamer.Host.Profiles;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Driver;
using RemoteGameStreamer.Host.Network;

namespace RemoteGameStreamer.Host;

public enum HostState { Starting, Waiting, Streaming, Stopped, Failed }

public sealed record PcAddress(string Ip, bool IsVpn);

public sealed record HostStatus(
    HostState State,
    string? Problem = null,
    string? Pin = null,
    IReadOnlyList<PcAddress>? Addresses = null,
    string? EncoderName = null,
    SessionInfo? Session = null,
    bool ControllerEnabled = true);

public readonly record struct StreamStats(double Fps, double Mbps);

/// <summary>What the next stream should use: the active game's settings, or the global ones.</summary>
public sealed record SessionPolicy(StreamProfile Profile, AutomationOptions Automation, string? StreamDisplay, string? GameName);

public enum ConnectionQuality { Good, Unstable, Lost }

/// <summary>Live stream and encoder health, updated every second while a phone is connected.</summary>
public sealed record StreamHealth(
    string Codec, string Encoder, int TargetFps, double ActualFps, double Mbps,
    long FramesBelowTarget, long SendErrors, long? PhoneSilenceMs, ConnectionQuality Connection, string ProfileSource);

/// <summary>Owns everything the host runs. Knows nothing about the window that displays it.</summary>
public sealed class HostEngine : IDisposable
{
    private readonly HostOptions _options;
    private readonly object _gate = new();

    private VirtualPadManager? _pad;
    private AudioSource? _audio;
    private SessionManager? _sessions;
    private StreamPipeline? _pipeline;
    private UdpInputServer? _server;
    private Timer? _statsTimer;
    private long _lastFrames, _lastBytes;
    private volatile bool _remoteInput;

    // Worked out while negotiating; acted on only once the phone's PIN has been accepted.
    private (StreamTarget Plan, SessionPolicy Policy, IReadOnlyList<string> Notes)? _pendingPlan;
    private Protocol.Hello? _pendingHello;
    private SessionInfo? _automationSession;
    private string _profileSource = "Phone settings";
    private string? _encoderName;
    private long _framesBelowTarget, _sendErrorsAtStart;
    private int _secondsStreaming;

    /// <summary>Supplies the profile and automation for each new stream. Null streams with the phone's settings.</summary>
    public Func<SessionPolicy>? Policy { get; set; }

    /// <summary>This PC's ID, name and access password, for phones that look it up or sign in with the password.</summary>
    public Func<AccessInfo?>? Access { get; set; }

    /// <summary>Display and sound changes made while streaming.</summary>
    public SessionAutomation Automation { get; } = new();

    public StreamHealth? Health { get; private set; }
    public event Action<StreamHealth>? HealthUpdated;

    public HostEngine(HostOptions options)
    {
        _options = options;
        _remoteInput = options.Mouse;
    }

    /// <summary>Raised (on the caller's thread) when <see cref="RemoteInputAllowed"/> changes.</summary>
    public event Action<bool>? RemoteInputChanged;

    /// <summary>A phone connected and said which button confirms (true = B). Raised on a network thread.</summary>
    public event Action<bool>? PhoneConfirmChoice;

    /// <summary>A phone connected: what its own settings asked for, before any PC profile. Raised on a network thread.</summary>
    public event Action<Protocol.Hello>? PhoneRequested;

    /// <summary>The phone's performance overlay and playback settings, which the PC copies. Network thread; may repeat.</summary>
    public event Action<bool?, bool>? PhoneOptions;

    /// <summary>The phone set "One input at a time" (true) or controller and mouse together (false). Network thread.</summary>
    public event Action<bool>? PhoneExclusiveInput;

    /// <summary>The phone's theme colour changed there, so the PC adopts it (index into the shared list). Network thread.</summary>
    public event Action<byte>? PhoneTheme;

    /// <summary>The PC's theme colour (index into the shared list), sent to phones whose own colour didn't change.</summary>
    public Func<byte>? PcTheme { get; set; }

    /// <summary>How many theme colours both apps know (Mint, Sky, Violet, Rose, Coral, Gold, Lime).</summary>
    public const int ThemeCount = 7;

    private volatile bool _exclusiveInput = true;

    /// <summary>One input at a time: the phone's mouse or keyboard unplugs the virtual controller (see <see cref="VirtualPadManager.ExclusiveInput"/>).</summary>
    public bool ExclusiveInput
    {
        get => _exclusiveInput;
        set
        {
            _exclusiveInput = value;
            if (_pad != null) _pad.ExclusiveInput = value;
        }
    }

    /// <summary>Whether the phone may use the PC's mouse and keyboard. Turning on takes effect at the next connection.</summary>
    public bool RemoteInputAllowed
    {
        get => _remoteInput;
        set
        {
            if (_remoteInput == value) return;
            _remoteInput = value;
            _pad?.SetRemoteInput(value);
            RemoteInputChanged?.Invoke(value);
            AppLog.Info(value
                ? "Mouse and keyboard from the phone are on. If the phone is already connected, reconnect it to get the Pad and Kbd buttons."
                : "Mouse and keyboard from the phone are off.");
            if (value) WarnIfNotAdministrator();
        }
    }

    private static void WarnIfNotAdministrator()
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            AppLog.Warn("Games running as administrator will ignore the phone's mouse and keyboard unless OmniDeck also runs as administrator.");
    }

    public HostStatus Status { get; private set; } = new(HostState.Stopped);
    public event Action<HostStatus>? StatusChanged;
    public event Action<StreamStats>? StatsUpdated;

    public void Start()
    {
        lock (_gate)
        {
            if (Status.State is HostState.Starting or HostState.Waiting or HostState.Streaming) return;
            Publish(new HostStatus(HostState.Starting, ControllerEnabled: !_options.NoPad));
        }
        Task.Run(StartCore);
    }

    private void StartCore()
    {
        try
        {
            AppLog.Info("Starting OmniDeck host.");

            string? ffmpeg = FindFfmpeg(_options.FfmpegPath);
            if (ffmpeg == null)
            {
                Fail("FFmpeg is missing. Keep ffmpeg.exe in the same folder as OmniDeck.exe.");
                return;
            }

            AppLog.Info("Testing GPU encoders...");
            var probe = EncoderSelector.FindWorkingEncoder(ffmpeg, _options.Codec, _options.Output, _options.Fps, _options.Candidates, AppLog.Info);
            if (probe == null)
            {
                Fail("No working NVIDIA or AMD video encoder was found. Update your GPU driver and make sure the desktop isn't locked or in a Remote Desktop session.");
                return;
            }

            bool hevcAvailable = _options.Codec == VideoCodec.Hevc ||
                EncoderSelector.FindWorkingEncoder(ffmpeg, VideoCodec.Hevc, _options.Output, _options.Fps, new[] { probe.Encoder }, _ => { }) != null;
            // AV1 needs a newer GPU (NVIDIA RTX 40, AMD RX 7000 or later), so it is offered only if a real test encode works.
            bool av1Available = _options.Codec == VideoCodec.Av1 ||
                EncoderSelector.FindWorkingEncoder(ffmpeg, VideoCodec.Av1, _options.Output, _options.Fps, new[] { probe.Encoder }, _ => { }) != null;
            string encoderName = probe.Encoder == GpuEncoder.Nvenc ? "NVIDIA NVENC" : "AMD AMF";
            AppLog.Info($"Using {encoderName}. Desktop {probe.DesktopWidth}x{probe.DesktopHeight} at {DisplayInfo.PrimaryRefreshHz()} Hz. " +
                $"HEVC {(hevcAvailable ? "available" : "unavailable")}. AV1 {(av1Available ? "available" : "unavailable on this GPU")}.");

            VirtualPadManager? pad = null;
            if (!_options.NoPad)
            {
                pad = new VirtualPadManager(_remoteInput) { ExclusiveInput = _exclusiveInput };
                try
                {
                    pad.Initialize();
                }
                catch (VigemBusNotFoundException)
                {
                    pad.Dispose();
                    Fail("The ViGEmBus driver isn't installed. Install it, then press Start server.");
                    return;
                }
            }
            _pad = pad;

            // Sound starts when a phone connects and follows Windows' default output from then on,
            // so plugging headphones in or out never needs a restart.
            if (!_options.NoAudio) _audio = new AudioSource();
            int sampleRate = AudioCapture.OutputRate;

            uint pin = _options.Pin ?? (uint)RandomNumberGenerator.GetInt32(0, 1_000_000);
            var defaults = new StreamDefaults(_options.Codec, _options.MaxHeight, _options.Fps, _options.Bitrate,
                probe.DesktopWidth, probe.DesktopHeight, hevcAvailable, sampleRate, MouseEnabled: false, Av1Available: av1Available);

            _encoderName = encoderName;
            var sessions = new SessionManager((IPadSink?)pad ?? new NullPadSink(), pin,
                hello =>
                {
                    if (hello.AudioPort != 0) _audio?.EnsureStarted(); // retries if there was no device before
                    _pendingHello = hello; // acted on only once the session starts, so a wrong PIN changes nothing
                    return NegotiateWithPolicy(hello, defaults with { MouseEnabled = _remoteInput && pad != null });
                });
            var pipeline = new StreamPipeline(ffmpeg, probe.Encoder, _options.Output, _audio);

            sessions.PrefsHandler = prefs =>
            {
                // Newer phones choose the PC's overlay on its own; older ones had one switch, which the PC copied.
                if (prefs.Overlay is bool && prefs.SmoothPlayback is bool smooth) PhoneOptions?.Invoke(prefs.PcOverlayWanted, smooth);
                if (prefs.ThemeChanged && prefs.Theme < ThemeCount)
                {
                    PhoneTheme?.Invoke(prefs.Theme);
                    return prefs.Theme;
                }
                return (byte)(PcTheme?.Invoke() ?? 0);
            };
            sessions.InputModeHandler = together =>
            {
                ExclusiveInput = !together;
                PhoneExclusiveInput?.Invoke(!together);
            };
            sessions.PasswordRequired = () => Access?.Invoke()?.PasswordKey is { Length: > 0 };
            sessions.SessionStarted += OnSessionStarted;
            sessions.SessionEnded += OnSessionEnded;
            _sessions = sessions;
            _pipeline = pipeline;

            try
            {
                string identityPath = Path.Combine(Path.GetDirectoryName(AppLog.Folder)!, "host-identity.bin");
                _server = new UdpInputServer(_options.Port, sessions, HostIdentity.LoadOrCreate(identityPath));
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                Fail($"Port {_options.Port} is already in use. Close any other copy of the host, then press Start server.");
                return;
            }
            _server.Transport.Access = () => Access?.Invoke();
            _server.StartListening();

            _lastFrames = _lastBytes = 0;
            _statsTimer = new Timer(_ => ReportStats(), null, 1000, 1000);

            if (_remoteInput) WarnIfNotAdministrator();

            var addresses = LocalAddresses().ToArray();
            AppLog.Info($"Ready on UDP port {_options.Port}. PC address: {string.Join(", ", addresses.Select(a => a.Ip))}");

            lock (_gate)
            {
                Publish(new HostStatus(HostState.Waiting, Pin: pin.ToString("D6"), Addresses: addresses,
                    EncoderName: encoderName, ControllerEnabled: !_options.NoPad));
            }
        }
        catch (Exception ex)
        {
            Fail($"Couldn't start: {ex.Message}");
        }
    }

    /// <summary>
    /// Applies the active game's (or global) profile to the phone's request and plans the display.
    /// Runs for every Hello, including ones with a wrong PIN, so it must not change anything on the PC.
    /// </summary>
    private StreamParameters NegotiateWithPolicy(Protocol.Hello hello, StreamDefaults defaults)
    {
        SessionPolicy policy;
        try
        {
            policy = Policy?.Invoke() ?? new SessionPolicy(new StreamProfile(), new AutomationOptions(), null, null);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Couldn't read the stream profile, so the phone's settings are used: {ex.Message}");
            policy = new SessionPolicy(new StreamProfile(), new AutomationOptions(), null, null);
        }

        var resolved = ProfileResolver.Apply(hello, policy.Profile);
        var plan = SessionAutomation.Plan(policy.Automation, policy.StreamDisplay, _options.Output, defaults.DesktopWidth, defaults.DesktopHeight);
        int hz = plan.SwitchTo?.RefreshHz is > 0 and var switched ? switched
            : plan.DeviceName != null && DisplayControl.Current(plan.DeviceName) is { RefreshHz: > 1 } m ? m.RefreshHz
            : DisplayInfo.PrimaryRefreshHz();

        var p = StreamNegotiator.Negotiate(resolved.Hello, defaults with { DesktopWidth = plan.Width, DesktopHeight = plan.Height, DisplayHz = hz });
        _pendingPlan = (plan, policy, resolved.Notes);
        return p with { PlaybackHint = resolved.PlaybackHint, OutputIndex = plan.OutputIndex, ExtendedKeys = hello.SendsExtendedKeys,
            // Tell the phone which button confirms now: its own choice if it just sent one, otherwise the PC's.
            // Only phones that read the flags bit by bit get it (old ones test the byte for == 1).
            ConfirmWithB = hello.AcceptsPlaybackHint ? hello.ConfirmWithB ?? Input.ConfirmButtons.Swapped : null };
    }

    /// <summary>Ends the stream from the PC. The phone sees the video stop and closes the stream.</summary>
    public bool EndStream()
    {
        bool ended = _sessions?.EndCurrent() == true;
        if (ended) AppLog.Info("Stream ended from the PC.");
        return ended;
    }

    private void OnSessionStarted(SessionInfo s)
    {
        if (_pendingHello is { } hello)
        {
            _pendingHello = null;
            if (hello.ConfirmWithB is bool withB) PhoneConfirmChoice?.Invoke(withB);
            PhoneRequested?.Invoke(hello);
        }

        if (_pendingPlan is { } pending)
        {
            _pendingPlan = null;
            var (plan, policy, notes) = pending;
            _profileSource = policy.GameName != null ? $"{policy.GameName} profile" : policy.Profile.IsEmpty ? "Phone settings" : "Global profile";
            if (!policy.Profile.IsEmpty) AppLog.Info($"Stream profile: {_profileSource} ({policy.Profile.Describe()}).");
            foreach (var note in notes) AppLog.Warn(note);
            if (plan.Note != null) AppLog.Warn(plan.Note);
            try
            {
                Automation.Begin(plan, policy.Automation);
            }
            catch (Exception ex)
            {
                AppLog.Error($"Stream automation failed, so nothing was changed: {ex.Message}");
            }
            _automationSession = s;
        }

        _framesBelowTarget = 0;
        _secondsStreaming = 0;
        _sendErrorsAtStart = 0;
        var p = s.Parameters;
        AppLog.Info($"Phone connected: {s.Control.Address} ({p.Width}x{p.Height}, {p.Fps} FPS, {p.BitrateMbps} Mbps, {p.Codec}{(p.TenBit ? " 10-bit" : "")}, {p.Profile} mode, sound {(s.Audio.Port != 0 ? "on" : "off")})");
        if (p.Codec != p.RequestedCodec)
            AppLog.Warn($"The phone asked for {p.RequestedCodec}, but this GPU can't encode it, so the stream uses {p.Codec}.");

        int hz = DisplayInfo.PrimaryRefreshHz();
        if (hz > 0 && p.Fps == hz && p.RequestedFps > hz)
            AppLog.Warn($"The phone asked for {p.RequestedFps} FPS but your monitor is set to {hz} Hz, so the stream is limited to {hz}. Raise it in Windows display settings.");

        try
        {
            _pad?.AttachSession(s);
            if (_pad != null) AppLog.Info("Virtual Xbox controller connected.");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not create the virtual controller: {ex.Message}");
        }

        _lastFrames = _lastBytes = 0;
        if (_server?.Transport.HandshakeKeys is { } keys) _pipeline?.Start(s, keys, _server?.Socket);
        lock (_gate) Publish(Status with { State = HostState.Streaming, Session = s });
    }

    private void OnSessionEnded(SessionInfo s)
    {
        AppLog.Info($"Phone disconnected: {s.Control.Address}");
        try
        {
            _pad?.DetachSession(s);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not remove the virtual controller: {ex.Message}");
        }

        var pipeline = _pipeline;
        ThreadPool.QueueUserWorkItem(_ => pipeline?.Stop(s));

        if (ReferenceEquals(_automationSession, s))
        {
            _automationSession = null;
            Automation.End();
        }

        lock (_gate)
        {
            if (ReferenceEquals(Status.Session, s) && Status.State == HostState.Streaming)
                Publish(Status with { State = HostState.Waiting, Session = null });
        }
    }

    private void ReportStats()
    {
        var pipeline = _pipeline;
        if (pipeline == null || Status.State != HostState.Streaming) return;

        var (frames, bytes, sendErrors) = pipeline.ReadCounters();
        long frameDelta = frames - _lastFrames, byteDelta = bytes - _lastBytes;
        _lastFrames = frames;
        _lastBytes = bytes;

        if (frameDelta < 0 || byteDelta < 0) return;
        double mbps = byteDelta * 8 / 1e6;
        StatsUpdated?.Invoke(new StreamStats(frameDelta, mbps));

        if (Status.Session is not { } session) return;
        var p = session.Parameters;
        // The first seconds include encoder start-up, so they don't count as dropped frames.
        if (++_secondsStreaming == 3) _sendErrorsAtStart = sendErrors;
        if (_secondsStreaming > 3) _framesBelowTarget += Math.Max(0, p.Fps - 1 - frameDelta);

        long? silence = _server?.PhoneSilenceMs;
        var quality = silence switch { null or >= 2500 => ConnectionQuality.Lost, >= 700 => ConnectionQuality.Unstable, _ => ConnectionQuality.Good };
        Health = new StreamHealth(
            p.Codec switch { VideoCodec.Hevc => "HEVC", VideoCodec.Av1 => "AV1", _ => "H.264" },
            _encoderName ?? "—", p.Fps, frameDelta, mbps, _framesBelowTarget,
            Math.Max(0, sendErrors - _sendErrorsAtStart), silence, quality, _profileSource);
        HealthUpdated?.Invoke(Health);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (Status.State is not (HostState.Waiting or HostState.Streaming)) return;
        }
        ReleaseAll();
        lock (_gate) Publish(new HostStatus(HostState.Stopped, ControllerEnabled: !_options.NoPad));
        AppLog.Info("Server stopped.");
    }

    private void Fail(string problem)
    {
        AppLog.Error(problem);
        ReleaseAll();
        lock (_gate) Publish(new HostStatus(HostState.Failed, Problem: problem, ControllerEnabled: !_options.NoPad));
    }

    private void ReleaseAll()
    {
        _automationSession = null;
        try { Automation.End(); }
        catch (Exception ex) { AppLog.Warn($"Couldn't undo stream automation: {ex.Message}"); }
        Health = null;
        _statsTimer?.Dispose();
        _statsTimer = null;
        _server?.Dispose();
        _server = null;
        _pipeline?.Dispose();
        _pipeline = null;
        _audio?.Dispose();
        _audio = null;
        _pad?.Dispose();
        _pad = null;
        _sessions = null;
    }

    private void Publish(HostStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose() => ReleaseAll();

    private static IEnumerable<PcAddress> LocalAddresses() =>
        RankAddresses(NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address));

    /// <summary>Home-network addresses first, then VPN ranges. Unusable self-assigned ones are dropped.</summary>
    public static IEnumerable<PcAddress> RankAddresses(IEnumerable<IPAddress> addresses) => addresses
        .Select(a => a.GetAddressBytes())
        .Where(b => !(b[0] == 169 && b[1] == 254))
        .Select(b => new PcAddress(new IPAddress(b).ToString(), b[0] == 100 && b[1] is >= 64 and <= 127))
        .OrderBy(a => a.IsVpn);

    public static string? FindFfmpeg(string? explicitPath)
    {
        if (explicitPath != null) return File.Exists(explicitPath) ? explicitPath : null;

        string local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(local)) return local;

        // Development layout: <repo>/.tools/ffmpeg/bin/ffmpeg.exe
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, ".tools", "ffmpeg", "bin", "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}

public static class DisplayInfo
{
    private const int CurrentSettings = -1;

    /// <summary>The primary monitor's current refresh rate, or 0 if Windows won't say.</summary>
    public static int PrimaryRefreshHz()
    {
        var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        return EnumDisplaySettings(null, CurrentSettings, ref mode) && mode.dmDisplayFrequency > 1 ? (int)mode.dmDisplayFrequency : 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE devMode);
}
