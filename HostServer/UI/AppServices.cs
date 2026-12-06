using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.Telemetry;

namespace RemoteGameStreamer.Host.UI;

/// <summary>Everything the window's pages share. Created once in App.OnStartup.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(HostEngine engine)
    {
        Engine = engine;
        Settings = new SettingsStore();
        Library = new GameLibrary();
        Tracker = new PlaytimeTracker(Library, () => Settings.Current.Tracking, () => engine.Status.State == HostState.Streaming);
        Telemetry = new TelemetryService(engine, Tracker);

        engine.Policy = CurrentPolicy;
        if (Settings.Current.DeviceId == 0)
        {
            Settings.Current.DeviceId = Network.PcAccess.NewDeviceId();
            Settings.Save();
        }
        engine.Access = CurrentAccess;
        UpgradeSecrets();
        Tracker.GameRunningChanged += OnGameRunningChanged;
        Cloud = new Cloud.CloudSync(Library, () => Settings.Current.DeviceId);
    }

    public HostEngine Engine { get; }
    public SettingsStore Settings { get; }
    public GameLibrary Library { get; }
    public PlaytimeTracker Tracker { get; }
    public TelemetryService Telemetry { get; }
    /// <summary>Google sign-in, Firestore stats and the Drive backup. Off (but harmless) without cloud-config.json.</summary>
    public Cloud.CloudSync Cloud { get; }

    /// <summary>The active game's settings over the global ones. Read by the engine for each new stream.</summary>
    public SessionPolicy CurrentPolicy()
    {
        var s = Settings.Current;
        var game = Tracker.ActiveGame;
        bool gameHasOwn = game != null && (!game.Profile.IsEmpty || game.Automation != null);
        return new SessionPolicy(
            // The phone's own settings decide the stream; only a game's own profile (set on purpose for that game) overrides them.
            game != null ? game.Profile.Clone() : new StreamProfile(),
            (game?.Automation ?? s.Automation).Clone(),
            s.StreamDisplay,
            gameHasOwn ? game!.Name : null);
    }

    /// <summary>What a phone may learn about this PC, and its password key. Read for each lookup and connection.</summary>
    public Network.AccessInfo CurrentAccess()
    {
        var s = Settings.Current;
        return new Network.AccessInfo(s.DeviceId, Environment.MachineName, SecretVault.Unprotect(s.AccessPasswordKey));
    }

    /// <summary>Re-saves a password key written by an older version in plain form, encrypted with DPAPI.</summary>
    private void UpgradeSecrets()
    {
        var s = Settings.Current;
        if (!SecretVault.NeedsUpgrade(s.AccessPasswordKey)) return;
        if (SecretVault.Upgrade(s.AccessPasswordKey!) is { } upgraded)
        {
            s.AccessPasswordKey = upgraded;
            Settings.Save();
            AppLog.Info("The access password is now stored encrypted for this Windows user.");
        }
        else
        {
            AppLog.Warn("Couldn't encrypt the stored access password, so it was left as it was. Set it again in Settings › Network to retry.");
        }
    }

    private void OnGameRunningChanged(GameEntry game, bool running)
    {
        if (Engine.Status.State != HostState.Streaming) return;
        // Sound can switch on the fly. Resolution, codec and frame rate are agreed with the phone
        // when it connects, so those wait for the next connection rather than breaking the stream.
        Engine.Automation.SwitchAudio(CurrentPolicy().Automation);
        if (running && !game.Profile.IsEmpty)
            AppLog.Info($"{game.Name} has its own stream profile. Reconnect the phone to use it.");
    }

    public void Dispose()
    {
        Cloud.Dispose();
        Telemetry.Dispose();
        Tracker.Dispose();
    }
}
