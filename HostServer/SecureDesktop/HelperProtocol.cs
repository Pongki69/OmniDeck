using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Capture;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Network;

namespace RemoteGameStreamer.Host.SecureDesktop;

/// <summary>
/// Names and messages shared by OmniDeck, the helper service and its desktop agent.
///
/// Architecture (like RustDesk's service): a LocalSystem service keeps one agent process running as
/// SYSTEM in the signed-in user's session. Only SYSTEM can see and type on the secure desktop that
/// Windows uses for UAC prompts and the lock screen. While that desktop is showing, OmniDeck asks the
/// agent to capture it (the same FFmpeg capture and encode, sent to OmniDeck's usual loopback port) and
/// to replay the phone's mouse and keyboard there. Windows' own UAC settings are never changed.
/// </summary>
public static class HelperProtocol
{
    public const string ServiceName = "OmniDeckSecureDesktop";
    public const string ServiceDisplayName = "OmniDeck Secure Desktop Helper";
    public const string ServiceArgument = "--secure-desktop-service";
    public const string AgentArgument = "--secure-desktop-agent";
    public const string InstallArgument = "--install-secure-desktop-helper";
    public const string RemoveArgument = "--remove-secure-desktop-helper";
    public const int MaxLineBytes = 64 * 1024;

    public static string PipeName(uint sessionId) => $"OmniDeck.SecureDesktop.{sessionId}";

    /// <summary>The helper's own copy of OmniDeck, in Program Files where only administrators can change it.</summary>
    public static string HelperFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OmniDeck Secure Desktop Helper");

    public static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(HelperMessage message) => JsonSerializer.Serialize(message, Json);

    /// <summary>Null for anything malformed or oversized: the other side is never trusted to send valid JSON.</summary>
    public static HelperMessage? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || Encoding.UTF8.GetByteCount(line) > MaxLineBytes) return null;
        try
        {
            return JsonSerializer.Deserialize<HelperMessage>(line, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>One line on the pipe. Agent to app: hello, desktop, refused, capture-ended. App to agent: capture, stop-capture, input.</summary>
public sealed record HelperMessage
{
    public const string Hello = "hello", Desktop = "desktop", Refused = "refused", CaptureEnded = "capture-ended";
    public const string Capture = "capture", StopCapture = "stop-capture", Input = "input";

    public string Type { get; init; } = "";
    /// <summary>Name of the desktop receiving input: "Default", "Winlogon" (UAC and lock screen), "Screen-saver".</summary>
    public string? DesktopName { get; init; }
    public bool? Secure { get; init; }
    public CaptureRequest? Request { get; init; }
    public InjectedInput[]? Events { get; init; }
    public string? Error { get; init; }

    public static bool IsSecure(string? desktopName) => !string.Equals(desktopName, "Default", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What to capture, as plain numbers. The agent builds the FFmpeg command itself from these, so a
/// client can never make it run anything else, and output always goes to 127.0.0.1.
/// </summary>
public sealed record CaptureRequest(GpuEncoder Encoder, VideoCodec Codec, int OutputIndex, int Width, int Height, int Fps, int BitrateMbps, LatencyProfile Profile, int Port, bool TenBit = false)
{
    public static CaptureRequest From(CaptureSettings s, int port) =>
        new(s.Encoder, s.Codec, s.OutputIndex, s.Width, s.Height, s.Fps, s.BitrateMbps, s.Profile, port, s.TenBit);

    public CaptureSettings ToSettings(string ffmpeg) => new(ffmpeg, Encoder, Codec, OutputIndex, Width, Height, Fps, BitrateMbps, Profile, TenBit);

    /// <summary>Why this request is refused, or null if it's fine.</summary>
    public string? Problem =>
        !Enum.IsDefined(Encoder) || !Enum.IsDefined(Codec) || !Enum.IsDefined(Profile) ? "unknown encoder, codec or profile"
        : OutputIndex is < 0 or > 15 ? "display index out of range"
        : Width is < 160 or > 7680 || Height is < 120 or > 4320 || Width % 2 != 0 || Height % 2 != 0 ? "picture size out of range"
        : Fps is < 1 or > 240 ? "frame rate out of range"
        : BitrateMbps is < 1 or > 1000 ? "bitrate out of range"
        : Port is < 1024 or > 65535 ? "port out of range"
        : null;
}

/// <summary>Builds a Windows command line that CommandLineToArgvW splits back into the same arguments.</summary>
public static class CommandLine
{
    public static string Join(IEnumerable<string> args) => string.Join(' ', args.Select(Quote));

    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // Backslashes only need doubling right before a quote.
            sb.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
            backslashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }
}

/// <summary>
/// Which OmniDeck build the helper takes orders from. An administrator approves it when installing;
/// the helper then checks the connecting program's file and its OmniDeck.dll against the recorded
/// SHA-256 hashes, so swapping either file (OmniDeck installs per user, in a folder the user can
/// change) is refused. After an update, OmniDeck asks to approve the new build once.
/// </summary>
public sealed record TrustedClient(string ExePath, string ExeSha256, string DllSha256)
{
    private const string Key = @"SOFTWARE\OmniDeck\SecureDesktopHelper";

    public static TrustedClient? Describe(string exePath)
    {
        try
        {
            string full = Path.GetFullPath(exePath);
            string dll = Path.Combine(Path.GetDirectoryName(full)!, "OmniDeck.dll");
            return new TrustedClient(full, Hash(full), File.Exists(dll) ? Hash(dll) : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool Matches(TrustedClient? other) =>
        other != null &&
        string.Equals(ExePath, other.ExePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ExeSha256, other.ExeSha256, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(DllSha256, other.DllSha256, StringComparison.OrdinalIgnoreCase);

    public static TrustedClient? ReadApproved()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Key);
        return key?.GetValue("ClientPath") is string path && key.GetValue("ExeSha256") is string exe && key.GetValue("DllSha256") is string dll
            ? new TrustedClient(path, exe, dll)
            : null;
    }

    /// <summary>Administrators only (HKLM).</summary>
    public void SaveAsApproved()
    {
        using var key = Registry.LocalMachine.CreateSubKey(Key, writable: true);
        key.SetValue("ClientPath", ExePath);
        key.SetValue("ExeSha256", ExeSha256);
        key.SetValue("DllSha256", DllSha256);
    }

    public static void ForgetApproved() => Registry.LocalMachine.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

/// <summary>A small log for the service and agent (SYSTEM has no user profile worth looking in).</summary>
public static class HelperLog
{
    private static readonly object Gate = new();
    public static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OmniDeck", "secure-desktop-helper.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
                var info = new FileInfo(PathName);
                if (info.Exists && info.Length > 512 * 1024) File.Move(PathName, PathName + ".old", overwrite: true);
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the helper down.
        }
    }
}
