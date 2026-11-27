using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

/// <summary>
/// Verci-inspired Retro Vinyl / Spinning CD renderer with circularly clipped album art,
/// outer vinyl ring, center spindle, 3D tilt/spin modes, and layered bold + ghost lyrics.
/// </summary>
public sealed class RetroVinylRenderer : ILyricRenderer
{
    public string Id => "retro-vinyl";
    public string DisplayName => "Retro Vinyl";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity, 14f, scratch);

        var clipRect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        canvas.Save();
        canvas.ClipRect(clipRect);

        float discRadius = Math.Clamp(Math.Min(size.Width * 0.18f, size.Height * 0.36f), 26f, 118f);
        float discCx = Math.Max(22f + discRadius, size.Width * 0.25f);
        float discCy = size.Height * 0.50f;

        DrawSpinningDisc(canvas, discCx, discCy, discRadius, frame, theme, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
        {
            canvas.Restore();
            return;
        }

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = new SKColor(theme.TextMutedArgb);

        // Position lyric stack to overlap the right edge of the vinyl disc cleanly
        float textLeft = Math.Max(discCx + discRadius * 0.42f, size.Width * 0.36f);
        float textMaxW = Math.Max(90f, size.Width - textLeft - 24f);
        float textCenterX = textLeft + textMaxW * 0.5f;
        float centerY = size.Height * 0.52f;
        float baseSize = 23f * theme.FontScale;
        bool outline = theme.BackdropOpacity < 0.55f && !theme.IsLightBackdrop;

        // Previous line ghost (outlined / translucent)
        if (active > 0)
        {
            var prev = frame.Lines[active - 1];
            float prevSz = FisheyeRenderer.FitFontSize(prev.Text, baseSize * 0.80f, textMaxW, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = prevSz;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.46f);
            scratch.DrawTextWithFallback(canvas, prev.Text, textCenterX, centerY - baseSize * 1.15f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        }

        // Active focal line (bold, high-contrast with active word accent highlight)
        var live = frame.Lines[active];
        float liveSz = FisheyeRenderer.FitFontSize(live.Text, baseSize * 1.12f, textMaxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = liveSz;
        if (live.Words.Count > 0)
        {
            FisheyeRenderer.DrawWordSweepLine(canvas, textCenterX, centerY + liveSz * 0.34f, textMaxW, live, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
        }
        else
        {
            scratch.FillPaint.Color = primary;
            scratch.DrawTextWithFallback(canvas, live.Text, textCenterX, centerY + liveSz * 0.34f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        }

        // Next line ghost preview
        if (active + 1 < frame.Lines.Count)
        {
            var next = frame.Lines[active + 1];
            float nextSz = FisheyeRenderer.FitFontSize(next.Text, baseSize * 0.78f, textMaxW, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = nextSz;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(accent, 0.36f);
            scratch.DrawTextWithFallback(canvas, next.Text, textCenterX, centerY + baseSize * 1.48f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        }

        canvas.Restore();
    }

    private static void DrawSpinningDisc(SKCanvas canvas, float cx, float cy, float r, in LyricFrame frame, in StyleTheme theme, RenderScratch scratch)
    {
        float spinDeg = (scratch.SmoothTimeSec * 42f) % 360f;
        var art = scratch.GetOrDecodeAlbumArt(scratch.CurrentTrackKey, scratch.CurrentThumbnailBytes);
        var accent = new SKColor(scratch.SmoothAccentArgb);
        var bd = new SKColor(scratch.SmoothBackdropArgb);

        canvas.Save();
        canvas.Translate(cx, cy);

        // Apply optional 3D Flip / 3D Rotate matrix cleanly
        if (theme.VinylMode == VinylAnimationMode.Flip3D)
        {
            float scaleX = MathF.Cos(scratch.SmoothTimeSec * 0.95f);
            float absScaleX = Math.Max(0.18f, Math.Abs(scaleX));
            canvas.Scale(absScaleX, 1f);
        }
        else if (theme.VinylMode == VinylAnimationMode.Rotate3D)
        {
            float tiltX = 1f - 0.14f * MathF.Sin(scratch.SmoothTimeSec * 1.3f);
            float tiltY = 1f - 0.14f * MathF.Cos(scratch.SmoothTimeSec * 1.1f);
            canvas.Scale(tiltX, tiltY);
        }

        canvas.RotateDegrees(spinDeg);

        // Outer vinyl / CD dark rim
        scratch.FillPaint.Color = new SKColor(18, 20, 26, 232);
        canvas.DrawCircle(0f, 0f, r, scratch.FillPaint);

        // Circularly clipped album art inside inner disc
        float artR = r * 0.88f;
        if (art != null)
        {
            canvas.Save();
            scratch.Path.Reset();
            scratch.Path.AddCircle(0f, 0f, artR);
            canvas.ClipPath(scratch.Path, antialias: true);
            FisheyeRenderer.DrawAspectFillImage(canvas, art, new SKRect(-artR, -artR, artR, artR));
            canvas.Restore();
        }
        else
        {
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(bd, 0.92f);
            canvas.DrawCircle(0f, 0f, artR, scratch.FillPaint);
            scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(accent, 0.45f);
            scratch.StrokePaint.StrokeWidth = 1.5f;
            canvas.DrawCircle(0f, 0f, artR * 0.70f, scratch.StrokePaint);
        }

        // Subtle vinyl grooves
        scratch.StrokePaint.Color = new SKColor(255, 255, 255, 26);
        scratch.StrokePaint.StrokeWidth = 0.8f;
        canvas.DrawCircle(0f, 0f, r * 0.94f, scratch.StrokePaint);
        canvas.DrawCircle(0f, 0f, r * 0.72f, scratch.StrokePaint);
        canvas.DrawCircle(0f, 0f, r * 0.52f, scratch.StrokePaint);

        // Center hub ring & transparent/dark spindle hole
        float hubR = Math.Max(7f, r * 0.22f);
        scratch.FillPaint.Color = new SKColor(235, 238, 244, 210);
        canvas.DrawCircle(0f, 0f, hubR, scratch.FillPaint);
        scratch.FillPaint.Color = new SKColor(14, 16, 22, 245);
        canvas.DrawCircle(0f, 0f, Math.Max(3.5f, r * 0.09f), scratch.FillPaint);

        canvas.Restore();
    }
}
