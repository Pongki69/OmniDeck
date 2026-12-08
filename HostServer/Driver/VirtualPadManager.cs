using System.Runtime.InteropServices;
using System.Threading.Channels;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.SecureDesktop;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using RemoteGameStreamer.Host.Network;

namespace RemoteGameStreamer.Host.Driver;

public interface IPadSink
{
    void ProcessInputPacket(ControllerStatePacket packet);

    /// <summary>Releases every button, centers sticks, and lets go of held mouse buttons.</summary>
    void Neutralize();

    /// <summary>Queues text, then an optional special key, for the focused window. False if keyboard input is off.</summary>
    bool TypeText(string text, byte key, byte modifiers = 0);
}

/// <summary>Works out which mouse buttons changed, so a held button is one press rather than 200/s.</summary>
public static class MouseEdges
{
    public const uint LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;

    public static uint Flags(byte previous, byte current)
    {
        uint flags = 0;
        if (((previous ^ current) & 1) != 0) flags |= (current & 1) != 0 ? LeftDown : LeftUp;
        if (((previous ^ current) & 2) != 0) flags |= (current & 2) != 0 ? RightDown : RightUp;
        return flags;
    }
}

/// <summary>Virtual Xbox 360 pad through ViGEmBus, plus SendInput for touchpad mode and typed text.</summary>
public sealed class VirtualPadManager : IPadSink, IDisposable
{
    private const uint MouseMove = 0x0001;
    private const int KeyIntervalMs = 20; // 50 keys/s at most, well inside a normal keyboard's report rate

    private readonly record struct TypingJob(string Text, byte Key, byte Modifiers, int Generation);

    private ViGEmClient? _client;
    private IXbox360Controller? _controller;
    private ControllerStatePacket _last;
    private bool _hasLast;
    private byte _mouseButtons;
    private readonly object _sync = new();
    private bool _mouseEnabled;
    private object? _owner;
    private bool _padHidden, _toldHidden;

    /// <summary>
    /// One input at a time: mouse or keyboard from the phone unplugs the virtual controller, so games that
    /// show pad or keyboard prompts (and some that take only one) see a keyboard-and-mouse player; the next
    /// controller input plugs it back in, and the phone's mouse is ignored while the controller is in use.
    /// </summary>
    public bool ExclusiveInput
    {
        get => _exclusive;
        set
        {
            lock (_sync)
            {
                _exclusive = value;
                // Both together from now on: a controller unplugged for the mouse comes straight back.
                if (!value && _padHidden) ShowPadLocked();
            }
        }
    }

    private volatile bool _exclusive = true;

    /// <summary>The controller was unplugged (false) or plugged back in (true) because the input in use changed. Raised under the pad lock: keep it short.</summary>
    public event Action<bool>? ControllerShownChanged;

    private readonly Channel<TypingJob> _typing = Channel.CreateUnbounded<TypingJob>(new UnboundedChannelOptions { SingleReader = true });
    private int _typingGeneration;

    public VirtualPadManager(bool mouseEnabled)
    {
        _mouseEnabled = mouseEnabled;
        _ = Task.Run(TypeLoopAsync);
    }

    /// <summary>Switches mouse and keyboard from the phone on or off. Turning off applies immediately.</summary>
    public void SetRemoteInput(bool allowed)
    {
        lock (_sync)
        {
            if (!allowed)
            {
                ApplyMouse(0, 0, 0);
                CancelTypingLocked();
            }
            _mouseEnabled = allowed;
        }
    }

    public bool TypeText(string text, byte key, byte modifiers = 0)
    {
        lock (_sync)
        {
            if (!_mouseEnabled) return false;
            if (ExclusiveInput) HidePadLocked();
            _typing.Writer.TryWrite(new TypingJob(text, key, modifiers, _typingGeneration));
            return true;
        }
    }

    private void CancelTypingLocked() => Interlocked.Increment(ref _typingGeneration);

    private async Task TypeLoopAsync()
    {
        await foreach (var job in _typing.Reader.ReadAllAsync())
        {
            bool Current() => Volatile.Read(ref _typingGeneration) == job.Generation;

            // Ctrl+C and friends: one character with modifiers is a shortcut, not text.
            if (job.Modifiers != 0 && job.Key == Protocol.KeyNone && job.Text.Length <= 1)
            {
                if (!Current()) continue;
                ushort vk = job.Text.Length == 1 ? CharToVk(job.Text[0]) : (ushort)0;
                if (job.Text.Length == 1 && vk == 0) continue; // no key for that character on this layout
                Deliver(KeyMap.Combo(job.Modifiers, vk, extended: false, ScanOf));
                await Task.Delay(KeyIntervalMs);
                continue;
            }

            foreach (char c in job.Text)
            {
                if (!Current()) break;
                if (char.IsControl(c)) continue;
                Deliver(KeyMap.Text(c.ToString()));
                await Task.Delay(KeyIntervalMs);
            }

            if (job.Key != Protocol.KeyNone && Current() && KeyMap.ForKey(job.Key) is { } key)
            {
                Deliver(KeyMap.Combo(job.Modifiers, key.Vk, key.Extended, ScanOf));
                await Task.Delay(KeyIntervalMs);
            }
        }
    }

    /// <summary>To the secure desktop helper while a UAC prompt or the lock screen is up, otherwise to this desktop.</summary>
    private static void Deliver(IReadOnlyList<InjectedInput> events) => InputRoute.Send(events);

    private static ushort ScanOf(ushort vk) => (ushort)MapVirtualKeyW(vk, 0 /* MAPVK_VK_TO_VSC */);

    /// <summary>The key that types <paramref name="c"/> on the current layout, or 0. Letters map to A to Z.</summary>
    private static ushort CharToVk(char c)
    {
        short result = VkKeyScanW(char.ToLowerInvariant(c));
        return result == -1 ? (ushort)0 : (ushort)(result & 0xFF);
    }

    /// <summary>Opens the driver. The controller itself only exists during a session.</summary>
    /// <exception cref="Nefarius.ViGEm.Client.Exceptions.VigemBusNotFoundException">Driver not installed.</exception>
    public void Initialize() => _client = new ViGEmClient();

    /// <summary>Plugs in the virtual controller for this session.</summary>
    public void AttachSession(object owner)
    {
        lock (_sync)
        {
            _owner = owner;
            _padHidden = _toldHidden = false;
            if (_controller != null)
            {
                ReleaseLocked();
                return;
            }

            var controller = _client!.CreateXbox360Controller();
            controller.AutoSubmitReport = false; // otherwise every Set* call is a separate driver report
            controller.Connect();
            _controller = controller;
            _hasLast = false;
        }
    }

    /// <summary>Unplugs the controller, unless a newer session has already taken it over.</summary>
    public void DetachSession(object owner)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_owner, owner)) return;
            _owner = null;
            CancelTypingLocked(); // nothing left in the queue may be typed after the phone has gone
            DisconnectLocked();
            _padHidden = false;
        }
    }

    public void ProcessInputPacket(ControllerStatePacket p)
    {
        lock (_sync)
        {
            bool mouse = _mouseEnabled && (p.MouseDeltaX != 0 || p.MouseDeltaY != 0 || p.MouseButtons != 0);
            if (ExclusiveInput && _owner != null)
            {
                bool pad = !IsNeutral(p);
                if (pad && _padHidden) ShowPadLocked();
                else if (mouse && !pad) HidePadLocked();
                // The controller is in use: a stray touch on the mouse area must not make the game switch.
                if (pad) mouse = false;
            }
            ApplyController(p);
            if (mouse || _mouseButtons != 0) ApplyMouse(mouse ? p.MouseDeltaX : (short)0, mouse ? p.MouseDeltaY : (short)0, mouse ? p.MouseButtons : (byte)0);
        }
    }

    /// <summary>Sticks inside a small dead zone, triggers barely pressed and no buttons: what an idle pad (touch or physical) sends.</summary>
    public static bool IsNeutral(in ControllerStatePacket p)
    {
        const int StickDeadZone = 7000, TriggerDeadZone = 30;
        return p.Buttons == 0 && p.LeftTrigger < TriggerDeadZone && p.RightTrigger < TriggerDeadZone
            && Math.Abs((int)p.ThumbLX) < StickDeadZone && Math.Abs((int)p.ThumbLY) < StickDeadZone
            && Math.Abs((int)p.ThumbRX) < StickDeadZone && Math.Abs((int)p.ThumbRY) < StickDeadZone;
    }

    private void HidePadLocked()
    {
        if (_padHidden || _controller == null) return;
        DisconnectLocked();
        _padHidden = true;
        if (!_toldHidden)
        {
            _toldHidden = true;
            AppLog.Info("Mouse or keyboard in use: the virtual controller is unplugged so games switch to them. It comes back with the next controller input.");
        }
        ControllerShownChanged?.Invoke(false);
    }

    private void ShowPadLocked()
    {
        if (!_padHidden || _client == null || _owner == null) return;
        _padHidden = false;
        if (_mouseButtons != 0) ApplyMouse(0, 0, 0); // let go of a held click before the pad takes over
        var controller = _client.CreateXbox360Controller();
        controller.AutoSubmitReport = false;
        controller.Connect();
        _controller = controller;
        _hasLast = false;
        ControllerShownChanged?.Invoke(true);
    }

    public void Neutralize()
    {
        lock (_sync) ReleaseLocked();
    }

    private void ReleaseLocked()
    {
        ApplyController(default);
        if (_mouseEnabled) ApplyMouse(0, 0, 0);
    }

    private void DisconnectLocked()
    {
        ReleaseLocked();
        _controller?.Disconnect();
        _controller = null;
        _hasLast = false;
    }

    private void ApplyController(ControllerStatePacket p)
    {
        var c = _controller;
        if (c == null) return;

        // Skip identical reports (sent 200 times a second while idle).
        if (_hasLast && SameController(p, _last)) return;
        _last = p;
        _hasLast = true;

        c.SetSliderValue(Xbox360Slider.LeftTrigger, p.LeftTrigger);
        c.SetSliderValue(Xbox360Slider.RightTrigger, p.RightTrigger);

        c.SetAxisValue(Xbox360Axis.LeftThumbX, p.ThumbLX);
        c.SetAxisValue(Xbox360Axis.LeftThumbY, p.ThumbLY);
        c.SetAxisValue(Xbox360Axis.RightThumbX, p.ThumbRX);
        c.SetAxisValue(Xbox360Axis.RightThumbY, p.ThumbRY);

        c.SetButtonState(Xbox360Button.A, (p.Buttons & (1 << 0)) != 0);
        c.SetButtonState(Xbox360Button.B, (p.Buttons & (1 << 1)) != 0);
        c.SetButtonState(Xbox360Button.X, (p.Buttons & (1 << 2)) != 0);
        c.SetButtonState(Xbox360Button.Y, (p.Buttons & (1 << 3)) != 0);
        c.SetButtonState(Xbox360Button.LeftShoulder, (p.Buttons & (1 << 4)) != 0);
        c.SetButtonState(Xbox360Button.RightShoulder, (p.Buttons & (1 << 5)) != 0);
        c.SetButtonState(Xbox360Button.Start, (p.Buttons & (1 << 6)) != 0);
        c.SetButtonState(Xbox360Button.Back, (p.Buttons & (1 << 7)) != 0);
        c.SetButtonState(Xbox360Button.LeftThumb, (p.Buttons & (1 << 8)) != 0);
        c.SetButtonState(Xbox360Button.RightThumb, (p.Buttons & (1 << 9)) != 0);
        c.SetButtonState(Xbox360Button.Up, (p.Buttons & (1 << 10)) != 0);
        c.SetButtonState(Xbox360Button.Down, (p.Buttons & (1 << 11)) != 0);
        c.SetButtonState(Xbox360Button.Left, (p.Buttons & (1 << 12)) != 0);
        c.SetButtonState(Xbox360Button.Right, (p.Buttons & (1 << 13)) != 0);
        c.SetButtonState(Xbox360Button.Guide, (p.Buttons & (1 << 14)) != 0);

        c.SubmitReport();
    }

    private static bool SameController(in ControllerStatePacket a, in ControllerStatePacket b) =>
        a.Buttons == b.Buttons && a.LeftTrigger == b.LeftTrigger && a.RightTrigger == b.RightTrigger &&
        a.ThumbLX == b.ThumbLX && a.ThumbLY == b.ThumbLY && a.ThumbRX == b.ThumbRX && a.ThumbRY == b.ThumbRY;

    private void ApplyMouse(short dx, short dy, byte buttons)
    {
        uint flags = MouseEdges.Flags(_mouseButtons, buttons);
        _mouseButtons = buttons;
        if (dx != 0 || dy != 0) flags |= MouseMove;
        if (flags == 0) return;

        Deliver(new[] { InjectedInput.Mouse(dx, dy, flags) });
    }

    public void Dispose()
    {
        lock (_sync)
        {
            CancelTypingLocked();
            _typing.Writer.TryComplete();
            try { DisconnectLocked(); } catch { /* shutting down */ }
        }
        _client?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScanW(char c);
}

/// <summary>Used with --no-pad to run the stream without the driver.</summary>
public sealed class NullPadSink : IPadSink
{
    public void ProcessInputPacket(ControllerStatePacket packet) { }
    public void Neutralize() { }
    public bool TypeText(string text, byte key, byte modifiers = 0) => false;
}
