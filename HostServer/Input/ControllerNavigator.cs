using System.Runtime.InteropServices;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Input;

public enum ChordAction { ShowLibrary, ToggleTelemetry, EndStream }

public enum NavCommand { Up, Down, Left, Right, Accept, Back, Details, Favorite, PreviousSection, NextSection, View, Menu, Guide }

/// <summary>
/// Pure chord logic: an action fires once when exactly its buttons have been held long enough,
/// and can't fire again until the buttons change.
/// </summary>
public sealed class ChordDetector
{
    public static readonly TimeSpan ShortHold = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan LongHold = TimeSpan.FromMilliseconds(1500);

    private PadButtons _held;
    private long _since;
    private bool _fired;

    public ChordAction? Update(PadButtons buttons, long nowMs, ChordSettings chords)
    {
        if (buttons != _held)
        {
            _held = buttons;
            _since = nowMs;
            _fired = false;
            return null;
        }
        if (_fired || buttons == PadButtons.None) return null;

        foreach (var (action, combo, hold) in new[]
        {
            (ChordAction.EndStream, chords.EndStream, LongHold), // safety: ending needs the longest hold
            (ChordAction.ShowLibrary, chords.ShowLibrary, ShortHold),
            (ChordAction.ToggleTelemetry, chords.ToggleTelemetry, ShortHold),
        })
        {
            if (combo == PadButtons.None || buttons != combo || nowMs - _since < hold.TotalMilliseconds) continue;
            _fired = true;
            return action;
        }
        return null;
    }
}

/// <summary>
/// Pure menu-navigation logic: button presses become commands, and a held direction repeats after
/// 300 ms, then every 90 ms, so long lists are quick to cross without overshooting short ones.
/// </summary>
public sealed class NavMapper
{
    /// <summary>Radial stick deadzone as a fraction of full tilt. Ignores worn-stick drift.</summary>
    public const double Deadzone = 0.22;
    public const int FirstRepeatMs = 300, FastestRepeatMs = 90;
    /// <summary>View, Menu or the Xbox button released within this, with no other button, counts as a tap (not a chord).</summary>
    public const int TapMaxMs = 600;

    private PadButtons _previous;
    private NavCommand? _heldDirection;
    private long _nextRepeat;
    private PadButtons _tapButton;
    private long _tapStart;

    /// <summary>
    /// False while something uses the left stick itself (panning a cover). The d-pad still moves focus.
    /// Set from the UI thread, read on the polling thread.
    /// </summary>
    public volatile bool StickNavigates = true;

    /// <summary>Applies the radial deadzone and rescales what's left to 0–1, so motion starts smoothly at the edge.</summary>
    public static (double X, double Y) ApplyDeadzone(short x, short y)
    {
        double fx = x / 32767.0, fy = y / 32767.0;
        double magnitude = Math.Sqrt(fx * fx + fy * fy);
        if (magnitude <= Deadzone) return (0, 0);
        double scaled = Math.Min(1, (magnitude - Deadzone) / (1 - Deadzone));
        return (fx / magnitude * scaled, fy / magnitude * scaled);
    }

    public List<NavCommand> Update(PadButtons buttons, short stickX, short stickY, long nowMs)
    {
        var commands = new List<NavCommand>();
        // While Back, Start or the Xbox button is held the buttons belong to a chord (or desktop mouse mode), not to the menu.
        bool chording = (buttons & (PadButtons.Back | PadButtons.Start | PadButtons.Guide)) != 0;
        var (sx, sy) = StickNavigates ? ApplyDeadzone(stickX, stickY) : (0, 0);
        bool stickActive = sx != 0 || sy != 0;
        bool vertical = Math.Abs(sy) >= Math.Abs(sx);

        NavCommand? direction = chording ? null
            : (buttons & PadButtons.DpadUp) != 0 || (stickActive && vertical && sy > 0) ? NavCommand.Up
            : (buttons & PadButtons.DpadDown) != 0 || (stickActive && vertical && sy < 0) ? NavCommand.Down
            : (buttons & PadButtons.DpadLeft) != 0 || (stickActive && !vertical && sx < 0) ? NavCommand.Left
            : (buttons & PadButtons.DpadRight) != 0 || (stickActive && !vertical && sx > 0) ? NavCommand.Right
            : null;

        if (direction != _heldDirection)
        {
            _heldDirection = direction;
            if (direction is { } d)
            {
                commands.Add(d);
                _nextRepeat = nowMs + FirstRepeatMs;
            }
        }
        else if (direction is { } d && nowMs >= _nextRepeat)
        {
            commands.Add(d);
            _nextRepeat = nowMs + FastestRepeatMs;
        }

        PadButtons pressed = buttons & ~_previous;
        if (!chording)
        {
            // A confirms and B goes back, or the other way round (Settings > Controller > Confirm with B).
            if ((pressed & ConfirmButtons.Accept) != 0) commands.Add(NavCommand.Accept);
            if ((pressed & ConfirmButtons.Cancel) != 0) commands.Add(NavCommand.Back);
            if ((pressed & PadButtons.X) != 0) commands.Add(NavCommand.Details);
            if ((pressed & PadButtons.Y) != 0) commands.Add(NavCommand.Favorite);
            if ((pressed & PadButtons.LeftShoulder) != 0) commands.Add(NavCommand.PreviousSection);
            if ((pressed & PadButtons.RightShoulder) != 0) commands.Add(NavCommand.NextSection);
        }

        // View, Menu and the Xbox button on their own are taps: they fire on release, and only if no chord was started.
        if (_tapButton == PadButtons.None && _previous == PadButtons.None && buttons is PadButtons.Back or PadButtons.Start or PadButtons.Guide)
        {
            _tapButton = buttons;
            _tapStart = nowMs;
        }
        else if (_tapButton != PadButtons.None && buttons != _tapButton)
        {
            if (buttons == PadButtons.None && nowMs - _tapStart <= TapMaxMs)
                commands.Add(_tapButton switch { PadButtons.Back => NavCommand.View, PadButtons.Start => NavCommand.Menu, _ => NavCommand.Guide });
            _tapButton = PadButtons.None;
        }

        _previous = buttons;
        return commands;
    }
}

/// <summary>
/// Reports a controller connecting or disconnecting only once the change has held for 300 ms, so a
/// flaky cable or a wireless pad waking up doesn't flash the badge or the toasts.
/// </summary>
public sealed class PresenceDebouncer
{
    public const int DebounceMs = 300;

    private bool _reported;
    private bool? _pending;
    private long _since;

    public bool Connected => _reported;

    /// <summary>Returns the new state when it changes, otherwise null.</summary>
    public bool? Update(bool connected, long nowMs)
    {
        if (connected == _reported)
        {
            _pending = null;
            return null;
        }
        if (_pending != connected)
        {
            _pending = connected;
            _since = nowMs;
            return null;
        }
        if (nowMs - _since < DebounceMs) return null;
        _reported = connected;
        _pending = null;
        return connected;
    }
}

public enum PadPower { Unknown, Wired, Empty, Low, Medium, Full }

/// <summary>The controller OmniDeck is listening to: the one used most recently.</summary>
public sealed record PadInfo(int Slot, PadPower Power, int Count);

/// <summary>Everything the controller reports right now, for the button tester. Sticks −1…1 raw (no deadzone), triggers 0…1.</summary>
public readonly record struct PadSnapshot(bool Connected, PadButtons Buttons, double LeftX, double LeftY, double RightX, double RightY, double LeftTrigger, double RightTrigger)
{
    public static readonly PadSnapshot Disconnected = new(false, PadButtons.None, 0, 0, 0, 0, 0, 0);

    /// <summary>Same picture to the eye: compared in 1% steps so stick noise doesn't redraw the tester.</summary>
    public bool LooksLike(PadSnapshot other) =>
        Connected == other.Connected && Buttons == other.Buttons &&
        Near(LeftX, other.LeftX) && Near(LeftY, other.LeftY) && Near(RightX, other.RightX) && Near(RightY, other.RightY) &&
        Near(LeftTrigger, other.LeftTrigger) && Near(RightTrigger, other.RightTrigger);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.01;
}

/// <summary>Analog state for one poll, after the deadzone: sticks −1…1 (up is positive), triggers 0…1.</summary>
public readonly record struct PadAnalog(double LeftX, double LeftY, double RightX, double RightY, double LeftTrigger, double RightTrigger, double Seconds)
{
    public bool IsIdle => LeftX == 0 && LeftY == 0 && RightX == 0 && RightY == 0 && LeftTrigger == 0 && RightTrigger == 0;
}

/// <summary>
/// Reads every Xbox-compatible controller through XInput (the phone's virtual pad included) to drive
/// the OmniDeck window and the shortcut chords. Reading is passive: games still receive the same
/// button presses as usual and no game process is touched. The only input it ever sends is desktop
/// mouse mode's ordinary mouse events, and only while no library game is in front.
/// </summary>
public sealed class ControllerNavigator : IDisposable
{
    private const int Slots = 4;
    private const uint Success = 0;
    private const double TriggerDeadzone = 0.12;

    private readonly Func<ChordSettings> _chords;
    private readonly Func<bool> _menuHasFocus;
    private readonly ChordDetector _chordDetector = new();
    private readonly NavMapper _nav = new();
    private readonly PresenceDebouncer _presence = new();
    private readonly DesktopMouseMapper _desktopMouse = new();
    private PadSnapshot _lastSnapshot = PadSnapshot.Disconnected;
    private bool _useEx = true;
    private readonly uint[] _packets = new uint[Slots];
    private readonly long[] _nextProbe = new long[Slots];
    private readonly long[] _lastUsed = new long[Slots];
    private readonly bool[] _connected = new bool[Slots];
    private readonly Thread _thread;
    private volatile bool _stop;
    private long _lastPoll, _nextBatteryCheck;
    private PadInfo? _reported;

    public ControllerNavigator(Func<ChordSettings> chords, Func<bool> menuHasFocus)
    {
        _chords = chords;
        _menuHasFocus = menuHasFocus;
        _thread = new Thread(Loop) { IsBackground = true, Name = "ControllerNavigator" };
        _thread.Start();
    }

    /// <summary>Raised on the polling thread.</summary>
    public event Action<ChordAction>? Chord;
    /// <summary>Raised on the polling thread, only while an OmniDeck window has focus.</summary>
    public event Action<NavCommand>? Navigate;
    /// <summary>Raised on the polling thread while a stick or trigger is held and an OmniDeck window has focus.</summary>
    public event Action<PadAnalog>? Analog;
    /// <summary>Raised on the polling thread when a controller connects, disconnects, or its battery level changes. Null: none left.</summary>
    public event Action<PadInfo?>? PadChanged;
    /// <summary>Raised on the polling thread when what the controller reports changes visibly. For the button tester.</summary>
    public event Action<PadSnapshot>? SnapshotChanged;

    /// <summary>
    /// Asked on the polling thread while the Xbox button is held: may desktop mouse mode act now?
    /// The window answers no while a library game is in front or the mode is off.
    /// </summary>
    public Func<bool>? DesktopMouseAllowed { get; set; }

    /// <summary>The last state seen, for a tester opening mid-press.</summary>
    public PadSnapshot Snapshot => _lastSnapshot;

    public bool Enabled { get; set; } = true;

    /// <summary>See <see cref="NavMapper.StickNavigates"/>.</summary>
    public bool StickNavigates { get => _nav.StickNavigates; set => _nav.StickNavigates = value; }

    public int ConnectedCount => _connected.Count(c => c);

    private void Loop()
    {
        try
        {
            while (!_stop)
            {
                Thread.Sleep(16);
                if (!Enabled) continue;
                try
                {
                    Poll(Environment.TickCount64);
                }
                catch (Exception ex) when (ex is not (DllNotFoundException or EntryPointNotFoundException))
                {
                    // This runs on its own thread: an unexpected error here would close the whole app.
                    // Log it (once a minute at most) and keep polling.
                    long now = Environment.TickCount64;
                    if (now - _lastPollError > 60_000)
                    {
                        _lastPollError = now;
                        AppLog.Warn($"Controller polling hit an error and carried on: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Warn("XInput isn't available, so controller navigation is off.");
        }
    }

    private long _lastPollError = -60_000;

    private void Poll(long now)
    {
        double seconds = _lastPoll == 0 ? 0.016 : Math.Min(0.1, (now - _lastPoll) / 1000.0);
        _lastPoll = now;
        PadButtons buttons = PadButtons.None;
        short lx = 0, ly = 0, rx = 0, ry = 0;
        byte lt = 0, rt = 0;
        for (int i = 0; i < Slots; i++)
        {
            // Asking an empty slot is slow, so empty slots are only checked every two seconds.
            if (!_connected[i] && now < _nextProbe[i]) continue;
            if (ReadState((uint)i, out var state) != Success)
            {
                _connected[i] = false;
                _nextProbe[i] = now + 2000;
                continue;
            }
            if (!_connected[i]) _lastUsed[i] = Math.Max(_lastUsed[i], 1);
            _connected[i] = true;
            if (state.dwPacketNumber != _packets[i])
            {
                _packets[i] = state.dwPacketNumber;
                _lastUsed[i] = now;
                InputActivity.Touch();
            }
            var pad = state.Gamepad;
            buttons |= (PadButtons)pad.wButtons;
            if (Math.Abs((int)pad.sThumbLX) > Math.Abs((int)lx)) lx = pad.sThumbLX;
            if (Math.Abs((int)pad.sThumbLY) > Math.Abs((int)ly)) ly = pad.sThumbLY;
            if (Math.Abs((int)pad.sThumbRX) > Math.Abs((int)rx)) rx = pad.sThumbRX;
            if (Math.Abs((int)pad.sThumbRY) > Math.Abs((int)ry)) ry = pad.sThumbRY;
            lt = Math.Max(lt, pad.bLeftTrigger);
            rt = Math.Max(rt, pad.bRightTrigger);
        }

        ReportPresence(now);
        ReportSnapshot(buttons, lx, ly, rx, ry, lt, rt);

        if (_chordDetector.Update(buttons, now, _chords()) is { } action) Chord?.Invoke(action);

        var (lsx, lsy) = NavMapper.ApplyDeadzone(lx, ly);
        var (rsx, rsy) = NavMapper.ApplyDeadzone(rx, ry);
        double ltv = Trigger(lt), rtv = Trigger(rt);

        // Desktop mouse mode first: a Guide hold that moved the mouse isn't also a Guide tap.
        bool guideUsed = _desktopMouse.UsedThisHold;
        bool guideHeld = (buttons & PadButtons.Guide) != 0;
        var mouse = _desktopMouse.Update(buttons, rsx, rsy, ltv, rtv, seconds, guideHeld && DesktopMouseAllowed?.Invoke() == true);
        if (mouse.Events.Count > 0) SecureDesktop.InputRoute.Send(mouse.Events);
        if (mouse.ToggleKeyboard) DesktopKeyboard.Toggle();

        var commands = _nav.Update(buttons, lx, ly, now);
        if (!_menuHasFocus()) return;
        foreach (var c in commands)
            if (c != NavCommand.Guide || !guideUsed) Navigate?.Invoke(c);

        if (_desktopMouse.Active) return; // the right stick and triggers are the mouse right now
        var analog = new PadAnalog(lsx, lsy, rsx, rsy, ltv, rtv, seconds);
        if (!analog.IsIdle) Analog?.Invoke(analog);
    }

    private void ReportSnapshot(PadButtons buttons, short lx, short ly, short rx, short ry, byte lt, byte rt)
    {
        if (SnapshotChanged == null) return;
        var snapshot = !_presence.Connected ? PadSnapshot.Disconnected
            : new PadSnapshot(true, buttons, lx / 32767.0, ly / 32767.0, rx / 32767.0, ry / 32767.0, lt / 255.0, rt / 255.0);
        if (snapshot.LooksLike(_lastSnapshot)) return;
        _lastSnapshot = snapshot;
        SnapshotChanged?.Invoke(snapshot);
    }

    /// <summary>XInputGetStateEx (ordinal 100) also reports the Xbox button; plain XInputGetState is the fallback.</summary>
    private uint ReadState(uint slot, out XINPUT_STATE state)
    {
        if (_useEx)
        {
            try
            {
                return XInputGetStateEx(slot, out state);
            }
            catch (EntryPointNotFoundException)
            {
                _useEx = false;
            }
        }
        return XInputGetState(slot, out state);
    }

    private static double Trigger(byte value)
    {
        double v = value / 255.0;
        return v <= TriggerDeadzone ? 0 : (v - TriggerDeadzone) / (1 - TriggerDeadzone);
    }

    /// <summary>Debounced connect/disconnect, plus the active pad's battery every ten seconds.</summary>
    private void ReportPresence(long now)
    {
        bool any = _connected.Any(c => c);
        bool? changed = _presence.Update(any, now);
        if (!_presence.Connected)
        {
            if (changed == false && _reported != null)
            {
                _reported = null;
                PadChanged?.Invoke(null);
            }
            return;
        }

        // Still "connected" while the disconnect is being debounced, but no slot may answer right now
        // (a wireless pad dropping out for a moment): keep what was last reported until one does.
        int slot = -1;
        for (int i = 0; i < Slots; i++)
            if (_connected[i] && (slot < 0 || _lastUsed[i] > _lastUsed[slot])) slot = i;
        if (slot < 0) return;
        PadPower power = _reported?.Slot == slot && now < _nextBatteryCheck ? _reported.Power : ReadPower(slot);
        if (_reported?.Slot != slot || now >= _nextBatteryCheck) _nextBatteryCheck = now + 10_000;
        var info = new PadInfo(slot, power, ConnectedCount);
        if (info != _reported)
        {
            _reported = info;
            PadChanged?.Invoke(info);
        }
    }

    private static PadPower ReadPower(int slot)
    {
        try
        {
            if (XInputGetBatteryInformation((uint)slot, 0 /* gamepad */, out var b) != Success) return PadPower.Unknown;
            return b.BatteryType switch
            {
                1 => PadPower.Wired,
                2 or 3 => b.BatteryLevel switch { 0 => PadPower.Empty, 1 => PadPower.Low, 2 => PadPower.Medium, _ => PadPower.Full },
                _ => PadPower.Unknown,
            };
        }
        catch (EntryPointNotFoundException)
        {
            return PadPower.Unknown;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(500);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger, bRightTrigger;
        public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint userIndex, out XINPUT_STATE state);

    [DllImport("xinput1_4.dll", EntryPoint = "#100")]
    private static extern uint XInputGetStateEx(uint userIndex, out XINPUT_STATE state);

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetBatteryInformation(uint userIndex, byte devType, out XINPUT_BATTERY_INFORMATION information);
}
