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
        float ease = FisheyeRenderer.EaseOutCubic(settle);
        float fade = 0.25f + 0.75f * ease;

        var line = frame.Lines[active];
        float trunkY = size.Height * 0.5f;
        float maxW = Math.Max(100f, size.Width - 56f);
        bool outline = theme.BackdropOpacity < 0.55f;

        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = new SKColor(theme.TextMutedArgb);

        canvas.Save();
        canvas.ClipRect(rect);

        // Central horizontal trunk across the screen
        scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(muted, 0.42f);
        scratch.StrokePaint.StrokeWidth = 1.6f;
        canvas.DrawLine(20f, trunkY, size.Width - 20f, trunkY, scratch.StrokePaint);

        if (line.Words.Count == 0)
        {
            scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(line.Text, 22f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = primary;
            scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, trunkY - 14f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
            canvas.Restore();
            return;
        }

        // Words flow horizontally left-to-right anchored on the center trunk, branching haphazardly up/down
        float fontSize = FisheyeRenderer.FitFontSize(line.Text, 20f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = fontSize;
        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);

        float totalW = 0f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            totalW += scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            if (line.Words[i].TrailingSpace && i < line.Words.Count - 1) totalW += spaceW;
        }

        float startX = Math.Max(26f, (size.Width - totalW) * 0.5f);
        float maxReach = Math.Max(22f, size.Height * 0.34f);
        float cursorX = startX;

        for (int w = 0; w < line.Words.Count; w++)
        {
            var word = line.Words[w];
            float wordW = scratch.MeasureTextWithFallback(word.Text, scratch.DisplayFont);
            float halfW = Math.Min(wordW * 0.5f, size.Width * 0.4f);
            float trunkX = Math.Clamp(cursorX + halfW, 24f, Math.Max(24f, size.Width - 24f));

            uint h = (uint)(active * 73856093 ^ w * 19349663);
            int dir = (h & 1) == 0 ? -1 : 1;
            float baseReach = 20f + ((h >> 3) % (uint)Math.Max(14, (int)maxReach - 18));
            float reach = baseReach * (0.45f + 0.55f * ease);
            float breeze = MathF.Sin(scratch.SmoothTimeSec * 1.5f + w * 0.85f) * 3.5f;
            float sway = ((int)((h >> 9) % 41u) - 20) + breeze;
            float minTipX = 24f + halfW;
            float branchTipX = Math.Clamp(trunkX + sway, minTipX, Math.Max(minTipX, size.Width - minTipX));
            float branchTipY = trunkY + dir * reach;

            bool lit = w <= frame.ActiveWordIndex;
            bool isCurrent = w == frame.ActiveWordIndex;

            scratch.Path.Reset();
            scratch.Path.MoveTo(trunkX, trunkY);
            scratch.Path.CubicTo(trunkX, trunkY + dir * reach * 0.45f, branchTipX - sway * 0.3f, branchTipY - dir * 8f, branchTipX, branchTipY);

            scratch.StrokePaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : (lit ? primary : muted), (isCurrent ? 1f : (lit ? 0.65f : 0.32f)) * fade);
            scratch.StrokePaint.StrokeWidth = isCurrent ? 2.1f : 1.1f;
            canvas.DrawPath(scratch.Path, scratch.StrokePaint);

            // Root node on horizontal centerline trunk
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : muted, (isCurrent ? 1f : (lit ? 0.75f : 0.35f)) * fade);
            canvas.DrawCircle(trunkX, trunkY, isCurrent ? 4.2f : 2.4f, scratch.FillPaint);

            float labelY = dir < 0 ? branchTipY - 6f : branchTipY + fontSize * 0.85f;
            labelY = Math.Clamp(labelY, 22f, size.Height - 14f);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(isCurrent ? accent : (lit ? primary : muted), (isCurrent ? 1f : (lit ? 1f : 0.52f)) * fade);
            scratch.DrawTextWithFallback(canvas, word.Text, branchTipX, labelY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);

            cursorX += wordW + (word.TrailingSpace ? spaceW : 0f);
        }
        canvas.Restore();
    }
}
