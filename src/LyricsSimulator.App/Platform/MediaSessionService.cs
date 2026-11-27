using System.Runtime.InteropServices;
using LyricsSimulator.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LyricsSimulator.App.Platform;

public sealed class MediaSessionService : IMediaSessionSource, IMediaTransportController
{
    private const int MaxThumbnailBytes = 5 * 1024 * 1024;
    private readonly Lock _sessionLock = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private CancellationTokenSource? _debounceCts;
    private CancellationTokenSource? _pollCts;
    private long _sessionGeneration;
    private bool _disposed;
    private string _preferredPlayer = "Auto";
    private string _lastTrackKey = string.Empty;
    private bool _hasThumbnailForCurrentTrack;
    private PlaybackCapabilities _currentCapabilities = PlaybackCapabilities.None;

    private bool _lastEmitValid;
    private bool _lastEmitPlaying;
    private double _lastEmitPosMs;
    private double _lastEmitDurMs;
    private DateTimeOffset _lastEmitUpdated;
    private double _lastEmitRate;

    public event Action<TrackInfo>? TrackChanged;
    public event Action<bool, double, double, DateTimeOffset, double>? PlaybackUpdated;
    public event Action<PlaybackCapabilities>? CapabilitiesChanged;

    public PlaybackCapabilities CurrentCapabilities
    {
        get { lock (_sessionLock) return _currentCapabilities; }
    }

    public void SetPreferredPlayer(string preferred)
    {
        lock (_sessionLock)
            _preferredPlayer = preferred;
        AttachBestSession();
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct);
            lock (_sessionLock)
            {
                if (_disposed || ct.IsCancellationRequested) return;
                _manager = mgr;
                _manager.CurrentSessionChanged += OnSessionsChanged;
                _manager.SessionsChanged += OnSessionsChanged;
                _pollCts?.Cancel();
                _pollCts = new CancellationTokenSource();
                _ = PollTimelineLoopAsync(_pollCts.Token);
            }
            AttachBestSession();
        }
        catch (OperationCanceledException) { }
        catch (COMException) { }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args) =>
        AttachBestSession();

    private void AttachBestSession()
    {
        GlobalSystemMediaTransportControlsSession? attached = null;
        bool emitIdle = false;

        lock (_sessionLock)
        {
            if (_disposed || _manager == null) return;
            GlobalSystemMediaTransportControlsSession? next = SelectBestSessionSafe(_manager);
            if (ReferenceEquals(next, _activeSession)) return;

            _sessionGeneration++;
            if (_activeSession != null)
            {
                try
                {
                    _activeSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                    _activeSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                    _activeSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
                }
                catch (COMException) { }
            }

            _activeSession = next;
            if (_activeSession != null)
            {
                try
                {
                    _activeSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                    _activeSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                    _activeSession.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                    _lastEmitValid = false;
                    attached = _activeSession;
                }
                catch (COMException)
                {
                    _activeSession = null;
                    _lastTrackKey = string.Empty;
                    _hasThumbnailForCurrentTrack = false;
                    _lastEmitValid = false;
                    emitIdle = true;
                }
            }
            else
            {
                _lastTrackKey = string.Empty;
                _hasThumbnailForCurrentTrack = false;
                _lastEmitValid = false;
                _currentCapabilities = PlaybackCapabilities.None;
                emitIdle = true;
            }
        }

        // Invoke external subscribers strictly outside _sessionLock
        if (attached != null)
        {
            EmitPlaybackAndTimeline(attached, forceEmit: true);
            ScheduleMediaRead(attached);
        }
        else if (emitIdle)
        {
            CapabilitiesChanged?.Invoke(PlaybackCapabilities.None);
            TrackChanged?.Invoke(TrackInfo.Empty);
            PlaybackUpdated?.Invoke(false, 0, 0, DateTimeOffset.UtcNow, 1.0);
        }
    }

    private GlobalSystemMediaTransportControlsSession? SelectBestSessionSafe(GlobalSystemMediaTransportControlsSessionManager mgr)
    {
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = mgr.GetSessions();
        }
        catch (COMException)
        {
            return null;
        }

        if (sessions.Count == 0)
        {
            try { return mgr.GetCurrentSession(); }
            catch (COMException) { return null; }
        }

        string? currentId = null;
        try { currentId = mgr.GetCurrentSession()?.SourceAppUserModelId; }
        catch (COMException) { }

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
                if (_preferredPlayer.Equals("Spotify", StringComparison.OrdinalIgnoreCase) && IsSpotifySession(id))
                    score += 200;
                else if (_preferredPlayer.Equals("Apple Music", StringComparison.OrdinalIgnoreCase) && IsAppleMusicSession(id))
                    score += 200;
                else if (IsSpotifySession(id) || IsAppleMusicSession(id))
                    score += 15;

                if (!string.IsNullOrEmpty(currentId) && string.Equals(id, currentId, StringComparison.OrdinalIgnoreCase))
                    score += 5;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }
            catch (COMException) { }
        }

        if (best != null) return best;
        try { return mgr.GetCurrentSession(); }
        catch (COMException) { return null; }
    }

    private static bool IsSpotifySession(string id) =>
        id.Contains("Spotify", StringComparison.OrdinalIgnoreCase);

    private static bool IsAppleMusicSession(string id) =>
        id.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)
        || id.Contains("Apple Music", StringComparison.OrdinalIgnoreCase)
        || id.Contains("iTunes", StringComparison.OrdinalIgnoreCase)
        || id.Contains("Cider", StringComparison.OrdinalIgnoreCase);

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        ScheduleMediaRead(sender);

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        EmitPlaybackAndTimeline(sender, forceEmit: false);

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) =>
        EmitPlaybackAndTimeline(sender, forceEmit: false);

    private async Task PollTimelineLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                GlobalSystemMediaTransportControlsSession? session;
                bool activePlaying;
                lock (_sessionLock)
                {
                    if (_disposed) return;
                    session = _activeSession;
                    activePlaying = _lastEmitValid && _lastEmitPlaying;
                }
                if (session == null || !activePlaying)
                {
                    AttachBestSession();
                    lock (_sessionLock) { session = _activeSession; }
                }
                if (session != null)
                    EmitPlaybackAndTimeline(session, forceEmit: false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void EmitPlaybackAndTimeline(GlobalSystemMediaTransportControlsSession session, bool forceEmit)
    {
        try
        {
            var info = session.GetPlaybackInfo();
            var tl = session.GetTimelineProperties();
            bool isPlaying = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            double rate = info?.PlaybackRate ?? 1.0;
            double startMs = tl?.StartTime.TotalMilliseconds ?? 0;
            double posMs = Math.Max(0, (tl?.Position.TotalMilliseconds ?? 0) - startMs);
            double durMs = Math.Max(0, (tl?.EndTime.TotalMilliseconds ?? 0) - startMs);
            var updated = tl?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
            if (updated <= DateTimeOffset.UnixEpoch) updated = DateTimeOffset.UtcNow;

            var ctrls = info?.Controls;
            var caps = new PlaybackCapabilities(
                HasSession: true,
                CanPlayPause: ctrls != null && (ctrls.IsPlayEnabled || ctrls.IsPauseEnabled || ctrls.IsPlayPauseToggleEnabled),
                CanNext: ctrls?.IsNextEnabled ?? false,
                CanPrevious: ctrls?.IsPreviousEnabled ?? false,
                CanSeek: ctrls?.IsPlaybackPositionEnabled ?? false);

            bool capsChanged = false;
            bool timelineChanged = false;
            lock (_sessionLock)
            {
                if (_disposed || !ReferenceEquals(session, _activeSession)) return;
                if (caps != _currentCapabilities)
                {
                    _currentCapabilities = caps;
                    capsChanged = true;
                }

                timelineChanged = forceEmit || !_lastEmitValid ||
                    _lastEmitPlaying != isPlaying ||
                    Math.Abs(_lastEmitPosMs - posMs) >= 1.0 ||
                    Math.Abs(_lastEmitDurMs - durMs) >= 1.0 ||
                    _lastEmitUpdated != updated ||
                    Math.Abs(_lastEmitRate - rate) >= 0.001;

                if (timelineChanged)
                {
                    _lastEmitValid = true;
                    _lastEmitPlaying = isPlaying;
                    _lastEmitPosMs = posMs;
                    _lastEmitDurMs = durMs;
                    _lastEmitUpdated = updated;
                    _lastEmitRate = rate;
                }
            }

            if (capsChanged)
                CapabilitiesChanged?.Invoke(caps);
            if (timelineChanged)
                PlaybackUpdated?.Invoke(isPlaying, posMs, durMs, updated, rate);
        }
        catch (COMException) { }
    }

    public async Task<bool> TryTogglePlayPauseAsync(CancellationToken ct = default)
    {
        var session = GetActiveSessionSnapshot();
        if (session == null || ct.IsCancellationRequested) return false;
        try { return await session.TryTogglePlayPauseAsync().AsTask(ct); }
        catch (OperationCanceledException) { return false; }
        catch (COMException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public async Task<bool> TrySkipNextAsync(CancellationToken ct = default)
    {
        var session = GetActiveSessionSnapshot();
        if (session == null || ct.IsCancellationRequested) return false;
        try { return await session.TrySkipNextAsync().AsTask(ct); }
        catch (OperationCanceledException) { return false; }
        catch (COMException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public async Task<bool> TrySkipPreviousAsync(CancellationToken ct = default)
    {
        var session = GetActiveSessionSnapshot();
        if (session == null || ct.IsCancellationRequested) return false;
        try { return await session.TrySkipPreviousAsync().AsTask(ct); }
        catch (OperationCanceledException) { return false; }
        catch (COMException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public async Task<bool> TrySeekRelativeAsync(double deltaMs, CancellationToken ct = default)
    {
        var session = GetActiveSessionSnapshot();
        if (session == null || ct.IsCancellationRequested) return false;
        try
        {
            var tl = session.GetTimelineProperties();
            if (tl == null) return false;
            long currentTicks = tl.Position.Ticks;
            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing &&
                tl.LastUpdatedTime > DateTimeOffset.UnixEpoch)
            {
                double elapsedMs = Math.Max(0, (DateTimeOffset.UtcNow - tl.LastUpdatedTime).TotalMilliseconds) * (info.PlaybackRate ?? 1.0);
                currentTicks += (long)Math.Round(elapsedMs * TimeSpan.TicksPerMillisecond);
            }
            long targetTicks = PlaybackCapabilities.ComputeClampedSeekTicks(
                tl.StartTime.Ticks,
                tl.EndTime.Ticks,
                currentTicks,
                deltaMs);
            return await session.TryChangePlaybackPositionAsync(targetTicks).AsTask(ct);
        }
        catch (OperationCanceledException) { return false; }
        catch (COMException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private GlobalSystemMediaTransportControlsSession? GetActiveSessionSnapshot()
    {
        lock (_sessionLock)
            return _disposed ? null : _activeSession;
    }

    private void ScheduleMediaRead(GlobalSystemMediaTransportControlsSession session)
    {
        CancellationTokenSource cts;
        CancellationToken token;
        long generation;
        lock (_sessionLock)
        {
            if (_disposed) return;
            try { _debounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            cts = new CancellationTokenSource();
            _debounceCts = cts;
            token = cts.Token;
            generation = _sessionGeneration;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token);
                var props = await session.TryGetMediaPropertiesAsync().AsTask(token);
                if (props == null || token.IsCancellationRequested) return;

                var tl = session.GetTimelineProperties();
                double durMs = Math.Max(0, (tl?.EndTime.TotalMilliseconds ?? 0) - (tl?.StartTime.TotalMilliseconds ?? 0));
                if (durMs <= 1000)
                {
                    // Apple Music often populates EndTime slightly after MediaPropertiesChanged
                    await Task.Delay(160, token);
                    tl = session.GetTimelineProperties();
                    durMs = Math.Max(0, (tl?.EndTime.TotalMilliseconds ?? 0) - (tl?.StartTime.TotalMilliseconds ?? 0));
                }
                byte[]? thumb = await ReadThumbnailAsync(props.Thumbnail, token);
                var track = TrackInfo.FromMediaProperties(
                    session.SourceAppUserModelId,
                    props.Title,
                    props.Artist,
                    props.AlbumTitle,
                    durMs,
                    thumb);

                bool emit;
                lock (_sessionLock)
                {
                    if (_disposed || generation != _sessionGeneration || !ReferenceEquals(session, _activeSession))
                        return;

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
                {
                    TrackChanged?.Invoke(track);
                    EmitPlaybackAndTimeline(session, forceEmit: true);
                }
            }
            catch (OperationCanceledException) { }
            catch (COMException) { }
            finally
            {
                lock (_sessionLock)
                {
                    if (ReferenceEquals(_debounceCts, cts))
                        _debounceCts = null;
                }
                cts.Dispose();
            }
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
            _disposed = true;
            _sessionGeneration++;
            try { _debounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _pollCts?.Cancel(); _pollCts?.Dispose(); } catch (ObjectDisposedException) { }
            _pollCts = null;
            if (_manager != null)
            {
                try
                {
                    _manager.CurrentSessionChanged -= OnSessionsChanged;
                    _manager.SessionsChanged -= OnSessionsChanged;
                }
                catch (COMException) { }
                _manager = null;
            }
            if (_activeSession != null)
            {
                try
                {
                    _activeSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                    _activeSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                    _activeSession.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
                }
                catch (COMException) { }
                _activeSession = null;
            }
        }
    }
}
