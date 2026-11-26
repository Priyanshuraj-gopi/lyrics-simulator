using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class CodestyleRenderer : ILyricRenderer
{
    public string Id => "codestyle";
    public string DisplayName => "Codestyle";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        var rect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        var bd = new SKColor(scratch.SmoothBackdropArgb);
        scratch.FillPaint.Color = new SKColor(bd.Red, bd.Green, bd.Blue, (byte)Math.Clamp(theme.BackdropOpacity * 185 + 65, 75, 215));
        canvas.DrawRoundRect(rect, 8, 8, scratch.FillPaint);

        scratch.StrokePaint.Color = new SKColor(36, 39, 47, 220);
        scratch.StrokePaint.StrokeWidth = 1f;
        canvas.DrawRoundRect(rect, 8, 8, scratch.StrokePaint);

        if (scratch.IsFullScreen)
            FisheyeRenderer.DrawFullscreenBorderGlow(canvas, size, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float smoothLine = scratch.SmoothLine;
        float baseFontSize = 18f * theme.FontScale;
        float lineHeight = baseFontSize * 1.75f;
        float centerY = size.Height * 0.54f;
        float gutterX = 24f;
        float codeX = 62f;
        float maxW = Math.Max(80f, size.Width - codeX - 24f);

        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = new SKColor(theme.TextMutedArgb);

        canvas.Save();
        canvas.ClipRect(rect);

        if (size.Height >= 150f)
        {
            scratch.MonoFont.Size = 10.5f;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(accent, 0.75f);
            string tabName = string.IsNullOrWhiteSpace(frame.TrackTitle) ? "lyrics.lrc" : $"{frame.TrackTitle.Trim()}.lrc";
            scratch.DrawTextWithFallback(canvas, tabName, gutterX, 23f, SKTextAlign.Left, scratch.MonoFont, scratch.FillPaint);
            scratch.StrokePaint.Color = new SKColor(36, 39, 47, 190);
            scratch.StrokePaint.StrokeWidth = 1f;
            canvas.DrawLine(rect.Left + 10f, 30f, rect.Right - 10f, 30f, scratch.StrokePaint);
            centerY = size.Height * 0.58f;
        }

        for (int offset = -2; offset <= 2; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float rel = idx - smoothLine;
            if (Math.Abs(rel) > 1.75f) continue;

            float y = centerY + rel * lineHeight;
            float focus = Math.Clamp(1f - Math.Abs(rel), 0f, 1f);
            if (offset == 0 && focus > 0.1f)
            {
                scratch.FillPaint.Color = new SKColor(255, 255, 255, (byte)(10 * focus));
                canvas.DrawRoundRect(new SKRect(rect.Left + 8f, y - baseFontSize * 0.92f, rect.Right - 8f, y + baseFontSize * 0.36f), 4f, 4f, scratch.FillPaint);
            }
            scratch.MonoFont.Size = baseFontSize;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.40f + 0.45f * focus);
            canvas.DrawText($"{idx + 1:00}", gutterX, y, SKTextAlign.Left, scratch.MonoFont, scratch.FillPaint);

            var line = frame.Lines[idx];
            if (offset != 0 || line.Words.Count == 0)
            {
                string commentText = $"// {line.Text}";
                scratch.MonoFont.Size = FisheyeRenderer.FitFontSize(commentText, baseFontSize, maxW, scratch.MonoFont, scratch);
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.45f);
                scratch.DrawTextWithFallback(canvas, commentText, codeX, y, SKTextAlign.Left, scratch.MonoFont, scratch.FillPaint);
                continue;
            }

            float activeFontSize = FisheyeRenderer.FitFontSize(line.Text, baseFontSize, maxW - 14f, scratch.MonoFont, scratch);
            scratch.MonoFont.Size = activeFontSize;
            float x = codeX;
            float spaceW = scratch.MeasureTextWithFallback(" ", scratch.MonoFont);

            for (int w = 0; w < line.Words.Count; w++)
            {
                var word = line.Words[w];
                float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.MonoFont);

                if (w < frame.ActiveWordIndex)
                    scratch.FillPaint.Color = primary;
                else if (w == frame.ActiveWordIndex)
                    scratch.FillPaint.Color = accent;
                else
                    scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.55f);

                scratch.DrawTextWithFallback(canvas, word.Text, x, y, SKTextAlign.Left, scratch.MonoFont, scratch.FillPaint);
                x += wordW + (word.TrailingSpace ? spaceW : 0f);
            }

            bool cursorOn = ((int)(scratch.SmoothTimeSec / 0.38f) % 2) == 0 || !frame.IsPlaying;
            if (cursorOn)
            {
                scratch.FillPaint.Color = accent;
                canvas.DrawRect(x + 2f, y - activeFontSize * 0.82f, 8f, activeFontSize * 0.96f, scratch.FillPaint);
            }
        }

        canvas.Restore();
    }
}
