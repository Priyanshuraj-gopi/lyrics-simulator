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
        float ease = FisheyeRenderer.EaseOutCubic(settle);
        float fade = 0.25f + 0.75f * ease;

        var line = frame.Lines[active];
        float maxW = Math.Max(80f, size.Width - 56f);
        float fontSize = FisheyeRenderer.FitFontSize(line.Text, 23f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = fontSize;

        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        bool outline = theme.BackdropOpacity < 0.50f;

        canvas.Save();
        canvas.ClipRect(new SKRect(8, 8, size.Width - 8, size.Height - 8));
        if (line.Words.Count == 0)
        {
            scratch.FillPaint.Color = primary;
            scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, size.Height * 0.54f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
            canvas.Restore();
            return;
        }

        int n = line.Words.Count;
        // Scatter word nodes chaotically across the full 2D canvas using deterministic cell-shuffled jitter
        int cols = Math.Max(2, (int)Math.Ceiling(Math.Sqrt(n * (size.Width / Math.Max(1f, size.Height)))));
        int rows = Math.Max(2, (int)Math.Ceiling((double)n / cols));
        int totalCells = cols * rows;
        Span<int> cellPerm = totalCells <= 64 ? stackalloc int[totalCells] : new int[totalCells];
        for (int i = 0; i < totalCells; i++) cellPerm[i] = i;
        uint shuffle = seed ^ (uint)(active * 2654435761u);
        for (int i = totalCells - 1; i > 0; i--)
        {
            shuffle = shuffle * 1664525u + 1013904223u;
            int j = (int)(shuffle % (uint)(i + 1));
            (cellPerm[i], cellPerm[j]) = (cellPerm[j], cellPerm[i]);
        }

        float cellW = Math.Max(40f, (size.Width - 64f) / cols);
        float cellH = Math.Max(28f, (size.Height - 48f) / rows);
        float prevNodeX = 0f, prevNodeY = 0f;

        for (int w = 0; w < n; w++)
        {
            var word = line.Words[w];
            float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
            int cellIdx = cellPerm[w % totalCells];
            int cx = cellIdx % cols;
            int cy = cellIdx / cols;

            uint h = (seed ^ (uint)(w * 747796405u + active * 2891336453u)) * 277803737u;
            float jx = ((h & 0xFF) / 255f - 0.5f) * cellW * 0.55f;
            float jy = (((h >> 8) & 0xFF) / 255f - 0.5f) * cellH * 0.55f;
            float driftX = MathF.Sin(scratch.SmoothTimeSec * 1.4f + w * 2.1f) * 4f;
            float driftY = MathF.Cos(scratch.SmoothTimeSec * 1.1f + w * 1.7f) * 4f;

            float rawCenterX = 32f + (cx + 0.5f) * cellW + jx + driftX;
            float halfW = Math.Min(wordW * 0.5f, size.Width * 0.42f);
            float targetX = Math.Clamp(rawCenterX, 22f + halfW, Math.Max(22f + halfW, size.Width - 22f - halfW));
            float nodeX = size.Width * 0.5f + (targetX - size.Width * 0.5f) * (0.45f + 0.55f * ease);
            float targetWordY = Math.Clamp(32f + (cy + 0.55f) * cellH + jy + driftY, 34f, size.Height - 16f);
            float wordY = size.Height * 0.55f + (targetWordY - size.Height * 0.55f) * (0.45f + 0.55f * ease);
            float nodeY = Math.Max(18f, wordY - fontSize * 0.95f);

            bool lit = w <= frame.ActiveWordIndex;
            bool isCurrent = w == frame.ActiveWordIndex;
            if (w > 0)
            {
                scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(lit ? accent : muted, (lit ? 0.72f : 0.28f) * fade);
                scratch.StrokePaint.StrokeWidth = lit ? 1.4f : 0.85f;
                canvas.DrawLine(prevNodeX, prevNodeY, nodeX, nodeY, scratch.StrokePaint);
            }

            if (isCurrent)
            {
                scratch.GlowPaint.Color = FisheyeRenderer.WithAlpha(accent, 0.60f * fade);
                canvas.DrawCircle(nodeX, nodeY, 6.5f, scratch.GlowPaint);
            }
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(lit ? accent : muted, (lit ? 1f : 0.45f) * fade);
            canvas.DrawCircle(nodeX, nodeY, isCurrent ? 3.8f : 2.3f, scratch.FillPaint);

            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : (lit ? primary : muted), (isCurrent || lit ? 1f : 0.48f) * fade);
            scratch.DrawTextWithFallback(canvas, word.Text, nodeX, wordY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);

            prevNodeX = nodeX;
            prevNodeY = nodeY;
        }
        canvas.Restore();
    }
}
