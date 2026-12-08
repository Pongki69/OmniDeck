using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteGameStreamer.Host.Platform;

/// <summary>
/// Keeps OmniDeck out of a game's way. While nobody is using its window and no stream is running, the process
/// steps back: below-normal priority, so a game always wins the CPU, and Windows' efficiency mode (EcoQoS), which
/// on hybrid CPUs keeps OmniDeck on the efficiency cores and off the cores the game runs on. Using the window or
/// streaming restores normal priority, so the UI and the encoder never lag.
/// </summary>
public static class GameFriendly
{
    private static readonly object Gate = new();
    private static bool? _yielding;

    /// <summary>Steps back (true) or returns to normal (false). Cheap to call repeatedly.</summary>
    public static void Yield(bool yield)
    {
        lock (Gate)
        {
            if (_yielding == yield) return;
            _yielding = yield;
            Apply(yield);
        }
    }

    /// <summary>
    /// Starts a game or its launcher at normal priority. A program started by a stepped-back OmniDeck would inherit
    /// below-normal priority (and a launcher like Steam would pass it on to every game it starts), so OmniDeck
    /// returns to normal for the moment of the start.
    /// </summary>
    public static Process? StartAtNormal(ProcessStartInfo start)
    {
        lock (Gate)
        {
            bool stepBack = _yielding == true;
            if (stepBack) Apply(false);
            try
            {
                return Process.Start(start);
            }
            finally
            {
                if (stepBack) Apply(true);
            }
        }
    }

    private static void Apply(bool yield)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = yield ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            SetEfficiency(self.Handle, yield);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn($"Couldn't change OmniDeck's priority: {ex.Message}");
        }
    }

    /// <summary>
    /// A child OmniDeck starts (FFmpeg) would inherit below-normal priority from a stepped-back OmniDeck.
    /// The encoder must keep pace with the game, so it is always put back to normal.
    /// </summary>
    public static void RunAtNormal(Process child)
    {
        try
        {
            child.PriorityClass = ProcessPriorityClass.Normal;
            SetEfficiency(child.Handle, false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It already exited, or Windows refused: nothing to do.
        }
    }

    /// <summary>On: EcoQoS. Off: Windows decides, as for any other app.</summary>
    private static void SetEfficiency(IntPtr process, bool on)
    {
        var state = new PowerThrottlingState
        {
            Version = PowerThrottlingCurrentVersion,
            ControlMask = on ? PowerThrottlingExecutionSpeed : 0,
            StateMask = on ? PowerThrottlingExecutionSpeed : 0,
        };
        try
        {
            SetProcessInformation(process, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Older Windows without efficiency mode: priority alone still keeps out of the way.
        }
    }

    private const int ProcessPowerThrottling = 4;
    private const uint PowerThrottlingCurrentVersion = 1;
    private const uint PowerThrottlingExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, uint size);
}
