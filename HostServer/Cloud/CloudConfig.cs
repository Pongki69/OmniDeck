using System.IO;
using System.Text.Json;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Cloud;

/// <summary>
/// The Firebase / Google Cloud project the PC signs in to, from cloud-config.json. Looked for in
/// %LOCALAPPDATA%\OmniDeck first, then next to OmniDeck.exe. None of these values is a secret in the
/// usual sense (a desktop OAuth "secret" ships inside every desktop app; PKCE is what protects the
/// sign-in), but the file is kept out of the repository so each build can point at its own project.
/// See docs/CLOUD_SETUP.md.
/// </summary>
public sealed class CloudConfig
{
    public string ProjectId { get; set; } = "";
    /// <summary>The Firebase Web API key (Project settings › General).</summary>
    public string ApiKey { get; set; } = "";
    /// <summary>The Google OAuth client of type "Desktop app".</summary>
    public string DesktopClientId { get; set; } = "";
    public string DesktopClientSecret { get; set; } = "";

    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(ProjectId) && !string.IsNullOrWhiteSpace(ApiKey) &&
        !string.IsNullOrWhiteSpace(DesktopClientId) && !string.IsNullOrWhiteSpace(DesktopClientSecret);

    public const string FileName = "cloud-config.json";

    public static IEnumerable<string> SearchPaths() => new[]
    {
        Path.Combine(AppPaths.Root, FileName),
        Path.Combine(AppContext.BaseDirectory, FileName),
    };

    /// <summary>The config, or null when there is none or it is incomplete (sign-in then says it isn't set up).</summary>
    public static CloudConfig? Load()
    {
        foreach (var path in SearchPaths())
        {
            try
            {
                if (!File.Exists(path)) continue;
                var config = JsonSerializer.Deserialize<CloudConfig>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (config?.IsComplete == true) return config;
                AppLog.Warn($"{path} is missing some values, so Google sign-in is off. See docs/CLOUD_SETUP.md.");
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Couldn't read {path}: {ex.Message}");
            }
        }
        return null;
    }
}
