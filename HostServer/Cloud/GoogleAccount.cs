using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.Cloud;

/// <summary>Who is signed in. Never holds a token.</summary>
public sealed record AccountInfo(string Uid, string Email, string? DisplayName, string? PhotoUrl = null);

/// <summary>
/// "Sign in with Google" for the PC, and the tokens that follow from it:
/// <list type="bullet">
/// <item>Google sign-in in the browser (OAuth 2.0 for installed apps, PKCE, a one-time loopback redirect),
/// asking for the profile and Drive's hidden app folder (drive.appdata, which can't see the user's own files).</item>
/// <item>The Google ID token exchanged for a Firebase session (uid, ID token, refresh token) for Firestore.</item>
/// </list>
/// Both refresh tokens are kept in account.bin, encrypted for this Windows user (DPAPI). Tokens are never logged.
/// </summary>
public sealed class GoogleAccount
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string Scopes = "openid email profile https://www.googleapis.com/auth/drive.appdata";

    private readonly CloudConfig _config;
    private readonly HttpClient _http;
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Saved? _saved;
    private string? _firebaseIdToken, _googleAccessToken;
    private DateTime _firebaseExpiry, _googleExpiry;

    public GoogleAccount(CloudConfig config, HttpClient http, string? file = null)
    {
        _config = config;
        _http = http;
        _file = file ?? Path.Combine(AppPaths.Root, "account.bin");
        _avatarFile = Path.Combine(Path.GetDirectoryName(_file)!, "avatar.png");
        _saved = Load(_file);
    }

    private readonly string _avatarFile;

    public AccountInfo? Current => _saved is { } s ? new AccountInfo(s.Uid, s.Email, s.DisplayName, s.PhotoUrl) : null;

    /// <summary>
    /// The signed-in user's Google profile picture as a local file, for the title bar. Downloaded once (and again
    /// after a week, in case it changed); null when signed out, or when the account has no picture or is offline.
    /// Accounts signed in before pictures were kept ask Google's profile endpoint for its link, with the
    /// "profile" permission they already gave.
    /// </summary>
    public async Task<string?> AvatarFileAsync(CancellationToken cancel)
    {
        if (_saved is not { } saved) return null;
        try
        {
            if (File.Exists(_avatarFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_avatarFile) < TimeSpan.FromDays(7)) return _avatarFile;
            string? url = saved.PhotoUrl;
            if (string.IsNullOrEmpty(url))
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
                ask.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await DriveTokenAsync(cancel).ConfigureAwait(false));
                using var reply = await _http.SendAsync(ask, cancel).ConfigureAwait(false);
                var info = await ReadJson(reply, cancel).ConfigureAwait(false);
                url = info["picture"]?.GetValue<string>();
                if (string.IsNullOrEmpty(url)) return File.Exists(_avatarFile) ? _avatarFile : null;
                if (_saved is { } still && still.Uid == saved.Uid)
                {
                    _saved = still with { PhotoUrl = url };
                    Store(_file, _saved);
                }
            }
            // Google picture links take a size; ask for one sharp enough for a 32 px circle on a high-DPI screen.
            url = System.Text.RegularExpressions.Regex.Replace(url, @"=s\d+(-c)?$", "") + "=s128-c";
            byte[] bytes = await _http.GetByteArrayAsync(url, cancel).ConfigureAwait(false);
            string temp = _avatarFile + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, cancel).ConfigureAwait(false);
            File.Move(temp, _avatarFile, overwrite: true);
            return _avatarFile;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or CloudException or TaskCanceledException or UnauthorizedAccessException)
        {
            AppLog.Info($"The account picture couldn't be fetched: {ex.Message}");
            return File.Exists(_avatarFile) ? _avatarFile : null;
        }
    }
    public CloudConfig Config => _config;

    public event Action? Changed;

    /// <summary>Opens the browser for Google sign-in and waits (up to 5 minutes) for the user to finish.</summary>
    public async Task<AccountInfo> SignInAsync(CancellationToken cancel)
    {
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomNumberGenerator.GetBytes(16));

        // A free port on the loopback address, for this one redirect.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        string redirect = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(redirect);
        listener.Start();

        string url = AuthEndpoint + "?" + Query(
            ("client_id", _config.DesktopClientId), ("redirect_uri", redirect), ("response_type", "code"), ("scope", Scopes),
            ("code_challenge", challenge), ("code_challenge_method", "S256"), ("state", state),
            ("access_type", "offline"), ("prompt", "consent select_account"));
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var contextTask = listener.GetContextAsync();
        var done = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeout.Token)).ConfigureAwait(false);
        if (done != contextTask) throw new OperationCanceledException("Sign-in was not finished in the browser.");
        var context = await contextTask.ConfigureAwait(false);
        var q = context.Request.QueryString;
        bool ok = q["state"] == state && !string.IsNullOrEmpty(q["code"]);
        await Reply(context.Response, ok
            ? "You're signed in to OmniDeck. You can close this tab."
            : "Sign-in didn't finish. Go back to OmniDeck and try again.").ConfigureAwait(false);
        if (!ok) throw new CloudException(q["error"] == "access_denied" ? "Sign-in was cancelled." : "Sign-in didn't finish. Try again.");

        var google = await PostForm(TokenEndpoint, cancel,
            ("code", q["code"]!), ("client_id", _config.DesktopClientId), ("client_secret", _config.DesktopClientSecret),
            ("redirect_uri", redirect), ("grant_type", "authorization_code"), ("code_verifier", verifier)).ConfigureAwait(false);
        string idToken = Str(google, "id_token");
        string googleRefresh = Str(google, "refresh_token");
        _googleAccessToken = Str(google, "access_token");
        _googleExpiry = DateTime.UtcNow.AddSeconds(Num(google, "expires_in", 3600) - 120);

        // Google's ID token for a Firebase session: the uid every device of this user shares.
        var firebase = await PostJson($"https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp?key={_config.ApiKey}", new JsonObject
        {
            ["postBody"] = $"id_token={idToken}&providerId=google.com",
            ["requestUri"] = "http://localhost",
            ["returnSecureToken"] = true,
            ["returnIdpCredential"] = false,
        }, cancel).ConfigureAwait(false);
        _firebaseIdToken = Str(firebase, "idToken");
        _firebaseExpiry = DateTime.UtcNow.AddSeconds(Num(firebase, "expiresIn", 3600) - 300);

        _saved = new Saved(Str(firebase, "localId"), Str(firebase, "email"), firebase["displayName"]?.GetValue<string>(),
            Str(firebase, "refreshToken"), googleRefresh, firebase["photoUrl"]?.GetValue<string>());
        try { File.Delete(_avatarFile); } catch (IOException) { } // maybe a different account: fetch its picture
        Store(_file, _saved);
        AppLog.Info($"Signed in to Google as {_saved.Email}.");
        Changed?.Invoke();
        return Current!;
    }

    public void SignOut()
    {
        _saved = null;
        _firebaseIdToken = _googleAccessToken = null;
        try { File.Delete(_file); } catch (IOException) { }
        try { File.Delete(_avatarFile); } catch (IOException) { }
        AppLog.Info("Signed out of Google.");
        Changed?.Invoke();
    }

    /// <summary>A Firebase ID token for Firestore, refreshed when under 5 minutes from expiry.</summary>
    public async Task<string> FirebaseTokenAsync(CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var saved = _saved ?? throw new CloudException("Not signed in.");
            if (_firebaseIdToken != null && DateTime.UtcNow < _firebaseExpiry) return _firebaseIdToken;
            var reply = await PostForm($"https://securetoken.googleapis.com/v1/token?key={_config.ApiKey}", cancel,
                ("grant_type", "refresh_token"), ("refresh_token", saved.FirebaseRefresh)).ConfigureAwait(false);
            _firebaseIdToken = Str(reply, "id_token");
            _firebaseExpiry = DateTime.UtcNow.AddSeconds(Num(reply, "expires_in", 3600) - 300);
            if (reply["refresh_token"]?.GetValue<string>() is { Length: > 0 } rotated && rotated != saved.FirebaseRefresh)
            {
                _saved = saved with { FirebaseRefresh = rotated };
                Store(_file, _saved);
            }
            return _firebaseIdToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A Google access token for Drive's app folder.</summary>
    public async Task<string> DriveTokenAsync(CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var saved = _saved ?? throw new CloudException("Not signed in.");
            if (_googleAccessToken != null && DateTime.UtcNow < _googleExpiry) return _googleAccessToken;
            var reply = await PostForm(TokenEndpoint, cancel,
                ("client_id", _config.DesktopClientId), ("client_secret", _config.DesktopClientSecret),
                ("refresh_token", saved.GoogleRefresh), ("grant_type", "refresh_token")).ConfigureAwait(false);
            _googleAccessToken = Str(reply, "access_token");
            _googleExpiry = DateTime.UtcNow.AddSeconds(Num(reply, "expires_in", 3600) - 120);
            return _googleAccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------- HTTP helpers. Error messages carry Google's error code, never a token. ----------

    private async Task<JsonObject> PostForm(string url, CancellationToken cancel, params (string Key, string Value)[] form)
    {
        using var response = await _http.PostAsync(url, new FormUrlEncodedContent(form.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))), cancel).ConfigureAwait(false);
        return await ReadJson(response, cancel).ConfigureAwait(false);
    }

    private async Task<JsonObject> PostJson(string url, JsonObject body, CancellationToken cancel)
    {
        using var response = await _http.PostAsync(url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), cancel).ConfigureAwait(false);
        return await ReadJson(response, cancel).ConfigureAwait(false);
    }

    internal static async Task<JsonObject> ReadJson(HttpResponseMessage response, CancellationToken cancel)
    {
        string text = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        JsonObject? json = null;
        try { json = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { }
        if (!response.IsSuccessStatusCode)
        {
            string code = json?["error"] switch
            {
                JsonObject e => e["message"]?.ToString() ?? e["status"]?.ToString() ?? "",
                JsonValue v => v.ToString(),
                _ => "",
            };
            throw new CloudException($"Google answered {(int)response.StatusCode} {code}".Trim(), response.StatusCode);
        }
        return json ?? new JsonObject();
    }

    private static async Task Reply(HttpListenerResponse response, string message)
    {
        byte[] body = Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>OmniDeck</title></head>" +
            $"<body style=\"font-family:Segoe UI,sans-serif;background:#080c12;color:#f3f6f9;display:flex;align-items:center;justify-content:center;height:100vh;margin:0\">" +
            $"<p style=\"font-size:20px\">{WebUtility.HtmlEncode(message)}</p></body></html>");
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body).ConfigureAwait(false);
        response.Close();
    }

    private static string Query(params (string Key, string Value)[] items) =>
        string.Join("&", items.Select(i => Uri.EscapeDataString(i.Key) + "=" + Uri.EscapeDataString(i.Value)));

    private static string Str(JsonObject o, string key) =>
        o[key]?.GetValue<string>() is { Length: > 0 } v ? v : throw new CloudException($"Google's answer had no {key}.");

    private static double Num(JsonObject o, string key, double fallback) => o[key] switch
    {
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
        _ => fallback,
    };

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---------- account.bin: the signed-in user and both refresh tokens, DPAPI-encrypted. ----------

    private sealed record Saved(string Uid, string Email, string? DisplayName, string FirebaseRefresh, string GoogleRefresh, string? PhotoUrl = null);

    private static Saved? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var plain = SecretVault.Unprotect(File.ReadAllText(file));
            return plain == null ? null : JsonSerializer.Deserialize<Saved>(plain);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn($"The saved Google sign-in couldn't be read, so you're signed out: {ex.Message}");
            return null;
        }
    }

    private static void Store(string file, Saved saved)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        AtomicFile.WriteAllText(file, SecretVault.Protect(JsonSerializer.SerializeToUtf8Bytes(saved)));
    }
}

public sealed class CloudException : Exception
{
    public CloudException(string message, HttpStatusCode? status = null) : base(message) => Status = status;
    public HttpStatusCode? Status { get; }
}
