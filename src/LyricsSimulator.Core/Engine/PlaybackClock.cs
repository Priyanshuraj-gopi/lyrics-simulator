using System.Diagnostics;

namespace LyricsSimulator.Core.Engine;

/// <summary>
/// Monotonic Stopwatch playback clock with deadband, slew, and seek-snap reconciliation.
/// </summary>
public sealed class PlaybackClock
{
    private const double DeadbandMs = 40.0;
    private const double SeekSnapThresholdMs = 350.0;
    private const double SlewDurationMs = 200.0;

    private readonly Func<long> _timestampProvider;
    private readonly double _tickToMs;

    private bool _isPlaying;
    private double _anchorPosMs;
    private long _anchorTicks;
    private double _durationMs;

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

    public void UpdateFromMedia(bool isPlaying, double reportedPosMs, double durationMs, DateTimeOffset lastUpdatedUtc)
    {
        long nowTicks = _timestampProvider();
        double currentPos = EvaluateRaw(nowTicks);

        // Guard against DateTimeOffset.MinValue / stale timestamps from GSMTC
        double ageMs = lastUpdatedUtc > DateTimeOffset.UnixEpoch
            ? Math.Clamp((DateTimeOffset.UtcNow - lastUpdatedUtc).TotalMilliseconds, 0.0, 60_000.0)
            : 0.0;

        double targetPos = isPlaying ? reportedPosMs + ageMs : reportedPosMs;
        if (durationMs > 0) targetPos = Math.Clamp(targetPos, 0.0, durationMs);

        bool wasPlaying = _isPlaying;
        _isPlaying = isPlaying;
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
            ? _anchorPosMs + (nowTicks - _anchorTicks) * _tickToMs
            : _anchorPosMs;

        if (Math.Abs(_slewOffsetMs) > 0.1)
        {
            double slewElapsed = (nowTicks - _slewStartTicks) * _tickToMs;
            double remainingRatio = Math.Clamp(1.0 - slewElapsed / SlewDurationMs, 0.0, 1.0);
            basePos += _slewOffsetMs * remainingRatio;
            if (remainingRatio <= 0.0) _slewOffsetMs = 0.0;
        }

        return Math.Max(0.0, basePos);
    }
}
