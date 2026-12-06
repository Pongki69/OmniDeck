using System.Runtime.InteropServices;

namespace RemoteGameStreamer.Host.Platform;

/// <summary>
/// Tells OmniDeck when the window in front changes, or a minimized window is restored, using Windows'
/// own accessibility notifications (SetWinEventHook, out of context). Nothing is loaded into any other
/// program and nothing runs between events; the callback only learns which process owns the window.
/// </summary>
public sealed class ForegroundHook : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const uint WmQuit = 0x0012;

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time);

    // Kept in a field for the hook's whole life: Windows holds only a raw pointer to it, so if the garbage
    // collector freed the delegate the next event would call into freed memory.
    private readonly WinEventProc _proc;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private bool _disposed;

    /// <summary>Raised on the hook's own thread with the id of the process that owns the window now in front.</summary>
    public event Action<int>? ForegroundChanged;

    public ForegroundHook()
    {
        _proc = OnEvent;
        // Out-of-context hooks deliver events through the message queue of the thread that set them,
        // so the hook gets a small thread of its own with a message loop.
        _thread = new Thread(Run) { IsBackground = true, Name = "OmniDeck foreground hook" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        const uint flags = WinEventOutOfContext | WinEventSkipOwnProcess;
        IntPtr foreground = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _proc, 0, 0, flags);
        IntPtr restored = SetWinEventHook(EventSystemMinimizeEnd, EventSystemMinimizeEnd, IntPtr.Zero, _proc, 0, 0, flags);
        if (foreground == IntPtr.Zero || restored == IntPtr.Zero) AppLog.Warn("Couldn't watch the window in front; playtime falls back to the 10-second check.");
        _ready.Set();
        try
        {
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            // Unhook on the thread that hooked.
            if (foreground != IntPtr.Zero) UnhookWinEvent(foreground);
            if (restored != IntPtr.Zero) UnhookWinEvent(restored);
        }
    }

    private void OnEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        if (objectId != 0) return; // OBJID_WINDOW only: the window itself, not a part of it
        int pid = Win32.WindowProcessId(window);
        if (pid == 0) return;
        try
        {
            ForegroundChanged?.Invoke(pid);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Foreground change handling failed: {ex.Message}"); // never let an exception unwind into Windows
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_threadId != 0) PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg msg, IntPtr window, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
