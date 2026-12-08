using System.Net;
using System.Security.Cryptography;
using RemoteGameStreamer.Host.Driver;

namespace RemoteGameStreamer.Host.Network;

public sealed record SessionInfo(IPEndPoint Control, IPEndPoint Video, IPEndPoint Audio, uint Token, StreamParameters Parameters);

/// <summary>
/// Socket-free session logic: PIN pairing, single-client ownership, stale-packet
/// rejection, and the safety watchdog that releases all inputs when the phone goes quiet.
/// </summary>
public sealed class SessionManager
{
    public const long InputTimeoutMs = 250;
    public const long SessionTimeoutMs = 3000;
    public const int MaxPinFailures = 5;
    public const long LockoutMs = 30_000;

    private readonly object _lock = new();
    private readonly IPadSink _pad;
    private readonly uint _pin;
    private readonly Func<Protocol.Hello, StreamParameters> _negotiate;
    private readonly Dictionary<IPAddress, (int Failures, long LockedUntil)> _failures = new();

    private SessionInfo? _session;
    private uint _lastSeq;
    private bool _anyInput;
    private bool _neutral = true;
    private long _lastPacketMs;
    private uint _lastKeyboardId;
    private bool _lastKeyboardAccepted;

    public event Action<SessionInfo>? SessionStarted;
    public event Action<SessionInfo>? SessionEnded;

    public SessionManager(IPadSink pad, uint pin, Func<Protocol.Hello, StreamParameters> negotiate)
    {
        _pad = pad;
        _pin = pin;
        _negotiate = negotiate;
    }

    public SessionManager(IPadSink pad, uint pin, StreamParameters parameters)
        : this(pad, pin, _ => parameters)
    {
    }

    /// <summary>
    /// Answers a phone's shared preferences with the theme both should use (the phone's when it changed there,
    /// otherwise the PC's). Raised on the network thread; may be retried, so it must be idempotent.
    /// </summary>
    public Func<Protocol.Prefs, byte>? PrefsHandler { get; set; }

    /// <summary>
    /// The phone chose its input mode: true keeps the virtual controller connected while its mouse and keyboard are
    /// used. Raised on the network thread; may be retried, so it must be idempotent.
    /// </summary>
    public Action<bool>? InputModeHandler { get; set; }

    public SessionInfo? Current { get { lock (_lock) return _session; } }

    /// <summary>Handles one datagram. Returns a reply to send to <paramref name="from"/>, or null.</summary>
    /// <summary>
    /// True while this PC has an access password. Then only the password opens it: the PIN is for PCs
    /// without one, like RustDesk's "use permanent password" mode.
    /// </summary>
    public Func<bool>? PasswordRequired { get; set; }

    /// <param name="passwordAccepted">The encrypted hello carried this PC's access password, so no PIN is needed.</param>
    public byte[]? HandleDatagram(ReadOnlySpan<byte> d, IPEndPoint from, long nowMs, bool passwordAccepted = false)
    {
        if (!Protocol.HasHeader(d)) return null;

        switch (d[2])
        {
            case Protocol.TypeHello when d.Length is Protocol.HelloSize or Protocol.HelloSize + Protocol.HelloExtraSize:
                return HandleHello(Protocol.ReadHello(d), from, nowMs, passwordAccepted);

            case Protocol.TypeInput when d.Length == Protocol.InputSize:
                HandleInput(d, from, nowMs);
                return null;

            case Protocol.TypeBye when d.Length == Protocol.ByeSize:
                HandleBye(Protocol.ReadToken(d), from);
                return null;

            case Protocol.TypeKeyboard when Protocol.IsValidKeyboard(d):
                return HandleKeyboard(d, from, nowMs);

            case Protocol.TypePing when d.Length == Protocol.PingSize:
                lock (_lock)
                {
                    if (_session is not { } s || !s.Control.Equals(from) || Protocol.ReadToken(d) != s.Token) return null;
                    _lastPacketMs = nowMs;
                }
                return Protocol.BuildPong(Protocol.ReadSeq(d));

            case Protocol.TypePrefs when d.Length == Protocol.PrefsSize:
                var prefs = Protocol.ReadPrefs(d);
                lock (_lock)
                {
                    if (_session is not { } s || !s.Control.Equals(from) || prefs.Token != s.Token) return null;
                    _lastPacketMs = nowMs;
                }
                // Outside the lock: the handler saves settings. Without one, there is nothing to share.
                return PrefsHandler is { } handler ? Protocol.BuildPrefsReply(handler(prefs)) : null;

            case Protocol.TypeInputMode when d.Length == Protocol.InputModeSize:
                var (modeToken, together) = Protocol.ReadInputMode(d);
                lock (_lock)
                {
                    if (_session is not { } s || !s.Control.Equals(from) || modeToken != s.Token) return null;
                    _lastPacketMs = nowMs;
                }
                InputModeHandler?.Invoke(together);
                return Protocol.BuildInputModeAck(together);

            default:
                return null;
        }
    }

    private byte[] HandleHello(Protocol.Hello hello, IPEndPoint from, long nowMs, bool passwordAccepted)
    {
        SessionInfo? ended = null, started = null;
        byte[] reply;
        var parameters = _negotiate(hello);

        lock (_lock)
        {
            if (_failures.TryGetValue(from.Address, out var f) && f.LockedUntil > nowMs)
                return Protocol.BuildWelcome(Protocol.WelcomeStatus.Locked, 0, parameters);

            bool pinRefused = !passwordAccepted && PasswordRequired?.Invoke() == true;
            if (!passwordAccepted && (hello.Pin != _pin || pinRefused))
            {
                int failures = (f.LockedUntil != 0 ? 0 : f.Failures) + 1;
                _failures[from.Address] = failures >= MaxPinFailures ? (0, nowMs + LockoutMs) : (failures, 0);
                AppLog.Warn(failures >= MaxPinFailures
                    ? $"Too many wrong PINs from {from.Address}. Locked out for {LockoutMs / 1000} seconds."
                    : hello.Pin == Protocol.PasswordPin ? $"Wrong password from {from.Address}."
                    : pinRefused ? $"{from.Address} tried the PIN, but this PC has a password: only the password connects."
                    : $"Wrong PIN from {from.Address}.");
                return Protocol.BuildWelcome(Protocol.WelcomeStatus.BadPin, 0, parameters);
            }

            _failures.Remove(from.Address);

            if (_session is { } s && !s.Control.Address.Equals(from.Address))
                return Protocol.BuildWelcome(Protocol.WelcomeStatus.Busy, 0, parameters);

            // Single-socket phones get video and audio on the socket they talk from (all that survives a router);
            // older phones on the separate ports they named. Audio port 0 still means "no sound".
            bool single = hello.WantsSingleSocket;
            parameters = parameters with { SingleSocket = single };
            var video = single ? from : new IPEndPoint(from.Address, hello.VideoPort);
            var audio = single ? (hello.AudioPort != 0 ? from : new IPEndPoint(from.Address, 0)) : new IPEndPoint(from.Address, hello.AudioPort);

            if (_session is { } same && same.Control.Equals(from) && same.Video.Equals(video) && same.Audio.Equals(audio))
            {
                // Our Welcome was lost and the client retried. Idempotent.
                return Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, same.Token, same.Parameters);
            }

            // Same phone reconnecting with new sockets replaces its old session.
            if (_session != null)
            {
                ended = _session;
                ReleaseInputs();
            }

            started = new SessionInfo(from, video, audio, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), parameters);
            _session = started;
            _anyInput = false;
            _lastSeq = 0;
            _lastKeyboardId = 0;
            _lastKeyboardAccepted = false;
            _lastPacketMs = nowMs;
            reply = Protocol.BuildWelcome(Protocol.WelcomeStatus.Ok, started.Token, parameters);
        }

        if (ended != null) SessionEnded?.Invoke(ended);
        SessionStarted?.Invoke(started);
        return reply;
    }

    private void HandleInput(ReadOnlySpan<byte> d, IPEndPoint from, long nowMs)
    {
        lock (_lock)
        {
            if (_session is not { } s || !s.Control.Equals(from) || Protocol.ReadToken(d) != s.Token) return;

            _lastPacketMs = nowMs;

            uint seq = Protocol.ReadSeq(d);
            if (_anyInput && seq <= _lastSeq) return; // late or duplicated UDP datagram

            _anyInput = true;
            _lastSeq = seq;
            _neutral = false;
            _pad.ProcessInputPacket(Protocol.ReadControllerState(d));
        }
    }

    /// <summary>The phone resends until acknowledged, so a repeated id is acknowledged but never typed twice.</summary>
    private byte[]? HandleKeyboard(ReadOnlySpan<byte> d, IPEndPoint from, long nowMs)
    {
        lock (_lock)
        {
            if (_session is not { } s || !s.Control.Equals(from) || Protocol.ReadToken(d) != s.Token) return null;

            _lastPacketMs = nowMs;

            uint id = Protocol.ReadSeq(d);
            if (id > _lastKeyboardId)
            {
                _lastKeyboardId = id;
                _lastKeyboardAccepted = _pad.TypeText(Protocol.ReadKeyboardText(d), Protocol.ReadKeyboardKey(d), Protocol.ReadKeyboardModifiers(d));
            }
            return Protocol.BuildKeyboardAck(id, _lastKeyboardAccepted);
        }
    }

    private void HandleBye(uint token, IPEndPoint from)
    {
        SessionInfo? ended = null;
        lock (_lock)
        {
            if (_session is { } s && s.Control.Equals(from) && s.Token == token)
            {
                ended = s;
                _session = null;
                ReleaseInputs();
            }
        }
        if (ended != null) SessionEnded?.Invoke(ended);
    }

    /// <summary>Ends the current stream from the PC side. The phone notices the video stop and disconnects.</summary>
    public bool EndCurrent()
    {
        SessionInfo? ended;
        lock (_lock)
        {
            ended = _session;
            if (ended == null) return false;
            _session = null;
            ReleaseInputs();
        }
        SessionEnded?.Invoke(ended);
        return true;
    }

    /// <summary>Milliseconds since the phone was last heard from, or null with no phone connected.</summary>
    public long? SilenceMs(long nowMs)
    {
        lock (_lock) return _session == null ? null : nowMs - _lastPacketMs;
    }

    /// <summary>Call regularly (about every 50 ms).</summary>
    public void Tick(long nowMs)
    {
        SessionInfo? ended = null;
        lock (_lock)
        {
            if (_session == null) return;
            long silence = nowMs - _lastPacketMs;

            if (silence >= InputTimeoutMs && !_neutral) ReleaseInputs();

            if (silence >= SessionTimeoutMs)
            {
                ended = _session;
                _session = null;
            }
        }
        if (ended != null) SessionEnded?.Invoke(ended);
    }

    private void ReleaseInputs()
    {
        _neutral = true;
        _pad.Neutralize();
    }
}
