using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Input;

/// <summary>
/// Which face button confirms and which goes back. Xbox style is A to confirm and B to go back; with
/// <see cref="Swapped"/> it's the other way round (as on Nintendo consoles). Menu navigation, the on-screen
/// button prompts and the select/back sounds all follow it. Set from Settings, and from the phone app's
/// own setting when a phone connects, so the two never disagree.
/// </summary>
public static class ConfirmButtons
{
    private static volatile bool _swapped;

    /// <summary>Raised on the thread that changed it (the UI thread in practice).</summary>
    public static event Action? Changed;

    public static bool Swapped
    {
        get => _swapped;
        set
        {
            if (_swapped == value) return;
            _swapped = value;
            Changed?.Invoke();
        }
    }

    public static PadButtons Accept => _swapped ? PadButtons.B : PadButtons.A;
    public static PadButtons Cancel => _swapped ? PadButtons.A : PadButtons.B;

    /// <summary>The letter to show for confirm / back in button prompts.</summary>
    public static string AcceptGlyph => _swapped ? "B" : "A";
    public static string CancelGlyph => _swapped ? "A" : "B";
}
