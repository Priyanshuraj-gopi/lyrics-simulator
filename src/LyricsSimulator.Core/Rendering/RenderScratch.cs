using System.Diagnostics;
using System.Globalization;
using System.Text;
using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering;

/// <summary>
/// Pre-allocated SkiaSharp scratch objects and glyph-fallback helpers reused across frames.
/// </summary>
public sealed class RenderScratch : IDisposable
{
    private const int MaxCodepointCacheEntries = 4096;

    private readonly Dictionary<string, SKTypeface> _fallbackTypefaces = new(StringComparer.Ordinal);
    private readonly Dictionary<(nint PrimaryHandle, int Codepoint), SKTypeface> _codepointCache = new();
    private readonly List<GlyphRun> _runs = new(16);

    private string _activeFontFamily = "Segoe UI Variable Display";
    private SKTypeface? _customDisplayTypeface;
    private string _cachedArtKey = string.Empty;
    private int _cachedArtLength;
    private SKImage? _cachedArtImage;
    private SKImage? _cachedBlurImage;
    private SKImage? _prevBlurImage;
    private float _blurFade = 1f;

    public SKPaint FillPaint { get; } = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    public SKPaint StrokePaint { get; } = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    public SKPaint DitherPaint { get; } = new()
    {
        IsAntialias = false,
        Style = SKPaintStyle.Fill,
        Color = new SKColor(255, 255, 255, 8),
        BlendMode = SKBlendMode.SoftLight,
        Shader = SKShader.CreatePerlinNoiseFractalNoise(0.85f, 0.85f, 1, 0f)
    };
    public SKPaint OutlinePaint { get; } = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2.4f,
        StrokeJoin = SKStrokeJoin.Round,
        Color = new SKColor(12, 13, 16, 210)
    };
    public SKPaint GlowPaint { get; } = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Fill,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6f)
    };
    public SKPaint FullscreenGlowPaint { get; } = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 14f,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 16f)
    };
    public SKPath Path { get; } = new();

    public SKFont DisplayFont { get; } = new(
        CreatePreferredTypeface(
            new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright),
            "Segoe UI Variable Display",
            "Inter",
            "SF Pro Display"),
        28f)
    { Subpixel = true, Hinting = SKFontHinting.Slight, Edging = SKFontEdging.SubpixelAntialias };

    public SKFont MonoFont { get; } = new(
        CreatePreferredTypeface(
            SKFontStyle.Normal,
            "Cascadia Mono",
            "Consolas",
            "Menlo"),
        20f)
    { Subpixel = true };

    /// <summary>
    /// Verifies that the platform font manager actually resolved a requested family rather than a substitute default.
    /// </summary>
    public static SKTypeface CreatePreferredTypeface(SKFontStyle style, params string[] families)
    {
        foreach (string family in families)
        {
            var matched = SKFontManager.Default.MatchFamily(family, style);
            if (matched != null && string.Equals(matched.FamilyName, family, StringComparison.OrdinalIgnoreCase))
                return matched;
            matched?.Dispose();
        }
        return SKTypeface.Default;
    }

    public SKTypeface ResolveTypefaceForCodepoint(int codepoint, SKFont font) =>
        ResolveTypeface(codepoint, font.Typeface ?? SKTypeface.Default);

    public float MeasureTextWithFallback(string text, SKFont font)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        return BuildRuns(text, font);
    }

    public void DrawTextWithFallback(SKCanvas canvas, string text, float x, float y, SKTextAlign align, SKFont font, SKPaint paint, bool drawContrastOutline = false)
    {
        if (string.IsNullOrEmpty(text)) return;

        float totalW = BuildRuns(text, font);
        float cursorX = align switch
        {
            SKTextAlign.Center => x - totalW * 0.5f,
            SKTextAlign.Right => x - totalW,
            _ => x
        };

        bool drawOutline = drawContrastOutline && paint.Color.Alpha >= 8;
        if (drawOutline)
            OutlinePaint.Color = new SKColor(12, 13, 16, (byte)((210 * paint.Color.Alpha) / 255));

        SKTypeface original = font.Typeface;
        try
        {
            if (_runs.Count == 1)
            {
                font.Typeface = _runs[0].Typeface;
                if (drawOutline)
                    canvas.DrawText(text, cursorX, y, SKTextAlign.Left, font, OutlinePaint);
                canvas.DrawText(text, cursorX, y, SKTextAlign.Left, font, paint);
                return;
            }

            foreach (var r in _runs)
            {
                string segment = text.Substring(r.Start, r.Length);
                font.Typeface = r.Typeface;
                if (drawOutline)
                    canvas.DrawText(segment, cursorX, y, SKTextAlign.Left, font, OutlinePaint);
                canvas.DrawText(segment, cursorX, y, SKTextAlign.Left, font, paint);
                cursorX += r.Width;
            }
        }
        finally
        {
            font.Typeface = original;
        }
    }

    private float BuildRuns(string text, SKFont font)
    {
        _runs.Clear();
        SKTypeface primary = font.Typeface ?? SKTypeface.Default;
        SKTypeface original = font.Typeface ?? primary;
        SKTypeface currentTf = primary;
        int runStart = 0;
        float totalW = 0f;

        try
        {
            // Iterate grapheme clusters without allocating per-element strings so ZWJ emoji and combining marks stay intact
            int idx = 0;
            while (idx < text.Length)
            {
                int elemLen = Math.Max(1, StringInfo.GetNextTextElementLength(text.AsSpan(idx)));
                int cp = PickClusterRepresentativeCodepoint(text.AsSpan(idx, elemLen));
                SKTypeface tf = ResolveTypeface(cp, primary);

                if (!ReferenceEquals(tf, currentTf) && idx > runStart)
                {
                    font.Typeface = currentTf;
                    float w = font.MeasureText(text.AsSpan(runStart, idx - runStart));
                    _runs.Add(new GlyphRun(runStart, idx - runStart, w, currentTf));
                    totalW += w;
                    runStart = idx;
                }
                currentTf = tf;
                idx += elemLen;
            }

            if (runStart < text.Length)
            {
                font.Typeface = currentTf;
                float w = font.MeasureText(text.AsSpan(runStart, text.Length - runStart));
                _runs.Add(new GlyphRun(runStart, text.Length - runStart, w, currentTf));
                totalW += w;
            }
        }
        finally
        {
            font.Typeface = original;
        }
        return totalW;
    }

    private static int PickClusterRepresentativeCodepoint(ReadOnlySpan<char> element)
    {
        int fallbackCp = 0xFFFD;
        foreach (Rune r in element.EnumerateRunes())
        {
            if (r.Value == 0x200D || r.Value == 0xFE0E || r.Value == 0xFE0F)
            {
                if (fallbackCp == 0xFFFD) fallbackCp = r.Value;
                continue;
            }
            return r.Value;
        }
        return fallbackCp;
    }

    private SKTypeface ResolveTypeface(int codepoint, SKTypeface primary)
    {
        if (primary.ContainsGlyph(codepoint)) return primary;
        var key = (primary.Handle, codepoint);
        if (_codepointCache.TryGetValue(key, out var cached)) return cached;

        if (_codepointCache.Count >= MaxCodepointCacheEntries)
            _codepointCache.Clear();

        var matched = SKFontManager.Default.MatchCharacter(codepoint);
        if (matched != null)
        {
            if (!_fallbackTypefaces.TryGetValue(matched.FamilyName, out var kept))
            {
                kept = matched;
                _fallbackTypefaces[matched.FamilyName] = kept;
            }
            else if (!ReferenceEquals(kept, matched))
            {
                matched.Dispose();
            }
            _codepointCache[key] = kept;
            return kept;
        }

        _codepointCache[key] = primary;
        return primary;
    }

    private bool _animInit;
    private long _lastAnimTicks;
    private double _lastRawPosMs;
    private int _lastRawLine = -1;
    private int _lastLineCount = -1;

    public float SmoothLine { get; private set; }
    public float SmoothWord { get; private set; }
    public float SmoothTimeSec { get; private set; }
    public uint SmoothAccentArgb { get; private set; } = 0xFFE5A93C;
    public uint SmoothBackdropArgb { get; private set; } = 0xFF101218;
    public uint SmoothBezelPrimaryArgb { get; private set; } = 0xFFE5A93C;
    public uint SmoothBezelSecondaryArgb { get; private set; } = 0xFF9CA3AF;
    public bool IsFullScreen { get; private set; }
    public bool IsLightBackdrop { get; private set; }
    public bool UseVisualBackdrop { get; private set; }
    public byte[]? CurrentThumbnailBytes { get; private set; }
    public string CurrentTrackKey { get; private set; } = string.Empty;

    public void EnsureDisplayFont(string? family)
    {
        string target = string.IsNullOrWhiteSpace(family) ? "Segoe UI Variable Display" : family.Trim();
        if (string.Equals(_activeFontFamily, target, StringComparison.OrdinalIgnoreCase))
            return;

        _activeFontFamily = target;
        var next = CreatePreferredTypeface(
            new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright),
            target,
            "Segoe UI Variable Display",
            "Segoe UI",
            "Inter");
        var prev = _customDisplayTypeface;
        _customDisplayTypeface = next;
        DisplayFont.Typeface = next;
        prev?.Dispose();
    }

    public SKImage? GetOrDecodeAlbumArt(string trackKey, byte[]? thumbnailBytes)
    {
        if (thumbnailBytes == null || thumbnailBytes.Length == 0)
            return null;

        string effectiveKey = string.IsNullOrEmpty(trackKey) ? $"len:{thumbnailBytes.Length}" : trackKey;
        if (_cachedArtImage != null && _cachedArtLength == thumbnailBytes.Length && string.Equals(_cachedArtKey, effectiveKey, StringComparison.Ordinal))
            return _cachedArtImage;

        _cachedArtImage?.Dispose();
        _prevBlurImage?.Dispose();
        _prevBlurImage = _cachedBlurImage;
        _blurFade = _prevBlurImage != null ? 0f : 1f;
        _cachedArtImage = null;
        _cachedBlurImage = null;
        _cachedArtKey = effectiveKey;
        _cachedArtLength = thumbnailBytes.Length;

        try
        {
            using var decoded = SKBitmap.Decode(thumbnailBytes);
            if (decoded == null) return null;
            _cachedArtImage = SKImage.FromBitmap(decoded);
            return _cachedArtImage;
        }
        catch
        {
            return null;
        }
    }

    public SKImage? PreviousBlurredBackdrop => _prevBlurImage;
    public float BlurredBackdropFade => _blurFade;

    public SKImage? GetOrCreateBlurredBackdrop(string trackKey, byte[]? thumbnailBytes)
    {
        var art = GetOrDecodeAlbumArt(trackKey, thumbnailBytes);
        if (art == null) return null;
        if (_cachedBlurImage != null) return _cachedBlurImage;

        try
        {
            using var surface = SKSurface.Create(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface == null) return null;
            // Ambient-Light-style wide blur + 1.32x saturation lift so dark artwork blooms vividly
            const float sat = 1.32f;
            float inv = (1f - sat);
            float lr = 0.2126f * inv, lg = 0.7152f * inv, lb = 0.0722f * inv;
            float[] satMatrix =
            [
                lr + sat, lg, lb, 0, 0,
                lr, lg + sat, lb, 0, 0,
                lr, lg, lb + sat, 0, 0,
                0, 0, 0, 1, 0
            ];
            using var satFilter = SKColorFilter.CreateColorMatrix(satMatrix);
            using var blurFilter = SKImageFilter.CreateBlur(24f, 24f);
            using var paint = new SKPaint { IsAntialias = true, ImageFilter = blurFilter, ColorFilter = satFilter };
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawImage(art, new SKRect(0, 0, 128, 128), paint);
            _cachedBlurImage = surface.Snapshot();
            return _cachedBlurImage;
        }
        catch
        {
            return null;
        }
    }

    public void BeginFrame(in LyricFrame frame, in StyleTheme theme)
    {
        EnsureDisplayFont(theme.FontFamily);
        IsFullScreen = theme.IsFullScreen;
        IsLightBackdrop = theme.IsLightBackdrop;
        UseVisualBackdrop = theme.UseVisualBackdrop;
        CurrentThumbnailBytes = frame.ThumbnailBytes;
        CurrentTrackKey = string.IsNullOrEmpty(frame.TrackKey) ? $"{frame.Artist}|{frame.TrackTitle}" : frame.TrackKey;

        uint targetBezelPrimary = theme.BezelPrimaryArgb != 0 ? theme.BezelPrimaryArgb : theme.AccentArgb;
        uint targetBezelSecondary = theme.BezelSecondaryArgb != 0 ? theme.BezelSecondaryArgb : theme.SecondaryArgb;

        long now = Stopwatch.GetTimestamp();
        float dt = _animInit
            ? (float)Math.Clamp((now - _lastAnimTicks) / (double)Stopwatch.Frequency, 0.0005, 0.05)
            : 0.016f;
        _lastAnimTicks = now;

        float targetLine = frame.Lines.Count > 0 ? Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1) : 0f;
        float targetWord = Math.Max(0f, frame.ActiveWordIndex + frame.ActiveWordProgress);

        bool seekOrSwitch = !_animInit
            || _lastLineCount != frame.Lines.Count
            || frame.ActiveLineIndex < 0
            || Math.Abs(frame.PositionMs - _lastRawPosMs) > 650.0
            || Math.Abs(targetLine - SmoothLine) > 2.5f;

        if (seekOrSwitch)
        {
            SmoothLine = targetLine;
            SmoothWord = targetWord;
            SmoothTimeSec = (float)(frame.PositionMs * 0.001);
            if (!_animInit)
            {
                SmoothAccentArgb = theme.AccentArgb;
                SmoothBackdropArgb = theme.BackdropArgb;
                SmoothBezelPrimaryArgb = targetBezelPrimary;
                SmoothBezelSecondaryArgb = targetBezelSecondary;
            }
            else
            {
                float cRate = 1f - MathF.Exp(-6f * dt);
                SmoothAccentArgb = LerpArgb(SmoothAccentArgb, theme.AccentArgb, cRate);
                SmoothBackdropArgb = LerpArgb(SmoothBackdropArgb, theme.BackdropArgb, cRate);
                SmoothBezelPrimaryArgb = LerpArgb(SmoothBezelPrimaryArgb, targetBezelPrimary, cRate);
                SmoothBezelSecondaryArgb = LerpArgb(SmoothBezelSecondaryArgb, targetBezelSecondary, cRate);
            }
            _animInit = true;
        }
        else
        {
            SmoothLine += (targetLine - SmoothLine) * (1f - MathF.Exp(-18f * dt));
            if (Math.Abs(targetLine - SmoothLine) < 0.001f) SmoothLine = targetLine;

            // Snap word cursor when advancing to a new active line so lens tracks live audio tightly
            if (_lastRawLine != frame.ActiveLineIndex)
                SmoothWord = targetWord;
            else
                SmoothWord += (targetWord - SmoothWord) * (1f - MathF.Exp(-34f * dt));

            if (frame.IsPlaying) SmoothTimeSec += dt;

            float colorAlpha = 1f - MathF.Exp(-5.5f * dt);
            SmoothAccentArgb = LerpArgb(SmoothAccentArgb, theme.AccentArgb, colorAlpha);
            SmoothBackdropArgb = LerpArgb(SmoothBackdropArgb, theme.BackdropArgb, colorAlpha);
            SmoothBezelPrimaryArgb = LerpArgb(SmoothBezelPrimaryArgb, targetBezelPrimary, colorAlpha);
            SmoothBezelSecondaryArgb = LerpArgb(SmoothBezelSecondaryArgb, targetBezelSecondary, colorAlpha);
        }

        if (_blurFade < 1f)
        {
            _blurFade = Math.Min(1f, _blurFade + dt * 2.2f);
            if (_blurFade >= 1f)
            {
                _prevBlurImage?.Dispose();
                _prevBlurImage = null;
            }
        }

        _lastRawPosMs = frame.PositionMs;
        _lastRawLine = frame.ActiveLineIndex;
        _lastLineCount = frame.Lines.Count;
    }

    internal static uint LerpArgb(uint from, uint to, float t)
    {
        if (from == to || t >= 0.999f) return to;
        t = Math.Clamp(t, 0f, 1f);
        byte a = (byte)(((from >> 24) & 0xFF) + (((int)((to >> 24) & 0xFF) - (int)((from >> 24) & 0xFF)) * t));
        byte r = (byte)(((from >> 16) & 0xFF) + (((int)((to >> 16) & 0xFF) - (int)((from >> 16) & 0xFF)) * t));
        byte g = (byte)(((from >> 8) & 0xFF) + (((int)((to >> 8) & 0xFF) - (int)((from >> 8) & 0xFF)) * t));
        byte b = (byte)((from & 0xFF) + (((int)(to & 0xFF) - (int)(from & 0xFF)) * t));
        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    public void Dispose()
    {
        FillPaint.Dispose();
        StrokePaint.Dispose();
        DitherPaint.Dispose();
        OutlinePaint.Dispose();
        GlowPaint.Dispose();
        FullscreenGlowPaint.Dispose();
        Path.Dispose();
        DisplayFont.Dispose();
        MonoFont.Dispose();
        _customDisplayTypeface?.Dispose();
        _cachedArtImage?.Dispose();
        _cachedBlurImage?.Dispose();
        _prevBlurImage?.Dispose();
        foreach (var tf in _fallbackTypefaces.Values) tf.Dispose();
        _fallbackTypefaces.Clear();
        _codepointCache.Clear();
    }

    private readonly record struct GlyphRun(int Start, int Length, float Width, SKTypeface Typeface);
}
