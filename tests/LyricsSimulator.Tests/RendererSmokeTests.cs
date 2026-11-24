using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;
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
    public void AllRegisteredRenderers_DrawWithoutExceptions(double positionMs)
    {
        using var surface = SKSurface.Create(new SKImageInfo(820, 210, SKColorType.Rgba8888, SKAlphaType.Premul));
        Assert.NotNull(surface);

        using var scratch = new RenderScratch();
        var frame = SampleLyrics.EvaluateAt(positionMs);
        var theme = StyleTheme.StudioDefault;

        foreach (var renderer in RendererRegistry.All)
        {
            surface.Canvas.Clear(SKColors.Transparent);
            renderer.Render(in frame, surface.Canvas, new SKSize(820, 210), in theme, scratch);
        }
    }

    [Fact]
    public void AllRegisteredRenderers_HandleEmptyLinesGracefully()
    {
        using var surface = SKSurface.Create(new SKImageInfo(400, 120, SKColorType.Rgba8888, SKAlphaType.Premul));
        Assert.NotNull(surface);

        using var scratch = new RenderScratch();
        var empty = new LyricFrame(0, 0, false, "", "", -1, -1, 0f, []);
        var theme = StyleTheme.StudioDefault;

        foreach (var renderer in RendererRegistry.All)
        {
            surface.Canvas.Clear(SKColors.Transparent);
            renderer.Render(in empty, surface.Canvas, new SKSize(400, 120), in theme, scratch);
        }
    }
}
