using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Platform;

namespace RemoteGameStreamer.Host.Telemetry;

public sealed record TelemetrySnapshot(
    HardwareReading Hardware,
    string? GameName,
    FrameStats? Game,
    string GameFpsStatus,
    StreamHealth? Stream);

/// <summary>Gathers hardware, game and stream readings once a second for the Performance page and overlay.</summary>
public sealed class TelemetryService : IDisposable
{
    private readonly HostEngine _engine;
    private readonly PlaytimeTracker _tracker;
    private readonly PresentMonReader _presentMon = new();
    private readonly Timer _timer;
    private HardwareMonitor? _hardware;
    private int _viewers;
    private int _busy;
    private int _idleTicks;
    private const int IdleTicksBeforeRelease = 60;

    public TelemetryService(HostEngine engine, PlaytimeTracker tracker)
    {
        _engine = engine;
        _tracker = tracker;
        _timer = new Timer(_ => Tick(), null, 500, 1000);
    }

    /// <summary>Raised on a pool thread about once a second while anything is watching.</summary>
    public event Action<TelemetrySnapshot>? Updated;

    public TelemetrySnapshot? Latest { get; private set; }

    /// <summary>Call when a page or overlay starts showing readings; dispose the result when it stops.</summary>
    public IDisposable Watch()
    {
        Interlocked.Increment(ref _viewers);
        return new Viewer(this);
    }

    private sealed class Viewer(TelemetryService owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref owner._viewers);
        }
    }

    private void Tick()
    {
        if (Volatile.Read(ref _viewers) == 0)
        {
            _presentMon.Stop();
            // Nobody has looked for a minute: let go of the sensors, so a tray-only OmniDeck stays small.
            if (_hardware != null && ++_idleTicks >= IdleTicksBeforeRelease && Interlocked.Exchange(ref _busy, 1) == 0)
            {
                try
                {
                    _hardware.Dispose();
                    _hardware = null;
                }
                finally
                {
                    Volatile.Write(ref _busy, 0);
                }
            }
            return;
        }
        _idleTicks = 0;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            _hardware ??= new HardwareMonitor();
            var hw = _hardware.Sample();

            var game = _tracker.ActiveGame;
            var pids = game != null ? _tracker.PidsOf(game.Id) : Array.Empty<int>();
            if (pids.Count > 0)
            {
                int front = Win32.ForegroundProcessId();
                _presentMon.Watch(pids.Contains(front) ? front : pids[0]);
            }
            else
            {
                _presentMon.Stop();
            }

            var frames = pids.Count > 0 ? _presentMon.Take() : null;
            string status = pids.Count == 0 ? "No library game running" : _presentMon.Status;
            Latest = new TelemetrySnapshot(hw, game?.Name, frames, status, _engine.Status.State == HostState.Streaming ? _engine.Health : null);
            Updated?.Invoke(Latest);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Performance readings failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _presentMon.Dispose();
        _hardware?.Dispose();
    }
}
