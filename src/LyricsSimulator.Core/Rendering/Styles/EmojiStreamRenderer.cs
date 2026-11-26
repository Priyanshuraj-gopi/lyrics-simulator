using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class EmojiStreamRenderer : ILyricRenderer
{
    private static readonly string[] AmbientEmojis = ["🎵", "✨", "🎶", "💫", "🌙", "🎧", "⚡", "🌊"];

    public string Id => "emojistream";
    public string DisplayName => "Emoji Pulse";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity, 16f, scratch);

        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        var cardClip = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        canvas.Save();
        canvas.ClipRect(cardClip);

        // Flowing translucent emoji stream across background layer synced monotonically to playback clock
        double t = frame.PositionMs * 0.001;
        float spanW = Math.Max(120f, size.Width - 36f);
        float spanH = Math.Max(60f, size.Height - 40f);
        for (int e = 0; e < 7; e++)
        {
            float cycle = (float)((t * (0.14 + (e % 3) * 0.05) + e * 0.17) % 1.0);
            float ex = 18f + ((e * 137 + frame.ActiveLineIndex * 53) % (int)spanW);
            float driftX = MathF.Sin((float)t * 1.6f + e * 1.9f) * 14f;
            float ey = 22f + (1f - cycle) * spanH;
            float alpha = MathF.Sin(cycle * MathF.PI) * 0.62f;
            if (alpha < 0.05f) continue;

            scratch.DisplayFont.Size = (15f + (e % 3) * 4f) * theme.FontScale;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(SKColors.White, alpha);
            string glyph = AmbientEmojis[(e + Math.Max(0, frame.ActiveLineIndex)) % AmbientEmojis.Length];
            scratch.DrawTextWithFallback(canvas, glyph, Math.Clamp(ex + driftX, 18f, size.Width - 26f), ey, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
        }

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        var line = frame.Lines[active];
        float maxW = Math.Max(80f, size.Width - 56f);
        float baseSize = 24f * theme.FontScale;
        bool outline = theme.BackdropOpacity < 0.55f;

        if (active - 1 >= 0)
        {
            var prev = frame.Lines[active - 1];
            scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(prev.Text, baseSize * 0.72f, maxW, scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.TextMutedArgb), 0.42f);
            scratch.DrawTextWithFallback(canvas, prev.Text, size.Width * 0.5f, size.Height * 0.28f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        }

        // Main active lyric line + reactive contextual emoji pulsing beside the active word
        scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(line.Text, baseSize * 1.12f, maxW, scratch.DisplayFont, scratch);
        if (line.Words.Count > 0)
        {
            float activeY = size.Height * 0.56f;
            FisheyeRenderer.DrawWordSweepLine(canvas, size.Width * 0.5f, activeY, maxW, line, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);

            int wIdx = Math.Clamp(frame.ActiveWordIndex, 0, line.Words.Count - 1);
            string moodEmoji = PickMoodEmoji(line.Words[wIdx].Text, active + wIdx);
            float pulse = FisheyeRenderer.EaseOutCubic(frame.ActiveWordProgress);
            float emojiSize = (18f + 5f * MathF.Sin(pulse * MathF.PI)) * theme.FontScale;
            float liftY = activeY - baseSize * 1.1f - pulse * 10f;
            float anchorX = Math.Clamp(size.Width * 0.5f + MathF.Sin(wIdx * 1.7f + active) * (maxW * 0.28f), 28f, size.Width - 28f);

            scratch.DisplayFont.Size = emojiSize;
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(SKColors.White, 0.92f - pulse * 0.25f);
            scratch.DrawTextWithFallback(canvas, moodEmoji, anchorX, liftY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint);
        }
        else
        {
            scratch.FillPaint.Color = new SKColor(theme.TextPrimaryArgb);
            scratch.DrawTextWithFallback(canvas, line.Text, size.Width * 0.5f, size.Height * 0.56f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        }

        if (active + 1 < frame.Lines.Count)
        {
            var next = frame.Lines[active + 1];
            scratch.DisplayFont.Size = FisheyeRenderer.FitFontSize(next.Text, baseSize * 0.72f, maxW, scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(new SKColor(theme.TextMutedArgb), 0.42f);
            scratch.DrawTextWithFallback(canvas, next.Text, size.Width * 0.5f, size.Height * 0.84f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        }

        canvas.Restore();
    }

    public static string PickMoodEmoji(string? word, int seed)
    {
        if (!string.IsNullOrEmpty(word))
        {
            string lower = word.ToLowerInvariant();
            if (lower.Contains("night") || lower.Contains("moon") || lower.Contains("dark")) return "🌙";
            if (lower.Contains("star") || lower.Contains("sky") || lower.Contains("shine")) return "✨";
            if (lower.Contains("fire") || lower.Contains("burn") || lower.Contains("hot")) return "🔥";
            if (lower.Contains("love") || lower.Contains("heart") || lower.Contains("kiss")) return "❤️";
            if (lower.Contains("rain") || lower.Contains("ocean") || lower.Contains("sea") || lower.Contains("tear")) return "🌊";
            if (lower.Contains("light") || lower.Contains("sun") || lower.Contains("gold")) return "💫";
            if (lower.Contains("sing") || lower.Contains("song") || lower.Contains("music")) return "🎶";
        }
        return AmbientEmojis[Math.Abs(seed) % AmbientEmojis.Length];
    }
}
