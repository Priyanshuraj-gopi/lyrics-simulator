using System.Runtime.InteropServices;
using LyricsSimulator.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LyricsSimulator.App.Platform;

public sealed class MediaSessionService : IMediaSessionSource
{
    private const int MaxThumbnailBytes = 5 * 1024 * 1024;
    private readonly Lock _sessionLock = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private CancellationTokenSource? _debounceCts;
    private string _preferredPlayer = "Auto";
    private string _lastTrackKey = string.Empty;
    private bool _hasThumbnailForCurrentTrack;

    public event Action<TrackInfo>? TrackChanged;
    public event Action<bool, double, double, DateTimeOffset, double>? PlaybackUpdated;

    public void SetPreferredPlayer(string preferred)
    {
        _preferredPlayer = preferred;
        AttachBestSession();
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct);
            _manager.CurrentSessionChanged += OnSessionsChanged;
            _manager.SessionsChanged += OnSessionsChanged;
            AttachBestSession();
        }
        catch (Exception)
        {
            // GSMTC unavailable in restricted/headless contexts
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args) =>
        AttachBestSession();

    private void AttachBestSession()
    {
        lock (_sessionLock)
        {
            if (_manager == null) return;
            var next = SelectBestSession(_manager);
            if (ReferenceEquals(next, _activeSession)) return;

            if (_activeSession != null)
            {
                _activeSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _activeSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _activeSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }

            _activeSession = next;
            if (_activeSession != null)
            {
                _activeSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _activeSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _activeSession.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                EmitPlaybackAndTimeline(_activeSession);
                ScheduleMediaRead(_activeSession);
            }
            else
            {
                _lastTrackKey = string.Empty;
                _hasThumbnailForCurrentTrack = false;
                TrackChanged?.Invoke(new TrackInfo("", "", "", "", 0, null));
                PlaybackUpdated?.Invoke(false, 0, 0, DateTimeOffset.UtcNow, 1.0);
            }
        }
    }

    private GlobalSystemMediaTransportControlsSession? SelectBestSession(GlobalSystemMediaTransportControlsSessionManager mgr)
    {
        var sessions = mgr.GetSessions();
        if (sessions.Count == 0) return mgr.GetCurrentSession();

        GlobalSystemMediaTransportControlsSession? best = null;
        int bestScore = -1;

        foreach (var s in sessions)
        {
            try
            {
                string id = s.SourceAppUserModelId ?? "";
                bool playing = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                int score = playing ? 100 : 0;

                // Explicit player pin outranks unpinned playing background tabs
                if (_preferredPlayer.Equals("Spotify", StringComparison.OrdinalIgnoreCase) && id.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                    score += 200;
                else if (_preferredPlayer.Equals("Apple Music", StringComparison.OrdinalIgnoreCase) && id.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase))
                    score += 200;
                else if (id.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                    score += 20;
                else if (id.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase))
                    score += 10;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }
            catch (COMException) { }
        }

        return best ?? mgr.GetCurrentSession();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        ScheduleMediaRead(sender);

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        EmitPlaybackAndTimeline(sender);

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) =>
        EmitPlaybackAndTimeline(sender);

    private void EmitPlaybackAndTimeline(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var info = session.GetPlaybackInfo();
            var tl = session.GetTimelineProperties();
            bool isPlaying = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            double rate = info?.PlaybackRate ?? 1.0;
            double posMs = tl?.Position.TotalMilliseconds ?? 0;
            double durMs = tl?.EndTime.TotalMilliseconds ?? 0;
            var updated = tl?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
            if (updated <= DateTimeOffset.UnixEpoch) updated = DateTimeOffset.UtcNow;
            PlaybackUpdated?.Invoke(isPlaying, posMs, durMs, updated, rate);
        }
        catch (COMException) { }
    }

    private void ScheduleMediaRead(GlobalSystemMediaTransportControlsSession session)
    {
        CancellationToken token;
        lock (_sessionLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token);
                var props = await session.TryGetMediaPropertiesAsync().AsTask(token);
                if (props == null || token.IsCancellationRequested) return;

                var tl = session.GetTimelineProperties();
                double durMs = tl?.EndTime.TotalMilliseconds ?? 0;
                byte[]? thumb = await ReadThumbnailAsync(props.Thumbnail, token);
                var track = new TrackInfo(
                    session.SourceAppUserModelId ?? "",
                    props.Title ?? "",
                    props.Artist ?? "",
                    props.AlbumTitle ?? "",
                    durMs,
                    thumb);

                bool emit;
                lock (_sessionLock)
                {
                    bool newKey = track.NormalizedKey != _lastTrackKey;
                    emit = newKey || (!_hasThumbnailForCurrentTrack && thumb != null);
                    if (newKey)
                    {
                        _lastTrackKey = track.NormalizedKey;
                        _hasThumbnailForCurrentTrack = thumb != null;
                    }
                    else if (thumb != null)
                    {
                        _hasThumbnailForCurrentTrack = true;
                    }
                }

                if (emit)
                    TrackChanged?.Invoke(track);
            }
            catch (OperationCanceledException) { }
            catch (COMException) { }
        }, token);
    }

    private static async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? thumbRef, CancellationToken ct)
    {
        if (thumbRef == null) return null;
        try
        {
            using var stream = await thumbRef.OpenReadAsync().AsTask(ct);
            if (stream.Size > MaxThumbnailBytes) return null;
            using var netStream = stream.AsStreamForRead();
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int total = 0;
            int read;
            while ((read = await netStream.ReadAsync(buf, ct)) > 0)
            {
                total += read;
                if (total > MaxThumbnailBytes) return null;
                ms.Write(buf, 0, read);
            }
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_sessionLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            if (_manager != null)
            {
                _manager.CurrentSessionChanged -= OnSessionsChanged;
                _manager.SessionsChanged -= OnSessionsChanged;
            }
            if (_activeSession != null)
            {
                _activeSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _activeSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                _activeSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
                _activeSession = null;
            }
        }
    }
}
