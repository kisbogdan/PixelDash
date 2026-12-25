using Windows.Media.Control;

namespace PixelDash;

public sealed record MediaInfo(string Artist, string Title, string Album);

/// <summary>
/// Az éppen szóló szám adatai a Windows médiakezelőjéből (GlobalSystemMediaTransportControls), másodpercenként lekérdezve.
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    const int PollMs = 1000;
    static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);

    readonly CancellationTokenSource _cts = new();
    volatile MediaInfo? _current;

    /// <summary>Null, ha nincs médialejátszó.</summary>
    public MediaInfo? Current => _current;

    public MediaWatcher() => _ = Task.Run(Run);

    async Task Run()
    {
        var ct = _cts.Token;
        GlobalSystemMediaTransportControlsSessionManager? manager = null;
        string? lastError = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                manager ??= await RequestManager();
                _current = await Read(manager);
                lastError = null;
            }
            catch (Exception ex)
            {
                // pl. a lejátszó épp kilépett, vagy a médiaszolgáltatás újraindult
                if (ex.Message != lastError) Log.Write("Media info: " + ex.Message);
                lastError = ex.Message;
                manager = null;
                _current = null;
            }
            try { await Task.Delay(PollMs, ct); }
            catch (OperationCanceledException) { }
        }
    }

    public static Task<GlobalSystemMediaTransportControlsSessionManager> RequestManager() =>
        GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(CallTimeout);

    public static async Task<MediaInfo?> Read(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        // az aktuális munkamenet lehet szüneteltetett, miközben egy másik szól: a szóló az érdekes
        var current = manager.GetCurrentSession();
        var session = IsPlaying(current) ? current : manager.GetSessions().FirstOrDefault(IsPlaying) ?? current;
        if (session is null) return null;
        var p = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallTimeout);
        if (p is null) return null;
        string artist = string.IsNullOrWhiteSpace(p.Artist) ? p.AlbumArtist : p.Artist;
        return new(artist ?? "", p.Title ?? "", p.AlbumTitle ?? "");
    }

    public static bool IsPlaying(GlobalSystemMediaTransportControlsSession? s) =>
        s?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    public void Dispose() => _cts.Cancel();
}
