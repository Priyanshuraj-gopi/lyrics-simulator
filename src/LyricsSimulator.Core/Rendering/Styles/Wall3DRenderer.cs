using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class Wall3DRenderer : ILyricRenderer
{
    public string Id => "wall3d";
    public string DisplayName => "Wall 3D";

    public static SKMatrix BuildPerspectiveMatrix(float tiltDegrees, float perspectiveDepth = 700f)
    {
        var rot = SKMatrix44.CreateRotationDegrees(1f, 0f, 0f, tiltDegrees);
        var persp = SKMatrix44.CreateIdentity();
        // SkiaSharp SKMatrix44 uses [2, 3] for z->w perspective division in 2D SKMatrix projection
        persp[2, 3] = -1f / perspectiveDepth;
        return persp.PostConcat(rot).Matrix;
    }

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity, 14f, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float smoothLine = scratch.SmoothLine;
        float baseSize = 25f * theme.FontScale;
        float drift = MathF.Sin(scratch.SmoothTimeSec * 1.2f) * 3.6f;
        float maxW = Math.Max(80f, size.Width - 64f);
        bool outline = theme.BackdropOpacity < 0.50f;

        canvas.Save();
        canvas.ClipRect(new SKRect(8, 8, size.Width - 8, size.Height - 8));
        var m = BuildPerspectiveMatrix(22f + drift);
        canvas.Translate(size.Width * 0.5f, size.Height * 0.52f);
        canvas.Concat(in m);
        canvas.Translate(-size.Width * 0.5f, -size.Height * 0.52f);

        for (int offset = -2; offset <= 2; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float rel = idx - smoothLine;
            if (Math.Abs(rel) > 1.75f) continue;

            float focus = Math.Clamp(1f - Math.Abs(rel), 0f, 1f);
            float y = size.Height * 0.52f + rel * (baseSize * 1.75f);
            float alpha = rel < 0 ? (0.32f + 0.68f * focus) : (0.48f + 0.52f * focus);
            var line = frame.Lines[idx];
            float desired = baseSize * (0.86f + 0.28f * focus);
            scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(line.Text, desired, maxW, scratch.DisplayFont, scratch);

            if (offset == 0 && line.Words.Count > 0 && Math.Abs(rel) < 0.55f)
            {
                FisheyeRenderer.DrawWordSweepLine(canvas, size.Width * 0.5f, y, maxW, line, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
            }
            else
            {
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.TextMutedArgb), alpha);
                scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, y, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
            }
        }

        canvas.Restore();
    }
}
