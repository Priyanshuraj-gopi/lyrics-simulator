using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class Wall3DRenderer : ILyricRenderer
{
    public string Id => "wall3d";
    public string DisplayName => "Wall 3D";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        if (theme.BackdropOpacity > 0.01f)
        {
            scratch.FillPaint.Color = new SKColor(16, 17, 20, (byte)(theme.BackdropOpacity * 200));
            canvas.DrawRoundRect(new SKRect(8, 8, size.Width - 8, size.Height - 8), 12, 12, scratch.FillPaint);
        }

        if (frame.Lines.Count == 0)
        {
            FisheyeRenderer.DrawCenteredMessage(canvas, size, "Waiting for playback", theme, scratch);
            return;
        }

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float baseSize = 25f * theme.FontScale;
        float drift = (float)Math.Sin(frame.PositionMs * 0.0012) * 3.5f;

        canvas.Save();
        // Perspective tilt around the center plane
        var rot = SKMatrix44.CreateRotationDegrees(1f, 0f, 0f, 14f + drift * 0.4f);
        var persp = SKMatrix44.CreateIdentity();
        persp[3, 2] = -1f / 900f;
        var combined = persp.PostConcat(rot);

        canvas.Translate(size.Width * 0.5f, size.Height * 0.52f);
        var m = combined.Matrix;
        canvas.Concat(in m);
        canvas.Translate(-size.Width * 0.5f, -size.Height * 0.52f);

        for (int offset = -1; offset <= 1; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float y = size.Height * 0.52f + offset * (baseSize * 1.75f);
            float alpha = offset == 0 ? 1.0f : 0.35f;
            scratch.DisplayFont.Size = offset == 0 ? baseSize * 1.12f : baseSize * 0.88f;

            var line = frame.Lines[idx];
            if (offset == 0 && line.Words.Count > 0)
            {
                FisheyeRenderer.DrawWordSweepLine(canvas, size.Width * 0.5f, y, line, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
            }
            else
            {
                scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.TextMutedArgb), alpha);
                canvas.DrawText(line.Text, size.Width * 0.5f, y, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
            }
        }

        canvas.Restore();
    }
}
