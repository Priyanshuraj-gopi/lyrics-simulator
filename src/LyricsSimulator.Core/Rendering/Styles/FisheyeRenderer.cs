using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class FisheyeRenderer : ILyricRenderer
{
    public string Id => "fisheye";
    public string DisplayName => "Fisheye";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        if (theme.BackdropOpacity > 0.01f)
        {
            scratch.FillPaint.Color = new SKColor(16, 17, 20, (byte)(theme.BackdropOpacity * 210));
            canvas.DrawRoundRect(new SKRect(8, 8, size.Width - 8, size.Height - 8), 12, 12, scratch.FillPaint);
        }

        if (ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float centerY = size.Height * 0.5f;
        float baseSize = 26f * theme.FontScale;
        float lineSpacing = baseSize * 1.65f;
        float maxW = Math.Max(80f, size.Width - 48f);
        bool outline = theme.BackdropOpacity < 0.50f;

        for (int offset = -1; offset <= 1; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float scale = offset == 0 ? 1.18f : 0.78f;
            float alpha = offset == 0 ? 1.0f : 0.42f;
            float y = centerY + offset * lineSpacing;

            var line = frame.Lines[idx];
            float targetSize = FitFontSize(line.Text, baseSize * scale, maxW, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = targetSize;

            if (offset != 0 || line.Words.Count == 0)
            {
                scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), alpha);
                scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, y + targetSize * 0.35f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
                continue;
            }

            DrawWordSweepLine(canvas, size.Width * 0.5f, y + targetSize * 0.35f, maxW, line, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
        }
    }

    internal static bool ShouldDrawIntroOrEmpty(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        if (frame.IsInstrumental)
        {
            DrawCenteredMessage(canvas, size, "Instrumental", theme, scratch);
            return true;
        }
        if (frame.Lines.Count == 0)
        {
            DrawCenteredMessage(canvas, size, string.IsNullOrEmpty(frame.TrackTitle) ? "Waiting for playback" : $"{frame.TrackTitle} — Searching lyrics...", theme, scratch);
            return true;
        }
        if (frame.ActiveLineIndex < 0)
        {
            float baseSize = 18f * theme.FontScale;
            scratch.DisplayFont.Size = FitFontSize(frame.Lines[0].Text, baseSize, Math.Max(80f, size.Width - 48f), scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), 0.55f);
            scratch.DrawTextWithFallback(canvas, frame.Lines[0].Text, size.Width * 0.5f, size.Height * 0.52f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, theme.BackdropOpacity < 0.50f);

            double phase = frame.PositionMs * 0.005;
            for (int d = -1; d <= 1; d++)
            {
                float a = 0.25f + 0.55f * (float)Math.Max(0, Math.Sin(phase - d * 0.9));
                scratch.FillPaint.Color = WithAlpha(new SKColor(theme.AccentArgb), a);
                canvas.DrawCircle(size.Width * 0.5f + d * 12f, size.Height * 0.52f - 28f, 2.5f, scratch.FillPaint);
            }
            return true;
        }
        return false;
    }

    internal static float FitFontSize(string text, float desiredSize, float maxWidth, SKFont font, RenderScratch scratch)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 10f) return desiredSize;
        font.Size = desiredSize;
        float measured = scratch.MeasureTextWithFallback(text, font);
        if (measured <= maxWidth || measured <= 1f) return desiredSize;
        float ratio = Math.Clamp(maxWidth / measured, 0.55f, 1.0f);
        return desiredSize * ratio;
    }

    internal static void DrawWordSweepLine(
        SKCanvas canvas,
        float centerX,
        float baselineY,
        float maxWidth,
        LyricLine line,
        int activeWordIdx,
        float activeProgress,
        in StyleTheme theme,
        RenderScratch scratch)
    {
        scratch.DisplayFont.Size = FitFontSize(line.Text, scratch.DisplayFont.Size, maxWidth, scratch.DisplayFont, scratch);
        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);
        float totalW = 0f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            totalW += scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            if (line.Words[i].TrailingSpace && i < line.Words.Count - 1) totalW += spaceW;
        }

        float x = centerX - totalW * 0.5f;
        var accent = new SKColor(theme.AccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = WithAlpha(new SKColor(theme.TextMutedArgb), 0.55f);
        bool outline = theme.BackdropOpacity < 0.50f;

        for (int i = 0; i < line.Words.Count; i++)
        {
            var wordSpan = line.Words[i];
            float w = scratch.MeasureTextWithFallback(wordSpan.Text, scratch.DisplayFont);

            if (i < activeWordIdx)
            {
                scratch.FillPaint.Color = primary;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
            }
            else if (i == activeWordIdx)
            {
                scratch.FillPaint.Color = muted;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);

                canvas.Save();
                canvas.ClipRect(new SKRect(x, baselineY - scratch.DisplayFont.Size * 1.25f, x + w * activeProgress, baselineY + scratch.DisplayFont.Size * 0.45f));
                scratch.GlowPaint.Color = WithAlpha(accent, 0.45f);
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.GlowPaint);
                scratch.FillPaint.Color = accent;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
                canvas.Restore();
            }
            else
            {
                scratch.FillPaint.Color = muted;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
            }

            x += w + (wordSpan.TrailingSpace ? spaceW : 0f);
        }
    }

    internal static void DrawCenteredMessage(SKCanvas canvas, SKSize size, string text, in StyleTheme theme, RenderScratch scratch)
    {
        float target = FitFontSize(text, 18f * theme.FontScale, Math.Max(60f, size.Width - 40f), scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = target;
        scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), 0.72f);
        scratch.DrawTextWithFallback(canvas, text, size.Width * 0.5f, size.Height * 0.54f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, theme.BackdropOpacity < 0.50f);
    }

    internal static SKColor WithAlpha(SKColor c, float alpha) =>
        new(c.Red, c.Green, c.Blue, (byte)Math.Clamp(c.Alpha * alpha, 0, 255));
}
