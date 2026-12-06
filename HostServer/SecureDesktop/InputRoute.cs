using RemoteGameStreamer.Host.Input;

namespace RemoteGameStreamer.Host.SecureDesktop;

/// <summary>
/// Where the phone's (and the controller's) mouse and keyboard go. Windows ignores input from a normal app in
/// a window running as administrator, such as Task Manager. The secure desktop helper's agent can reach those
/// windows and UAC prompts, so they go through it; everything else is sent directly as before.
/// </summary>
public static class InputRoute
{
    private const long CacheMs = 250, WarnEveryMs = 60_000;
    private static long _checkedAt = long.MinValue, _warnedAt = long.MinValue;
    private static bool _elevated;

    /// <summary>A window running at a higher level than OmniDeck has the focus or the mouse (checked at most every 250 ms).</summary>
    public static bool TargetIsElevated()
    {
        long now = Environment.TickCount64;
        if (now - _checkedAt >= CacheMs)
        {
            _elevated = Native.OwnIntegrity < Native.HighIntegrity && Native.TargetIntegrity() > Native.OwnIntegrity;
            _checkedAt = now;
        }
        return _elevated;
    }

    public static void Send(IReadOnlyList<InjectedInput> events)
    {
        if (SecureDesktopClient.Current?.TryInject(events) == true) return;
        InputInjector.Send(events);
        if (events.Count > 0 && TargetIsElevated()) WarnBlocked();
    }

    private static void WarnBlocked()
    {
        long now = Environment.TickCount64;
        if (now - _warnedAt < WarnEveryMs) return;
        _warnedAt = now;
        const string message = "That window runs as administrator, so Windows blocks the phone's mouse and keyboard there. " +
            "Install the Secure Desktop Helper (Settings › Network) or run OmniDeck as administrator.";
        AppLog.Warn(message);
        UI.Toast.Show("That window runs as administrator. Install the helper in Settings › Network to control it");
    }
}
