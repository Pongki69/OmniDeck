using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteGameStreamer.Host.Network;

namespace RemoteGameStreamer.Host.Settings;

/// <summary>Where OmniDeck keeps its files: %LOCALAPPDATA%\OmniDeck.</summary>
public static class AppPaths
{
    public static string Root { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniDeck");

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string LibraryFile => Path.Combine(Root, "library.json");
    public static string RestoreFile => Path.Combine(Root, "restore-on-start.json");
    public static string Covers => Path.Combine(Root, "covers");
}

/// <summary>How the phone shows frames. PhoneDecides leaves the phone's own setting alone.</summary>
public enum PlaybackMode { PhoneDecides = 0, Smooth = 1, LowestLatency = 2 }

/// <summary>
/// Stream settings that override what the phone asks for. Every field is optional: null means
/// "not set here", so a game profile falls back to the global profile, which falls back to the phone.
/// </summary>
public sealed class StreamProfile
{
    /// <summary>Highest stream height, for example 720, 1080, 1440. 2160 means native up to 4K.</summary>
    public int? MaxHeight { get; set; }
    public int? Fps { get; set; }
    public int? BitrateMbps { get; set; }
    public VideoCodec? Codec { get; set; }
    public PlaybackMode? Playback { get; set; }

    [JsonIgnore]
    public bool IsEmpty => MaxHeight == null && Fps == null && BitrateMbps == null && Codec == null && Playback == null;

    /// <summary>Fields set here win; unset ones come from <paramref name="fallback"/>.</summary>
    public StreamProfile Over(StreamProfile? fallback) => new()
    {
        MaxHeight = MaxHeight ?? fallback?.MaxHeight,
        Fps = Fps ?? fallback?.Fps,
        BitrateMbps = BitrateMbps ?? fallback?.BitrateMbps,
        Codec = Codec ?? fallback?.Codec,
        Playback = Playback ?? fallback?.Playback,
    };

    public StreamProfile Clone() => Over(null);

    public string Describe()
    {
        if (IsEmpty) return "Phone settings";
        var parts = new List<string>();
        if (MaxHeight is int h) parts.Add(h >= 2160 ? "Native" : $"{h}p");
        if (Fps is int f) parts.Add($"{f} FPS");
        if (BitrateMbps is int b) parts.Add($"{b} Mbps");
        if (Codec is VideoCodec c) parts.Add(c switch { VideoCodec.Hevc => "HEVC", VideoCodec.Av1 => "AV1", _ => "H.264" });
        if (Playback is PlaybackMode p && p != PlaybackMode.PhoneDecides) parts.Add(p == PlaybackMode.Smooth ? "Smooth" : "Lowest latency");
        return string.Join(" · ", parts);
    }
}

public enum AudioAction { None = 0, MutePc = 1, RouteToDevice = 2 }

/// <summary>What OmniDeck changes on the PC while a phone is streaming. Everything is put back afterwards.</summary>
public sealed class AutomationOptions
{
    /// <summary>Switch the streamed display to <see cref="Width"/>×<see cref="Height"/> at <see cref="RefreshHz"/>.</summary>
    public bool ChangeDisplayMode { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    /// <summary>0 keeps the current refresh rate.</summary>
    public int RefreshHz { get; set; }

    public AudioAction Audio { get; set; } = AudioAction.None;
    /// <summary>Windows audio endpoint id used for <see cref="AudioAction.RouteToDevice"/>.</summary>
    public string? AudioDeviceId { get; set; }
    public string? AudioDeviceName { get; set; }

    /// <summary>Stream a virtual display (Virtual Display Driver, Parsec VDD and similar) when one is turned on.</summary>
    public bool UseVirtualDisplay { get; set; }

    [JsonIgnore]
    public bool DoesAnything => ChangeDisplayMode || Audio != AudioAction.None || UseVirtualDisplay;

    public AutomationOptions Clone() => (AutomationOptions)MemberwiseClone();
}

/// <summary>Buttons on an Xbox controller, as XInput reports them.</summary>
[Flags]
public enum PadButtons : ushort
{
    None = 0,
    DpadUp = 0x0001, DpadDown = 0x0002, DpadLeft = 0x0004, DpadRight = 0x0008,
    Start = 0x0010, Back = 0x0020, LeftThumb = 0x0040, RightThumb = 0x0080,
    LeftShoulder = 0x0100, RightShoulder = 0x0200,
    /// <summary>The Xbox button. Only XInputGetStateEx reports it; games never see it from OmniDeck.</summary>
    Guide = 0x0400,
    A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
}

public sealed class ChordSettings
{
    public PadButtons ShowLibrary { get; set; } = PadButtons.Back | PadButtons.Start;
    public PadButtons ToggleTelemetry { get; set; } = PadButtons.Back | PadButtons.RightShoulder;
    public PadButtons EndStream { get; set; } = PadButtons.Back | PadButtons.Start | PadButtons.LeftShoulder | PadButtons.RightShoulder;
}

public sealed class TrackingRules
{
    /// <summary>Stop counting playtime while the game's window isn't in front.</summary>
    public bool PauseWhenUnfocused { get; set; }
    /// <summary>Stop counting after this long with no mouse, keyboard or controller input.</summary>
    public bool PauseWhenIdle { get; set; } = true;
    public int IdleMinutes { get; set; } = 10;
}

public enum OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>The app's accent colour. Mint is the original OmniDeck look.</summary>
/// <summary>The phone's stream settings as it sent them. MaxHeight 0 means the PC's own size.</summary>
public sealed class PhoneRequest
{
    public int MaxHeight { get; set; }
    public int Fps { get; set; }
    public int BitrateMbps { get; set; }
    public VideoCodec Codec { get; set; }
    public LatencyProfile Mode { get; set; }
    /// <summary>Null until a phone new enough to say has connected.</summary>
    public bool? SmoothPlayback { get; set; }
}

public enum ThemeColor { Mint, Sky, Violet, Rose, Coral, Gold, Lime }

/// <summary>The performance overlay's readings, each on or off. All on by default.</summary>
public sealed class OverlayItems
{
    public bool Fps { get; set; } = true;
    public bool FrameTime { get; set; } = true;
    public bool CpuUsage { get; set; } = true;
    public bool CpuTemperature { get; set; } = true;
    public bool CpuPower { get; set; } = true;
    public bool GpuUsage { get; set; } = true;
    public bool GpuTemperature { get; set; } = true;
    public bool GpuPower { get; set; } = true;
    public bool Stream { get; set; } = true;

    public OverlayItems Clone() => (OverlayItems)MemberwiseClone();
}

/// <summary>Auto: controller layout while a controller is in use, normal layout once the mouse moves. On: always. Off: no controller navigation.</summary>
public enum ControllerUiMode { Auto = 0, On = 1, Off = 2 }

public sealed class HostSettings
{
    public StreamProfile DefaultProfile { get; set; } = new();

    /// <summary>What the phone's own settings asked for last time, so "Phone decides" can show the real value.</summary>
    public PhoneRequest? LastPhoneRequest { get; set; }

    /// <summary>This PC's permanent nine-digit ID (0 until first run assigns one).</summary>
    public uint DeviceId { get; set; }

    /// <summary>
    /// Key derived from the access password, encrypted for this Windows user (<see cref="SecretVault"/>), or null when
    /// there is none. The password itself is never stored. Older versions wrote it as plain Base64; it is upgraded on start.
    /// </summary>
    public string? AccessPasswordKey { get; set; }
    public AutomationOptions Automation { get; set; } = new();
    public TrackingRules Tracking { get; set; } = new();
    public ChordSettings Chords { get; set; } = new();

    /// <summary>Open the window full screen (F11 toggles). Remembered between runs.</summary>
    public bool Fullscreen { get; set; } = true;

    /// <summary>Monitor to stream, such as \\.\DISPLAY2. Null uses --output (the main monitor by default).</summary>
    public string? StreamDisplay { get; set; }

    /// <summary>Controller navigation on or off. Older settings files only have this switch.</summary>
    public bool ControllerNavigation { get; set; } = true;

    /// <summary>When the big-target, button-prompt controller layout shows. Off also turns controller navigation off.</summary>
    public ControllerUiMode ControllerMode { get; set; } = ControllerUiMode.Auto;

    /// <summary>Console-style menu sounds (controller, mouse and keyboard), and a swell when a game starts. On by default.</summary>
    public bool NavigationSounds { get; set; } = true;

    /// <summary>B confirms and A goes back (Nintendo style). The phone app's own setting overrides it when a phone connects.</summary>
    public bool ConfirmWithB { get; set; }

    /// <summary>How loud the menu sounds are, 0–100.</summary>
    public int NavigationSoundVolume { get; set; } = 70;

    /// <summary>
    /// Desktop mouse mode: with no library game in front, hold the Xbox (Guide) button and use the right
    /// stick as the mouse, RT / LT to click and X for the on-screen keyboard. Off by default.
    /// </summary>
    public bool DesktopMouse { get; set; }

    /// <summary>The Stream page's "Mouse & keyboard" switch for the phone, kept across restarts. A game's launcher switch doesn't change it.</summary>
    public bool PhoneMouseKeyboard { get; set; }

    /// <summary>Mouse or keyboard from the phone unplugs the virtual controller and the controller plugs it back, so games see one at a time.</summary>
    public bool ExclusiveInput { get; set; } = true;

    /// <summary>The Stats chart's main colour as a hex code ("#33AAFF"), for the most-played game. Null: the theme accent.</summary>
    public string? ChartColor { get; set; }

    /// <summary>Stats colours chosen per game: game id to "#RRGGBB". Games without one use the chart's defaults.</summary>
    public Dictionary<string, string> GameColors { get; set; } = new();

    /// <summary>The mode in force, honouring the older on/off switch.</summary>
    [JsonIgnore]
    public ControllerUiMode EffectiveControllerMode => ControllerNavigation ? ControllerMode : ControllerUiMode.Off;
    public bool TelemetryOverlay { get; set; }
    public OverlayCorner OverlayCorner { get; set; } = OverlayCorner.TopRight;
    /// <summary>Which readings the performance overlay shows.</summary>
    public OverlayItems OverlayItems { get; set; } = new();

    /// <summary>Accent colour of the whole app. Applied at start-up.</summary>
    public ThemeColor ThemeColor { get; set; } = ThemeColor.Mint;

    /// <summary>Play the logo intro when OmniDeck opens.</summary>
    public bool PlayIntro { get; set; } = true;

    /// <summary>The user closed the "install PresentMon for game FPS" notice on the Performance page.</summary>
    public bool HidePresentMonTip { get; set; }

    public bool StartWithWindows { get; set; }
    public bool StartMinimizedToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;

    /// <summary>Folders the user asked to scan for games.</summary>
    public List<string> ScanFolders { get; set; } = new();

    /// <summary>How the library orders its posters; Custom is the order the user dragged them into.</summary>
    public LibrarySort LibrarySort { get; set; } = LibrarySort.NameAscending;
}

public enum LibrarySort { NameAscending, NameDescending, RecentlyPlayed, MostPlayed, RecentlyAdded, Custom }

/// <summary>Loads and saves <see cref="HostSettings"/> as JSON. A damaged file falls back to defaults.</summary>
public sealed class SettingsStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private readonly object _gate = new();

    public SettingsStore(string? path = null)
    {
        _path = path ?? AppPaths.SettingsFile;
        Current = Load(_path);
    }

    public HostSettings Current { get; }
    public event Action? Saved;

    public static HostSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<HostSettings>(File.ReadAllText(path), Json) ?? new HostSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Settings file couldn't be read, so defaults are used: {ex.Message}");
        }
        return new HostSettings();
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(Current, Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Couldn't save settings: {ex.Message}");
                return;
            }
        }
        Saved?.Invoke();
    }
}

public static class AtomicFile
{
    /// <summary>Writes to a temporary file first so a crash can never leave a half-written file.</summary>
    public static void WriteAllText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
