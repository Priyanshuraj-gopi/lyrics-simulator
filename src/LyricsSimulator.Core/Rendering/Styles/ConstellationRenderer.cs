using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class ConstellationRenderer : ILyricRenderer
{
    public string Id => "constellation";
    public string DisplayName => "Constellation";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity, 14f, scratch);

        uint seed = 2166136261u;
        foreach (char ch in frame.TrackTitle ?? "default")
            seed = (seed ^ ch) * 16777619u;
        uint spanW = (uint)Math.Max(100, (int)size.Width - 40);
        uint spanH = (uint)Math.Max(60, (int)size.Height - 30);
        var muted = new SKColor(theme.TextMutedArgb);
        for (int s = 0; s < 22; s++)
        {
            uint u = (uint)s;
            float driftX = MathF.Sin(scratch.SmoothTimeSec * (0.45f + (s % 4) * 0.15f) + u * 1.7f) * 6f;
            float driftY = MathF.Cos(scratch.SmoothTimeSec * (0.35f + (s % 3) * 0.18f) + u * 2.3f) * 4f;
            float sx = Math.Clamp(((seed * 31u + u * 197u) % spanW) + 20f + driftX, 12f, size.Width - 12f);
            float sy = Math.Clamp(((seed * 17u + u * 113u) % spanH) + 15f + driftY, 12f, size.Height - 12f);
            float twinkle = 0.16f + 0.24f * (0.5f + 0.5f * MathF.Sin(scratch.SmoothTimeSec * (2.2f + (s % 5) * 0.4f) + s * 1.3f));
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, twinkle);
            canvas.DrawCircle(sx, sy, (s % 4 == 0) ? 2.1f : 1.15f, scratch.FillPaint);
        }

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float settle = Math.Clamp(1f - Math.Abs(active - scratch.SmoothLine), 0f, 1f);
        float lineFade = 0.25f + 0.75f * FisheyeRenderer.EaseOutCubic(settle);

        var line = frame.Lines[active];
        float maxW = Math.Max(80f, size.Width - 72f);
        float baseSize = FisheyeRenderer.FitFontSize(line.Text, 20.5f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = baseSize;

        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        bool outline = theme.BackdropOpacity < 0.50f;

        canvas.Save();
        canvas.ClipRect(new SKRect(8, 8, size.Width - 8, size.Height - 8));
        if (line.Words.Count == 0)
        {
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(primary, lineFade);
            scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, size.Height * 0.54f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
            canvas.Restore();
            return;
        }

        // Dynamic chaotic constellation silhouettes (left-to-right readability with organic jitter, drift & cross-links)
        int n = line.Words.Count;
        int maxVisible = Math.Min(n - 1, frame.ActiveWordIndex);
        int pattern = (int)((seed ^ (uint)active) % 4u);
        float edgePad = Math.Clamp(size.Width * 0.08f, 34f, 60f);
        float centerY = size.Height * 0.50f;
        float amp = Math.Clamp(size.Height * 0.24f, 20f, 44f);
        float slotStep = n > 1 ? (size.Width - edgePad * 2f) / (n - 1) : 0f;

        float prevNodeX = 0f, prevNodeY = 0f;
        float prev2NodeX = 0f, prev2NodeY = 0f;

        for (int w = 0; w <= maxVisible; w++)
        {
            var word = line.Words[w];
            scratch.DisplayFont.Size = baseSize;
            float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
            float halfW = Math.Min(wordW * 0.5f, size.Width * 0.40f);

            uint wh = (seed ^ (uint)(active * 73856093) ^ (uint)(w * 19349663)) * 2654435761u;
            float jitterXNorm = ((wh & 0xFF) / 255f - 0.5f) * 2f;         // -1..1
            float jitterYNorm = (((wh >> 8) & 0xFF) / 255f - 0.5f) * 2f;  // -1..1
            float starScaleHash = 0.85f + (((wh >> 16) & 0xFF) / 255f) * 0.55f;

            float frac = n == 1 ? 0.5f : w / (float)(n - 1);
            float baseX = edgePad + (size.Width - edgePad * 2f) * frac;
            float orbitalX = MathF.Sin(scratch.SmoothTimeSec * 1.4f + w * 2.1f + (wh & 7u)) * 3.5f;
            float orbitalY = MathF.Cos(scratch.SmoothTimeSec * 1.7f + w * 1.7f + ((wh >> 3) & 7u)) * 4.0f;
            float slotX = baseX + jitterXNorm * Math.Min(18f, slotStep * 0.22f) + orbitalX;
            float minX = 24f + halfW;
            float nodeX = Math.Clamp(slotX, minX, Math.Max(minX, size.Width - minX));

            float shapeOffset = pattern switch
            {
                0 => -MathF.Cos(frac * 2.6f * MathF.PI) * amp * 0.75f,
                1 => MathF.Sin(frac * 1.65f * MathF.PI - 0.45f) * amp * 0.8f,
                2 => -MathF.Sin(frac * MathF.PI) * amp * 0.72f,
                _ => ((frac - 0.5f) * 1.5f) * amp * 0.65f
            };
            float chaosY = jitterYNorm * amp * 0.68f + (((w & 1) == 0 ? -1f : 1f) * Math.Min(10f, amp * 0.24f));
            float nodeY = Math.Clamp(centerY + shapeOffset + chaosY + orbitalY, 28f, size.Height - 26f);

            bool isCurrent = w == frame.ActiveWordIndex;
            int wordsBehind = Math.Max(0, frame.ActiveWordIndex - w);
            float lifecycleFade = isCurrent ? 1f : Math.Max(0.24f, 1f - wordsBehind * 0.22f);
            float rawProgress = !isCurrent
                ? 1f
                : Math.Clamp(Math.Max(0f, scratch.SmoothWord - w) * 1.45f + 0.14f, 0f, 1f);
            float grow = FisheyeRenderer.EaseOutCubic(rawProgress);
            float alpha = lineFade * lifecycleFade * (0.20f + 0.80f * grow);

            // Secondary cross-constellation filament (w-2 -> w) for polygonal star webs
            if (w >= 2)
            {
                float crossX = prev2NodeX + (nodeX - prev2NodeX) * grow;
                float crossY = prev2NodeY + (nodeY - prev2NodeY) * grow;
                scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, 0.20f * alpha);
                scratch.StrokePaint.StrokeWidth = 0.75f;
                canvas.DrawLine(prev2NodeX, prev2NodeY, crossX, crossY, scratch.StrokePaint);
            }

            // Primary constellation beam generating toward spawning word vertex
            if (w > 0)
            {
                float beamX = prevNodeX + (nodeX - prevNodeX) * grow;
                float beamY = prevNodeY + (nodeY - prevNodeY) * grow;
                scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, (isCurrent ? 0.88f : 0.44f) * alpha);
                scratch.StrokePaint.StrokeWidth = isCurrent ? 1.65f : 1.0f;
                canvas.DrawLine(prevNodeX, prevNodeY, beamX, beamY, scratch.StrokePaint);
            }

            // Star vertex glow & dynamic rotating 4-point star marker (✦)
            if (isCurrent)
            {
                scratch.GlowPaint.Color = FisheyeRenderer.WithAlpha(accent, 0.64f * alpha);
                canvas.DrawCircle(nodeX, nodeY, 7.6f * grow, scratch.GlowPaint);
            }
            float starRadius = (isCurrent ? (3.8f + 2.8f * grow) : 3.2f) * starScaleHash;
            float starSpinDeg = isCurrent ? (scratch.SmoothTimeSec * 45f + w * 23f) : (w * 29f);
            canvas.Save();
            canvas.Translate(nodeX, nodeY);
            canvas.RotateDegrees(starSpinDeg);
            DrawFourPointStar(canvas, 0f, 0f, starRadius, scratch.Path);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, (isCurrent ? 1f : 0.85f) * alpha);
            canvas.DrawPath(scratch.Path, scratch.FillPaint);
            canvas.Restore();

            // Word label spawns smoothly beside its star vertex
            float wordScale = isCurrent ? (0.88f + 0.14f * grow) : 1.0f;
            scratch.DisplayFont.Size = baseSize * wordScale;
            bool labelAbove = nodeY <= centerY;
            float wordY = labelAbove ? nodeY - 9f : nodeY + baseSize * wordScale * 0.95f + 6f;
            wordY = Math.Clamp(wordY, 24f, size.Height - 14f);

            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, alpha);
            scratch.DrawTextWithFallback(canvas, word.Text, nodeX, wordY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);

            prev2NodeX = prevNodeX;
            prev2NodeY = prevNodeY;
            prevNodeX = nodeX;
            prevNodeY = nodeY;
        }
        canvas.Restore();
    }

    private static void DrawFourPointStar(SKCanvas canvas, float cx, float cy, float outerRadius, SKPath path)
    {
        float inner = outerRadius * 0.28f;
        path.Reset();
        path.MoveTo(cx, cy - outerRadius);
        path.LineTo(cx + inner, cy - inner);
        path.LineTo(cx + outerRadius, cy);
        path.LineTo(cx + inner, cy + inner);
        path.LineTo(cx, cy + outerRadius);
        path.LineTo(cx - inner, cy + inner);
        path.LineTo(cx - outerRadius, cy);
        path.LineTo(cx - inner, cy - inner);
        path.Close();
    }
}
