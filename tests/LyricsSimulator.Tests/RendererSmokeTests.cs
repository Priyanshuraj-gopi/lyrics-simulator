using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;
using LyricsSimulator.Core.Rendering.Styles;
using SkiaSharp;
using Xunit;

namespace LyricsSimulator.Tests;

public sealed class RendererSmokeTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1500)]
    [InlineData(4200)]
    [InlineData(9000)]
    public void AllRegisteredRenderers_DrawVisiblePixelsWithoutExceptions(double positionMs)
    {
        using var bmp = new SKBitmap(820, 210, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var frame = SampleLyrics.EvaluateAt(positionMs);
        var theme = StyleTheme.StudioDefault with { BackdropOpacity = 0f }; // Verify text pixels itself

        foreach (var renderer in RendererRegistry.All)
        {
            canvas.Clear(SKColors.Transparent);
            renderer.Render(in frame, canvas, new SKSize(820, 210), in theme, scratch);
            Assert.True(CountVisiblePixels(bmp) > 25, $"Renderer '{renderer.Id}' produced blank output at {positionMs}ms");
        }

        Assert.Equal(0f, FisheyeRenderer.EaseOutCubic(-0.2f));
        Assert.Equal(1f, FisheyeRenderer.EaseOutCubic(1.4f));
        Assert.True(FisheyeRenderer.EaseOutCubic(0.5f) > 0.8f);
    }

    [Fact]
    public void AllRegisteredRenderers_HandleIntroInstrumentalEmptyAndLongCjkLines()
    {
        using var bmp = new SKBitmap(500, 160, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var theme = StyleTheme.StudioDefault;

        var cjkAndLong = new List<LyricLine>
        {
            new(5000, 9000, "東京の夜に星が降る extremely long lyric line that must scale down cleanly 🎵",
            [
                new("東京の夜に星が降る", 5000, 6500),
                new("extremely", 6500, 7200),
                new("long", 7200, 7600),
                new("lyric", 7600, 8000),
                new("line", 8000, 8400),
                new("🎵", 8400, 9000, false)
            ])
        };

        var introFrame = SampleLyrics.EvaluateAt(1000, true, cjkAndLong); // ActiveLineIndex == -1
        var activeFrame = SampleLyrics.EvaluateAt(6700, true, cjkAndLong);
        var instrumentalFrame = new LyricFrame(1000, 120000, true, "Orion", "Metallica", -1, -1, 0f, [], IsInstrumental: true);
        var emptyFrame = new LyricFrame(0, 0, false, "", "", -1, -1, 0f, []);

        foreach (var renderer in RendererRegistry.All)
        {
            foreach (var f in new[] { introFrame, activeFrame, instrumentalFrame, emptyFrame })
            {
                canvas.Clear(SKColors.Transparent);
                renderer.Render(in f, canvas, new SKSize(500, 160), in theme, scratch);
                Assert.True(CountVisiblePixels(bmp) > 10, $"Renderer '{renderer.Id}' drew empty frame");
            }
        }
    }

    [Fact]
    public void Wall3DRenderer_AppliesTruePerspectiveMatrix()
    {
        var matrix = Wall3DRenderer.BuildPerspectiveMatrix(22f);
        Assert.NotEqual(0f, matrix.Persp1);
        Assert.True(matrix.ScaleY < 1.0f);
    }

    [Fact]
    public void RenderScratch_FontFallbackMissingRejectsFakeMatch_AndIsolatesPrimaryFonts()
    {
        using var missingOnly = RenderScratch.CreatePreferredTypeface(SKFontStyle.Normal, "NonExistentFontXYZ_999");
        Assert.Equal(SKTypeface.Default.Handle, missingOnly.Handle);

        using var scratch = new RenderScratch();
        // Private Use Area rune absent from standard fonts stays isolated per font handle
        const int missingCp = 0xE001;
        if (!scratch.DisplayFont.Typeface.ContainsGlyph(missingCp) && !scratch.MonoFont.Typeface.ContainsGlyph(missingCp))
        {
            var dispRes = scratch.ResolveTypefaceForCodepoint(missingCp, scratch.DisplayFont);
            var monoRes = scratch.ResolveTypefaceForCodepoint(missingCp, scratch.MonoFont);
            Assert.NotEqual(dispRes.Handle, monoRes.Handle);
            Assert.Equal(scratch.DisplayFont.Typeface.Handle, dispRes.Handle);
            Assert.Equal(scratch.MonoFont.Typeface.Handle, monoRes.Handle);
        }
    }

    [Fact]
    public void RenderScratch_ScalesOutlineAlpha_AndClipsExtremeLongLinesWithinCardBounds()
    {
        using var bmp = new SKBitmap(500, 160, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();

        // Zero alpha text must draw 0 outline or fill pixels
        canvas.Clear(SKColors.Transparent);
        scratch.FillPaint.Color = new SKColor(255, 255, 255, 0);
        scratch.DrawTextWithFallback(canvas, "Hidden line", 250f, 80f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, drawContrastOutline: true);
        Assert.Equal(0, CountVisiblePixels(bmp));

        // Low opacity text (alpha=40) must keep outline alpha proportional (< 100), not opaque 210
        canvas.Clear(SKColors.Transparent);
        scratch.FillPaint.Color = new SKColor(240, 240, 240, 40);
        scratch.DrawTextWithFallback(canvas, "Faded line", 250f, 80f, SKTextAlign.Center, scratch.DisplayFont, scratch.FillPaint, drawContrastOutline: true);
        Assert.True(CountVisiblePixels(bmp) > 10);
        Assert.True(MaxPixelAlpha(bmp) <= 75, $"Expected scaled outline alpha <= 75, got {MaxPixelAlpha(bmp)}");

        // All 6 renderers keep unbroken 160-char lines clipped inside (8,8..W-8,H-8) when BackdropOpacity=0
        string mega = new('M', 160);
        var longLine = new LyricLine(0, 5000, mega, [new(mega, 0, 5000, false)]);
        var frame = new LyricFrame(2500, 5000, true, "Track", "Artist", 0, 0, 0.5f, [longLine]);
        var noBg = StyleTheme.StudioDefault with { BackdropOpacity = 0f };
        foreach (var r in RendererRegistry.All)
        {
            canvas.Clear(SKColors.Transparent);
            r.Render(in frame, canvas, new SKSize(500, 160), in noBg, scratch);
            Assert.Equal(0, CountOuterMarginPixels(bmp, margin: 6));
        }
    }

    [Fact]
    public void RenderScratch_HandlesZwjCombiningMarksAndRtlWithoutCrashing()
    {
        using var bmp = new SKBitmap(640, 180, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        const string polyglot = "👨‍👩‍👧‍👦 café\u0301 مرحبا שָׁלוֹם";
        var lines = new List<LyricLine> { new(0, 4000, polyglot, [new("👨‍👩‍👧‍👦", 0, 1500), new("café\u0301", 1500, 2500), new("مرحبا", 2500, 3200), new("שָׁלוֹם", 3200, 4000, false)]) };
        var frame = SampleLyrics.EvaluateAt(2600, true, lines);
        var noBg = StyleTheme.StudioDefault with { BackdropOpacity = 0f };

        foreach (var r in RendererRegistry.All)
        {
            canvas.Clear(SKColors.Transparent);
            r.Render(in frame, canvas, new SKSize(640, 180), in noBg, scratch);
            Assert.True(CountVisiblePixels(bmp) > 20, $"Renderer '{r.Id}' rendered empty polyglot/ZWJ output");
        }
    }

    [Fact]
    public void Renderer_DistinguishesSearchingNotFoundAndFailedLoadStates()
    {
        using var bmp = new SKBitmap(600, 160, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var theme = StyleTheme.StudioDefault with { BackdropOpacity = 0f };
        var r = new FisheyeRenderer();

        byte[] Capture(LyricsLoadState state)
        {
            canvas.Clear(SKColors.Transparent);
            var f = new LyricFrame(0, 0, false, "Song", "Artist", -1, -1, 0f, [], LoadState: state);
            r.Render(in f, canvas, new SKSize(600, 160), in theme, scratch);
            return bmp.GetPixelSpan().ToArray();
        }

        byte[] searching = Capture(LyricsLoadState.Searching);
        byte[] notFound = Capture(LyricsLoadState.NotFound);
        byte[] failed = Capture(LyricsLoadState.Failed);
        Assert.False(searching.AsSpan().SequenceEqual(notFound));
        Assert.False(notFound.AsSpan().SequenceEqual(failed));
    }

    [Fact]
    public void RegistryIncludesEmojiPulse_AndMoodEmojiMappingWorks()
    {
        Assert.Equal(9, RendererRegistry.All.Count);
        Assert.Contains(RendererRegistry.All, r => r.Id == "emojistream");
        Assert.Contains(RendererRegistry.All, r => r.Id == "retro-vinyl");
        Assert.Contains(RendererRegistry.All, r => r.Id == "kinetic-echo");
        Assert.Equal("❤️", EmojiStreamRenderer.PickMoodEmoji("My heart beats for you", 0));
        Assert.Equal("🌙", EmojiStreamRenderer.PickMoodEmoji("Under midnight stars", 1));
        Assert.Equal("🔥", EmojiStreamRenderer.PickMoodEmoji("Lights on fire now", 2));
        Assert.Equal("🌊", EmojiStreamRenderer.PickMoodEmoji("Tears in the rain", 3));
        Assert.False(string.IsNullOrWhiteSpace(EmojiStreamRenderer.PickMoodEmoji("Ordinary morning walk", 4)));
    }

    [Fact]
    public void MessagesFisheyeBranchesConstellation_RenderMultiLineProgressCleanly()
    {
        using var bmp = new SKBitmap(820, 210, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var theme = StyleTheme.StudioDefault with { BackdropOpacity = 0f };
        var frameLine0 = SampleLyrics.EvaluateAt(600);
        var frameLine2 = SampleLyrics.EvaluateAt(6400);

        // Messages stacks history; active line 2 differs significantly from active line 0
        var messages = new MessagesRenderer();
        canvas.Clear(SKColors.Transparent);
        messages.Render(in frameLine0, canvas, new SKSize(820, 210), in theme, scratch);
        byte[] snap0 = bmp.GetPixelSpan().ToArray();

        canvas.Clear(SKColors.Transparent);
        messages.Render(in frameLine2, canvas, new SKSize(820, 210), in theme, scratch);
        byte[] snap2 = bmp.GetPixelSpan().ToArray();
        Assert.False(snap0.AsSpan().SequenceEqual(snap2));

        // Redesigned Fisheye, Branches, Constellation & EmojiStream render non-trivial pixels inside margin bounds
        foreach (ILyricRenderer r in new ILyricRenderer[]
        {
            new FisheyeRenderer(),
            new BranchesRenderer(),
            new ConstellationRenderer(),
            new EmojiStreamRenderer()
        })
        {
            canvas.Clear(SKColors.Transparent);
            r.Render(in frameLine2, canvas, new SKSize(820, 210), in theme, scratch);
            Assert.True(CountVisiblePixels(bmp) > 150, $"Renderer '{r.Id}' rendered too few pixels");
            Assert.Equal(0, CountOuterMarginPixels(bmp, margin: 6));
        }
    }

    [Fact]
    public void RenderScratch_InterpolatesLineScrollAndAlbumBackdropSmoothlyAcrossFrames()
    {
        using var scratch = new RenderScratch();
        var themeBlue = StyleTheme.StudioDefault with { AccentArgb = 0xFF4FA8FF, BackdropArgb = 0xFF102038 };
        var themeRed = StyleTheme.StudioDefault with { AccentArgb = 0xFFFF5566, BackdropArgb = 0xFF381018 };

        // Frame 0 snaps cleanly on initialization
        var f0 = SampleLyrics.EvaluateAt(2900); // ActiveLineIndex == 0
        scratch.BeginFrame(in f0, in themeBlue);
        Assert.Equal(0f, scratch.SmoothLine, precision: 3);
        Assert.Equal(themeBlue.BackdropArgb, scratch.SmoothBackdropArgb);

        // Advancing cleanly across line boundary (~3.2s) interpolates SmoothLine instead of snapping to 1 in one step
        Thread.Sleep(20);
        var f1 = SampleLyrics.EvaluateAt(3250); // ActiveLineIndex == 1
        scratch.BeginFrame(in f1, in themeRed);
        Assert.InRange(scratch.SmoothLine, 0.05f, 0.90f);
        Assert.NotEqual(themeBlue.BackdropArgb, scratch.SmoothBackdropArgb);
        Assert.NotEqual(themeRed.BackdropArgb, scratch.SmoothBackdropArgb);
    }

    [Fact]
    public void BranchesAndConstellation_SpawnWordsAndConnectionsProgressivelyWhileStationary()
    {
        using var bmp = new SKBitmap(820, 210, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var theme = StyleTheme.StudioDefault with { BackdropOpacity = 0f };
        var early = SampleLyrics.EvaluateAt(100);   // Word 0 only
        var later = SampleLyrics.EvaluateAt(2900);  // Words 0..9 spawned

        foreach (ILyricRenderer r in new ILyricRenderer[] { new BranchesRenderer(), new ConstellationRenderer() })
        {
            canvas.Clear(SKColors.Transparent);
            r.Render(in early, canvas, new SKSize(820, 210), in theme, scratch);
            int earlyPixels = CountVisiblePixels(bmp);

            // Re-evaluating later on same stationary line spawns additional words/connections
            canvas.Clear(SKColors.Transparent);
            r.Render(in later, canvas, new SKSize(820, 210), in theme, scratch);
            int laterPixels = CountVisiblePixels(bmp);

            Assert.True(laterPixels > earlyPixels + 150, $"Renderer '{r.Id}' did not progressively spawn words/links ({earlyPixels} -> {laterPixels})");
        }
    }

    [Fact]
    public void FullscreenMode_DrawsGlowingPerimeterBordersAcrossStyles()
    {
        using var bmp = new SKBitmap(820, 210, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var frame = SampleLyrics.EvaluateAt(4200);
        var fsTheme = StyleTheme.StudioDefault with { BackdropOpacity = 0f, IsFullScreen = true };

        foreach (ILyricRenderer r in new ILyricRenderer[] { new FisheyeRenderer(), new CodestyleRenderer(), new ConstellationRenderer() })
        {
            canvas.Clear(SKColors.Transparent);
            r.Render(in frame, canvas, new SKSize(820, 210), in fsTheme, scratch);
            // Edge ring pixels near (10, H/2) must glow brightly even when BackdropOpacity=0
            Assert.True(bmp.GetPixel(10, 105).Alpha > 100, $"Renderer '{r.Id}' did not render fullscreen perimeter glow");
        }
    }

    private static int CountVisiblePixels(SKBitmap bmp)
    {
        int count = 0;
        var span = bmp.GetPixelSpan();
        for (int i = 3; i < span.Length; i += 4)
        {
            if (span[i] > 10) count++;
        }
        return count;
    }

    private static byte MaxPixelAlpha(SKBitmap bmp)
    {
        byte max = 0;
        var span = bmp.GetPixelSpan();
        for (int i = 3; i < span.Length; i += 4)
        {
            if (span[i] > max) max = span[i];
        }
        return max;
    }

    private static int CountOuterMarginPixels(SKBitmap bmp, int margin)
    {
        int count = 0;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                if (x >= margin && x < bmp.Width - margin && y >= margin && y < bmp.Height - margin)
                    continue;
                if (bmp.GetPixel(x, y).Alpha > 15) count++;
            }
        }
        return count;
    }

    [Fact]
    public void RetroVinylAndKineticEcho_RenderAllModesWithSyntheticArtAndFallback()
    {
        using var artBmp = new SKBitmap(64, 64);
        using (var ac = new SKCanvas(artBmp)) ac.Clear(new SKColor(245, 210, 38));
        using var artImg = SKImage.FromBitmap(artBmp);
        using var artData = artImg.Encode(SKEncodedImageFormat.Png, 100);
        byte[] artBytes = artData.ToArray();

        using var bmp = new SKBitmap(820, 240, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();

        var frameWithArt = SampleLyrics.EvaluateAt(4200, true) with
        {
            ThumbnailBytes = artBytes,
            TrackKey = "post|psycho"
        };

        var vinyl = new RetroVinylRenderer();
        foreach (var mode in new[] { VinylAnimationMode.Spin, VinylAnimationMode.Flip3D, VinylAnimationMode.Rotate3D })
        {
            canvas.Clear(SKColors.Transparent);
            var theme = StyleTheme.StudioDefault with { VinylMode = mode, UseVisualBackdrop = true, BackdropOpacity = 0.5f };
            vinyl.Render(in frameWithArt, canvas, new SKSize(820, 240), in theme, scratch);
            Assert.True(CountVisiblePixels(bmp) > 200);
        }

        // Kinetic Echo with plain LRC (Words empty) fallback
        var plainLine = new LyricLine(0, 5000, "Rodeo lights up the night", []);
        var plainFrame = new LyricFrame(2000, 5000, true, "Rodeo", "Travis Scott", 0, -1, 0f, [plainLine], ThumbnailBytes: artBytes, TrackKey: "travis|rodeo");
        var kinetic = new KineticEchoRenderer();
        canvas.Clear(SKColors.Transparent);
        var kTheme = StyleTheme.StudioDefault with { FontFamily = "Segoe UI" };
        kinetic.Render(in plainFrame, canvas, new SKSize(820, 240), in kTheme, scratch);
        Assert.True(CountVisiblePixels(bmp) > 100);
    }

    [Fact]
    public void AmbientBezelRenderer_DrawsEdgesWhenEnabledAndIsNoOpWhenDisabled()
    {
        using var bmp = new SKBitmap(600, 220, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var frame = SampleLyrics.EvaluateAt(4200, true);

        // Disabled -> zero pixels drawn
        var disabledTheme = StyleTheme.StudioDefault with { BezelEnabled = false };
        scratch.BeginFrame(in frame, in disabledTheme);
        canvas.Clear(SKColors.Transparent);
        AmbientBezelRenderer.Render(canvas, new SKSize(600, 220), in frame, in disabledTheme, scratch);
        Assert.Equal(0, CountVisiblePixels(bmp));

        // Enabled across all 4 animation modes + notch compensation
        foreach (var mode in new[] { BezelAnimationMode.Default, BezelAnimationMode.MusicSync, BezelAnimationMode.Idle, BezelAnimationMode.NoAnimation })
        {
            var enabledTheme = StyleTheme.StudioDefault with
            {
                BezelEnabled = true,
                BezelAnimation = mode,
                BezelThickness = 18f,
                BezelGlow = 0.8f,
                BezelNotchCompensation = mode == BezelAnimationMode.Default
            };
            scratch.BeginFrame(in frame, in enabledTheme);
            canvas.Clear(SKColors.Transparent);
            AmbientBezelRenderer.Render(canvas, new SKSize(600, 220), in frame, in enabledTheme, scratch);
            Assert.True(CountVisiblePixels(bmp) > 200, $"Bezel mode {mode} produced empty output");
        }
    }

    [Fact]
    public void PlaybackCapabilities_SeekClampingAndMockTransportContract()
    {
        long start = TimeSpan.FromSeconds(0).Ticks;
        long end = TimeSpan.FromSeconds(180).Ticks;

        // Forward +10s from 5s -> 15s
        Assert.Equal(TimeSpan.FromSeconds(15).Ticks, PlaybackCapabilities.ComputeClampedSeekTicks(start, end, TimeSpan.FromSeconds(5).Ticks, 10_000));
        // Backward -10s from 3s -> clamped to 0s
        Assert.Equal(start, PlaybackCapabilities.ComputeClampedSeekTicks(start, end, TimeSpan.FromSeconds(3).Ticks, -10_000));
        // Forward +10s from 175s -> clamped to 180s
        Assert.Equal(end, PlaybackCapabilities.ComputeClampedSeekTicks(start, end, TimeSpan.FromSeconds(175).Ticks, 10_000));
    }

    [Fact]
    public void RenderScratch_FontSwitchingAndDoubleDisposeAreSafe()
    {
        var scratch = new RenderScratch();
        scratch.EnsureDisplayFont("Segoe UI");
        scratch.EnsureDisplayFont("Cascadia Mono");
        scratch.EnsureDisplayFont("NonExistentFontXYZ_999");
        scratch.Dispose();
        scratch.Dispose(); // Idempotent double-dispose must not throw
    }
}
