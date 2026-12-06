using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace RemoteGameStreamer.Host.Cloud;

/// <summary>
/// Firestore over its REST API with the user's Firebase ID token (the security rules let each user
/// reach only users/{uid}/...). Writes replace whole small documents, so sending one twice is harmless.
/// </summary>
public sealed class FirestoreClient
{
    private readonly HttpClient _http;
    private readonly GoogleAccount _account;

    public FirestoreClient(HttpClient http, GoogleAccount account)
    {
        _http = http;
        _account = account;
    }

    private string Base(string uid) =>
        $"https://firestore.googleapis.com/v1/projects/{_account.Config.ProjectId}/databases/(default)/documents/users/{uid}";

    /// <summary>Writes users/{uid}/{path} with <paramref name="fields"/> (plain .NET values, see <see cref="Encode"/>).</summary>
    public async Task SetAsync(string uid, string path, IDictionary<string, object?> fields, CancellationToken cancel)
    {
        string token = await _account.FirebaseTokenAsync(cancel).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"{Base(uid)}/{path}")
        {
            Content = new StringContent(Document(fields).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancel).ConfigureAwait(false);
        await GoogleAccount.ReadJson(response, cancel).ConfigureAwait(false);
    }

    public static JsonObject Document(IDictionary<string, object?> fields)
    {
        var map = new JsonObject();
        foreach (var (key, value) in fields) map[key] = Encode(value);
        return new JsonObject { ["fields"] = map };
    }

    /// <summary>A value in Firestore's typed JSON: strings, whole numbers, doubles, booleans, times, maps and null.</summary>
    public static JsonObject Encode(object? value) => value switch
    {
        null => new JsonObject { ["nullValue"] = null },
        string s => new JsonObject { ["stringValue"] = s },
        bool b => new JsonObject { ["booleanValue"] = b },
        int or long or uint => new JsonObject { ["integerValue"] = Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) },
        double or float => new JsonObject { ["doubleValue"] = Convert.ToDouble(value, CultureInfo.InvariantCulture) },
        DateTimeOffset t => new JsonObject { ["timestampValue"] = t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) },
        DateTime t => Encode(new DateTimeOffset(t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Local) : t)),
        IDictionary<string, object?> m => new JsonObject { ["mapValue"] = Document(m) },
        _ => throw new ArgumentException($"Firestore can't store a {value.GetType().Name}."),
    };
}

/// <summary>
/// The full stats file in Google Drive's hidden app folder (drive.appdata): only OmniDeck can see it,
/// and it doesn't use up the user's visible Drive. One file per PC: omnideck-stats-pc-{id}.json.
/// </summary>
public sealed class DriveBackup
{
    private readonly HttpClient _http;
    private readonly GoogleAccount _account;

    public DriveBackup(HttpClient http, GoogleAccount account)
    {
        _http = http;
        _account = account;
    }

    public static string FileNameFor(uint pcId) => $"omnideck-stats-pc-{pcId}.json";

    public sealed record BackupFile(string Id, string Name, DateTimeOffset Modified);

    public async Task<IReadOnlyList<BackupFile>> ListAsync(CancellationToken cancel)
    {
        var json = await SendAsync(HttpMethod.Get,
            "https://www.googleapis.com/drive/v3/files?spaces=appDataFolder&pageSize=100&fields=files(id,name,modifiedTime)&q=" +
            Uri.EscapeDataString("name contains 'omnideck-stats-' and trashed = false"), null, cancel).ConfigureAwait(false);
        var list = new List<BackupFile>();
        foreach (var f in (json["files"] as JsonArray) ?? new JsonArray())
        {
            if (f is not JsonObject o || o["id"]?.ToString() is not { } id) continue;
            var modified = DateTimeOffset.TryParse(o["modifiedTime"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m : default;
            list.Add(new BackupFile(id, o["name"]?.ToString() ?? "", modified));
        }
        return list;
    }

    /// <summary>Creates or replaces this PC's backup file.</summary>
    public async Task UploadAsync(uint pcId, string json, CancellationToken cancel)
    {
        string name = FileNameFor(pcId);
        var existing = (await ListAsync(cancel).ConfigureAwait(false)).FirstOrDefault(f => f.Name == name);
        if (existing != null)
        {
            await SendAsync(HttpMethod.Patch, $"https://www.googleapis.com/upload/drive/v3/files/{existing.Id}?uploadType=media",
                new StringContent(json, Encoding.UTF8, "application/json"), cancel).ConfigureAwait(false);
            return;
        }
        var meta = new JsonObject { ["name"] = name, ["parents"] = new JsonArray("appDataFolder"), ["mimeType"] = "application/json" };
        var body = new MultipartContent("related")
        {
            new StringContent(meta.ToJsonString(), Encoding.UTF8, "application/json"),
            new StringContent(json, Encoding.UTF8, "application/json"),
        };
        await SendAsync(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart", body, cancel).ConfigureAwait(false);
    }

    public async Task<string> DownloadAsync(string fileId, CancellationToken cancel)
    {
        string token = await _account.DriveTokenAsync(cancel).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) await GoogleAccount.ReadJson(response, cancel).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
    }

    private async Task<JsonObject> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken cancel)
    {
        string token = await _account.DriveTokenAsync(cancel).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancel).ConfigureAwait(false);
        return await GoogleAccount.ReadJson(response, cancel).ConfigureAwait(false);
    }
}
