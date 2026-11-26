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
    Plain
}

public sealed record LyricDocument(
    string TrackKey,
    bool IsSynced,
    bool IsInstrumental,
    LyricsSourceKind Source,
    IReadOnlyList<LyricLine> Lines);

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
    LyricsLoadState LoadState = LyricsLoadState.Ready);

public readonly record struct StyleTheme(
    uint AccentArgb,
    uint SecondaryArgb,
    uint TextPrimaryArgb,
    uint TextMutedArgb,
    float FontScale,
    float BackdropOpacity,
    uint BackdropArgb = 0xFF101218,
    bool IsFullScreen = false)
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
}

public interface IMediaSessionSource : IDisposable
{
    event Action<TrackInfo>? TrackChanged;
    event Action<bool, double, double, DateTimeOffset, double>? PlaybackUpdated;
    Task StartAsync(CancellationToken ct = default);
}

public interface ILyricsService
{
    Task<LyricDocument?> GetLyricsAsync(TrackInfo track, bool bypassCache, bool enableNetEase, CancellationToken ct = default);
    string CacheDirectory { get; }
}
