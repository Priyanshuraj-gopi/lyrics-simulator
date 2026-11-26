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

    public SKPaint FillPaint { get; } = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    public SKPaint StrokePaint { get; } = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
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
    public SKPath Path { get; } = new();

    public SKFont DisplayFont { get; } = new(
        CreatePreferredTypeface(
            new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright),
            "Segoe UI Variable Display",
            "Inter",
            "SF Pro Display"),
        28f)
    { Subpixel = true };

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
        if (_runs.Count == 1)
        {
            font.Typeface = _runs[0].Typeface;
            if (drawOutline)
                canvas.DrawText(text, cursorX, y, SKTextAlign.Left, font, OutlinePaint);
            canvas.DrawText(text, cursorX, y, SKTextAlign.Left, font, paint);
            font.Typeface = original;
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
        font.Typeface = original;
    }

    private float BuildRuns(string text, SKFont font)
    {
        _runs.Clear();
        SKTypeface primary = font.Typeface ?? SKTypeface.Default;
        SKTypeface original = font.Typeface ?? primary;
        SKTypeface currentTf = primary;
        int runStart = 0;
        float totalW = 0f;

        // Iterate grapheme clusters so ZWJ emoji sequences and combining marks never split across fonts
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            int elemStart = enumerator.ElementIndex;
            string elem = enumerator.GetTextElement();
            int cp = PickClusterRepresentativeCodepoint(elem);
            SKTypeface tf = ResolveTypeface(cp, primary);

            if (!ReferenceEquals(tf, currentTf) && elemStart > runStart)
            {
                font.Typeface = currentTf;
                float w = font.MeasureText(text.AsSpan(runStart, elemStart - runStart));
                _runs.Add(new GlyphRun(runStart, elemStart - runStart, w, currentTf));
                totalW += w;
                runStart = elemStart;
            }
            currentTf = tf;
        }

        if (runStart < text.Length)
        {
            font.Typeface = currentTf;
            float w = font.MeasureText(text.AsSpan(runStart, text.Length - runStart));
            _runs.Add(new GlyphRun(runStart, text.Length - runStart, w, currentTf));
            totalW += w;
        }

        font.Typeface = original;
        return totalW;
    }

    private static int PickClusterRepresentativeCodepoint(string element)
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

    public void Dispose()
    {
        FillPaint.Dispose();
        StrokePaint.Dispose();
        OutlinePaint.Dispose();
        GlowPaint.Dispose();
        Path.Dispose();
        DisplayFont.Dispose();
        MonoFont.Dispose();
        foreach (var tf in _fallbackTypefaces.Values) tf.Dispose();
        _fallbackTypefaces.Clear();
        _codepointCache.Clear();
    }

    private readonly record struct GlyphRun(int Start, int Length, float Width, SKTypeface Typeface);
}
