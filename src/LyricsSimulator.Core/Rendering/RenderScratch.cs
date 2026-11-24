using SkiaSharp;

namespace LyricsSimulator.Core.Rendering;

/// <summary>
/// Pre-allocated SkiaSharp scratch objects reused across frames to avoid per-frame GC allocations.
/// </summary>
public sealed class RenderScratch : IDisposable
{
    public SKPaint FillPaint { get; } = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    public SKPaint StrokePaint { get; } = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    public SKPaint GlowPaint { get; } = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Fill,
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6f)
    };

    public SKFont DisplayFont { get; } = new(
        SKTypeface.FromFamilyName("Segoe UI Variable Display", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default, 28f) { Subpixel = true };

    public SKFont MonoFont { get; } = new(
        SKTypeface.FromFamilyName("Cascadia Mono") ?? SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default, 20f) { Subpixel = true };

    public void SetDisplayTypeface(SKTypeface? typeface)
    {
        if (typeface != null) DisplayFont.Typeface = typeface;
    }

    public void SetMonoTypeface(SKTypeface? typeface)
    {
        if (typeface != null) MonoFont.Typeface = typeface;
    }

    public void Dispose()
    {
        FillPaint.Dispose();
        StrokePaint.Dispose();
        GlowPaint.Dispose();
        DisplayFont.Dispose();
        MonoFont.Dispose();
    }
}
