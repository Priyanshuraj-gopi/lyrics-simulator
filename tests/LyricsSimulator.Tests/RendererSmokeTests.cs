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
}
