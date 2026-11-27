using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class MessagesRenderer : ILyricRenderer
{
    public string Id => "messages";
    public string DisplayName => "Messages";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity * 0.72f, 16f, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        int first = Math.Max(0, active - 2);
        int visibleCount = active - first + 1; // Up to last 3 messages ending with active line

        float enter = Math.Clamp(1f - Math.Abs(active - scratch.SmoothLine), 0f, 1f);
        float easedEnter = FisheyeRenderer.EaseOutCubic(enter);
        float slideY = (1f - easedEnter) * 26f;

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

        float curY = Math.Max(14f, (size.Height - stackH) * 0.5f - (active + 1 < frame.Lines.Count ? 6f : 0f)) + slideY;
        var accent = new SKColor(scratch.SmoothAccentArgb);
        var imessageBlue = new SKColor(10, 132, 255);
        var incomingCharcoal = theme.IsLightBackdrop ? new SKColor(229, 229, 234) : new SKColor(44, 44, 46);

        for (int s = 0; s < visibleCount; s++)
        {
            int idx = first + s;
            var msgLine = frame.Lines[idx];
            bool isLive = idx == active;
            int age = active - idx;
            float ageAlpha = age switch { 0 => 0.45f + 0.55f * easedEnter, 1 => 0.78f, _ => 0.52f };

            scratch.DisplayFont.Size = fontSizes[s];
            float textW = Math.Min(maxTextW, scratch.MeasureTextWithFallback(msgLine.Text, scratch.DisplayFont));
            float boxW = textW + padX * 2f;
            bool outgoing = idx % 2 == 0;
            float boxX = outgoing ? size.Width - boxW - 22f : 22f;
            var rect = new SKRect(boxX, curY, boxX + boxW, curY + boxH[s]);

            byte fillAlpha = (byte)Math.Clamp((theme.BackdropOpacity * 70f + 175f) * ageAlpha, 120, 248);
            var bubbleColor = outgoing ? imessageBlue : incomingCharcoal;
            scratch.FillPaint.Color = new SKColor(bubbleColor.Red, bubbleColor.Green, bubbleColor.Blue, fillAlpha);
            canvas.DrawRoundRect(rect, 15f, 15f, scratch.FillPaint);

            scratch.StrokePaint.Color = new SKColor(255, 255, 255, (byte)((isLive ? 48 : 22) * ageAlpha));
            scratch.StrokePaint.StrokeWidth = 0.85f;
            canvas.DrawRoundRect(rect, 15f, 15f, scratch.StrokePaint);

            float textCenterX = boxX + boxW * 0.5f;
            float baselineY = curY + padY + fontSizes[s] * 0.82f;
            canvas.Save();
            canvas.ClipRect(rect);
            var bubbleTextPrimary = (outgoing || !theme.IsLightBackdrop) ? SKColors.White : new SKColor(17, 19, 24);
            var bubbleTextMuted = (outgoing || !theme.IsLightBackdrop) ? new SKColor(255, 255, 255, 138) : new SKColor(90, 96, 108, 175);

            if (isLive && msgLine.Words.Count > 0)
            {
                DrawMessageWordReveal(canvas, textCenterX, baselineY, maxTextW, msgLine, frame.ActiveWordIndex, frame.ActiveWordProgress, bubbleTextPrimary, bubbleTextMuted, scratch);
            }
            else
            {
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(bubbleTextPrimary, ageAlpha);
                scratch.DrawTextWithFallback(canvas, msgLine.Text, textCenterX, baselineY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
            }
            canvas.Restore();

            curY += boxH[s] + rowGap;
        }

        // Dedicated '•••' typing-indicator bubble between line transitions (not flickering on every word)
        bool betweenLines = active + 1 < frame.Lines.Count && (frame.ActiveWordIndex < 0 || (frame.ActiveWordIndex >= frame.Lines[active].Words.Count - 1 && frame.ActiveWordProgress > 0.72f));
        if (betweenLines)
        {
            float dotY = Math.Min(size.Height - 16f, curY + 6f);
            bool nextOutgoing = (active + 1) % 2 == 0;
            float pillW = 46f;
            float pillX = nextOutgoing ? size.Width - pillW - 22f : 22f;
            var pillRect = new SKRect(pillX, dotY - 10f, pillX + pillW, dotY + 10f);
            scratch.FillPaint.Color = nextOutgoing ? new SKColor(10, 132, 255, 195) : new SKColor(incomingCharcoal.Red, incomingCharcoal.Green, incomingCharcoal.Blue, 210);
            canvas.DrawRoundRect(pillRect, 10f, 10f, scratch.FillPaint);

            float phase = scratch.SmoothTimeSec * 5.2f;
            for (int d = 0; d < 3; d++)
            {
                float a = 0.35f + 0.65f * Math.Max(0f, MathF.Sin(phase - d * 0.9f));
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha((nextOutgoing || !theme.IsLightBackdrop) ? SKColors.White : new SKColor(60, 64, 72), a);
                canvas.DrawCircle(pillX + 13f + d * 10f, dotY, 2.5f, scratch.FillPaint);
            }
        }

        canvas.Restore();
    }

    private static void DrawMessageWordReveal(
        SKCanvas canvas,
        float centerX,
        float baselineY,
        float maxWidth,
        LyricLine line,
        int activeWordIdx,
        float activeProgress,
        SKColor brightColor,
        SKColor mutedColor,
        RenderScratch scratch)
    {
        float baseSize = scratch.DisplayFont.Size;
        float fittedSize = FisheyeRenderer.FitFontSize(line.Text, baseSize, maxWidth, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = fittedSize;

        float totalW = 0f;
        Span<float> wordWidths = line.Words.Count <= 64 ? stackalloc float[line.Words.Count] : new float[line.Words.Count];
        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);
        for (int i = 0; i < line.Words.Count; i++)
        {
            wordWidths[i] = scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            totalW += wordWidths[i] + (i < line.Words.Count - 1 && line.Words[i].TrailingSpace ? spaceW : 0f);
        }

        float cursorX = centerX - totalW * 0.5f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            float reveal = i < activeWordIdx ? 1f : (i == activeWordIdx ? FisheyeRenderer.EaseOutCubic(activeProgress) : 0f);
            byte r = (byte)(mutedColor.Red + (brightColor.Red - mutedColor.Red) * reveal);
            byte g = (byte)(mutedColor.Green + (brightColor.Green - mutedColor.Green) * reveal);
            byte b = (byte)(mutedColor.Blue + (brightColor.Blue - mutedColor.Blue) * reveal);
            byte a = (byte)(mutedColor.Alpha + (brightColor.Alpha - mutedColor.Alpha) * reveal);

            scratch.FillPaint.Color = new SKColor(r, g, b, a);
            scratch.DrawTextWithFallback(canvas, line.Words[i].Text, cursorX, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint);
            cursorX += wordWidths[i] + (i < line.Words.Count - 1 && line.Words[i].TrailingSpace ? spaceW : 0f);
        }
    }
}
