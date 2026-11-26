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
        for (int s = 0; s < 18; s++)
        {
            uint u = (uint)s;
            float sx = ((seed * 31u + u * 197u) % spanW) + 20f;
            float sy = ((seed * 17u + u * 113u) % spanH) + 15f;
            float twinkle = 0.18f + 0.16f * (0.5f + 0.5f * MathF.Sin(scratch.SmoothTimeSec * 2.0f + s * 1.1f));
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, twinkle);
            canvas.DrawCircle(sx, sy, (s % 3 == 0) ? 1.8f : 1.1f, scratch.FillPaint);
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

        // Structured, stationary constellation silhouettes (left-to-right vertices, zero backwards scribble)
        int n = line.Words.Count;
        int maxVisible = Math.Min(n - 1, frame.ActiveWordIndex);
        int pattern = (int)((seed ^ (uint)active) % 4u);
        float edgePad = Math.Clamp(size.Width * 0.09f, 38f, 64f);
        float centerY = size.Height * 0.50f;
        float amp = Math.Clamp(size.Height * 0.18f, 16f, 32f);

        float prevNodeX = 0f, prevNodeY = 0f;

        for (int w = 0; w <= maxVisible; w++)
        {
            var word = line.Words[w];
            scratch.DisplayFont.Size = baseSize;
            float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
            float halfW = Math.Min(wordW * 0.5f, size.Width * 0.40f);

            float frac = n == 1 ? 0.5f : w / (float)(n - 1);
            float slotX = edgePad + (size.Width - edgePad * 2f) * frac;
            float minX = 24f + halfW;
            float nodeX = Math.Clamp(slotX, minX, Math.Max(minX, size.Width - minX));

            float shapeOffset = pattern switch
            {
                0 => -MathF.Cos(frac * 2.4f * MathF.PI) * amp,                 // Cassiopeia W-crest
                1 => MathF.Sin(frac * 1.35f * MathF.PI - 0.35f) * amp,          // Dipper bowl curve
                2 => -MathF.Sin(frac * MathF.PI) * amp * 0.85f,                 // Graceful celestial arch
                _ => ((frac - 0.5f) * 1.4f) * amp * 0.7f                        // Rising constellation belt
            };
            float facetStep = ((w & 1) == 0 ? -1f : 1f) * Math.Min(10f, amp * 0.32f);
            float nodeY = Math.Clamp(centerY + shapeOffset + facetStep, 30f, size.Height - 28f);

            bool isCurrent = w == frame.ActiveWordIndex;
            float rawProgress = !isCurrent
                ? 1f
                : Math.Clamp(Math.Max(0f, scratch.SmoothWord - w) * 1.45f + 0.14f, 0f, 1f);
            float grow = FisheyeRenderer.EaseOutCubic(rawProgress);
            float alpha = lineFade * (0.20f + 0.80f * grow);

            // Connecting constellation beam generates simultaneously toward spawning word vertex
            if (w > 0)
            {
                float beamX = prevNodeX + (nodeX - prevNodeX) * grow;
                float beamY = prevNodeY + (nodeY - prevNodeY) * grow;
                scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, (isCurrent ? 0.85f : 0.42f) * alpha);
                scratch.StrokePaint.StrokeWidth = isCurrent ? 1.55f : 1.0f;
                canvas.DrawLine(prevNodeX, prevNodeY, beamX, beamY, scratch.StrokePaint);
            }

            // Star vertex glow & crisp star point at exact stationary coordinate
            if (isCurrent)
            {
                scratch.GlowPaint.Color = FisheyeRenderer.WithAlpha(accent, 0.55f * alpha);
                canvas.DrawCircle(nodeX, nodeY, 6.2f * grow, scratch.GlowPaint);
            }
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, (isCurrent ? 1f : 0.82f) * alpha);
            canvas.DrawCircle(nodeX, nodeY, isCurrent ? (2.2f + 1.6f * grow) : 2.3f, scratch.FillPaint);

            // Word label spawns smoothly beside its star vertex
            float wordScale = isCurrent ? (0.88f + 0.12f * grow) : 1.0f;
            scratch.DisplayFont.Size = baseSize * wordScale;
            bool labelAbove = nodeY <= centerY;
            float wordY = labelAbove ? nodeY - 9f : nodeY + baseSize * wordScale * 0.95f + 6f;
            wordY = Math.Clamp(wordY, 24f, size.Height - 14f);

            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, alpha);
            scratch.DrawTextWithFallback(canvas, word.Text, nodeX, wordY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);

            prevNodeX = nodeX;
            prevNodeY = nodeY;
        }
        canvas.Restore();
    }
}
