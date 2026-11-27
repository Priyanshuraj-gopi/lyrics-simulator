using System.Diagnostics;

namespace LyricsSimulator.Core.Engine;

/// <summary>
/// Monotonic Stopwatch playback clock with PlaybackRate, deadband, slew, and seek-snap reconciliation.
/// </summary>
public sealed class PlaybackClock
{
    private const double DeadbandMs = 20.0;
    private const double SeekSnapThresholdMs = 500.0;
    private const double SlewDurationMs = 200.0;

    private readonly Func<long> _timestampProvider;
    private readonly double _tickToMs;

    private bool _isPlaying;
    private double _playbackRate = 1.0;
    private double _anchorPosMs;
    private long _anchorTicks;
    private double _durationMs;
    private double _lastReportedPosMs = -1;
    private DateTimeOffset _lastUpdatedUtc;
    private int _quantizedStreak;

    private double _slewOffsetMs;
    private long _slewStartTicks;

    public PlaybackClock(Func<long>? timestampProvider = null, long? frequencyOverride = null)
    {
        _timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
        double freq = frequencyOverride ?? Stopwatch.Frequency;
        _tickToMs = 1000.0 / freq;
    }

    public bool IsPlaying => _isPlaying;
    public double DurationMs => _durationMs;

    public void Reset()
    {
        _isPlaying = false;
        _playbackRate = 1.0;
        _anchorPosMs = 0.0;
        _durationMs = 0.0;
        _slewOffsetMs = 0.0;
        _lastReportedPosMs = -1;
        _lastUpdatedUtc = default;
        _quantizedStreak = 0;
        _anchorTicks = _timestampProvider();
    }

    /// <summary>
    /// Clears stale anchor/slew at track switch so the next media timeline update snaps cleanly without losing active playback.
    /// </summary>
    public void ResetForNewTrack()
    {
        _isPlaying = false;
        _anchorPosMs = 0.0;
        _slewOffsetMs = 0.0;
        _lastReportedPosMs = -1;
        _lastUpdatedUtc = default;
        _quantizedStreak = 0;
        _anchorTicks = _timestampProvider();
    }

    public void UpdateFromMedia(bool isPlaying, double reportedPosMs, double durationMs, DateTimeOffset lastUpdatedUtc, double playbackRate = 1.0)
    {
        long nowTicks = _timestampProvider();
        double currentPos = EvaluateRaw(nowTicks);
        double rate = Math.Clamp(playbackRate <= 0 ? 1.0 : playbackRate, 0.25, 4.0);
        bool wasPlaying = _isPlaying;

        // Detect 1-second quantized players (e.g. Apple Music on Windows)
        if (reportedPosMs > 0 && Math.Abs(reportedPosMs % 1000.0) < 0.5)
            _quantizedStreak = Math.Min(10, _quantizedStreak + 1);
        else if (Math.Abs(reportedPosMs - _lastReportedPosMs) > 0.5)
            _quantizedStreak = 0;

        bool isQuantizedPlayer = _quantizedStreak >= 2;
        bool staleResumeTimestamp = !wasPlaying && isPlaying &&
            ((lastUpdatedUtc == _lastUpdatedUtc && _lastUpdatedUtc > DateTimeOffset.UnixEpoch) ||
             (Math.Abs(reportedPosMs - _lastReportedPosMs) < 1.0 && _lastReportedPosMs >= 0));

        double ageMs = (!staleResumeTimestamp && lastUpdatedUtc > DateTimeOffset.UnixEpoch)
            ? Math.Clamp((DateTimeOffset.UtcNow - lastUpdatedUtc).TotalMilliseconds, 0.0, 60_000.0)
            : 0.0;

        _lastReportedPosMs = reportedPosMs;
        _lastUpdatedUtc = lastUpdatedUtc;

        double targetPos = isPlaying ? reportedPosMs + ageMs * rate : reportedPosMs;
        if (durationMs > 0) targetPos = Math.Clamp(targetPos, 0.0, durationMs);

        _isPlaying = isPlaying;
        _playbackRate = rate;
        _durationMs = durationMs;
        _anchorTicks = nowTicks;

        if (!wasPlaying || !isPlaying)
        {
            _anchorPosMs = targetPos;
            _slewOffsetMs = 0.0;
            return;
        }

        double drift = targetPos - currentPos;
        double absDrift = Math.Abs(drift);

        if (absDrift < DeadbandMs)
        {
            _anchorPosMs = currentPos;
        }
        else if (absDrift >= SeekSnapThresholdMs)
        {
            _anchorPosMs = targetPos;
            _slewOffsetMs = 0.0;
        }
        else
        {
            _anchorPosMs = targetPos;
            _slewOffsetMs = currentPos - targetPos;
            _slewStartTicks = nowTicks;
        }
    }

    public double GetPositionMs(int userOffsetMs = 0)
    {
        double pos = EvaluateRaw(_timestampProvider()) + userOffsetMs;
        return _durationMs > 0 ? Math.Clamp(pos, 0.0, _durationMs) : Math.Max(0.0, pos);
    }

    private double EvaluateRaw(long nowTicks)
    {
        double basePos = _isPlaying
            ? _anchorPosMs + (nowTicks - _anchorTicks) * _tickToMs * _playbackRate
            : _anchorPosMs;

        if (Math.Abs(_slewOffsetMs) > 0.1)
        {
            double slewElapsed = (nowTicks - _slewStartTicks) * _tickToMs;
            double remainingRatio = Math.Clamp(1.0 - slewElapsed / SlewDurationMs, 0.0, 1.0);
            double smoothRemaining = remainingRatio * remainingRatio * (3.0 - 2.0 * remainingRatio);
            basePos += _slewOffsetMs * smoothRemaining;
            if (remainingRatio <= 0.0) _slewOffsetMs = 0.0;
        }

        return Math.Max(0.0, basePos);
    }
}
