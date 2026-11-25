using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using SkiaSharp;
using Xunit;

namespace LyricsSimulator.Tests;

public sealed class PaletteAndCacheTests
{
    [Fact]
    public void AlbumPalette_ExtractsDeterministicWcagSafeAccent()
    {
        using var bmp = new SKBitmap(32, 32);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(12, 48, 120)); // Dark navy -> must brighten to meet 4.5:1
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = data.ToArray();

        uint first = AlbumPalette.ExtractAccentArgb(bytes);
        uint second = AlbumPalette.ExtractAccentArgb(bytes);

        Assert.Equal(first, second);
        double ratio = AlbumPalette.ComputeContrastRatio(new SKColor(first), new SKColor(16, 17, 20));
        Assert.True(ratio >= 4.5, $"Expected contrast >= 4.5, got {ratio:0.00}");
    }

    [Fact]
    public void AlbumPalette_FallsBackOnPureBlackOrEmpty()
    {
        using var bmp = new SKBitmap(16, 16);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Black);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        Assert.Equal(0xFFE5A93Cu, AlbumPalette.ExtractAccentArgb(data.ToArray()));
        Assert.Equal(0xFFE5A93Cu, AlbumPalette.ExtractAccentArgb(null));
    }

    [Fact]
    public async Task LyricsService_ReadsLocalLrcCacheWithoutNetwork()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            await File.WriteAllTextAsync(Path.Combine(tempDir, "M83 - Midnight City.lrc"), "[00:01.00]waiting in a car");

            var svc = new LyricsService(tempDir, new HttpClient());
            var track = new TrackInfo("Spotify", "Midnight City", "M83", "Hurry Up", 240_000, null);

            var doc = await svc.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.NotNull(doc);
            Assert.Equal(LyricsSourceKind.Cache, doc!.Source);
            Assert.Single(doc.Lines);
            Assert.Equal("waiting in a car", doc.Lines[0].Text);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void NormalizeTitle_StripsRemasteredAndFeatTags()
    {
        Assert.Equal("Midnight City", LyricsService.NormalizeTitle("Midnight City (Remastered 2011) [Explicit]"));
        Assert.Equal("Starboy", LyricsService.NormalizeTitle("Starboy (feat. Daft Punk)"));
    }
}
