using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering.Styles;

public sealed class FisheyeRenderer : ILyricRenderer
{
    public string Id => "fisheye";
    public string DisplayName => "Fisheye";

    public void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        scratch.BeginFrame(in frame, in theme);
        DrawCardSurface(canvas, size, theme.BackdropOpacity, 16f, scratch);

        if (ShouldDrawIntroOrEmpty(in frame, canvas, size, in theme, scratch))
            return;

        var clipRect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
        canvas.Save();
        canvas.ClipRect(clipRect);

        var activeAccent = new SKColor(scratch.SmoothAccentArgb);
        if (size.Height >= 185f && !string.IsNullOrWhiteSpace(frame.TrackTitle))
        {
            string meta = string.IsNullOrWhiteSpace(frame.Artist) ? frame.TrackTitle : $"{frame.Artist} — {frame.TrackTitle}";
            scratch.DisplayFont.Size = FitFontSize(meta, 11f * theme.FontScale, Math.Max(80f, size.Width - 64f), scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), 0.65f);
            scratch.DrawTextWithFallback(canvas, meta, size.Width * 0.5f, 22f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, theme.BackdropOpacity < 0.35f);
        }

        int active = Math.Clamp(frame.ActiveLineIndex, 0, frame.Lines.Count - 1);
        float smoothLine = scratch.SmoothLine;
        float centerX = size.Width * 0.5f;
        float centerY = size.Height * 0.52f;
        float baseSize = 25f * theme.FontScale;
        float maxW = Math.Max(80f, size.Width - 48f);
        bool outline = theme.BackdropOpacity < 0.55f;

        // Subtle convex lens halo centered behind focal point
        if (theme.BackdropOpacity > 0.05f)
        {
            scratch.StrokePaint.Color = WithAlpha(activeAccent, 0.16f);
            scratch.StrokePaint.StrokeWidth = 1f;
            float lensRx = Math.Min(size.Width * 0.42f, 260f);
            float lensRy = Math.Min(size.Height * 0.36f, 68f);
            canvas.DrawOval(centerX, centerY, lensRx, lensRy, scratch.StrokePaint);
        }

        // Smooth continuous barrel / radial fisheye projection gliding across lines
        for (int offset = -3; offset <= 3; offset++)
        {
            int idx = active + offset;
            if (idx < 0 || idx >= frame.Lines.Count) continue;

            float rel = idx - smoothLine;
            float absRel = Math.Abs(rel);
            if (absRel > 2.45f) continue;

            float barrel = 1f / (1f + 0.36f * absRel * absRel);
            float focusMix = Math.Clamp(1f - absRel, 0f, 1f);
            float scale = (0.92f + 0.32f * focusMix) * barrel;
            float alpha = (0.58f + 0.42f * focusMix) * barrel;
            float radialY = rel * (baseSize * 1.48f) * MathF.Pow(barrel, 0.45f);
            float y = centerY + radialY;

            var line = frame.Lines[idx];
            float targetSize = FitFontSize(line.Text, baseSize * scale, maxW, scratch.DisplayFont, scratch);
            scratch.DisplayFont.Size = targetSize;

            if (offset != 0 || line.Words.Count == 0 || absRel > 0.55f)
            {
                scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), alpha);
                scratch.DrawTextWithFallback(canvas, line.Text, centerX, y + targetSize * 0.34f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, outline);
                continue;
            }

            DrawFisheyeFocalLine(canvas, centerX, y + targetSize * 0.34f, maxW, line, frame.ActiveWordIndex, frame.ActiveWordProgress, theme, scratch);
        }
        canvas.Restore();
    }

    internal static void DrawCardSurface(SKCanvas canvas, SKSize size, float backdropOpacity, float radius, RenderScratch scratch)
    {
        if (backdropOpacity > 0.01f)
        {
            var rect = new SKRect(8, 8, size.Width - 8, size.Height - 8);
            var bg = new SKColor(scratch.SmoothBackdropArgb);
            var accent = new SKColor(scratch.SmoothAccentArgb);

            // Optional Visual Backdrop: blurred full-bleed album-art canvas + temporal crossfade + contrast scrim
            if (scratch.UseVisualBackdrop)
            {
                var blurred = scratch.GetOrCreateBlurredBackdrop(scratch.CurrentTrackKey, scratch.CurrentThumbnailBytes);
                if (blurred != null)
                {
                    canvas.Save();
                    scratch.Path.Reset();
                    scratch.Path.AddRoundRect(rect, radius, radius);
                    canvas.ClipPath(scratch.Path, antialias: true);
                    float maxAlpha = Math.Clamp(backdropOpacity * 240f, 90f, 235f);
                    float fade = scratch.BlurredBackdropFade;
                    if (fade < 0.99f && scratch.PreviousBlurredBackdrop is { } prevBlur)
                        DrawAspectFillImage(canvas, prevBlur, rect, (byte)(maxAlpha * (1f - fade)), scratch);
                    DrawAspectFillImage(canvas, blurred, rect, (byte)(maxAlpha * fade), scratch);
                    byte scrimAlpha = (byte)(scratch.IsLightBackdrop ? 85 : 110);
                    scratch.FillPaint.Color = scratch.IsLightBackdrop
                        ? new SKColor(bg.Red, bg.Green, bg.Blue, scrimAlpha)
                        : new SKColor(10, 12, 16, scrimAlpha);
                    canvas.DrawRect(rect, scratch.FillPaint);
                    canvas.Restore();
                }
            }

            // Apple optical glass wash over native frosted blur: clear album-tinted gradient + luminous top specular edge
            byte topAlpha = (byte)Math.Clamp(backdropOpacity * (scratch.IsLightBackdrop ? 165f : 72f), 8, 175);
            byte botAlpha = (byte)Math.Clamp(backdropOpacity * (scratch.IsLightBackdrop ? 190f : 102f), 12, 200);
            var topTint = new SKColor(
                (byte)Math.Min(255, bg.Red + 12),
                (byte)Math.Min(255, bg.Green + 12),
                (byte)Math.Min(255, bg.Blue + 14),
                topAlpha);
            var botTint = new SKColor(bg.Red, bg.Green, bg.Blue, botAlpha);

            using (var bodyGrad = SKShader.CreateLinearGradient(
                new SKPoint(rect.Left, rect.Top),
                new SKPoint(rect.Left, rect.Bottom),
                [topTint, botTint],
                SKShaderTileMode.Clamp))
            {
                scratch.FillPaint.Shader = bodyGrad;
                canvas.DrawRoundRect(rect, radius, radius, scratch.FillPaint);
                scratch.FillPaint.Shader = null;
            }

            // Power-curve multi-stop ambient aura + subtle debanding dither (eliminates 8-bit gradient banding)
            canvas.Save();
            scratch.Path.Reset();
            scratch.Path.AddRoundRect(rect, radius, radius);
            canvas.ClipPath(scratch.Path, antialias: true);
            byte auraPeak = (byte)Math.Clamp(backdropOpacity * 76f, 10, 72);
            using (var auraShader = SKShader.CreateRadialGradient(
                new SKPoint(rect.Left + rect.Width * 0.35f, rect.Top + rect.Height * 0.22f),
                Math.Max(rect.Width * 0.72f, 170f),
                [
                    new SKColor(accent.Red, accent.Green, accent.Blue, auraPeak),
                    new SKColor(accent.Red, accent.Green, accent.Blue, (byte)(auraPeak * 0.56f)),
                    new SKColor(accent.Red, accent.Green, accent.Blue, (byte)(auraPeak * 0.22f)),
                    new SKColor(accent.Red, accent.Green, accent.Blue, (byte)(auraPeak * 0.05f)),
                    SKColors.Transparent
                ],
                [0.0f, 0.28f, 0.56f, 0.80f, 1.0f],
                SKShaderTileMode.Clamp))
            {
                scratch.FillPaint.Shader = auraShader;
                canvas.DrawRect(rect, scratch.FillPaint);
                scratch.FillPaint.Shader = null;
            }
            canvas.DrawRect(rect, scratch.DitherPaint);
            canvas.Restore();

            // Crisp 1px optical specular rim (top bright highlight fading into album-tinted edge)
            byte rimTop = (byte)Math.Clamp(backdropOpacity * 130f, 24, 96);
            byte rimBot = (byte)Math.Clamp(backdropOpacity * 60f, 10, 44);
            using (var borderGrad = SKShader.CreateLinearGradient(
                new SKPoint(rect.Left, rect.Top),
                new SKPoint(rect.Left, rect.Bottom),
                [new SKColor(255, 255, 255, rimTop), new SKColor(accent.Red, accent.Green, accent.Blue, rimBot)],
                SKShaderTileMode.Clamp))
            {
                scratch.StrokePaint.Shader = borderGrad;
                scratch.StrokePaint.StrokeWidth = 1f;
                canvas.DrawRoundRect(rect, radius, radius, scratch.StrokePaint);
                scratch.StrokePaint.Shader = null;
            }
        }

        if (scratch.IsFullScreen)
            DrawFullscreenBorderGlow(canvas, size, scratch);
    }

    internal static void DrawAspectFillImage(SKCanvas canvas, SKImage image, SKRect dest, byte alpha = 255, RenderScratch? scratch = null)
    {
        if (image.Width <= 0 || image.Height <= 0 || dest.Width <= 0 || dest.Height <= 0)
            return;
        float scale = Math.Max(dest.Width / image.Width, dest.Height / image.Height);
        float drawW = image.Width * scale;
        float drawH = image.Height * scale;
        float left = dest.Left + (dest.Width - drawW) * 0.5f;
        float top = dest.Top + (dest.Height - drawH) * 0.5f;
        var drawRect = new SKRect(left, top, left + drawW, top + drawH);
        if (alpha >= 254)
        {
            canvas.DrawImage(image, drawRect);
        }
        else if (scratch != null)
        {
            var prev = scratch.FillPaint.Color;
            scratch.FillPaint.Color = new SKColor(255, 255, 255, alpha);
            canvas.DrawImage(image, drawRect, scratch.FillPaint);
            scratch.FillPaint.Color = prev;
        }
        else
        {
            using var p = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, alpha) };
            canvas.DrawImage(image, drawRect, p);
        }
    }

    internal static void DrawFullscreenBorderGlow(SKCanvas canvas, SKSize size, RenderScratch scratch)
    {
        var borderRect = new SKRect(9f, 9f, size.Width - 9f, size.Height - 9f);
        var accent = new SKColor(scratch.SmoothAccentArgb);
        accent.ToHsl(out float h, out float s, out float l);
        var warmShift = SKColor.FromHsl((h + 52f) % 360f, Math.Max(s, 72f), Math.Clamp(l, 58f, 76f));
        var coolShift = SKColor.FromHsl((h + 300f) % 360f, Math.Max(s, 70f), Math.Clamp(l, 56f, 74f));

        float pulse = 0.85f + 0.15f * MathF.Sin(scratch.SmoothTimeSec * 2.8f + scratch.SmoothWord * 1.4f);
        float angle = (scratch.SmoothTimeSec * 38f) % 360f;
        var rot = SKMatrix.CreateRotationDegrees(angle, size.Width * 0.5f, size.Height * 0.5f);

        using var sweep = SKShader.CreateSweepGradient(
            new SKPoint(size.Width * 0.5f, size.Height * 0.5f),
            [
                WithAlpha(accent, 0.88f * pulse),
                WithAlpha(warmShift, 0.85f * pulse),
                WithAlpha(coolShift, 0.82f * pulse),
                WithAlpha(accent, 0.88f * pulse)
            ],
            null,
            SKShaderTileMode.Clamp,
            0f,
            360f,
            rot);

        canvas.Save();
        canvas.ClipRect(new SKRect(8, 8, size.Width - 8, size.Height - 8));

        scratch.FullscreenGlowPaint.Shader = sweep;
        scratch.FullscreenGlowPaint.StrokeWidth = 14f + 4f * pulse;
        canvas.DrawRect(borderRect, scratch.FullscreenGlowPaint);
        scratch.FullscreenGlowPaint.Shader = null;

        scratch.StrokePaint.Shader = sweep;
        scratch.StrokePaint.StrokeWidth = 2.6f;
        canvas.DrawRect(borderRect, scratch.StrokePaint);
        scratch.StrokePaint.Shader = null;

        canvas.Restore();
    }

    private static void DrawFisheyeFocalLine(
        SKCanvas canvas,
        float centerX,
        float baselineY,
        float maxWidth,
        LyricLine line,
        int activeWordIdx,
        float activeProgress,
        in StyleTheme theme,
        RenderScratch scratch)
    {
        float baseSize = scratch.DisplayFont.Size;
        float lensCenterIdx = Math.Clamp(activeWordIdx + activeProgress, 0, Math.Max(0, line.Words.Count - 1));

        // First measure scaled widths with optical magnification centered on the active sung word
        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);
        Span<float> scales = line.Words.Count <= 64 ? stackalloc float[line.Words.Count] : new float[line.Words.Count];
        Span<float> widths = line.Words.Count <= 64 ? stackalloc float[line.Words.Count] : new float[line.Words.Count];
        float rawTotal = 0f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            float dist = Math.Abs(i - lensCenterIdx);
            float wordScale = 0.80f + 0.36f * MathF.Exp(-0.35f * dist * dist);
            scales[i] = wordScale;
            scratch.DisplayFont.Size = baseSize * wordScale;
            widths[i] = scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            rawTotal += widths[i];
            if (line.Words[i].TrailingSpace && i < line.Words.Count - 1) rawTotal += spaceW * wordScale;
        }

        float fitFactor = rawTotal > maxWidth && rawTotal > 1f ? Math.Clamp(maxWidth / rawTotal, 0.55f, 1.0f) : 1.0f;
        float x = centerX - (rawTotal * fitFactor) * 0.5f;
        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = WithAlpha(new SKColor(theme.TextMutedArgb), 0.55f);
        bool outline = theme.BackdropOpacity < 0.55f;

        for (int i = 0; i < line.Words.Count; i++)
        {
            float ws = scales[i] * fitFactor;
            scratch.DisplayFont.Size = baseSize * ws;
            float w = widths[i] * fitFactor;
            float dist = Math.Abs(i - lensCenterIdx);
            float bulgeY = baselineY - 2.5f * MathF.Exp(-0.45f * dist * dist);

            if (i < activeWordIdx)
            {
                scratch.FillPaint.Color = primary;
                scratch.DrawTextWithFallback(canvas, line.Words[i].Text, x, bulgeY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
            }
            else if (i == activeWordIdx)
            {
                float eased = EaseOutCubic(activeProgress);
                scratch.FillPaint.Color = muted;
                scratch.DrawTextWithFallback(canvas, line.Words[i].Text, x, bulgeY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);

                canvas.Save();
                canvas.ClipRect(new SKRect(x, bulgeY - scratch.DisplayFont.Size * 1.25f, x + w * eased, bulgeY + scratch.DisplayFont.Size * 0.45f));
                scratch.GlowPaint.Color = WithAlpha(accent, 0.55f);
                scratch.DrawTextWithFallback(canvas, line.Words[i].Text, x, bulgeY, SKTextAlign.Left, scratch.DisplayFont, scratch.GlowPaint);
                scratch.FillPaint.Color = accent;
                scratch.DrawTextWithFallback(canvas, line.Words[i].Text, x, bulgeY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, drawContrastOutline: false);
                canvas.Restore();
            }
            else
            {
                scratch.FillPaint.Color = muted;
                scratch.DrawTextWithFallback(canvas, line.Words[i].Text, x, bulgeY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
            }

            x += w + (line.Words[i].TrailingSpace ? spaceW * ws : 0f);
        }
        scratch.DisplayFont.Size = baseSize;
    }

    public static float EaseOutCubic(float t)
    {
        float inv = 1f - Math.Clamp(t, 0f, 1f);
        return 1f - inv * inv * inv;
    }

    internal static bool ShouldDrawIntroOrEmpty(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch)
    {
        if (frame.IsInstrumental || frame.LoadState == LyricsLoadState.Instrumental)
        {
            DrawCenteredMessage(canvas, size, "Instrumental", theme, scratch);
            return true;
        }
        if (frame.Lines.Count == 0)
        {
            string message = frame.LoadState switch
            {
                LyricsLoadState.Searching when !string.IsNullOrEmpty(frame.TrackTitle) => $"{frame.TrackTitle} — Searching lyrics...",
                LyricsLoadState.NotFound when !string.IsNullOrEmpty(frame.TrackTitle) => $"{frame.TrackTitle} — No lyrics found",
                LyricsLoadState.Failed when !string.IsNullOrEmpty(frame.TrackTitle) => $"{frame.TrackTitle} — Lyrics unavailable",
                _ => "Waiting for playback"
            };
            DrawCenteredMessage(canvas, size, message, theme, scratch);
            return true;
        }
        if (frame.ActiveLineIndex < 0)
        {
            float baseSize = 18f * theme.FontScale;
            scratch.DisplayFont.Size = FitFontSize(frame.Lines[0].Text, baseSize, Math.Max(80f, size.Width - 48f), scratch.DisplayFont, scratch);
            scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), 0.55f);
            scratch.DrawTextWithFallback(canvas, frame.Lines[0].Text, size.Width * 0.5f, size.Height * 0.52f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, theme.BackdropOpacity < 0.50f);

            double phase = frame.PositionMs * 0.005;
            for (int d = -1; d <= 1; d++)
            {
                float a = 0.25f + 0.55f * (float)Math.Max(0, Math.Sin(phase - d * 0.9));
                scratch.FillPaint.Color = WithAlpha(new SKColor(theme.AccentArgb), a);
                canvas.DrawCircle(size.Width * 0.5f + d * 12f, size.Height * 0.52f - 28f, 2.5f, scratch.FillPaint);
            }
            return true;
        }
        return false;
    }

    internal static float FitFontSize(string text, float desiredSize, float maxWidth, SKFont font, RenderScratch scratch)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 10f) return desiredSize;
        font.Size = desiredSize;
        float measured = scratch.MeasureTextWithFallback(text, font);
        if (measured <= maxWidth || measured <= 1f) return desiredSize;
        float ratio = Math.Clamp(maxWidth / measured, 0.55f, 1.0f);
        return desiredSize * ratio;
    }

    internal static void DrawWordSweepLine(
        SKCanvas canvas,
        float centerX,
        float baselineY,
        float maxWidth,
        LyricLine line,
        int activeWordIdx,
        float activeProgress,
        in StyleTheme theme,
        RenderScratch scratch)
    {
        scratch.DisplayFont.Size = FitFontSize(line.Text, scratch.DisplayFont.Size, maxWidth, scratch.DisplayFont, scratch);
        float spaceW = scratch.MeasureTextWithFallback(" ", scratch.DisplayFont);
        float totalW = 0f;
        for (int i = 0; i < line.Words.Count; i++)
        {
            totalW += scratch.MeasureTextWithFallback(line.Words[i].Text, scratch.DisplayFont);
            if (line.Words[i].TrailingSpace && i < line.Words.Count - 1) totalW += spaceW;
        }

        float x = centerX - totalW * 0.5f;
        var accent = new SKColor(scratch.SmoothAccentArgb);
        var primary = new SKColor(theme.TextPrimaryArgb);
        var muted = WithAlpha(new SKColor(theme.TextMutedArgb), 0.55f);
        bool outline = theme.BackdropOpacity < 0.50f;

        for (int i = 0; i < line.Words.Count; i++)
        {
            var wordSpan = line.Words[i];
            float w = scratch.MeasureTextWithFallback(wordSpan.Text, scratch.DisplayFont);

            if (i < activeWordIdx)
            {
                scratch.FillPaint.Color = primary;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
            }
            else if (i == activeWordIdx)
            {
                float eased = EaseOutCubic(activeProgress);
                float liftY = baselineY - 1.5f * MathF.Sin(eased * MathF.PI);
                scratch.FillPaint.Color = muted;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, liftY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);

                canvas.Save();
                canvas.ClipRect(new SKRect(x, liftY - scratch.DisplayFont.Size * 1.25f, x + w * eased, liftY + scratch.DisplayFont.Size * 0.45f));
                scratch.GlowPaint.Color = WithAlpha(accent, 0.52f);
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, liftY, SKTextAlign.Left, scratch.DisplayFont, scratch.GlowPaint);
                scratch.FillPaint.Color = accent;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, liftY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, drawContrastOutline: false);
                canvas.Restore();
            }
            else
            {
                scratch.FillPaint.Color = muted;
                scratch.DrawTextWithFallback(canvas, wordSpan.Text, x, baselineY, SKTextAlign.Left, scratch.DisplayFont, scratch.FillPaint, outline);
            }

            x += w + (wordSpan.TrailingSpace ? spaceW : 0f);
        }
    }

    internal static void DrawCenteredMessage(SKCanvas canvas, SKSize size, string text, in StyleTheme theme, RenderScratch scratch)
    {
        float target = FitFontSize(text, 18f * theme.FontScale, Math.Max(60f, size.Width - 40f), scratch.DisplayFont, scratch);
        scratch.DisplayFont.Size = target;
        scratch.FillPaint.Color = WithAlpha(new SKColor(theme.TextMutedArgb), 0.72f);
        scratch.DrawTextWithFallback(canvas, text, size.Width * 0.5f, size.Height * 0.54f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, theme.BackdropOpacity < 0.50f);
    }

    internal static SKColor WithAlpha(SKColor c, float alpha) =>
        new(c.Red, c.Green, c.Blue, (byte)Math.Clamp(c.Alpha * alpha, 0, 255));
}
