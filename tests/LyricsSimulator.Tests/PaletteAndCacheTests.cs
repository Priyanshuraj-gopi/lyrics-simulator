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

        var bluePalette = AlbumPalette.ExtractThemePalette(bytes);
        var blueBg = new SKColor(bluePalette.BackdropArgb);
        Assert.True(blueBg.Blue > blueBg.Red, $"Expected blue-tinted backdrop, got {blueBg}");
        Assert.True(AlbumPalette.ComputeContrastRatio(new SKColor(bluePalette.AccentArgb), blueBg) >= 4.5);

        using var redBmp = new SKBitmap(32, 32);
        using (var rc = new SKCanvas(redBmp)) { rc.Clear(new SKColor(190, 24, 30)); }
        using var redImg = SKImage.FromBitmap(redBmp);
        using var redData = redImg.Encode(SKEncodedImageFormat.Png, 100);
        var redPalette = AlbumPalette.ExtractThemePalette(redData.ToArray());
        var redBg = new SKColor(redPalette.BackdropArgb);
        Assert.True(redBg.Red > redBg.Blue, $"Expected red-tinted backdrop, got {redBg}");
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

    [Fact]
    public void NormalizeTitle_StripsNoiseWithoutCollapsingLegitimateTitles()
    {
        Assert.Equal("Midnight City", LyricsService.NormalizeTitle("Midnight City (Remastered 2011) [Explicit]"));
        Assert.Equal("Starboy", LyricsService.NormalizeTitle("Starboy (feat. Daft Punk)"));
        Assert.Equal("Track One", LyricsService.NormalizeTitle("Track One - Radio Edit"));
        Assert.Equal("Live Forever", LyricsService.NormalizeTitle("  Live   Forever "));
        Assert.Equal(string.Empty, LyricsService.NormalizeTitle(null));
        Assert.Equal(string.Empty, LyricsService.NormalizeTitle("   "));
    }

    [Fact]
    public async Task LyricsService_BypassCachePreservesOn500AndInvalidatesOn404()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_bypass_" + Guid.NewGuid().ToString("N"));
        try
        {
            var track = new TrackInfo("Spotify", "Echo", "Artist", "", 240_000, null);
            var hitHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"syncedLyrics":"[00:01.00]initial cached"}""", Encoding.UTF8, "application/json")
            });
            var svcHit = new LyricsService(tempDir, new HttpClient(hitHandler));
            Assert.NotNull(await svcHit.GetLyricsAsync(track, bypassCache: false, enableNetEase: false));

            // 5xx refresh keeps offline .lrc intact
            var svc500 = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway))));
            await svc500.GetLyricsAsync(track, bypassCache: true, enableNetEase: false);
            var retained = await svc500.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.NotNull(retained);
            Assert.Equal("initial cached", retained!.Lines[0].Text);

            // Confirmed 404 on forced refresh deletes stale positive files and stops resurrection
            var svc404 = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
            Assert.Null(await svc404.GetLyricsAsync(track, bypassCache: true, enableNetEase: false));
            Assert.Empty(Directory.GetFiles(tempDir, "*.lrc"));
            Assert.Single(Directory.GetFiles(tempDir, "*.miss"));
            Assert.Null(await svcHit.GetLyricsAsync(track, bypassCache: false, enableNetEase: false));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task LyricsService_PrefersYrcOverStaleLrc_AndIsolatesMismatchedLegacy()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_prio_" + Guid.NewGuid().ToString("N"));
        try
        {
            var track = new TrackInfo("Spotify", "Neon", "Artist", "", 180_000, null);
            var lrclibOnly = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"syncedLyrics":"[00:01.00]old line"}""", Encoding.UTF8, "application/json")
            })));
            await lrclibOnly.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.Single(Directory.GetFiles(tempDir, "*.lrc"));

            // Upgrade via NetEase -> deletes stale .lrc and serves YRC from cache afterwards
            var netease = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(req =>
            {
                string u = req.RequestUri!.ToString();
                if (u.Contains("music.163.com/api/search"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"result":{"songs":[{"id":"bad","duration":180000},{"id":null,"duration":180000},{"id":333,"duration":180000}]}}""", Encoding.UTF8, "application/json") };
                if (u.Contains("id=333"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"yrc":{"lyric":"[0,1500](0,500,0)neon (500,1000,0)yrc"}}""", Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            })));
            var upgraded = await netease.GetLyricsAsync(track, bypassCache: true, enableNetEase: true);
            Assert.NotNull(upgraded);
            Assert.Equal(LyricsSourceKind.NetEaseYrc, upgraded!.Source);
            Assert.Empty(Directory.GetFiles(tempDir, "*.lrc"));

            var cached = await netease.GetLyricsAsync(track, bypassCache: false, enableNetEase: false);
            Assert.Equal("neon yrc", cached!.Lines[0].Text);

            // Legacy unhashed file for 400s cut must not match 180s track
            await File.WriteAllTextAsync(Path.Combine(tempDir, "Other - ShortCut.lrc"), "[06:00.00]way too late");
            var shortTrack = new TrackInfo("Spotify", "ShortCut", "Other", "", 180_000, null);
            var missHandler = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
            Assert.Null(await missHandler.GetLyricsAsync(shortTrack, bypassCache: false, enableNetEase: false));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task LyricsService_LrcLibSearchScoringRejectsWrongArtistAndPicksSynced()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_score_" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHttpHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.Contains("/api/get")) return new HttpResponseMessage(HttpStatusCode.NotFound);
                string json = """
                [
                  {"trackName":"Echo","artistName":"WrongBand","duration":200,"syncedLyrics":"[00:01.00]wrong artist"},
                  {"trackName":"Echo","artistName":"RealArtist","duration":200,"plainLyrics":"plain match"},
                  {"trackName":"Echo","artistName":"RealArtist","duration":202,"syncedLyrics":"[00:01.00]right synced"}
                ]
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            });

            var svc = new LyricsService(tempDir, new HttpClient(handler));
            var doc = await svc.GetLyricsAsync(new TrackInfo("Spotify", "Echo", "RealArtist", "", 200_000, null), false, false);
            Assert.NotNull(doc);
            Assert.True(doc!.IsSynced);
            Assert.Equal("right synced", doc.Lines[0].Text);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task LyricsService_NetEaseBadIdsDoNotTripBreaker_AndBreakerTripsThreadSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_brk_" + Guid.NewGuid().ToString("N"));
        try
        {
            var badIdSvc = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"result":{"songs":[{"id":null,"duration":200000},{"id":"notnum","duration":200000},{"id":99999999999999999999999,"duration":200000}]}}""", Encoding.UTF8, "application/json")
                })));
            var track = new TrackInfo("Spotify", "Song", "Artist", "", 200_000, null);
            Assert.Null(await badIdSvc.GetLyricsAsync(track, true, enableNetEase: true));
            Assert.False(badIdSvc.IsNetEaseBreakerOpen);

            var forbidSvc = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
                forbidSvc.GetLyricsAsync(track with { Title = $"Song{i}" }, true, enableNetEase: true)));
            Assert.True(forbidSvc.IsNetEaseBreakerOpen);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
