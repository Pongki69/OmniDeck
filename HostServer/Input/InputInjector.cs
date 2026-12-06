using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using RemoteGameStreamer.Host.Network;

namespace RemoteGameStreamer.Host.Input;

/// <summary>
/// One synthetic mouse or keyboard event, in the shape Windows' SendInput takes. Plain data, so the
/// same events can be sent locally or handed to the secure desktop helper while a UAC prompt is up.
/// </summary>
public readonly record struct InjectedInput(
    [property: JsonPropertyName("k")] bool IsKey,
    [property: JsonPropertyName("x")] int Dx,
    [property: JsonPropertyName("y")] int Dy,
    [property: JsonPropertyName("v")] ushort Vk,
    [property: JsonPropertyName("s")] ushort Scan,
    [property: JsonPropertyName("f")] uint Flags)
{
    public const uint KeyExtended = 0x0001, KeyUp = 0x0002, KeyUnicode = 0x0004, KeyScanCode = 0x0008;
    public const uint MouseMove = 0x0001;

    public static InjectedInput Key(ushort vk, ushort scan, uint flags) => new(true, 0, 0, vk, scan, flags);
    public static InjectedInput Mouse(int dx, int dy, uint flags) => new(false, dx, dy, 0, 0, flags);

    /// <summary>Only flags SendInput documents for each kind: nothing else is passed through.</summary>
    public bool IsValid => IsKey
        ? (Flags & ~(KeyExtended | KeyUp | KeyUnicode | KeyScanCode)) == 0
        : (Flags & ~0x01FFu) == 0 && Math.Abs(Dx) <= 32767 && Math.Abs(Dy) <= 32767; // move and button flags; no absolute or wheel
}

/// <summary>Sends <see cref="InjectedInput"/> with SendInput on the calling thread's desktop.</summary>
public static class InputInjector
{
    private const uint InputMouse = 0, InputKeyboard = 1;

    /// <summary>Sends all events in one call, so a modifier combo can't be split by other input. Returns how many went through.</summary>
    public static int Send(IReadOnlyList<InjectedInput> events)
    {
        if (events.Count == 0) return 0;
        var inputs = new INPUT[events.Count];
        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            inputs[i] = e.IsKey
                ? new INPUT { type = InputKeyboard, u = new InputUnion { ki = new KEYBDINPUT { wVk = e.Vk, wScan = e.Scan, dwFlags = e.Flags } } }
                : new INPUT { type = InputMouse, u = new InputUnion { mi = new MOUSEINPUT { dx = e.Dx, dy = e.Dy, dwFlags = e.Flags } } };
        }
        return (int)SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}

/// <summary>
/// Turns the phone's key codes and modifier flags into key strokes. Every combo is self-contained:
/// modifiers go down, the key is pressed and released, modifiers come back up, all in one batch.
/// The PC therefore never holds a modifier between messages, so nothing can get stuck.
/// </summary>
public static class KeyMap
{
    public const ushort VkShift = 0xA0, VkControl = 0xA2, VkAlt = 0xA4, VkWin = 0x5B;

    /// <summary>Virtual key and "extended" flag for a protocol key code, or null for unknown codes.</summary>
    public static (ushort Vk, bool Extended)? ForKey(byte key) => key switch
    {
        Protocol.KeyBackspace => (0x08, false),
        Protocol.KeyTab => (0x09, false),
        Protocol.KeyEnter => (0x0D, false),
        Protocol.KeyEscape => (0x1B, false),
        Protocol.KeyHome => (0x24, true),
        Protocol.KeyEnd => (0x23, true),
        Protocol.KeyInsert => (0x2D, true),
        Protocol.KeyDelete => (0x2E, true),
        Protocol.KeyPageUp => (0x21, true),
        Protocol.KeyPageDown => (0x22, true),
        Protocol.KeyPrintScreen => (0x2C, true),
        Protocol.KeyScrollLock => (0x91, false),
        Protocol.KeyPause => (0x13, false),
        Protocol.KeyMenu => (0x5D, true),
        Protocol.KeyLeft => (0x25, true),
        Protocol.KeyUp => (0x26, true),
        Protocol.KeyRight => (0x27, true),
        Protocol.KeyDown => (0x28, true),
        Protocol.KeySpace => (0x20, false),
        >= Protocol.KeyF1 and <= Protocol.KeyF12 => ((ushort)(0x70 + key - Protocol.KeyF1), false),
        _ => null,
    };

    /// <summary>Modifiers down, key down and up, modifiers up (in reverse). <paramref name="vk"/> 0 taps just the modifiers (Win alone opens Start).</summary>
    public static List<InjectedInput> Combo(byte modifiers, ushort vk, bool extended, Func<ushort, ushort> scanOf)
    {
        var mods = Modifiers(modifiers);
        var strokes = new List<InjectedInput>(mods.Count * 2 + 2);
        foreach (var m in mods) strokes.Add(InjectedInput.Key(m, scanOf(m), m == VkWin ? InjectedInput.KeyExtended : 0));
        if (vk != 0)
        {
            uint ext = extended ? InjectedInput.KeyExtended : 0;
            strokes.Add(InjectedInput.Key(vk, scanOf(vk), ext));
            strokes.Add(InjectedInput.Key(vk, scanOf(vk), ext | InjectedInput.KeyUp));
        }
        for (int i = mods.Count - 1; i >= 0; i--)
            strokes.Add(InjectedInput.Key(mods[i], scanOf(mods[i]), (mods[i] == VkWin ? InjectedInput.KeyExtended : 0) | InjectedInput.KeyUp));
        return strokes;
    }

    /// <summary>Text as Unicode key strokes (works for any language without a keyboard layout).</summary>
    public static List<InjectedInput> Text(string text)
    {
        var strokes = new List<InjectedInput>(text.Length * 2);
        foreach (char c in text)
        {
            if (char.IsControl(c)) continue;
            strokes.Add(InjectedInput.Key(0, c, InjectedInput.KeyUnicode));
            strokes.Add(InjectedInput.Key(0, c, InjectedInput.KeyUnicode | InjectedInput.KeyUp));
        }
        return strokes;
    }

    /// <summary>Ctrl, Alt, Shift, Win, in the order a person presses them.</summary>
    public static List<ushort> Modifiers(byte flags)
    {
        var list = new List<ushort>(4);
        if ((flags & Protocol.ModCtrl) != 0) list.Add(VkControl);
        if ((flags & Protocol.ModAlt) != 0) list.Add(VkAlt);
        if ((flags & Protocol.ModShift) != 0) list.Add(VkShift);
        if ((flags & Protocol.ModWin) != 0) list.Add(VkWin);
        return list;
    }
}
