using Windows.Media.Control;

namespace AutoPause;

/// <summary>Pauses and plays the music app through Windows' media controls (the same ones the media keys use).</summary>
sealed class Music
{
    GlobalSystemMediaTransportControlsSessionManager? manager;

    public async Task InitAsync() =>
        manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

    GlobalSystemMediaTransportControlsSession? Find(Settings s) =>
        manager?.GetSessions().FirstOrDefault(x => s.IsMusic(x.SourceAppUserModelId));

    public bool IsPlaying(Settings s) =>
        Find(s)?.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    public async Task<bool> PauseAsync(Settings s) => Find(s) is { } x && await x.TryPauseAsync();

    public async Task<bool> PlayAsync(Settings s) => Find(s) is { } x && await x.TryPlayAsync();
}
