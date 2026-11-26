using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class BranchesRenderer : ILyricRenderer
{
    public string Id => "branches";
    public string DisplayName => "Branches";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        var rect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity, 16f, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float settle = Math.Clamp(1f - Math.Abs(active - scratch.SmoothLine), 0f, 1f);
        float lineFade = 0.25f + 0.75f * FisheyeRenderer.EaseOutCubic(settle);

        var line = frame.Lines[active];
        float trunkY = size.Height * 0.5f;
        float maxW = Math.Max(100f, size.Width - 64f);
        bool outline = theme.BackdropOpacity < 0.55f;

        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = new SKColor(theme.TextMutedArgb);

        canvas.Save();
        canvas.ClipRect(rect);

        // Stationary central horizontal trunk across the screen
        scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(muted, 0.38f * lineFade);
        scratch.StrokePaint.StrokeWidth = 1.4f;
        canvas.DrawLine(24f, trunkY, size.Width - 24f, trunkY, scratch.StrokePaint);

        if (line.Words.Count == 0)
        {
            scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(line.Text, 22f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(primary, lineFade);
            scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, trunkY - 14f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
            canvas.Restore();
            return;
        }

        // Words laid out strictly left-to-right along the stationary trunk; branches + words spawn together on beat
        int n = line.Words.Count;
        float baseSize = FisheyeRenderer.FitFontSize(line.Text, 19.5f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = baseSize;
        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);

        float totalW = 0f;
        for (int i = 0; i < n; i++)
        {
            totalW += scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            if (line.Words[i].TrailingSpace && i < n - 1) totalW += spaceW;
        }

        float startX = Math.Max(30f, (size.Width - totalW) * 0.5f);
        float maxReach = Math.Clamp(size.Height * 0.28f, 22f, 44f);
        float cursorX = startX;
        int maxVisible = Math.Min(n - 1, frame.ActiveWordIndex);

        for (int w = 0; w <= maxVisible; w++)
        {
            var word = line.Words[w];
            scratch.DisplayFont.Size = baseSize;
            float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
            float halfW = Math.Min(wordW * 0.5f, size.Width * 0.4f);
            float trunkX = Math.Clamp(cursorX + halfW, 26f, Math.Max(26f, size.Width - 26f));

            bool isCurrent = w == frame.ActiveWordIndex;
            float rawProgress = !isCurrent
                ? 1f
                : Math.Clamp(Math.Max(0f, scratch.SmoothWord - w) * 1.45f + 0.14f, 0f, 1f);
            float grow = FisheyeRenderer.EaseOutCubic(rawProgress);

            // Structured alternating up/down branches with calm two-tier heights (stationary coordinates)
            int dir = (w & 1) == 0 ? -1 : 1;
            float tier = (w % 4 < 2) ? 0.64f : 1.0f;
            float reach = maxReach * tier;
            float slant = Math.Min(10f, spaceW * 1.25f);
            float minTipX = 24f + halfW;
            float branchTipX = Math.Clamp(trunkX + slant, minTipX, Math.Max(minTipX, size.Width - minTipX));
            float branchTipY = trunkY + dir * reach;

            // Exact De Casteljau subdivision for partial cubic Bezier [0..grow]
            var p0 = new SKPoint(trunkX, trunkY);
            var c1 = new SKPoint(trunkX, trunkY + dir * reach * 0.48f);
            var c2 = new SKPoint(branchTipX - slant * 0.45f, branchTipY - dir * 8f);
            var p3 = new SKPoint(branchTipX, branchTipY);
            var a = LerpPoint(p0, c1, grow);
            var b = LerpPoint(c1, c2, grow);
            var c = LerpPoint(c2, p3, grow);
            var d = LerpPoint(a, b, grow);
            var e = LerpPoint(b, c, grow);
            var tip = LerpPoint(d, e, grow);

            float alpha = lineFade * (0.20f + 0.80f * grow);
            scratch.Path.Reset();
            scratch.Path.MoveTo(p0);
            scratch.Path.CubicTo(a, d, tip);

            scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, (isCurrent ? 0.95f : 0.48f) * alpha);
            scratch.StrokePaint.StrokeWidth = isCurrent ? 1.9f : 1.15f;
            canvas.DrawPath(scratch.Path, scratch.StrokePaint);

            // Trunk junction dot
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, (isCurrent ? 1f : 0.65f) * alpha);
            canvas.DrawCircle(trunkX, trunkY, isCurrent ? 3.4f * (0.7f + 0.3f * grow) : 2.3f, scratch.FillPaint);

            // Word scales gently in-place at branch tip synchronously as branch arrives
            float wordScale = isCurrent ? (0.88f + 0.12f * grow) : 1.0f;
            scratch.DisplayFont.Size = baseSize * wordScale;
            float labelY = dir < 0 ? branchTipY - 7f : branchTipY + baseSize * wordScale * 0.88f;
            labelY = Math.Clamp(labelY, 24f, size.Height - 14f);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : primary, alpha);
            scratch.DrawTextWithFallback(canvas, word.Text, branchTipX, labelY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);

            cursorX += wordW + (word.TrailingSpace ? spaceW : 0f);
        }
        canvas.Restore();
    }

    private static SKPoint LerpPoint(SKPoint p0, SKPoint p1, float t) =>
        new(p0.X + (p1.X - p0.X) * t, p0.Y + (p1.Y - p0.Y) * t);
}
