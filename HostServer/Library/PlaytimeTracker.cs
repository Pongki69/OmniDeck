using System.IO;
using Microsoft.Win32.SafeHandles;
using RemoteGameStreamer.Host.Platform;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Library;

/// <summary>Remembers when anyone last used a controller, so the idle rule also sees phone and gamepad play.</summary>
public static class InputActivity
{
    private static long _lastTicks = Environment.TickCount64;

    public static void Touch() => Interlocked.Exchange(ref _lastTicks, Environment.TickCount64);

    public static TimeSpan Since => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastTicks));
}

/// <summary>What one game is doing at one poll.</summary>
public readonly record struct GameObservation(string GameId, bool Focused);

/// <summary>
/// Pure playtime bookkeeping: turns periodic "these games are running" observations into sessions.
/// Gaps longer than <see cref="MaxStep"/> (sleep, hibernate, a stalled poll) are not counted.
/// </summary>
public sealed class PlaytimeAccumulator
{
    public static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(30);

    private sealed class Open
    {
        public DateTime Start, LastSeen;
        public double ActiveSeconds, RunSeconds;
        public bool Streamed;
    }

    private readonly Dictionary<string, Open> _open = new();

    public IReadOnlyCollection<string> Running => _open.Keys;

    /// <summary>Returns the sessions of games that stopped since the last call, and the ids that started.</summary>
    public (List<(string GameId, PlaySession Session)> Ended, List<string> Started) Tick(
        DateTime now, IReadOnlyCollection<GameObservation> running, bool idle, bool streaming, TrackingRules rules)
    {
        var ended = new List<(string, PlaySession)>();
        var started = new List<string>();

        foreach (var obs in running)
        {
            if (!_open.TryGetValue(obs.GameId, out var s))
            {
                _open[obs.GameId] = new Open { Start = now, LastSeen = now, Streamed = streaming };
                started.Add(obs.GameId);
                continue;
            }

            var step = now - s.LastSeen;
            s.LastSeen = now;
            s.Streamed |= streaming;
            bool paused = (rules.PauseWhenUnfocused && !obs.Focused) || (rules.PauseWhenIdle && idle);
            bool counted = step > TimeSpan.Zero && step <= MaxStep; // a longer gap is sleep or a stalled poll
            if (counted) s.RunSeconds += step.TotalSeconds;
            if (!paused && counted) s.ActiveSeconds += step.TotalSeconds;
        }

        foreach (var id in _open.Keys.Except(running.Select(r => r.GameId)).ToList())
        {
            ended.Add((id, Close(id, _open[id])));
            _open.Remove(id);
        }
        return (ended, started);
    }

    /// <summary>Sessions still running, as they stand now, so Stats include the game being played.</summary>
    public List<(string GameId, PlaySession Session)> Snapshot() =>
        _open.Select(kv => (kv.Key, Close(kv.Key, kv.Value))).ToList();

    /// <summary>Closes every open session, for example when OmniDeck exits.</summary>
    public List<(string GameId, PlaySession Session)> CloseAll()
    {
        var all = _open.Select(kv => (kv.Key, Close(kv.Key, kv.Value))).ToList();
        _open.Clear();
        return all;
    }

    private static PlaySession Close(string id, Open s) => new()
    {
        Start = s.Start,
        End = s.LastSeen,
        ActiveSeconds = (long)Math.Round(s.ActiveSeconds),
        RunSeconds = (long)Math.Round(s.RunSeconds),
        Streamed = s.Streamed,
    };
}

/// <summary>
/// Watches for library games running (however they were started), records playtime, and knows which game
/// is "active" for stream profiles and automation.
///
/// Event-driven and anti-cheat safe:
/// <list type="bullet">
/// <item>Windows reports every change of the window in front (<see cref="ForegroundHook"/>: SetWinEventHook,
/// out of context, so nothing is injected anywhere). The owner's program path is read with
/// PROCESS_QUERY_LIMITED_INFORMATION and QueryFullProcessImageName, the same right Task Manager uses. Never
/// PROCESS_VM_READ, PROCESS_ALL_ACCESS or debug privileges.</item>
/// <item>On each switch the time since the last switch (<c>_lastSwitch</c>) goes to the program that was in front
/// (<c>_currentExe</c>), unless that wasn't a game or nobody touched the PC (GetLastInputInfo).</item>
/// <item>A game seen in front is watched through that same limited handle until it exits; a light 10-second check
/// looks only at those few handles, never the whole process list.</item>
/// <item>The whole process list is read once, at start-up, to pick up games that were already open.</item>
/// </list>
/// </summary>
public sealed class PlaytimeTracker : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(3);

    private readonly GameLibrary _library;
    private readonly Func<TrackingRules> _rules;
    private readonly Func<bool> _streaming;
    private readonly PlaytimeAccumulator _acc = new();
    /// <summary>Game processes being watched: pid → game and the limited handle that tells when it exits.</summary>
    private readonly Dictionary<int, (string GameId, SafeProcessHandle Handle)> _watched = new();
    private readonly Dictionary<string, int[]> _pids = new();
    private readonly List<string> _startOrder = new();
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly ForegroundHook? _hook;
    private (string Id, DateTime At)? _launched;
    private int _foregroundPid;
    private string? _currentExe;
    private DateTime _lastSwitch = DateTime.Now;
    private bool _disposed;

    public PlaytimeTracker(GameLibrary library, Func<TrackingRules> rules, Func<bool> streaming, bool watchForeground = true)
    {
        _library = library;
        _rules = rules;
        _streaming = streaming;
        _timer = new Timer(_ => Safely(Check), null, Timeout.Infinite, Timeout.Infinite);
        if (watchForeground)
        {
            _hook = new ForegroundHook();
            _hook.ForegroundChanged += pid => Safely(() => OnForeground(pid));
        }
        ThreadPool.QueueUserWorkItem(_ => Safely(() =>
        {
            ScanRunning(); // games already open before OmniDeck started
            OnForeground(Win32.ForegroundProcessId());
            _timer.Change(CheckInterval, CheckInterval);
        }));
    }

    /// <summary>Raised on a background thread when a game starts (true) or stops (false).</summary>
    public event Action<GameEntry, bool>? GameRunningChanged;

    /// <summary>The game being played: the most recently started library game that is running,
    /// or one just launched from the library that hasn't shown up yet.</summary>
    public GameEntry? ActiveGame
    {
        get
        {
            lock (_gate)
            {
                string? id = _startOrder.LastOrDefault();
                if (id == null && _launched is { } l && DateTime.Now - l.At < LaunchGrace) id = l.Id;
                return id == null ? null : _library.Find(id);
            }
        }
    }

    public IReadOnlyList<int> PidsOf(string gameId)
    {
        lock (_gate) return _pids.TryGetValue(gameId, out var p) ? p : Array.Empty<int>();
    }

    /// <summary>Sessions of games running right now, so far.</summary>
    public List<(string GameId, PlaySession Session)> OpenSessions()
    {
        lock (_gate) return _acc.Snapshot();
    }

    public bool IsRunning(string gameId)
    {
        lock (_gate) return _startOrder.Contains(gameId);
    }

    /// <summary>The program in front, as last reported by Windows (null before the first report or when it couldn't be read).</summary>
    public string? CurrentExe
    {
        get { lock (_gate) return _currentExe; }
    }

    /// <summary>True when the window in front belongs to a running library game (checked live).</summary>
    public bool GameInForeground()
    {
        int front = Win32.ForegroundProcessId();
        lock (_gate) return _watched.ContainsKey(front);
    }

    /// <summary>
    /// Call when the library starts a game, so its profile applies before the process appears. A game that
    /// opens behind its launcher is picked up by a few one-off looks over the next minute.
    /// </summary>
    public void NoteLaunched(string gameId)
    {
        lock (_gate) _launched = (gameId, DateTime.Now);
        foreach (int seconds in new[] { 5, 20, 60 })
            _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => Safely(() =>
            {
                bool seen;
                lock (_gate) seen = _startOrder.Contains(gameId);
                if (!seen) ScanRunning(gameId);
            }), TaskScheduler.Default);
    }

    private static void Safely(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Playtime tracking error: {ex.Message}");
        }
    }

    private GameEntry[] TrackableGames() => _library.Snapshot().Where(g => g.ExePath != null || g.InstallDir != null).ToArray();

    /// <summary>Windows says a different window is in front.</summary>
    private void OnForeground(int pid)
    {
        if (pid == Environment.ProcessId || pid <= 4) pid = 0; // OmniDeck itself, or the desktop / system
        string? path = pid != 0 ? Win32.ProcessImagePath(pid) : null;
        var game = path != null ? TrackableGames().FirstOrDefault(g => Matches(g, path)) : null;

        lock (_gate)
        {
            if (_disposed) return;
            if (pid == _foregroundPid && path == _currentExe) return; // same window restored, nothing changed
            if (game != null) Watch(pid, game.Id);
        }
        // Credit the time since the last switch to the program that was in front until now...
        Check();
        // ...then the newly focused one starts its own stretch.
        lock (_gate)
        {
            _foregroundPid = pid;
            _currentExe = path;
            _lastSwitch = DateTime.Now;
        }
    }

    /// <summary>Starts watching a game's process (call under <see cref="_gate"/>).</summary>
    private void Watch(int pid, string gameId)
    {
        if (_watched.ContainsKey(pid)) return;
        if (Win32.OpenForQuery(pid) is { } handle) _watched[pid] = (gameId, handle);
    }

    /// <summary>One read of the process list, for games already running (at start-up, or after a launch).</summary>
    private void ScanRunning(string? onlyGameId = null)
    {
        var games = TrackableGames().Where(g => onlyGameId == null || g.Id == onlyGameId).ToArray();
        if (games.Length == 0) return;
        int self = Environment.ProcessId;
        var found = new List<(int Pid, string GameId)>();
        foreach (var (pid, _) in Win32.Processes())
        {
            if (pid == self || pid <= 4) continue;
            if (Win32.ProcessImagePath(pid) is not { } path) continue;
            if (games.FirstOrDefault(g => Matches(g, path)) is { } g) found.Add((pid, g.Id));
        }
        if (found.Count == 0) return;
        lock (_gate)
            foreach (var (pid, id) in found) Watch(pid, id);
        Check();
    }

    private readonly object _checkGate = new();

    /// <summary>
    /// Brings the books up to now: drops exited game processes, then credits the time since the last check
    /// with the focus that held during it. Runs on each foreground switch and every 10 seconds.
    /// </summary>
    private void Check()
    {
        // One check at a time, in order: a switch waits for a running 10-second check instead of being skipped,
        // so the stretch before the switch is always credited to the program that was in front.
        lock (_checkGate) CheckCore();
    }

    private void CheckCore()
    {
        var rules = _rules();
        var idleFor = Min(Win32.SinceLastInput(), InputActivity.Since);
        bool idle = idleFor > TimeSpan.FromMinutes(Math.Max(1, rules.IdleMinutes));

        List<(string GameId, PlaySession Session)> ended;
        List<string> started;
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var pid in _watched.Where(kv => !Win32.IsRunning(kv.Value.Handle)).Select(kv => kv.Key).ToList())
            {
                _watched[pid].Handle.Dispose();
                _watched.Remove(pid);
            }
            var running = _watched.GroupBy(kv => kv.Value.GameId).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToArray());
            var obs = running.Select(kv => new GameObservation(kv.Key, kv.Value.Contains(_foregroundPid))).ToArray();
            (ended, started) = _acc.Tick(DateTime.Now, obs, idle, _streaming(), rules);
            _pids.Clear();
            foreach (var kv in running) _pids[kv.Key] = kv.Value;
            foreach (var id in started)
            {
                _startOrder.Add(id);
                if (_launched?.Id == id) _launched = null;
            }
            foreach (var (id, _) in ended) _startOrder.Remove(id);
        }

        foreach (var (id, session) in ended)
        {
            _library.RecordSession(id, session);
            if (_library.Find(id) is { } g)
            {
                AppLog.Info($"{g.Name} closed after {GameEntry.FormatPlaytime(session.ActiveSeconds)} of play.");
                GameRunningChanged?.Invoke(g, false);
            }
        }
        foreach (var id in started)
        {
            if (_library.Find(id) is not { } g) continue;
            _library.Update(id, e => e.LastPlayed = DateTime.Now);
            AppLog.Info($"{g.Name} is running.");
            GameRunningChanged?.Invoke(g, true);
        }
    }

    public static bool Matches(GameEntry g, string path)
    {
        if (g.ExePath != null && string.Equals(g.ExePath, path, StringComparison.OrdinalIgnoreCase)) return true;
        // A launcher sitting inside the game's folder isn't the game: waiting in it is neither playtime nor "in game".
        if (g.InstallDir == null || (g.LauncherPath != null && string.Equals(g.LauncherPath, path, StringComparison.OrdinalIgnoreCase))) return false;
        string dir = Path.TrimEndingDirectorySeparator(g.InstallDir) + Path.DirectorySeparatorChar;
        return path.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    public void Dispose()
    {
        _hook?.Dispose(); // UnhookWinEvent, on the hook's own thread
        _timer.Dispose();
        List<(string GameId, PlaySession Session)> open;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            open = _acc.CloseAll();
            foreach (var (_, w) in _watched) w.Handle.Dispose();
            _watched.Clear();
        }
        foreach (var (id, session) in open) _library.RecordSession(id, session);
    }
}
