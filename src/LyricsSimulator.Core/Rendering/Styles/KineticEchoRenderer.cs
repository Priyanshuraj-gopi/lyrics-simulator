using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

/// <summary>
/// Energetic 3-row Kinetic Echo / Sticker renderer:
/// 1) Top phrase + inline vector emblem, 2) Oversized hero word with cascading vertical echo trail,
/// 3) Bottom word inside a slightly tilted warm-white cutout pill badge.
/// </summary>
public sealed class KineticEchoRenderer : ILyricRenderer
{
    public string Id => "kinetic-echo";
    public string DisplayName => "Kinetic Echo";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        FisheyeRenderer.DrawCardSurface(canvas, size, theme.BackdropOpacity, 14f, scratch);
        if (FisheyeRenderer.ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        var clipRect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        canvas.Save();
        canvas.ClipRect(clipRect);

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        var line = frame.Lines[active];

        // Extract top phrase, hero word, and bottom badge word (supports both eLRC/YRC words and plain LRC fallback)
        string topPhrase;
        string heroWord;
        string badgeWord;

        if (line.Words.Count >= 3)
        {
            int wIdx = Math.Clamp(frame.ActiveWordIndex, 0, line.Words.Count - 1);
            heroWord = line.Words[wIdx].Text;
            topPhrase = wIdx > 0
                ? string.Join(" ", line.Words.Take(wIdx).Select(w => w.Text))
                : (active > 0 ? frame.Lines[active - 1].Text : frame.TrackTitle);
            badgeWord = wIdx + 1 < line.Words.Count
                ? line.Words[wIdx + 1].Text
                : (active + 1 < frame.Lines.Count ? FirstWord(frame.Lines[active + 1].Text) : "♪");
        }
        else
        {
            string[] tokens = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 3)
            {
                int mid = tokens.Length / 2;
                topPhrase = string.Join(" ", tokens.Take(mid));
                heroWord = tokens[mid];
                badgeWord = tokens[^1];
            }
            else
            {
                topPhrase = active > 0 ? frame.Lines[active - 1].Text : string.Empty;
                heroWord = line.Text;
                badgeWord = active + 1 < frame.Lines.Count ? FirstWord(frame.Lines[active + 1].Text) : "♪";
            }
        }

        float cx = size.Width * 0.5f;
        float cy = size.Height * 0.52f;
        float maxW = Math.Max(90f, size.Width - 52f);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var accent = new SKColor(scratch.SmoothAccentArgb);
        var muted = new SKColor(theme.TextMutedArgb);
        bool outline = theme.BackdropOpacity < 0.55f && !theme.IsLightBackdrop;

        // 1) Top phrase + minimal inline 4-point vector icon
        if (!string.IsNullOrWhiteSpace(topPhrase))
        {
            float topSize = FisheyeRenderer.FitFontSize(topPhrase, 15.5f * theme.FontScale, maxW - 28f, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = topSize;
            float topW = scratch.MeasureTextWithFallback(topPhrase, scratch.DisplayFont);
            float topY = Math.Max(26f, cy - 38f * theme.FontScale);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(muted, 0.90f);
            scratch.DrawTextWithFallback(canvas, topPhrase, cx - 8f, topY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);

            // Inline geometric star icon
            float iconX = Math.Min(size.Width - 22f, cx + topW * 0.5f + 4f);
            DrawMiniDiamond(canvas, iconX, topY - topSize * 0.32f, 5.2f, scratch.Path);
            scratch.FillPaint.Color = accent;
            canvas.DrawPath(scratch.Path, scratch.FillPaint);
        }

        // 2) Oversized middle hero word with vertical cascading echo/ghost trail
        float heroSize = FisheyeRenderer.FitFontSize(heroWord, 36f * theme.FontScale, maxW, scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = heroSize;
        float heroY = cy + heroSize * 0.28f;
        float pulseScale = 1f + 0.08f * MathF.Sin(Math.Clamp(frame.ActiveWordProgress, 0f, 1f) * MathF.PI);

        for (int echo = 2; echo >= 1; echo--)
        {
            float echoAlpha = echo == 2 ? 0.16f : 0.34f;
            float echoOffset = echo * (heroSize * 0.24f);
            scratch.FillPaint.Color = FisheyeRenderer.WithAlpha(accent, echoAlpha);
            scratch.DrawTextWithFallback(canvas, heroWord, cx, heroY + echoOffset, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, false);
        }

        canvas.Save();
        canvas.Scale(pulseScale, pulseScale, cx, heroY - heroSize * 0.3f);
        scratch.FillPaint.Color = primary;
        scratch.DrawTextWithFallback(canvas, heroWord, cx, heroY, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
        canvas.Restore();

        // 3) Bottom word inside a slightly tilted warm-white cutout pill badge with dark text
        if (!string.IsNullOrWhiteSpace(badgeWord))
        {
            float badgeFontSize = FisheyeRenderer.FitFontSize(badgeWord, 14.5f * theme.FontScale, maxW * 0.7f, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = badgeFontSize;
            float bw = scratch.MeasureTextWithFallback(badgeWord, scratch.DisplayFont) + 24f;
            float bh = badgeFontSize + 10f;
            float by = Math.Min(size.Height - bh * 0.5f - 14f, cy + 44f * theme.FontScale);

            canvas.Save();
            canvas.Translate(cx, by);
            canvas.RotateDegrees(-3.2f);
            var pill = new SKRect(-bw * 0.5f, -bh * 0.5f, bw * 0.5f, bh * 0.5f);
            scratch.FillPaint.Color = new SKColor(246, 241, 230, 245);
            canvas.DrawRoundRect(pill, bh * 0.45f, bh * 0.45f, scratch.FillPaint);
            scratch.FillPaint.Color = new SKColor(20, 22, 28, 255);
            scratch.DrawTextWithFallback(canvas, badgeWord, 0f, badgeFontSize * 0.34f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, false);
            canvas.Restore();
        }

        canvas.Restore();
    }

    private static string FirstWord(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        int sp = text.IndexOf(' ');
        return sp > 0 ? text[..sp] : text;
    }

    private static void DrawMiniDiamond(SKCanvas canvas, float cx, float cy, float r, SKPath path)
    {
        path.Reset();
        path.MoveTo(cx, cy - r);
        path.LineTo(cx + r * 0.8f, cy);
        path.LineTo(cx, cy + r);
        path.LineTo(cx - r * 0.8f, cy);
        path.Close();
    }
}
