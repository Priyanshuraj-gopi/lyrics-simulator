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

        if (frame.Lines.Count == 0)
        {
            DrawCenteredMessage(canvas, size, "Waiting for playback", theme, scratch);
            return;
        }

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float centerY = size.Height * 0.5f;
        float baseSize = 26f * theme.FontScale;
        float lineSpacing = baseSize * 1.65f;

        for (int offset = -1; offset <= 1; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float dist = Math.Abs(offset);
            float scale = offset == 0 ? 1.18f : 0.78f;
            float alpha = offset == 0 ? 1.0f : 0.42f;
            float y = centerY + offset * lineSpacing;

            scratch.DisplayFont.Size = baseSize * scale;
            var line = frame.Lines[idx];

            if (offset != 0 || line.Words.Count == 0)
            {
                scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), alpha);
                canvas.DrawText(line.Text, size.Width * 0.5f, y + baseSize * 0.35f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
                continue;
            }

            DrawWordSweepLine(canvas, size.Width * 0.5f, y + baseSize * 0.35f, line, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
        }
    }

    internal static void DrawWordSweepLine(
        SKCanvas canvas,
        float centerX,
        float baselineY,
        LyricLine line,
        int activeWordIdx,
        float activeProgress,
        in StyleTheme theme,
        RenderScratch scratch)
    {
        float spaceW = scratch.DisplayFont.MeasureText(" ");
        float totalW = 0f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            totalW += scratch.DisplayFont.MeasureText(line.Words[i].Text);
            if (i < line.Words.Count - 1) totalW += spaceW;
        }

        float x = centerX - totalW * 0.5f;
        var accent = new SKColor(theme.AccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = WithAlpha(new SKColor(theme.TextMutedArgb), 0.55f);

        for (int i = 0; i < line.Words.Count; i++)
        {
            string word = line.Words[i].Text;
            float w = scratch.DisplayFont.MeasureText(word);

            if (i < activeWordIdx)
            {
                scratch.FillPaint.Color = primary;
                canvas.DrawText(word, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint);
            }
            else if (i == activeWordIdx)
            {
                scratch.FillPaint.Color = muted;
                canvas.DrawText(word, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint);

                canvas.Save();
                canvas.ClipRect(new SKRect(x, baselineY - scratch.DisplayFont.Size * 1.2f, x + w * activeProgress, baselineY + scratch.DisplayFont.Size * 0.4f));
                scratch.GlowPaint.Color = WithAlpha(accent, 0.45f);
                canvas.DrawText(word, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.GlowPaint);
                scratch.FillPaint.Color = accent;
                canvas.DrawText(word, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint);
                canvas.Restore();
            }
            else
            {
                scratch.FillPaint.Color = muted;
                canvas.DrawText(word, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint);
            }

            x += w + spaceW;
        }
    }

    internal static void DrawCenteredMessage(SKCanvas canvas, SKSize size, string text, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.DisplayFont.Size = 18f * theme.FontScale;
        scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), 0.7f);
        canvas.DrawText(text, size.Width * 0.5f, size.Height * 0.54f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
    }

    internal static SKColor WithAlpha(SKColor c, float alpha) =>
        new(c.Red, c.Green, c.Blue, (byte)Math.Clamp(c.Alpha * alpha, 0, 255));
}
