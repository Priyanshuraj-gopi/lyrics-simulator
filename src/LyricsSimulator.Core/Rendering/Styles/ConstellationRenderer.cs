using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class ConstellationRenderer : ILyricRenderer
{
    public string Id => "constellation";
    public string DisplayName => "Constellation";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        if (theme.BackdropOpacity > 0.01f)
        {
            scratch.FillPaint.Color = new SKColor(12, 14, 18, (byte)(theme.BackdropOpacity * 220));
            canvas.DrawRoundRect(new SKRect(8, 8, size.Width - 8, size.Height - 8), 12, 12, scratch.FillPaint);
        }

        int seed = Math.Abs((frame.TrackTitle ?? "default").GetHashCode());
        var muted = new SKColor(theme.TextMutedArgb);
        for (int s = 0; s < 18; s++)
        {
            float sx = ((seed * 31 + s * 197) % Math.Max(100, (int)size.Width - 40)) + 20f;
            float sy = ((seed * 17 + s * 113) % Math.Max(60, (int)size.Height - 30)) + 15f;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.28f);
            canvas.DrawCircle(sx, sy, (s % 3 == 0) ? 1.8f : 1.1f, scratch.FillPaint);
        }

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        var line = frame.Lines[active];
        float maxW = Math.Max(80f, size.Width - 56f);
        float fontSize = FisheyeRenderer.FitFontSize(line.Text, 23f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = fontSize;

        var accent = new SKColor(theme.AccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        bool outline = theme.BackdropOpacity < 0.50f;

        if (line.Words.Count == 0)
        {
            scratch.FillPaint.Color = primary;
            scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, size.Height * 0.54f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
            return;
        }

        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);
        float totalW = 0f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            totalW += scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            if (line.Words[i].TrailingSpace && i < line.Words.Count - 1) totalW += spaceW;
        }

        float startX = Math.Max(28f, size.Width * 0.5f - totalW * 0.5f);
        float baseY = size.Height * 0.58f;
        float x = startX;
        float prevNodeX = 0f, prevNodeY = 0f;

        for (int w = 0; w < line.Words.Count; w++)
        {
            var word = line.Words[w];
            float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
            float waveY = baseY + MathF.Sin((active * 1.7f) + w * 0.85f) * MathF.Min(14f, size.Height * 0.08f);
            float nodeX = x + wordW * 0.5f;
            float nodeY = Math.Max(20f, waveY - fontSize * 1.05f);

            bool lit = w <= frame.ActiveWordIndex;
            if (w > 0)
            {
                scratch.StrokePaint.Color = lit ? FisheyeRenderer.WithAlpha(accent, 0.70f) : FisheyeRenderer.WithAlpha(muted, 0.25f);
                scratch.StrokePaint.StrokeWidth = lit ? 1.4f : 0.8f;
                canvas.DrawLine(prevNodeX, prevNodeY, nodeX, nodeY, scratch.StrokePaint);
            }

            if (w == frame.ActiveWordIndex)
            {
                scratch.GlowPaint.Color = FisheyeRenderer.WithAlpha(accent, 0.55f);
                canvas.DrawCircle(nodeX, nodeY, 6f, scratch.GlowPaint);
            }
            scratch.FillPaint.Color = lit ? accent : FisheyeRenderer.WithAlpha(muted, 0.45f);
            canvas.DrawCircle(nodeX, nodeY, w == frame.ActiveWordIndex ? 3.5f : 2.2f, scratch.FillPaint);

            scratch.FillPaint.Color = w == frame.ActiveWordIndex
                ? accent
                : (lit ? primary : FisheyeRenderer.WithAlpha(muted, 0.50f));
            scratch.DrawTextWithFallback(canvas, word.Text, x, waveY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);

            prevNodeX = nodeX;
            prevNodeY = nodeY;
            x += wordW + (word.TrailingSpace ? spaceW : 0f);
        }
    }
}
