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
                string url = req.RequestUri!.OriginalString;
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
                string url = req.RequestUri!.OriginalString;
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

    [Fact]
    public void AlbumPalette_AdaptiveDetectsBrightYellowWhiteMixedAndLowSaturation()
    {
        static byte[] EncodeSolid(SKColor color)
        {
            using var bmp = new SKBitmap(32, 32);
            using (var c = new SKCanvas(bmp)) c.Clear(color);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        // Bright yellow (Psycho-style)
        var yellow = AlbumPalette.ExtractAdaptivePalette(EncodeSolid(new SKColor(250, 218, 30)));
        Assert.True(yellow.IsLightArtwork);
        Assert.True(AlbumPalette.ComputeContrastRatio(new SKColor(yellow.TextPrimaryArgb), new SKColor(yellow.BackdropArgb)) >= 7.0);

        // Pure white / low-saturation bright cover
        var white = AlbumPalette.ExtractAdaptivePalette(EncodeSolid(new SKColor(248, 248, 250)));
        Assert.True(white.IsLightArtwork);
        Assert.True(AlbumPalette.ComputeContrastRatio(new SKColor(white.TextPrimaryArgb), new SKColor(white.BackdropArgb)) >= 7.0);

        // Dark cover
        var dark = AlbumPalette.ExtractAdaptivePalette(EncodeSolid(new SKColor(18, 24, 52)));
        Assert.False(dark.IsLightArtwork);
        Assert.True(AlbumPalette.ComputeContrastRatio(new SKColor(dark.TextPrimaryArgb), new SKColor(dark.BackdropArgb)) >= 7.0);

        // Mixed bright/dark split cover
        using var mixedBmp = new SKBitmap(32, 32);
        using (var mc = new SKCanvas(mixedBmp))
        {
            mc.Clear(new SKColor(18, 18, 22));
            using var p = new SKPaint { Color = new SKColor(245, 220, 45) };
            mc.DrawRect(0, 0, 16, 32, p);
        }
        using var mixedImg = SKImage.FromBitmap(mixedBmp);
        using var mixedData = mixedImg.Encode(SKEncodedImageFormat.Png, 100);
        var mixed = AlbumPalette.ExtractAdaptivePalette(mixedData.ToArray());
        Assert.True(AlbumPalette.ComputeContrastRatio(new SKColor(mixed.TextPrimaryArgb), new SKColor(mixed.BackdropArgb)) >= 4.5);

        // Manual overrides & reset
        var overridden = AlbumPalette.ApplyColorOverrides(yellow, true, 0xFF00AAFF, 0xFF101010, 0xFF555555);
        Assert.Equal(0xFF00AAFFu, overridden.AccentArgb);
        Assert.Equal(0xFF101010u, overridden.TextPrimaryArgb);
        Assert.Equal(0xFF555555u, overridden.TextMutedArgb);

        var reset = AlbumPalette.ApplyColorOverrides(yellow, false, 0xFF00AAFF, 0xFF101010, 0xFF555555);
        Assert.Equal(yellow.AccentArgb, reset.AccentArgb);
        Assert.Equal(yellow.TextPrimaryArgb, reset.TextPrimaryArgb);

        // Two-color artwork produces distinct Primary vs Secondary clusters for bezel gradients
        Assert.NotEqual(mixed.AccentArgb, mixed.SecondaryArgb);
    }

    [Fact]
    public async Task LyricsService_TruncatedOrNonArray200Search_DoesNotWriteNegativeCache()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_badjson_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(req =>
            {
                if (req.RequestUri!.OriginalString.Contains("/api/get"))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"unexpected":"object"}""", Encoding.UTF8, "application/json")
                };
            })));

            var track = new TrackInfo("Spotify", "BadJson", "Artist", "", 200_000, null);
            var (_, state) = await svc.GetLyricsWithStateAsync(track, false, false);
            Assert.Equal(LyricsLoadState.Failed, state);
            Assert.Empty(Directory.GetFiles(tempDir, "*.miss"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void AppSettings_FullRoundTripPreservesAllExtendedFields()
    {
        var original = new AppSettings
        {
            ActiveStyleId = "retro-vinyl",
            FontSizePx = 34f,
            BackdropOpacity = 0.52f,
            MaxFps = 30,
            GlobalOffsetMs = -250,
            UseAlbumPalette = false,
            HideInFullscreen = false,
            EnableNetEaseFallback = true,
            PreferredPlayer = "Apple Music",
            FontFamily = "Cascadia Mono",
            UseVisualBackdrop = true,
            VinylAnimationMode = "Flip3D",
            MessagesShowNotificationCard = false,
            ShowTransportHud = false,
            OverrideLyricColors = true,
            CustomPrimaryTextArgb = 0xFF112233,
            CustomActiveWordArgb = 0xFFFFAA00,
            CustomSecondaryTextArgb = 0xFF445566,
            BezelEnabled = true,
            BezelAnimationMode = "MusicSync",
            BezelThickness = 24f,
            BezelGlow = 0.85f,
            BezelNotchCompensation = true,
            BezelOverrideColor = true,
            BezelPrimaryArgb = 0xFFAA00FF,
            BezelSecondaryArgb = 0xFF00FFAA,
            BezelMonitorIndex = 1
        };

        string json = JsonSerializer.Serialize(original, AppJsonContext.Default.AppSettings);
        var restored = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
        Assert.NotNull(restored);
        Assert.Equal(original.FontFamily, restored!.FontFamily);
        Assert.Equal(original.UseVisualBackdrop, restored.UseVisualBackdrop);
        Assert.Equal(original.VinylAnimationMode, restored.VinylAnimationMode);
        Assert.Equal(original.MessagesShowNotificationCard, restored.MessagesShowNotificationCard);
        Assert.Equal(original.ShowTransportHud, restored.ShowTransportHud);
        Assert.Equal(original.OverrideLyricColors, restored.OverrideLyricColors);
        Assert.Equal(original.CustomPrimaryTextArgb, restored.CustomPrimaryTextArgb);
        Assert.Equal(original.CustomActiveWordArgb, restored.CustomActiveWordArgb);
        Assert.Equal(original.CustomSecondaryTextArgb, restored.CustomSecondaryTextArgb);
        Assert.Equal(original.BezelEnabled, restored.BezelEnabled);
        Assert.Equal(original.BezelAnimationMode, restored.BezelAnimationMode);
        Assert.Equal(original.BezelThickness, restored.BezelThickness);
        Assert.Equal(original.BezelGlow, restored.BezelGlow);
        Assert.Equal(original.BezelNotchCompensation, restored.BezelNotchCompensation);
        Assert.Equal(original.BezelOverrideColor, restored.BezelOverrideColor);
        Assert.Equal(original.BezelPrimaryArgb, restored.BezelPrimaryArgb);
        Assert.Equal(original.BezelSecondaryArgb, restored.BezelSecondaryArgb);
        Assert.Equal(original.BezelMonitorIndex, restored.BezelMonitorIndex);
    }

    [Fact]
    public async Task LyricsService_PersistsPerTrackOffsetInMetaJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_off_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new LyricsService(tempDir, new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"syncedLyrics":"[00:01.00]hello"}""", Encoding.UTF8, "application/json")
            })));
            var track = new TrackInfo("AppleMusic", "Song", "Artist", "", 200_000, null);
            await svc.GetLyricsAsync(track, false, false);
            await svc.SaveTrackOffsetAsync(track, -350);

            var reloaded = await svc.GetLyricsAsync(track, false, false);
            Assert.NotNull(reloaded);
            Assert.Equal(-350, reloaded!.TrackOffsetMs);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void AppSettings_DeserializesLegacyJsonWithSafeDefaults()
    {
        const string legacyJson = """
        {
          "activeStyleId": "constellation",
          "fontSizePx": 30,
          "backdropOpacity": 0.4,
          "preferredPlayer": "Spotify"
        }
        """;

        var parsed = JsonSerializer.Deserialize(legacyJson, AppJsonContext.Default.AppSettings);
        Assert.NotNull(parsed);
        Assert.Equal("constellation", parsed!.ActiveStyleId);
        Assert.Equal("Segoe UI Variable Display", parsed.FontFamily);
        Assert.False(parsed.BezelEnabled);
        Assert.Equal("Default", parsed.BezelAnimationMode);
        Assert.True(parsed.ShowTransportHud);
        Assert.False(parsed.OverrideLyricColors);
        Assert.Equal(-1, parsed.BezelMonitorIndex);
    }

    [Fact]
    public void TrackInfo_FromMediaProperties_NormalizesAppleMusicArtistAlbumQuirks()
    {
        // Apple Music Windows packing "Artist — Album" with empty AlbumTitle
        var packed = TrackInfo.FromMediaProperties(
            "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
            "Blinding Lights",
            "The Weeknd — After Hours",
            "",
            200_000,
            null);
        Assert.Equal("The Weeknd", packed.Artist);
        Assert.Equal("After Hours", packed.Album);
        Assert.Equal("the weeknd|blinding lights", packed.NormalizedKey);

        // Apple Music Windows duplicating AlbumTitle in Artist suffix
        var duped = TrackInfo.FromMediaProperties(
            "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
            "One Dance",
            "Drake - Views",
            "Views",
            174_000,
            null);
        Assert.Equal("Drake", duped.Artist);
        Assert.Equal("Views", duped.Album);

        // Hyphenated artist names without album suffix stay intact
        var hyphenArtist = TrackInfo.FromMediaProperties(
            "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
            "Take On Me",
            "a-ha",
            "Hunting High and Low",
            225_000,
            null);
        Assert.Equal("a-ha", hyphenArtist.Artist);
    }

    [Fact]
    public async Task LyricsService_HandlesSoundtrackFromTagsAndAmpersandMultiArtists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_apple_" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHttpHandler(req =>
            {
                string url = req.RequestUri!.OriginalString;
                if (url.Contains("/api/get")) return new HttpResponseMessage(HttpStatusCode.NotFound);
                // Verify search query stripped (From "Saiyaara") and used primary artist
                if (url.Contains("track_name=Tum%20Ho%20Toh") && url.Contains("artist_name=Vishal%20Mishra"))
                {
                    string json = """
                    [
                      {"trackName":"Tum Ho Toh","artistName":"Vishal Mishra, Hansika Pareek, Raj Shekhar","duration":318,"syncedLyrics":"[00:10.00]Tum ho toh"}
                    ]
                    """;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") };
            });

            var svc = new LyricsService(tempDir, new HttpClient(handler));
            var track = TrackInfo.FromMediaProperties(
                "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
                "Tum Ho Toh (From \"Saiyaara\")",
                "Vishal Mishra, Hansika Pareek & Raj Shekhar",
                "",
                318_000,
                null);

            var doc = await svc.GetLyricsAsync(track, false, false);
            Assert.NotNull(doc);
            Assert.True(doc!.IsSynced);
            Assert.Equal("Tum ho toh", doc.Lines[0].Text);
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
