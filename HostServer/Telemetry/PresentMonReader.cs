using System.Diagnostics;
using System.Globalization;
using System.IO;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Telemetry;

public readonly record struct FrameStats(double Fps, double AvgFrameTimeMs, double WorstFrameTimeMs);

/// <summary>
/// Measures a game's real frame rate with Intel PresentMon (MIT licence, optional, not bundled).
/// PresentMon reads Windows' own event tracing (ETW) of frame presentation: it doesn't inject into
/// or read the memory of the game. Windows only allows it for administrators or members of the
/// "Performance Log Users" group; otherwise OmniDeck falls back to the stream frame rate.
/// </summary>
public sealed class PresentMonReader : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private int _pid;
    private int _frames;
    private double _sumMs, _worstMs;
    private long _windowStart = Stopwatch.GetTimestamp();

    public string Status { get; private set; } = "Not measuring";

    /// <summary>Where PresentMon was found, or null. Looks beside OmniDeck.exe, in OmniDeck's tools folder and on PATH.</summary>
    public static string? Locate()
    {
        var folders = new[] { AppContext.BaseDirectory, Path.Combine(AppPaths.Root, "tools") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        foreach (var folder in folders)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                var exe = Directory.EnumerateFiles(folder, "PresentMon*.exe").OrderByDescending(f => f).FirstOrDefault();
                if (exe != null) return exe;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    /// <summary>Starts measuring <paramref name="pid"/>, replacing any earlier measurement.</summary>
    public void Watch(int pid)
    {
        lock (_gate)
        {
            if (_pid == pid && _process is { HasExited: false }) return;
            StopLocked();
            string? exe = Locate();
            if (exe == null)
            {
                Status = "Game FPS needs PresentMon. Showing stream FPS.";
                return;
            }

            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var a in new[] { "--process_id", pid.ToString(CultureInfo.InvariantCulture), "--output_stdout",
                             "--stop_existing_session", "--session_name", "OmniDeckFrameTimes", "--terminate_on_proc_exit" })
                    psi.ArgumentList.Add(a);

                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                int timeColumn = -1;
                p.OutputDataReceived += (_, e) =>
                {
                    if (e.Data is not { } line) return;
                    var cells = line.Split(',');
                    if (timeColumn < 0)
                    {
                        timeColumn = Array.FindIndex(cells, c => c.Trim() is "MsBetweenPresents" or "FrameTime" or "msBetweenPresents");
                        return;
                    }
                    if (timeColumn < cells.Length && double.TryParse(cells[timeColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) && ms > 0)
                        Add(ms);
                };
                p.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is { Length: > 0 } err && err.Contains("access", StringComparison.OrdinalIgnoreCase))
                        Status = "PresentMon needs OmniDeck to run as administrator (or your account in \"Performance Log Users\").";
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                _process = p;
                _pid = pid;
                ResetWindow();
                Status = "Measuring game frames with PresentMon";
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Status = $"Couldn't start PresentMon: {ex.Message}";
            }
        }
    }

    private void Add(double ms)
    {
        lock (_gate)
        {
            _frames++;
            _sumMs += ms;
            if (ms > _worstMs) _worstMs = ms;
        }
    }

    /// <summary>Frame rate since the last call, or null when nothing was measured.</summary>
    public FrameStats? Take()
    {
        lock (_gate)
        {
            double seconds = Stopwatch.GetElapsedTime(_windowStart).TotalSeconds;
            FrameStats? result = _frames > 0 && seconds > 0
                ? new FrameStats(_frames / seconds, _sumMs / _frames, _worstMs)
                : null;
            ResetWindow();
            return result;
        }
    }

    private void ResetWindow()
    {
        _frames = 0;
        _sumMs = _worstMs = 0;
        _windowStart = Stopwatch.GetTimestamp();
    }

    public void Stop()
    {
        lock (_gate) StopLocked();
    }

    private void StopLocked()
    {
        if (_process != null)
        {
            try { if (!_process.HasExited) _process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _process.Dispose();
            _process = null;
        }
        _pid = 0;
        Status = "Not measuring";
    }

    public void Dispose() => Stop();
}
