using System.Net;
using System.Text;
using System.Text.Json;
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
            canvas.Clear(new SKColor(12, 48, 120));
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
        using (var canvas = new SKCanvas(bmp)) { canvas.Clear(SKColors.Black); }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        Assert.Equal(0xFFE5A93Cu, AlbumPalette.ExtractAccentArgb(data.ToArray()));
        Assert.Equal(0xFFE5A93Cu, AlbumPalette.ExtractAccentArgb(null));
    }

    [Fact]
    public async Task LyricsService_Transient500DoesNotWriteNegativeCache_While404Does()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_neg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var svc = new LyricsService(tempDir, new HttpClient(handler));
            var track = new TrackInfo("Spotify", "Midnight City", "M83", "Hurry Up", 243_000, null);

            var doc = await svc.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.Null(doc);
            Assert.Empty(Directory.GetFiles(tempDir, "*.miss"));

            // Now confirm 404 DOES write .miss and blocks second fetch
            int calls = 0;
            var handler404 = new StubHttpHandler(_ =>
            {
                calls++;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            var svc404 = new LyricsService(tempDir, new HttpClient(handler404));
            await svc404.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.Single(Directory.GetFiles(tempDir, "*.miss"));
            int firstCalls = calls;

            await svc404.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.Equal(firstCalls, calls); // Cached 404 did not hit network
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task LyricsService_SeparatesDurationBucketsAndValidatesNetEaseDuration()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_dur_" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHttpHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.Contains("music.163.com/api/search"))
                {
                    // songs[0] is wrong 90s version; songs[1] matches 240s
                    string json = """{"result":{"songs":[{"id":111,"duration":90000},{"id":222,"duration":240000}]}}""";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                }
                if (url.Contains("id=222"))
                {
                    string json = """{"yrc":{"lyric":"[0,2000](0,1000,0)matched (1000,1000,0)song"}}""";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var svc = new LyricsService(tempDir, new HttpClient(handler));
            var track = new TrackInfo("Spotify", "Echo", "Artist", "", 240_000, null);
            var doc = await svc.GetLyricsAsync(track, bypassCache: false, enableNetEase: true);

            Assert.NotNull(doc);
            Assert.Equal(LyricsSourceKind.NetEaseYrc, doc!.Source);
            Assert.Equal("matched song", doc.Lines[0].Text);

            // Second call loads cached YRC directly from .meta.json without network
            var cached = await svc.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.NotNull(cached);
            Assert.Equal(LyricsSourceKind.Cache, cached!.Source);

            // Different duration bucket (420s live cut) should NOT hit the 240s cache
            var liveCut = track with { DurationMs = 420_000 };
            var missCut = await svc.GetLyricsAsync(liveCut, bypassCache: false, enableNetEase: false);
            Assert.Null(missCut);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void AppSettings_SourceGenRoundTripPreservesFields()
    {
        var original = new AppSettings
        {
            ActiveStyleId = "constellation",
            GlobalOffsetMs = -150,
            MaxFps = 30,
            PreferredPlayer = "Spotify",
            EnableNetEaseFallback = true
        };
        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.AppSettings);
        var restored = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);

        Assert.NotNull(restored);
        Assert.Equal("constellation", restored!.ActiveStyleId);
        Assert.Equal(-150, restored.GlobalOffsetMs);
        Assert.Equal(30, restored.MaxFps);
        Assert.Equal("Spotify", restored.PreferredPlayer);
        Assert.True(restored.EnableNetEaseFallback);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
