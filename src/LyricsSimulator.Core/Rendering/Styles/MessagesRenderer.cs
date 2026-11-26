using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class MessagesRenderer : ILyricRenderer
{
    public string Id => "messages";
    public string DisplayName => "Messages";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        var activeLine = frame.Lines[active];

        float padX = 18f;
        float padY = 12f;
        float maxTextW = Math.Max(80f, size.Width - 64f - padX * 2f);
        float fontSize = FisheyeRenderer.FitFontSize(activeLine.Text, 21f * theme.FontScale, maxTextW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = fontSize;

        float textW = Math.Min(maxTextW, scratch.MeasureTextWithFallback(activeLine.Text, scratch.DisplayFont));
        float boxW = textW + padX * 2f;
        float boxH = fontSize + padY * 2f;
        bool alignRight = active % 2 == 1;
        float boxX = alignRight ? size.Width - boxW - 24f : 24f;
        float boxY = size.Height * 0.5f - boxH * 0.5f;

        var rect = new SKRect(boxX, boxY, boxX + boxW, boxY + boxH);
        scratch.FillPaint.Color = new SKColor(18, 20, 25, (byte)Math.Clamp(theme.BackdropOpacity * 255 + 148, 185, 246));
        canvas.DrawRoundRect(rect, 10f, 10f, scratch.FillPaint);

        scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.AccentArgb), 0.72f);
        scratch.StrokePaint.StrokeWidth = 1f;
        canvas.DrawRoundRect(rect, 10f, 10f, scratch.StrokePaint);

        // Editorial accent stripe along leading edge of bubble
        float stripeX = alignRight ? rect.Right - 4f : rect.Left + 2f;
        scratch.FillPaint.Color = new SKColor(theme.AccentArgb);
        canvas.DrawRoundRect(new SKRect(stripeX, rect.Top + 6f, stripeX + 2.5f, rect.Bottom - 6f), 1.25f, 1.25f, scratch.FillPaint);

        float textCenterX = boxX + boxW * 0.5f;
        float baselineY = boxY + padY + fontSize * 0.82f;
        canvas.Save();
        canvas.ClipRect(rect);
        if (activeLine.Words.Count > 0)
        {
            FisheyeRenderer.DrawWordSweepLine(canvas, textCenterX, baselineY, maxTextW, activeLine, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
        }
        else
        {
            scratch.FillPaint.Color = new SKColor(theme.TextPrimaryArgb);
            scratch.DrawTextWithFallback(canvas, activeLine.Text, textCenterX, baselineY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
        }
        canvas.Restore();

        if (active + 1 < frame.Lines.Count)
        {
            float dotY = boxY + boxH + 16f;
            float dotBaseX = alignRight ? 36f : size.Width - 64f;
            double phase = frame.PositionMs * 0.005;
            for (int d = 0; d < 3; d++)
            {
                float a = 0.25f + 0.55f * (float)Math.Max(0, Math.Sin(phase - d * 0.9));
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.TextMutedArgb), a);
                canvas.DrawCircle(dotBaseX + d * 10f, dotY, 2.5f, scratch.FillPaint);
            }
        }
    }
}
