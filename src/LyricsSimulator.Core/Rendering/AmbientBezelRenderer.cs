using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering.Styles;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering;

/// <summary>
/// Independent Lumn-inspired 4-sided ambient edge bezel renderer (60% Primary / 40% Secondary).
/// Operates orthogonally to lyric renderers and incurs zero work when disabled.
/// </summary>
public static class AmbientBezelRenderer
{
    public static void Render(SKCanvas canvas, SKSize size, in LyricFrame frame, in StyleTheme theme, RenderScratch scratch)
    {
        if (!theme.BezelEnabled || size.Width <= 16f || size.Height <= 16f)
            return;

        var primary = new SKColor(scratch.SmoothBezelPrimaryArgb);
        var secondary = new SKColor(scratch.SmoothBezelSecondaryArgb);
        float thickness = Math.Clamp(theme.BezelThickness, 4f, 48f);
        float glow = Math.Clamp(theme.BezelGlow, 0f, 1f);

        float pulse = 1f;
        float angleDeg = 0f;
        switch (theme.BezelAnimation)
        {
            case BezelAnimationMode.Default:
                pulse = 0.86f + 0.14f * MathF.Sin(scratch.SmoothTimeSec * 1.8f);
                angleDeg = (scratch.SmoothTimeSec * 24f) % 360f;
                break;
            case BezelAnimationMode.MusicSync:
                // Playback/word-cadence reactive modulation (no audio FFT capture)
                float cadence = frame.IsPlaying ? MathF.Sin(frame.ActiveWordProgress * MathF.PI) : 0f;
                pulse = 0.72f + 0.28f * cadence;
                angleDeg = ((scratch.SmoothTimeSec * 36f) + scratch.SmoothWord * 14f) % 360f;
                break;
            case BezelAnimationMode.Idle:
                pulse = 0.58f + 0.24f * (0.5f + 0.5f * MathF.Sin(scratch.SmoothTimeSec * 0.9f));
                angleDeg = (scratch.SmoothTimeSec * 8f) % 360f;
                break;
            case BezelAnimationMode.NoAnimation:
                pulse = 1f;
                angleDeg = 0f;
                break;
        }

        float baseAlpha = Math.Clamp((0.35f + 0.65f * glow) * pulse, 0.08f, 1f);
        var pCol = FisheyeRenderer.WithAlpha(primary, baseAlpha);
        var sCol = FisheyeRenderer.WithAlpha(secondary, baseAlpha * 0.92f);
        var rot = SKMatrix.CreateRotationDegrees(angleDeg, size.Width * 0.5f, size.Height * 0.5f);

        // 60% Primary / 40% Secondary sweep distribution
        using var sweep = SKShader.CreateSweepGradient(
            new SKPoint(size.Width * 0.5f, size.Height * 0.5f),
            [pCol, pCol, sCol, pCol],
            [0.00f, 0.42f, 0.76f, 1.00f],
            SKShaderTileMode.Clamp,
            0f,
            360f,
            rot);

        canvas.Save();
        canvas.ClipRect(new SKRect(0f, 0f, size.Width, size.Height));

        float inset = Math.Max(2f, thickness * 0.35f);
        var rect = new SKRect(inset, inset, size.Width - inset, size.Height - inset);

        if (glow > 0.02f)
        {
            scratch.FullscreenGlowPaint.Shader = sweep;
            scratch.FullscreenGlowPaint.StrokeWidth = thickness * (0.75f + 0.65f * glow);
            DrawBezelShape(canvas, rect, theme.BezelNotchCompensation, scratch.Path, scratch.FullscreenGlowPaint);
            scratch.FullscreenGlowPaint.Shader = null;
        }

        scratch.StrokePaint.Shader = sweep;
        scratch.StrokePaint.StrokeWidth = Math.Max(2f, thickness * 0.24f);
        DrawBezelShape(canvas, rect, theme.BezelNotchCompensation, scratch.Path, scratch.StrokePaint);
        scratch.StrokePaint.Shader = null;

        canvas.Restore();
    }

    private static void DrawBezelShape(SKCanvas canvas, SKRect rect, bool notchCompensation, SKPath path, SKPaint paint)
    {
        if (!notchCompensation || rect.Width < 240f)
        {
            canvas.DrawRoundRect(rect, 10f, 10f, paint);
            return;
        }

        float cx = rect.MidX;
        float notchHalfW = Math.Min(78f, rect.Width * 0.14f);
        float notchDepth = Math.Min(22f, rect.Height * 0.12f);
        path.Reset();
        path.MoveTo(rect.Left + 10f, rect.Top);
        path.LineTo(cx - notchHalfW, rect.Top);
        path.QuadTo(cx - notchHalfW * 0.75f, rect.Top + notchDepth, cx - notchHalfW * 0.45f, rect.Top + notchDepth);
        path.LineTo(cx + notchHalfW * 0.45f, rect.Top + notchDepth);
        path.QuadTo(cx + notchHalfW * 0.75f, rect.Top + notchDepth, cx + notchHalfW, rect.Top);
        path.LineTo(rect.Right - 10f, rect.Top);
        path.QuadTo(rect.Right, rect.Top, rect.Right, rect.Top + 10f);
        path.LineTo(rect.Right, rect.Bottom - 10f);
        path.QuadTo(rect.Right, rect.Bottom, rect.Right - 10f, rect.Bottom);
        path.LineTo(rect.Left + 10f, rect.Bottom);
        path.QuadTo(rect.Left, rect.Bottom, rect.Left, rect.Bottom - 10f);
        path.LineTo(rect.Left, rect.Top + 10f);
        path.QuadTo(rect.Left, rect.Top, rect.Left + 10f, rect.Top);
        path.Close();
        canvas.DrawPath(path, paint);
    }
}
