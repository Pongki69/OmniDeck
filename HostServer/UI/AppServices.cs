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
        Tracker.GameRunningChanged += OnGameRunningChanged;
    }

    public HostEngine Engine { get; }
    public SettingsStore Settings { get; }
    public GameLibrary Library { get; }
    public PlaytimeTracker Tracker { get; }
    public TelemetryService Telemetry { get; }

    /// <summary>The active game's settings over the global ones. Read by the engine for each new stream.</summary>
    public SessionPolicy CurrentPolicy()
    {
        var s = Settings.Current;
        var game = Tracker.ActiveGame;
        bool gameHasOwn = game != null && (!game.Profile.IsEmpty || game.Automation != null);
        return new SessionPolicy(
            game != null ? game.Profile.Over(s.DefaultProfile) : s.DefaultProfile.Clone(),
            (game?.Automation ?? s.Automation).Clone(),
            s.StreamDisplay,
            gameHasOwn ? game!.Name : null);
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
        Telemetry.Dispose();
        Tracker.Dispose();
    }
}
