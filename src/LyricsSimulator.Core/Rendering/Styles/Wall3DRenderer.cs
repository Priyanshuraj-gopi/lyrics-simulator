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
        if (theme.BackdropOpacity > 0.01f)
        {
            scratch.FillPaint.Color = new SKColor(16, 17, 20, (byte)(theme.BackdropOpacity * 200));
            canvas.DrawRoundRect(new SKRect(8, 8, size.Width - 8, size.Height - 8), 12, 12, scratch.FillPaint);
        }

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float baseSize = 25f * theme.FontScale;
        float drift = (float)Math.Sin(frame.PositionMs * 0.0012) * 4.0f;
        float maxW = Math.Max(80f, size.Width - 64f);
        bool outline = theme.BackdropOpacity < 0.50f;

        canvas.Save();
        var m = BuildPerspectiveMatrix(22f + drift);
        canvas.Translate(size.Width * 0.5f, size.Height * 0.52f);
        canvas.Concat(in m);
        canvas.Translate(-size.Width * 0.5f, -size.Height * 0.52f);

        for (int offset = -1; offset <= 1; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float y = size.Height * 0.52f + offset * (baseSize * 1.75f);
            float alpha = offset == 0 ? 1.0f : 0.38f;
            var line = frame.Lines[idx];
            float desired = offset == 0 ? baseSize * 1.12f : baseSize * 0.88f;
            scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(line.Text, desired, maxW, scratch.DisplayFont, scratch);

            if (offset == 0 && line.Words.Count > 0)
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
