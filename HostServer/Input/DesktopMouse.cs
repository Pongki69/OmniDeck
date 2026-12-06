using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Input;

/// <summary>What one poll of desktop mouse mode wants done.</summary>
public sealed record DesktopMouseOutput(IReadOnlyList<InjectedInput> Events, bool ToggleKeyboard)
{
    public static readonly DesktopMouseOutput None = new(Array.Empty<InjectedInput>(), false);
    public bool IsEmpty => Events.Count == 0 && !ToggleKeyboard;
}

/// <summary>
/// Desktop mouse mode, as pure logic: while the Xbox (Guide) button is held, the right stick moves the
/// mouse, RT is the left button, LT the right button and X toggles the on-screen keyboard. Letting go
/// of Guide, or the mode becoming unavailable (a game came to the front), releases any held button so
/// nothing is ever left pressed.
///
/// It only produces ordinary SendInput mouse events for the Windows desktop. It never targets a game:
/// the caller allows it only while no library game is in front.
/// </summary>
public sealed class DesktopMouseMapper
{
    /// <summary>Cursor speed at full tilt, in pixels per second. The stick response is squared for fine control near the centre.</summary>
    public const double MaxSpeed = 1500;
    /// <summary>Triggers press past this and release below <see cref="TriggerRelease"/>, so a resting finger doesn't chatter.</summary>
    public const double TriggerPress = 0.5, TriggerRelease = 0.3;

    private const uint LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;

    private bool _left, _right, _xHeld;
    private double _carryX, _carryY;

    /// <summary>True from the moment Guide is pressed if anything was done with it, so its release isn't also a "Guide tap".</summary>
    public bool UsedThisHold { get; private set; }

    public bool Active { get; private set; }

    /// <param name="rightX">Right stick after the deadzone, −1…1, right positive.</param>
    /// <param name="rightY">Right stick after the deadzone, −1…1, up positive.</param>
    /// <param name="leftTrigger">0…1 after the trigger deadzone.</param>
    public DesktopMouseOutput Update(PadButtons buttons, double rightX, double rightY, double leftTrigger, double rightTrigger, double seconds, bool allowed)
    {
        bool guide = (buttons & PadButtons.Guide) != 0;
        if (!guide) UsedThisHold = false;
        bool active = guide && allowed;
        var events = new List<InjectedInput>();

        if (!active)
        {
            if (_left) events.Add(InjectedInput.Mouse(0, 0, LeftUp));
            if (_right) events.Add(InjectedInput.Mouse(0, 0, RightUp));
            _left = _right = _xHeld = false;
            _carryX = _carryY = 0;
            Active = false;
            return events.Count == 0 ? DesktopMouseOutput.None : new DesktopMouseOutput(events, false);
        }
        Active = true;

        // Squared response: small tilts move a pixel at a time, full tilt crosses the screen in about a second.
        double magnitude = Math.Sqrt(rightX * rightX + rightY * rightY);
        if (magnitude > 0)
        {
            double speed = MaxSpeed * magnitude * magnitude * seconds;
            _carryX += rightX / magnitude * speed;
            _carryY += -rightY / magnitude * speed; // screen Y grows downwards
            int dx = (int)Math.Truncate(_carryX), dy = (int)Math.Truncate(_carryY);
            _carryX -= dx;
            _carryY -= dy;
            if (dx != 0 || dy != 0)
            {
                events.Add(InjectedInput.Mouse(dx, dy, InjectedInput.MouseMove));
                UsedThisHold = true;
            }
        }

        Button(rightTrigger, ref _left, LeftDown, LeftUp, events);
        Button(leftTrigger, ref _right, RightDown, RightUp, events);

        bool x = (buttons & PadButtons.X) != 0;
        bool toggleKeyboard = x && !_xHeld;
        _xHeld = x;
        if (toggleKeyboard) UsedThisHold = true;
        return events.Count == 0 && !toggleKeyboard ? DesktopMouseOutput.None : new DesktopMouseOutput(events, toggleKeyboard);
    }

    private void Button(double trigger, ref bool down, uint downFlag, uint upFlag, List<InjectedInput> events)
    {
        if (!down && trigger >= TriggerPress)
        {
            down = true;
            events.Add(InjectedInput.Mouse(0, 0, downFlag));
            UsedThisHold = true;
        }
        else if (down && trigger < TriggerRelease)
        {
            down = false;
            events.Add(InjectedInput.Mouse(0, 0, upFlag));
        }
    }
}

/// <summary>Opens or closes Windows' own on-screen keyboard (osk.exe) for desktop mouse mode.</summary>
public static class DesktopKeyboard
{
    public static void Toggle() => ThreadPool.QueueUserWorkItem(_ =>
    {
        try
        {
            var running = System.Diagnostics.Process.GetProcessesByName("osk");
            if (running.Length > 0)
            {
                foreach (var p in running)
                    using (p)
                        p.CloseMainWindow();
                return;
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("osk.exe") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn($"Couldn't open the on-screen keyboard: {ex.Message}");
        }
    });
}
