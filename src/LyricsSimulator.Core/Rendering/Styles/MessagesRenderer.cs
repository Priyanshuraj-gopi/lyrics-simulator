using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class MessagesRenderer : ILyricRenderer
{
    public string Id => "messages";
    public string DisplayName => "Messages";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity * 0.65f, 16f, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        int first = Math.Max(0, active - 2);
        int visibleCount = active - first + 1; // Up to last 3 messages ending with active line

        var cardClip = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        canvas.Save();
        canvas.ClipRect(cardClip);

        float padX = 16f;
        float padY = 8f;
        float rowGap = 7f;
        float maxTextW = Math.Max(80f, size.Width - 78f - padX * 2f);
        float baseFont = (visibleCount >= 3 ? 17.5f : 20f) * theme.FontScale;

        // Compute stack heights cleanly so all up-to-3 messages center vertically inside card
        Span<float> boxH = stackalloc float[3];
        Span<float> fontSizes = stackalloc float[3];
        float stackH = 0f;
        for (int s = 0; s < visibleCount; s++)
        {
            int idx = first + s;
            bool isLive = idx == active;
            float desired = isLive ? baseFont : baseFont * 0.84f;
            fontSizes[s] = FisheyeRenderer.FitFontSize(frame.Lines[idx].Text, desired, maxTextW, scratch.DisplayFont, scratch);
            boxH[s] = fontSizes[s] + padY * 2f;
            stackH += boxH[s] + (s > 0 ? rowGap : 0f);
        }

        float curY = Math.Max(14f, (size.Height - stackH) * 0.5f - (active + 1 < frame.Lines.Count ? 6f : 0f));
        var accent = new SKColor(theme.AccentArgb);

        for (int s = 0; s < visibleCount; s++)
        {
            int idx = first + s;
            var msgLine = frame.Lines[idx];
            bool isLive = idx == active;
            int age = active - idx;
            float ageAlpha = age switch { 0 => 1.0f, 1 => 0.72f, _ => 0.44f };

            scratch.DisplayFont.Size = fontSizes[s];
            float textW = Math.Min(maxTextW, scratch.MeasureTextWithFallback(msgLine.Text, scratch.DisplayFont));
            float boxW = textW + padX * 2f;
            bool alignRight = idx % 2 == 1;
            float boxX = alignRight ? size.Width - boxW - 22f : 22f;
            var rect = new SKRect(boxX, curY, boxX + boxW, curY + boxH[s]);

            byte fillAlpha = (byte)Math.Clamp((theme.BackdropOpacity * 170f + 95f) * ageAlpha, 75, 225);
            scratch.FillPaint.Color = alignRight
                ? new SKColor(28, 32, 42, fillAlpha)
                : new SKColor(18, 20, 26, fillAlpha);
            canvas.DrawRoundRect(rect, 12f, 12f, scratch.FillPaint);

            scratch.StrokePaint.Color = isLive
                ? FisheyeRenderer.WithAlpha(accent, 0.85f)
                : new SKColor(255, 255, 255, (byte)(36 * ageAlpha));
            scratch.StrokePaint.StrokeWidth = isLive ? 1.2f : 0.8f;
            canvas.DrawRoundRect(rect, 12f, 12f, scratch.StrokePaint);

            if (isLive)
            {
                float stripeX = alignRight ? rect.Right - 4f : rect.Left + 2f;
                scratch.FillPaint.Color = accent;
                canvas.DrawRoundRect(new SKRect(stripeX, rect.Top + 5f, stripeX + 2.5f, rect.Bottom - 5f), 1.25f, 1.25f, scratch.FillPaint);
            }

            float textCenterX = boxX + boxW * 0.5f;
            float baselineY = curY + padY + fontSizes[s] * 0.82f;
            canvas.Save();
            canvas.ClipRect(rect);
            if (isLive && msgLine.Words.Count > 0)
            {
                FisheyeRenderer.DrawWordSweepLine(canvas, textCenterX, baselineY, maxTextW, msgLine, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
            }
            else
            {
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.TextPrimaryArgb), ageAlpha);
                scratch.DrawTextWithFallback(canvas, msgLine.Text, textCenterX, baselineY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
            }
            canvas.Restore();

            curY += boxH[s] + rowGap;
        }

        // Live typing indicator dots under newest active bubble while next line loads
        if (active + 1 < frame.Lines.Count)
        {
            float dotY = Math.Min(size.Height - 14f, curY + 4f);
            float dotBaseX = (active % 2 == 0) ? 28f : size.Width - 52f;
            double phase = frame.PositionMs * 0.006;
            for (int d = 0; d < 3; d++)
            {
                float a = 0.25f + 0.60f * (float)Math.Max(0, Math.Sin(phase - d * 0.9));
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(accent, a);
                canvas.DrawCircle(dotBaseX + d * 9f, dotY, 2.2f, scratch.FillPaint);
            }
        }

        canvas.Restore();
    }
}
