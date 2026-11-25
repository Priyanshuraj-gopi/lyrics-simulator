using System.Text;
using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering;

/// <summary>
/// Pre-allocated SkiaSharp scratch objects and glyph-fallback helpers reused across frames.
/// </summary>
public sealed class RenderScratch : IDisposable
{
    private readonly Dictionary<string, SKTypeface> _fallbackTypefaces = new(StringComparer.Ordinal);
    private readonly Dictionary<int, SKTypeface?> _codepointCache = new();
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
        SKTypeface.FromFamilyName("Segoe UI Variable Display", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.FromFamilyName("Inter")
        ?? SKTypeface.Default, 28f) { Subpixel = true };

    public SKFont MonoFont { get; } = new(
        SKTypeface.FromFamilyName("Cascadia Mono")
        ?? SKTypeface.FromFamilyName("Consolas")
        ?? SKTypeface.FromFamilyName("Menlo")
        ?? SKTypeface.Default, 20f) { Subpixel = true };

    public float MeasureTextWithFallback(string text, SKFont font)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        BuildRuns(text, font);
        float total = 0f;
        SKTypeface original = font.Typeface;
        foreach (var r in _runs)
        {
            font.Typeface = r.Typeface;
            total += font.MeasureText(r.Text);
        }
        font.Typeface = original;
        return total;
    }

    public void DrawTextWithFallback(SKCanvas canvas, string text, float x, float y, SKTextAlign align, SKFont font, SKPaint paint, bool drawContrastOutline = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        float totalW = align == SKTextAlign.Left ? 0f : MeasureTextWithFallback(text, font);
        float cursorX = align switch
        {
            SKTextAlign.Center => x - totalW * 0.5f,
            SKTextAlign.Right => x - totalW,
            _ => x
        };

        BuildRuns(text, font);
        SKTypeface original = font.Typeface;
        foreach (var r in _runs)
        {
            font.Typeface = r.Typeface;
            if (drawContrastOutline)
                canvas.DrawText(r.Text, cursorX, y, SKTextAlign.Left, font, OutlinePaint);
            canvas.DrawText(r.Text, cursorX, y, SKTextAlign.Left, font, paint);
            cursorX += font.MeasureText(r.Text);
        }
        font.Typeface = original;
    }

    private void BuildRuns(string text, SKFont font)
    {
        _runs.Clear();
        SKTypeface primary = font.Typeface ?? SKTypeface.Default;
        SKTypeface currentTf = primary;
        int runStart = 0;

        for (int i = 0; i < text.Length;)
        {
            Rune rune = Rune.GetRuneAt(text, i);
            int len = rune.Utf16SequenceLength;
            SKTypeface tf = ResolveTypeface(rune.Value, primary);

            if (!ReferenceEquals(tf, currentTf) && i > runStart)
            {
                _runs.Add(new GlyphRun(text[runStart..i], currentTf));
                runStart = i;
            }
            currentTf = tf;
            i += len;
        }

        if (runStart < text.Length)
            _runs.Add(new GlyphRun(text[runStart..], currentTf));
    }

    private SKTypeface ResolveTypeface(int codepoint, SKTypeface primary)
    {
        if (primary.ContainsGlyph(codepoint)) return primary;
        if (_codepointCache.TryGetValue(codepoint, out var cached) && cached != null) return cached;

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
            _codepointCache[codepoint] = kept;
            return kept;
        }

        _codepointCache[codepoint] = primary;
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

    private readonly record struct GlyphRun(string Text, SKTypeface Typeface);
}
