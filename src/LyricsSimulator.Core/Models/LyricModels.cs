using System.Text.Json.Serialization;

namespace LyricsSimulator.Core.Models;

public readonly record struct WordSpan(string Text, double StartMs, double EndMs, bool TrailingSpace = true);

public sealed record LyricLine(double StartMs, double EndMs, string Text, IReadOnlyList<WordSpan> Words);

public enum LyricsSourceKind
{
    None,
    Cache,
    LrcLib,
    NetEaseYrc,
    Plain,
    KugouKrc,
    Ttml
}

public enum TimingQuality
{
    LineOnlyTiming,
    EstimatedWordTiming,
    ExactWordTiming
}

public sealed record LyricDocument(
    string TrackKey,
    bool IsSynced,
    bool IsInstrumental,
    LyricsSourceKind Source,
    IReadOnlyList<LyricLine> Lines,
    int TrackOffsetMs = 0,
    TimingQuality TimingQuality = TimingQuality.EstimatedWordTiming);

public readonly record struct TrackInfo(
    string SourceAppId,
    string Title,
    string Artist,
    string Album,
    double DurationMs,
    byte[]? ThumbnailBytes)
{
    public static TrackInfo Empty => new(string.Empty, string.Empty, string.Empty, string.Empty, 0, null);
    public bool IsEmpty => string.IsNullOrWhiteSpace(Title);
    public string NormalizedKey => $"{(Artist ?? string.Empty).Trim().ToLowerInvariant()}|{(Title ?? string.Empty).Trim().ToLowerInvariant()}";

    /// <summary>
    /// Normalizes GSMTC metadata across players (notably Apple Music on Windows, which often packs
    /// "Artist — Album" into Artist with an empty or duplicated Album field).
    /// </summary>
    public static TrackInfo FromMediaProperties(
        string? sourceAppId,
        string? title,
        string? artist,
        string? album,
        double durationMs,
        byte[]? thumbnailBytes)
    {
        string cleanTitle = (title ?? string.Empty).Trim();
        string cleanArtist = (artist ?? string.Empty).Trim();
        string cleanAlbum = (album ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(cleanArtist))
        {
            if (!string.IsNullOrEmpty(cleanAlbum))
            {
                foreach (string sep in new[] { " — ", " – ", " - " })
                {
                    string suffix = sep + cleanAlbum;
                    if (cleanArtist.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && cleanArtist.Length > suffix.Length)
                    {
                        cleanArtist = cleanArtist[..^suffix.Length].Trim();
                        break;
                    }
                }
            }
            else
            {
                foreach (string sep in new[] { " — ", " – " })
                {
                    int idx = cleanArtist.IndexOf(sep, StringComparison.Ordinal);
                    if (idx > 0)
                    {
                        cleanAlbum = cleanArtist[(idx + sep.Length)..].Trim();
                        cleanArtist = cleanArtist[..idx].Trim();
                        break;
                    }
                }
            }
        }

        return new TrackInfo(
            sourceAppId ?? string.Empty,
            cleanTitle,
            cleanArtist,
            cleanAlbum,
            durationMs,
            thumbnailBytes);
    }
}

public enum LyricsLoadState
{
    Idle,
    Searching,
    Ready,
    Instrumental,
    NotFound,
    Failed
}

public readonly record struct LyricFrame(
    double PositionMs,
    double DurationMs,
    bool IsPlaying,
    string TrackTitle,
    string Artist,
    int ActiveLineIndex,
    int ActiveWordIndex,
    float ActiveWordProgress,
    IReadOnlyList<LyricLine> Lines,
    bool IsInstrumental = false,
    LyricsLoadState LoadState = LyricsLoadState.Ready,
    byte[]? ThumbnailBytes = null,
    string TrackKey = "",
    TimingQuality TimingQuality = TimingQuality.EstimatedWordTiming);

public readonly record struct SyncDiagnosticSnapshot(
    string Track,
    string MediaSource,
    double PlaybackPositionMs,
    DateTimeOffset LastTimelineUpdateUtc,
    double PlaybackRate,
    double ClockExtrapolatedMs,
    int GlobalOffsetMs,
    int TrackOffsetMs,
    int EffectiveOffsetMs,
    int ActiveLineIndex,
    int ActiveWordIndex,
    float ActiveWordProgress,
    TimingQuality TimingQuality,
    LyricsSourceKind LyricSource,
    string RendererId,
    double RenderFrameIntervalMs,
    long ClockUpdatedTicks,
    long FrameCalculatedTicks,
    long RendererInvokedTicks);

public enum BezelAnimationMode
{
    Default,
    MusicSync,
    Idle,
    NoAnimation
}

public enum VinylAnimationMode
{
    Spin,
    Flip3D,
    Rotate3D
}

public readonly record struct PlaybackCapabilities(
    bool HasSession,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek)
{
    public static PlaybackCapabilities None => new(false, false, false, false, false);

    public static long ComputeClampedSeekTicks(long startTicks, long endTicks, long currentTicks, double deltaMs)
    {
        long deltaTicks = (long)Math.Round(deltaMs * TimeSpan.TicksPerMillisecond);
        long target = currentTicks + deltaTicks;
        if (target < startTicks) return startTicks;
        if (endTicks > startTicks && target > endTicks) return endTicks;
        return target;
    }
}

public readonly record struct StyleTheme(
    uint AccentArgb,
    uint SecondaryArgb,
    uint TextPrimaryArgb,
    uint TextMutedArgb,
    float FontScale,
    float BackdropOpacity,
    uint BackdropArgb = 0xFF101218,
    bool IsFullScreen = false,
    bool IsLightBackdrop = false,
    bool UseVisualBackdrop = false,
    string FontFamily = "Segoe UI Variable Display",
    VinylAnimationMode VinylMode = VinylAnimationMode.Spin,
    bool MessagesShowNotificationCard = false,
    bool BezelEnabled = false,
    BezelAnimationMode BezelAnimation = BezelAnimationMode.Default,
    float BezelThickness = 18f,
    float BezelGlow = 0.7f,
    bool BezelNotchCompensation = false,
    uint BezelPrimaryArgb = 0,
    uint BezelSecondaryArgb = 0)
{
    public static StyleTheme StudioDefault => new(
        AccentArgb: 0xFFE5A93C,
        SecondaryArgb: 0xFF9CA3AF,
        TextPrimaryArgb: 0xFFF3F4F6,
        TextMutedArgb: 0xFF7A8190,
        FontScale: 1.0f,
        BackdropOpacity: 0.28f,
        BackdropArgb: 0xFF101218,
        IsFullScreen: false);
}

public sealed class TrackMeta
{
    public int OffsetMs { get; set; }
    public string Source { get; set; } = string.Empty;
    public double DurationSec { get; set; }
    public bool IsInstrumental { get; set; }
    public string? RawYrc { get; set; }
    public string? RawPlain { get; set; }
    public string? RawKrc { get; set; }
    public string? RawTtml { get; set; }
}

public sealed class AppSettings
{
    public string ActiveStyleId { get; set; } = "fisheye";
    public float FontSizePx { get; set; } = 28f;
    public float BackdropOpacity { get; set; } = 0.28f;
    public int MaxFps { get; set; } = 60;
    public int GlobalOffsetMs { get; set; }
    public bool UseAlbumPalette { get; set; } = true;
    public bool HideInFullscreen { get; set; } = true;
    public bool EnableNetEaseFallback { get; set; }
    public bool StartWithWindows { get; set; }
    public bool OverlayLocked { get; set; } = true;
    public bool OverlayVisible { get; set; } = true;
    public bool? HasCustomPosition { get; set; }
    public double OverlayX { get; set; } = -1;
    public double OverlayY { get; set; } = -1;
    public double OverlayWidth { get; set; } = 820;
    public double OverlayHeight { get; set; } = 210;
    public string PreferredPlayer { get; set; } = "Auto";
    public string FontFamily { get; set; } = "Segoe UI Variable Display";
    public bool UseVisualBackdrop { get; set; } = false;
    public string VinylAnimationMode { get; set; } = "Spin";
    public bool MessagesShowNotificationCard { get; set; } = false;
    public bool ShowTransportHud { get; set; } = true;
    public bool OverrideLyricColors { get; set; } = false;
    public uint CustomPrimaryTextArgb { get; set; } = 0;
    public uint CustomActiveWordArgb { get; set; } = 0;
    public uint CustomSecondaryTextArgb { get; set; } = 0;
    public bool BezelEnabled { get; set; } = false;
    public string BezelAnimationMode { get; set; } = "Default";
    public float BezelThickness { get; set; } = 18f;
    public float BezelGlow { get; set; } = 0.7f;
    public bool BezelNotchCompensation { get; set; } = false;
    public bool BezelOverrideColor { get; set; } = false;
    public uint BezelPrimaryArgb { get; set; } = 0;
    public uint BezelSecondaryArgb { get; set; } = 0;
    public int BezelMonitorIndex { get; set; } = -1;
}

public interface IMediaSessionSource : IDisposable
{
    event Action<TrackInfo>? TrackChanged;
    event Action<bool, double, double, DateTimeOffset, double>? PlaybackUpdated;
    Task StartAsync(CancellationToken ct = default);
}

public interface IMediaTransportController
{
    event Action<PlaybackCapabilities>? CapabilitiesChanged;
    PlaybackCapabilities CurrentCapabilities { get; }
    Task<bool> TryTogglePlayPauseAsync(CancellationToken ct = default);
    Task<bool> TrySkipNextAsync(CancellationToken ct = default);
    Task<bool> TrySkipPreviousAsync(CancellationToken ct = default);
    Task<bool> TrySeekRelativeAsync(double deltaMs, CancellationToken ct = default);
}

public interface ILyricsService
{
    Task<LyricDocument?> GetLyricsAsync(TrackInfo track, bool bypassCache, bool enableNetEase, CancellationToken ct = default);
    string CacheDirectory { get; }
}
