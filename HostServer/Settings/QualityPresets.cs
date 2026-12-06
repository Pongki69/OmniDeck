namespace RemoteGameStreamer.Host.Settings;

public enum QualityPreset { PhoneDecides, LowLatency60, Balanced, HighBitrate, Custom }

/// <summary>
/// One-press stream quality choices for the Quick Menu. Each fills in the global stream profile;
/// a profile that matches none of them is "Custom" (set field by field in Settings).
/// The codec is never changed here: it depends on what the phone can decode.
/// </summary>
public static class QualityPresets
{
    /// <summary>The presets a controller cycles through, in order. Custom is never chosen, only detected.</summary>
    public static readonly QualityPreset[] Cycle = { QualityPreset.PhoneDecides, QualityPreset.LowLatency60, QualityPreset.Balanced, QualityPreset.HighBitrate };

    public static string Label(QualityPreset preset) => preset switch
    {
        QualityPreset.PhoneDecides => "Phone decides",
        QualityPreset.LowLatency60 => "Low latency 60",
        QualityPreset.Balanced => "Balanced",
        QualityPreset.HighBitrate => "High bitrate",
        _ => "Custom",
    };

    public static string Describe(QualityPreset preset) => preset switch
    {
        QualityPreset.PhoneDecides => "The phone app's own settings",
        QualityPreset.LowLatency60 => "1080p · 60 FPS · 20 Mbps · lowest latency",
        QualityPreset.Balanced => "1080p · 60 FPS · 35 Mbps · smooth",
        QualityPreset.HighBitrate => "Native · 120 FPS · 80 Mbps · smooth",
        _ => "Set in Settings › Streaming",
    };

    /// <summary>Writes the preset into <paramref name="profile"/>, keeping its codec. Custom changes nothing.</summary>
    public static void Apply(StreamProfile profile, QualityPreset preset)
    {
        (int? height, int? fps, int? mbps, PlaybackMode? playback) = preset switch
        {
            QualityPreset.PhoneDecides => ((int?)null, (int?)null, (int?)null, (PlaybackMode?)null),
            QualityPreset.LowLatency60 => (1080, 60, 20, PlaybackMode.LowestLatency),
            QualityPreset.Balanced => (1080, 60, 35, PlaybackMode.Smooth),
            QualityPreset.HighBitrate => (2160, 120, 80, PlaybackMode.Smooth),
            _ => (profile.MaxHeight, profile.Fps, profile.BitrateMbps, profile.Playback),
        };
        profile.MaxHeight = height;
        profile.Fps = fps;
        profile.BitrateMbps = mbps;
        profile.Playback = playback;
    }

    /// <summary>Which preset the profile matches (ignoring the codec), or Custom.</summary>
    public static QualityPreset Detect(StreamProfile profile)
    {
        foreach (var preset in Cycle)
        {
            var probe = new StreamProfile();
            Apply(probe, preset);
            if (probe.MaxHeight == profile.MaxHeight && probe.Fps == profile.Fps && probe.BitrateMbps == profile.BitrateMbps && probe.Playback == profile.Playback)
                return preset;
        }
        return QualityPreset.Custom;
    }

    /// <summary>The preset after <paramref name="current"/> (Custom goes to the first).</summary>
    public static QualityPreset Next(QualityPreset current, int step = 1)
    {
        int i = Array.IndexOf(Cycle, current);
        if (i < 0) return step > 0 ? Cycle[0] : Cycle[^1];
        return Cycle[((i + step) % Cycle.Length + Cycle.Length) % Cycle.Length];
    }
}
