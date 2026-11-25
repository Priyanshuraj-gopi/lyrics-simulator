using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class BranchesRenderer : ILyricRenderer
{
    public string Id => "branches";
    public string DisplayName => "Branches";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        var rect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        if (theme.BackdropOpacity > 0.01f)
        {
            scratch.FillPaint.Color = new SKColor(16, 17, 20, (byte)(theme.BackdropOpacity * 200));
            canvas.DrawRoundRect(rect, 12, 12, scratch.FillPaint);
        }

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float spineX = 48f;
        float branchX = 96f;
        float maxW = Math.Max(80f, size.Width - branchX - 24f);
        float centerY = size.Height * 0.5f;
        float baseSize = 22f * theme.FontScale;
        float rowGap = baseSize * 1.9f;
        bool outline = theme.BackdropOpacity < 0.50f;

        var accent = new SKColor(theme.AccentArgb);
        var muted = new SKColor(theme.TextMutedArgb);

        scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(muted, 0.35f);
        scratch.StrokePaint.StrokeWidth = 1.5f;
        canvas.DrawLine(spineX, 24f, spineX, size.Height - 24f, scratch.StrokePaint);

        for (int offset = -1; offset <= 1; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float y = centerY + offset * rowGap;
            bool isCurrent = offset == 0;

            scratch.Path.Reset();
            scratch.Path.MoveTo(spineX, y + (offset == 0 ? 0 : -offset * 12f));
            scratch.Path.CubicTo(spineX + 20f, y, branchX - 24f, y, branchX - 10f, y);

            scratch.StrokePaint.Color = isCurrent ? accent : FisheyeRenderer.WithAlpha(muted, 0.35f);
            scratch.StrokePaint.StrokeWidth = isCurrent ? 2f : 1f;
            canvas.DrawPath(scratch.Path, scratch.StrokePaint);

            scratch.FillPaint.Color = isCurrent ? accent : FisheyeRenderer.WithAlpha(muted, 0.45f);
            canvas.DrawCircle(spineX, y + (offset == 0 ? 0 : -offset * 12f), isCurrent ? 4.5f : 2.5f, scratch.FillPaint);

            var line = frame.Lines[idx];
            float fontSize = FisheyeRenderer.FitFontSize(line.Text, isCurrent ? baseSize : baseSize * 0.80f, maxW, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = fontSize;

            if (!isCurrent || line.Words.Count == 0)
            {
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.45f);
                scratch.DrawTextWithFallback(canvas, line.Text, branchX, y + fontSize * 0.3f, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
                continue;
            }

            float x = branchX;
            float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);
            for (int w = 0; w < line.Words.Count; w++)
            {
                var word = line.Words[w];
                float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
                bool lit = w <= frame.ActiveWordIndex;

                scratch.FillPaint.Color = lit
                    ? (w == frame.ActiveWordIndex ? accent : new SKColor(theme.TextPrimaryArgb))
                    : FisheyeRenderer.WithAlpha(muted, 0.50f);

                scratch.DrawTextWithFallback(canvas, word.Text, x, y + fontSize * 0.3f, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);

                scratch.FillPaint.Color = w == frame.ActiveWordIndex ? accent : FisheyeRenderer.WithAlpha(muted, lit ? 0.65f : 0.2f);
                canvas.DrawCircle(x + wordW * 0.5f, y + fontSize * 0.62f, w == frame.ActiveWordIndex ? 2.8f : 1.5f, scratch.FillPaint);

                x += wordW + (word.TrailingSpace ? spaceW : 0f);
            }
        }
    }
}
