using Windows.Media.Control;

namespace AutoPause;

/// <summary>Pauses and plays the music app through Windows' media controls (the same ones the media keys use).</summary>
sealed class Music
{
    GlobalSystemMediaTransportControlsSessionManager? manager;

    // The session list is read once and again only when Windows says it changed, not on every tick.
    IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = [];

    public async Task InitAsync()
    {
        manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        manager.SessionsChanged += (m, _) => sessions = m.GetSessions();
        sessions = manager.GetSessions();
    }

    GlobalSystemMediaTransportControlsSession? Find(Settings s) =>
        sessions.FirstOrDefault(x => s.IsMusic(x.SourceAppUserModelId));

    public bool IsPlaying(Settings s)
    {
        try { return Find(s)?.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch
        {
            sessions = manager?.GetSessions() ?? []; // the session closed; re-read the list
            return false;
        }
    }

    public async Task<bool> PauseAsync(Settings s) => Find(s) is { } x && await x.TryPauseAsync();

    public async Task<bool> PlayAsync(Settings s) => Find(s) is { } x && await x.TryPlayAsync();
}
