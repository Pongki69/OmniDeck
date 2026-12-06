namespace RemoteGameStreamer.Host.Library;

/// <summary>
/// Per-game "mouse and keyboard while the launcher is open", as pure logic. Starting a game that wants
/// it turns the phone's mouse and keyboard on; once the game's own process runs they go off; when the
/// game closes (or never starts within <see cref="Timeout"/>) they go back to how they were before.
/// Every method returns the new setting, or null to leave it alone.
/// </summary>
public sealed class LauncherInput
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);

    private string? _gameId;
    private bool _before;
    private bool _inGame;
    private DateTime _since;

    /// <summary>The game whose launcher currently has the mouse and keyboard on, if any.</summary>
    public string? Waiting => _gameId != null && !_inGame ? _gameId : null;

    public bool? Launched(string gameId, bool wantsLauncherInput, bool currentlyAllowed, DateTime now)
    {
        if (!wantsLauncherInput) return null;
        if (_gameId == null) _before = currentlyAllowed; // a second launch keeps the first "before"
        _gameId = gameId;
        _inGame = false;
        _since = now;
        return true;
    }

    public bool? GameStarted(string gameId)
    {
        if (gameId != _gameId || _inGame) return null;
        _inGame = true;
        return false;
    }

    public bool? GameStopped(string gameId)
    {
        if (gameId != _gameId) return null;
        _gameId = null;
        return _before;
    }

    /// <summary>Call now and then: gives up on a launcher that never started the game.</summary>
    public bool? Tick(DateTime now)
    {
        if (_gameId == null || _inGame || now - _since < Timeout) return null;
        _gameId = null;
        return _before;
    }

    /// <summary>The user flipped the switch themselves: stop managing it.</summary>
    public void Forget() => _gameId = null;
}
