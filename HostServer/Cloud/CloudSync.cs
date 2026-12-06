using System.Globalization;
using System.Net.Http;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.Cloud;

/// <summary>
/// Keeps the signed-in account up to date with this PC's play stats:
/// <list type="bullet">
/// <item><b>Firestore</b> (live, small): one document per game with its totals, one per day of the last week,
/// and one for this PC. Written a minute after play changes; unchanged games aren't written again.</item>
/// <item><b>Google Drive</b> (backup, full): the whole stats file with every session, at most once an hour
/// and whenever asked. Restore merges it back, for example after a reinstall.</item>
/// </list>
/// Nothing here runs on the UI thread or near the stream; a failure only waits for the next try.
/// </summary>
public sealed class CloudSync : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan BackupEvery = TimeSpan.FromHours(1);

    private readonly GameLibrary _library;
    private readonly Func<uint> _pcId;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly FirestoreClient? _firestore;
    private readonly DriveBackup? _drive;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Timer _timer;
    private readonly Dictionary<string, string> _sent = new();
    private volatile bool _dirty = true;
    private DateTime _lastBackup = DateTime.MinValue;
    private bool _disposed;

    public CloudSync(GameLibrary library, Func<uint> pcId)
    {
        _library = library;
        _pcId = pcId;
        if (CloudConfig.Load() is { } config)
        {
            Account = new GoogleAccount(config, _http);
            _firestore = new FirestoreClient(_http, Account);
            _drive = new DriveBackup(_http, Account);
            Account.Changed += () => { _sent.Clear(); _dirty = true; StatusChanged?.Invoke(); };
        }
        _library.Changed += OnLibraryChanged;
        _timer = new Timer(_ => _ = SyncAsync(force: false), null, TimeSpan.FromSeconds(20), Retry);
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
    }

    /// <summary>
    /// Back online: send what piled up while offline in a few seconds, instead of waiting for the
    /// 15-minute retry. Play is always saved on the PC first, so nothing is lost while offline.
    /// </summary>
    private void OnNetworkChanged(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable && _dirty && !_disposed) _timer.Change(TimeSpan.FromSeconds(5), Retry);
    }

    /// <summary>Null when cloud-config.json isn't set up: sign-in is off, Export and Import still work.</summary>
    public GoogleAccount? Account { get; }
    public bool Configured => Account != null;
    public DateTime? LastSynced { get; private set; }
    public DateTime? LastBackedUp => _lastBackup == DateTime.MinValue ? null : _lastBackup;
    public string? LastError { get; private set; }

    /// <summary>Raised (on any thread) when the sign-in, sync time or error changes.</summary>
    public event Action? StatusChanged;

    public string StatusText => Account?.Current == null ? "Not signed in"
        : LastError != null ? $"Couldn't sync: {LastError}"
        : LastSynced is DateTime t ? $"Synced {GameEntry.FormatAgo(DateTime.Now - t).ToLowerInvariant()}"
        : "Waiting to sync";

    public async Task<AccountInfo> SignInAsync(CancellationToken cancel)
    {
        var account = Account ?? throw new CloudException("Google sign-in isn't set up in this build.");
        var info = await account.SignInAsync(cancel).ConfigureAwait(false);
        _ = SyncAsync(force: true, backup: true);
        return info;
    }

    public void SignOut()
    {
        Account?.SignOut();
        LastSynced = null;
        LastError = null;
        _lastBackup = DateTime.MinValue;
        StatusChanged?.Invoke();
    }

    private void OnLibraryChanged()
    {
        _dirty = true;
        if (!_disposed) _timer.Change(Debounce, Retry);
    }

    /// <summary>Uploads what changed. <paramref name="force"/> also sends unchanged games; <paramref name="backup"/> also writes the Drive file.</summary>
    public async Task SyncAsync(bool force, bool backup = false)
    {
        var account = Account;
        if (account?.Current is not { } user || _firestore == null || _drive == null) return;
        if (!force && !_dirty && DateTime.Now - _lastBackup < BackupEvery) return;
        if (!await _busy.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            _dirty = false;
            if (force) _sent.Clear();
            uint pcId = _pcId();
            string pc = pcId.ToString(CultureInfo.InvariantCulture);
            var games = _library.Snapshot().Where(g => g.Sessions.Count > 0 || g.PlaytimeSeconds > 0).ToList();

            await _firestore.SetAsync(user.Uid, $"pcs/{pc}", new Dictionary<string, object?>
            {
                ["name"] = Environment.MachineName,
                ["lastSeen"] = DateTimeOffset.Now,
                ["appVersion"] = typeof(CloudSync).Assembly.GetName().Version?.ToString(3) ?? "",
                ["games"] = games.Count,
            }, cancel.Token).ConfigureAwait(false);

            foreach (var g in games)
            {
                var fields = GameFields(g, pc);
                string key = $"game:{g.Id}";
                string print = Fingerprint(fields);
                if (_sent.TryGetValue(key, out var was) && was == print) continue;
                await _firestore.SetAsync(user.Uid, $"games/{pc}_{g.Id}", fields, cancel.Token).ConfigureAwait(false);
                _sent[key] = print;
            }

            foreach (var (month, fields) in MonthFields(games, pc, DateTime.Now))
            {
                string key = $"month:{month}";
                string print = Fingerprint(fields);
                if (_sent.TryGetValue(key, out var was) && was == print) continue;
                await _firestore.SetAsync(user.Uid, $"months/{pc}_{month}", fields, cancel.Token).ConfigureAwait(false);
                _sent[key] = print;
            }

            if (backup || DateTime.Now - _lastBackup >= BackupEvery)
            {
                string json = StatsFile.Write(StatsFile.FromLibrary(_library.Snapshot(), pcId, Environment.MachineName));
                await _drive.UploadAsync(pcId, json, cancel.Token).ConfigureAwait(false);
                _lastBackup = DateTime.Now;
            }
            LastSynced = DateTime.Now;
            LastError = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or CloudException or System.Text.Json.JsonException)
        {
            _dirty = true;
            LastError = ex is HttpRequestException or TaskCanceledException or OperationCanceledException ? "no connection, will retry" : ex.Message;
            AppLog.Warn($"Cloud sync: {LastError}");
        }
        finally
        {
            _busy.Release();
            StatusChanged?.Invoke();
        }
    }

    /// <summary>
    /// Merges the Drive backup into the library: this PC's file, or after a reinstall (a new PC ID) the
    /// most recent one. Returns null when there's no backup yet.
    /// </summary>
    public async Task<StatsImportResult?> RestoreAsync(CancellationToken cancel)
    {
        if (Account?.Current == null || _drive == null) throw new CloudException("Sign in first.");
        var files = await _drive.ListAsync(cancel).ConfigureAwait(false);
        var pick = files.FirstOrDefault(f => f.Name == DriveBackup.FileNameFor(_pcId())) ?? files.OrderByDescending(f => f.Modified).FirstOrDefault();
        if (pick == null) return null;
        var doc = StatsFile.Read(await _drive.DownloadAsync(pick.Id, cancel).ConfigureAwait(false));
        return _library.ImportStats(doc);
    }

    public static Dictionary<string, object?> GameFields(GameEntry g, string pcId) => new()
    {
        ["name"] = g.Name,
        ["pcId"] = pcId,
        ["pcName"] = Environment.MachineName,
        ["playtimeSeconds"] = g.PlaytimeSeconds,
        ["runSeconds"] = (long)g.Sessions.Sum(s => s.RunTime),
        ["sessions"] = g.Sessions.Count,
        ["lastPlayed"] = g.LastPlayed is DateTime t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Local)) : null,
        // The phone shows it beside the game; unchanged, it doesn't make the document be written again.
        ["icon"] = GameIcons.For(g),
    };

    /// <summary>
    /// One document per month with play, for the last 13 months (enough for "this year" and a week that
    /// starts in last year): each day's seconds per game, and the games' names. The phone works out Today,
    /// This week, This month and This year from these. Only a month that changed is written again.
    /// </summary>
    public static IEnumerable<(string Month, Dictionary<string, object?> Fields)> MonthFields(IReadOnlyList<GameEntry> games, string pcId, DateTime now)
    {
        var first = new DateTime(now.Year, now.Month, 1).AddMonths(-12);
        for (var month = first; month <= now; month = month.AddMonths(1))
        {
            var days = new Dictionary<string, object?>();
            var names = new Dictionary<string, object?>();
            double total = 0;
            for (var day = month; day < month.AddMonths(1) && day <= now.Date; day = day.AddDays(1))
            {
                var perGame = new Dictionary<string, object?>();
                foreach (var g in games)
                {
                    double secs = g.Sessions.Sum(s => PlayStats.SecondsIn(s, day, day.AddDays(1)));
                    if (secs < 1) continue;
                    perGame[g.Id] = (long)secs;
                    names[g.Id] = g.Name;
                    total += secs;
                }
                if (perGame.Count > 0) days[day.Day.ToString("00", CultureInfo.InvariantCulture)] = perGame;
            }
            if (days.Count == 0) continue;
            string key = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            yield return (key, new Dictionary<string, object?>
            {
                ["month"] = key,
                ["pcId"] = pcId,
                ["pcName"] = Environment.MachineName,
                ["totalSeconds"] = (long)total,
                ["names"] = names,
                ["days"] = days,
            });
        }
    }

    private static string Fingerprint(Dictionary<string, object?> fields) => FirestoreClient.Document(fields).ToJsonString();

    public void Dispose()
    {
        _disposed = true;
        _library.Changed -= OnLibraryChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        _timer.Dispose();
        _http.Dispose();
    }
}
