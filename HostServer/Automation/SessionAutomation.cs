using System.IO;
using System.Text.Json;
using RemoteGameStreamer.Host.Platform;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Automation;

/// <summary>Which display to stream, and the size it will have once automation has run.</summary>
public sealed record StreamTarget(int OutputIndex, string? DeviceName, int Width, int Height, DisplayMode? SwitchTo, string? Note);

/// <summary>
/// Applies display and sound changes for the length of a stream, then puts everything back.
/// What must be restored is written to disk first, so a crash or power cut is undone at next start.
/// </summary>
public sealed class SessionAutomation
{
    private sealed class RestoreState
    {
        public string? DisplayDevice { get; set; }
        public string? PreviousDefaultAudio { get; set; }
        public string? MutedDevice { get; set; }
        public bool PreviousMute { get; set; }
    }

    private readonly object _gate = new();
    private RestoreState? _applied;

    /// <summary>Plain-language summary of what is currently changed, for the window.</summary>
    public string Status { get; private set; } = "Nothing changed";
    public event Action<string>? StatusChanged;

    /// <summary>
    /// Works out which display will be streamed and its size, without changing anything.
    /// Called while negotiating, before the PIN is accepted.
    /// </summary>
    public static StreamTarget Plan(AutomationOptions o, string? preferredDisplay, int fallbackOutput, int probeWidth, int probeHeight)
    {
        var outputs = Dxgi.CaptureOutputs().Where(x => x.Attached).ToArray();
        string? note = null;

        GpuOutput? target = null;
        if (o.UseVirtualDisplay)
        {
            var vd = DisplayControl.FindVirtualDisplay();
            target = vd.State == VirtualDisplayState.Ready
                ? outputs.FirstOrDefault(x => string.Equals(x.DeviceName, vd.DeviceName, StringComparison.OrdinalIgnoreCase))
                : null;
            if (target == null)
                note = vd.State == VirtualDisplayState.Ready
                    ? "The virtual display runs on a different graphics adapter than the capture, so your main monitor is streamed instead."
                    : vd.Describe();
        }
        if (target == null && preferredDisplay != null)
            target = outputs.FirstOrDefault(x => string.Equals(x.DeviceName, preferredDisplay, StringComparison.OrdinalIgnoreCase));
        target ??= outputs.FirstOrDefault(x => x.Index == fallbackOutput) ?? outputs.FirstOrDefault();

        if (target == null) return new StreamTarget(fallbackOutput, null, probeWidth, probeHeight, null, note);

        DisplayMode? switchTo = null;
        int width = target.Width, height = target.Height;
        bool wantSize = o.ChangeDisplayMode || o.UseVirtualDisplay && o.Width > 0 && o.Height > 0 && note == null;
        if (wantSize && o.Width > 0 && o.Height > 0)
        {
            var current = DisplayControl.Current(target.DeviceName);
            var match = DisplayControl.BestMatch(DisplayControl.Modes(target.DeviceName), o.Width, o.Height, o.RefreshHz, current?.RefreshHz ?? 0);
            if (match is { } m && m != current)
            {
                switchTo = m;
                width = m.Width;
                height = m.Height;
            }
            else if (match == null)
            {
                note = $"{target.DeviceName} doesn't offer {o.Width}×{o.Height}, so its current size is streamed.";
            }
        }
        return new StreamTarget(target.Index, target.DeviceName, width, height, switchTo, note);
    }

    /// <summary>Makes the planned changes. Call only after the phone has been accepted.</summary>
    public void Begin(StreamTarget plan, AutomationOptions o)
    {
        lock (_gate)
        {
            EndLocked();
            var state = new RestoreState();
            var done = new List<string>();

            if (plan.SwitchTo is { } mode && plan.DeviceName != null)
            {
                state.DisplayDevice = plan.DeviceName;
                Save(state);
                string? problem = DisplayControl.Apply(plan.DeviceName, mode);
                if (problem == null) done.Add($"display set to {mode}");
                else
                {
                    state.DisplayDevice = null;
                    AppLog.Warn($"Couldn't change the display: {problem} The picture may look stretched until the phone reconnects.");
                }
            }

            ApplyAudioLocked(o, state, done);
            _applied = state;
            Save(state);
            SetStatus(done.Count == 0 ? "Nothing changed" : "While streaming: " + string.Join(", ", done));
            if (done.Count > 0) AppLog.Info($"Stream automation: {string.Join(", ", done)}. Everything is put back when the stream ends.");
        }
    }

    /// <summary>Changes only the sound part, for example when a game with its own settings starts mid-stream.</summary>
    public void SwitchAudio(AutomationOptions o)
    {
        lock (_gate)
        {
            if (_applied == null) return;
            RestoreAudio(_applied);
            var done = new List<string>();
            ApplyAudioLocked(o, _applied, done);
            Save(_applied);
            if (done.Count > 0) AppLog.Info($"Stream automation: {string.Join(", ", done)}.");
        }
    }

    public void End()
    {
        lock (_gate) EndLocked();
    }

    private void EndLocked()
    {
        if (_applied == null) return;
        Restore(_applied);
        _applied = null;
        Delete();
        SetStatus("Nothing changed");
    }

    private static void ApplyAudioLocked(AutomationOptions o, RestoreState state, List<string> done)
    {
        switch (o.Audio)
        {
            case AudioAction.MutePc:
                if (AudioControl.DefaultOutputId() is { } id && AudioControl.SetMute(id, true) is bool was)
                {
                    state.MutedDevice = id;
                    state.PreviousMute = was;
                    done.Add("PC speakers muted");
                }
                break;

            case AudioAction.RouteToDevice when o.AudioDeviceId != null:
                string? previous = AudioControl.DefaultOutputId();
                if (previous == o.AudioDeviceId) break;
                state.PreviousDefaultAudio = previous;
                if (AudioControl.SetDefaultOutput(o.AudioDeviceId)) done.Add($"sound moved to {o.AudioDeviceName ?? "the chosen device"}");
                else state.PreviousDefaultAudio = null;
                break;
        }
    }

    private static void RestoreAudio(RestoreState s)
    {
        if (s.MutedDevice != null)
        {
            AudioControl.SetMute(s.MutedDevice, s.PreviousMute);
            s.MutedDevice = null;
        }
        if (s.PreviousDefaultAudio != null)
        {
            AudioControl.SetDefaultOutput(s.PreviousDefaultAudio);
            s.PreviousDefaultAudio = null;
        }
    }

    private static void Restore(RestoreState s)
    {
        RestoreAudio(s);
        if (s.DisplayDevice != null)
        {
            if (DisplayControl.Restore(s.DisplayDevice)) AppLog.Info("Display mode restored.");
            else AppLog.Warn($"Couldn't restore {s.DisplayDevice}. Restarting Windows puts it back.");
            s.DisplayDevice = null;
        }
    }

    /// <summary>Undoes changes left behind if OmniDeck closed unexpectedly while streaming.</summary>
    public static void RecoverAfterCrash()
    {
        try
        {
            if (!File.Exists(AppPaths.RestoreFile)) return;
            var state = JsonSerializer.Deserialize<RestoreState>(File.ReadAllText(AppPaths.RestoreFile));
            if (state != null)
            {
                AppLog.Info("Putting back display and sound settings from the last stream.");
                Restore(state);
            }
            File.Delete(AppPaths.RestoreFile);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Couldn't read the restore file: {ex.Message}");
        }
    }

    private static void Save(RestoreState s)
    {
        try { AtomicFile.WriteAllText(AppPaths.RestoreFile, JsonSerializer.Serialize(s)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn($"Couldn't save the restore file: {ex.Message}"); }
    }

    private static void Delete()
    {
        try { File.Delete(AppPaths.RestoreFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke(status);
    }
}
