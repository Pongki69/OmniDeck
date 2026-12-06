using System.IO;
using System.IO.Pipes;
using RemoteGameStreamer.Host.Input;

namespace RemoteGameStreamer.Host.SecureDesktop;

public enum HelperStatus
{
    /// <summary>The helper service isn't installed (installing needs administrator approval).</summary>
    NotInstalled,
    /// <summary>Installed but the service isn't running.</summary>
    Stopped,
    /// <summary>The service runs but its agent hasn't answered yet (for example while Windows signs in).</summary>
    Starting,
    /// <summary>The helper refuses this copy of OmniDeck: it changed since an administrator approved it (usually after an update).</summary>
    NeedsApproval,
    /// <summary>Connected: UAC prompts and the lock screen will be shown and can be answered from the phone.</summary>
    Ready,
}

/// <summary>
/// OmniDeck's side of the secure desktop helper. Keeps a connection to the agent in this Windows
/// session, tracks which desktop has input, and hands it capture and input while a UAC prompt or the
/// lock screen is up. Without the helper everything still works as before, and OmniDeck can at least
/// tell that the secure desktop is showing.
/// </summary>
public sealed class SecureDesktopClient : IDisposable
{
    public static SecureDesktopClient? Current { get; private set; }

    private readonly CancellationTokenSource _stop = new();
    private readonly object _writeLock = new();
    private StreamWriter? _writer;
    private volatile bool _connected, _secure, _blockedFallback, _captureRunning;
    private volatile HelperStatus _status = HelperStatus.NotInstalled;
    private string? _desktopName;

    /// <summary>Status, secure desktop or capture changed. Raised on a background thread.</summary>
    public event Action? Changed;

    public HelperStatus Status => _status;
    public bool IsConnected => _connected;
    public string? DesktopName => _connected ? _desktopName : null;
    public string? LastError { get; private set; }

    /// <summary>True while a UAC prompt, the lock screen or another secure desktop has input.</summary>
    public bool SecureActive => _connected ? _secure : _blockedFallback;

    /// <summary>True from a successful <see cref="TryStartCapture"/> until the agent says capture ended.</summary>
    public bool CaptureRunning => _connected && _captureRunning;

    public static SecureDesktopClient Start()
    {
        Current?.Dispose();
        var client = new SecureDesktopClient();
        Current = client;
        new Thread(client.Loop) { IsBackground = true, Name = "SecureDesktopClient" }.Start();
        return client;
    }

    /// <summary>Asks the helper to capture the secure desktop into OmniDeck's loopback port.</summary>
    public bool TryStartCapture(CaptureRequest request)
    {
        if (request.Problem != null || !_connected || !_secure) return false;
        _captureRunning = Send(new HelperMessage { Type = HelperMessage.Capture, Request = request });
        return _captureRunning;
    }

    public void StopCapture()
    {
        if (!_captureRunning) return;
        _captureRunning = false;
        Send(new HelperMessage { Type = HelperMessage.StopCapture });
    }

    /// <summary>
    /// Sends input through the helper when, and only when, the secure desktop has input and the helper is
    /// connected. False means the caller should send it normally.
    /// </summary>
    public bool TryInject(IReadOnlyList<InjectedInput> events)
    {
        if (!_connected || events.Count == 0) return false;
        if (_secure)
        {
            if (events.Any(e => !e.IsValid)) return true; // swallowed: never fall back to typing it on the wrong desktop
            return Send(new HelperMessage { Type = HelperMessage.Input, Events = events.ToArray() });
        }
        // A window running as administrator (Task Manager, Registry Editor…) ignores input from a normal app.
        // The helper's agent may send it there; it checks the window again itself.
        if (!InputRoute.TargetIsElevated() || events.Any(e => !e.IsValid)) return false;
        return Send(new HelperMessage { Type = HelperMessage.Input, Events = events.ToArray() });
    }

    private bool Send(HelperMessage message)
    {
        lock (_writeLock)
        {
            if (_writer == null) return false;
            try
            {
                _writer.WriteLine(HelperProtocol.Serialize(message));
                _writer.Flush();
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    private void Loop()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                uint? state = Native.ServiceState(HelperProtocol.ServiceName);
                SetStatus(state switch
                {
                    null => HelperStatus.NotInstalled,
                    Native.ServiceRunning => _status == HelperStatus.NeedsApproval ? HelperStatus.NeedsApproval : HelperStatus.Starting,
                    _ => HelperStatus.Stopped,
                });
                if (state == Native.ServiceRunning) Converse(token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or ObjectDisposedException)
            {
                LastError = ex.Message;
            }
            finally
            {
                Disconnect();
            }

            // Between attempts, watch the desktop the plain way so streaming can still say a prompt is up.
            // After a refusal, wait longer: nothing changes until someone approves this copy.
            int waitMs = _status == HelperStatus.NeedsApproval ? 10_000 : 2_000;
            for (int waited = 0; waited < waitMs && !token.IsCancellationRequested; waited += 250)
            {
                PollFallback();
                if (token.WaitHandle.WaitOne(250)) return;
            }
        }
    }

    private void PollFallback()
    {
        bool blocked = Native.InputDesktopBlocked();
        if (blocked == _blockedFallback) return;
        _blockedFallback = blocked;
        Raise();
    }

    private void Converse(CancellationToken token)
    {
        using var pipe = new NamedPipeClientStream(".", HelperProtocol.PipeName(Native.CurrentSession), PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect(1000);
        }
        catch (TimeoutException)
        {
            return; // agent not up yet in this session
        }

        // Only talk to the helper's own copy, from the administrators-only folder: a program that grabbed the
        // pipe name first must not receive what's typed on a UAC prompt.
        if (!IsGenuineAgent(pipe))
        {
            LastError = "Something other than the helper answered. OmniDeck didn't connect.";
            HelperLog.Write("Client: refused a pipe server that isn't the helper's agent.");
            return;
        }

        using var reader = new StreamReader(pipe);
        lock (_writeLock) _writer = new StreamWriter(pipe) { AutoFlush = false, NewLine = "\n" };
        using var registration = token.Register(() => { try { pipe.Dispose(); } catch (IOException) { } });

        while (!token.IsCancellationRequested)
        {
            string? line = reader.ReadLine();
            if (line == null) return;
            var message = HelperProtocol.Parse(line);
            if (message == null) continue;
            switch (message.Type)
            {
                case HelperMessage.Hello:
                case HelperMessage.Desktop:
                    _desktopName = message.DesktopName;
                    _secure = message.Secure ?? HelperMessage.IsSecure(message.DesktopName);
                    if (!_secure) _captureRunning = false;
                    _connected = true;
                    LastError = null;
                    SetStatus(HelperStatus.Ready);
                    Raise();
                    break;
                case HelperMessage.Refused:
                    LastError = message.Error;
                    SetStatus(HelperStatus.NeedsApproval);
                    return;
                case HelperMessage.CaptureEnded:
                    _captureRunning = false;
                    if (!string.IsNullOrEmpty(message.Error)) LastError = message.Error;
                    Raise();
                    break;
            }
        }
    }

    private static bool IsGenuineAgent(NamedPipeClientStream pipe)
    {
        if (!Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid)) return false;
        string? path = Native.ProcessImagePath(pid);
        string expected = Path.Combine(HelperProtocol.HelperFolder, "OmniDeck.exe");
        return path != null && string.Equals(Path.GetFullPath(path), expected, StringComparison.OrdinalIgnoreCase)
            && Native.SessionOf(pid) == Native.CurrentSession;
    }

    private void Disconnect()
    {
        bool was = _connected;
        lock (_writeLock) _writer = null;
        _connected = false;
        _secure = false;
        _captureRunning = false;
        if (_status == HelperStatus.Ready) _status = HelperStatus.Starting;
        if (was) Raise();
    }

    private void SetStatus(HelperStatus status)
    {
        if (_status == status) return;
        _status = status;
        Raise();
    }

    private void Raise()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Secure desktop status handler failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Current == this) Current = null;
        _stop.Cancel();
    }
}
