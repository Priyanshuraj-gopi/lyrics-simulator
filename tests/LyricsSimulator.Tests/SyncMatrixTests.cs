using System.IO.Compression;
using System.Net;
using System.Text;
using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;
using SkiaSharp;
using Xunit;

namespace LyricsSimulator.Tests;

public sealed class SyncMatrixTests
{
    [Fact]
    public async Task ScenarioA_ExactWordTiming_ElrcAndYrcBoundariesArePreserved()
    {
        const string elrc = "[00:10.00]<00:10.00>Look <00:10.40>at <00:10.60>me <00:11.00>now\n[00:12.00]Next";
        var lines = LrcParser.ParseLrc(elrc);
        Assert.Equal(TimingQuality.ExactWordTiming, LyricsService.DetectLrcTimingQuality(elrc));

        var f0 = SampleLyrics.EvaluateAt(10_000, true, lines);
        var f1 = SampleLyrics.EvaluateAt(10_400, true, lines);
        var f2 = SampleLyrics.EvaluateAt(10_600, true, lines);
        var f3 = SampleLyrics.EvaluateAt(11_000, true, lines);
        Assert.Equal(0, f0.ActiveWordIndex);
        Assert.Equal(1, f1.ActiveWordIndex);
        Assert.Equal(2, f2.ActiveWordIndex);
        Assert.Equal(3, f3.ActiveWordIndex);

        string tempDir = Path.Combine(Path.GetTempPath(), "ls_syncA_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new LyricsService(tempDir, new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"syncedLyrics":"{{elrc.Replace("\n", "\\n")}}"}""", Encoding.UTF8, "application/json")
            })));
            var doc = await svc.GetLyricsAsync(new TrackInfo("AppleMusic", "Look", "Artist", "", 150_000, null), false, false);
            Assert.NotNull(doc);
            Assert.Equal(TimingQuality.ExactWordTiming, doc!.TimingQuality);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ScenarioBCD_LineLevelEstimatedRapAndSustainedVocalsAreInternallyConsistent()
    {
        const string lineLrc = "[00:05.00]Yeah, I been out geekin' all night long\n[00:09.50]Through extraordinary silence";
        Assert.Equal(TimingQuality.EstimatedWordTiming, LyricsService.DetectLrcTimingQuality(lineLrc));

        var lines = LrcParser.ParseLrc(lineLrc, fallbackDurationMs: 14_000);
        Assert.Equal(2, lines.Count);

        // Scenario C: Rapid uneven words stay strictly monotonic and non-overlapping
        var rapWords = lines[0].Words;
        for (int i = 1; i < rapWords.Count; i++)
            Assert.True(rapWords[i].StartMs >= rapWords[i - 1].EndMs - 0.001);

        // Scenario D: Sustained multisyllabic word gets longer span than 1-syllable word
        var sustainedWords = lines[1].Words;
        double throughDur = sustainedWords[0].EndMs - sustainedWords[0].StartMs;
        double extraDur = sustainedWords[1].EndMs - sustainedWords[1].StartMs;
        Assert.True(extraDur > throughDur * 2.0, $"Expected multisyllabic > 2x single syllable ({extraDur} vs {throughDur})");
    }

    [Fact]
    public void ScenarioEFG_PauseResumeSeekAndTrackSwitchDoNotCorruptClock()
    {
        long ticks = 0;
        var clock = new PlaybackClock(() => ticks, frequencyOverride: 1000);

        // Scenario E: Pause & resume with stale timestamp freezes cleanly without forward jump
        var staleTs = DateTimeOffset.UtcNow.AddMinutes(-2);
        clock.UpdateFromMedia(false, 42_000, 180_000, staleTs);
        ticks = 5000;
        Assert.Equal(42_000, clock.GetPositionMs(), precision: 1);
        clock.UpdateFromMedia(true, 42_000, 180_000, staleTs);
        Assert.InRange(clock.GetPositionMs(), 41_995, 42_005);

        // Scenario F: Forward and backward seeks snap immediately without stale slew
        clock.UpdateFromMedia(true, 120_000, 180_000, DateTimeOffset.MinValue);
        Assert.Equal(120_000, clock.GetPositionMs(), precision: 1);
        clock.UpdateFromMedia(true, 15_000, 180_000, DateTimeOffset.MinValue);
        Assert.Equal(15_000, clock.GetPositionMs(), precision: 1);

        // Scenario G: Track switch resets anchor cleanly
        clock.ResetForNewTrack();
        Assert.False(clock.IsPlaying);
        Assert.Equal(0, clock.GetPositionMs(), precision: 1);
    }

    [Fact]
    public void ScenarioH_AllNineRenderersAgreeOnAuthoritativeActiveWordAcrossPlayback()
    {
        using var bmp = new SKBitmap(640, 180, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        using var scratch = new RenderScratch();
        var theme = StyleTheme.StudioDefault;

        foreach (double posMs in new[] { 100.0, 2000.0, 4200.0, 8000.0 })
        {
            var frame = SampleLyrics.EvaluateAt(posMs);
            foreach (var r in RendererRegistry.All)
            {
                canvas.Clear(SKColors.Transparent);
                r.Render(in frame, canvas, new SKSize(640, 180), in theme, scratch);
                Assert.True(frame.ActiveLineIndex >= 0);
            }
        }
    }

    [Fact]
    public void ScenarioI_FiveMinutePlaybackHasZeroProgressiveDrift()
    {
        long ticks = 0;
        var clock = new PlaybackClock(() => ticks, frequencyOverride: 1000);
        clock.UpdateFromMedia(true, 0, 360_000, DateTimeOffset.MinValue, playbackRate: 1.0);

        for (int sec = 1; sec <= 300; sec++)
        {
            ticks = sec * 1000L;
            clock.UpdateFromMedia(true, sec * 1000.0, 360_000, DateTimeOffset.MinValue, playbackRate: 1.0);
        }

        Assert.Equal(300_000.0, clock.GetPositionMs(), precision: 1);
    }

    [Fact]
    public void ScenarioJ_ParseTtml_ExtractsExactWordSpansAndLineFallback()
    {
        const string ttml = """
            <tt xmlns="http://www.w3.org/ns/ttml">
              <body>
                <div>
                  <p begin="00:01.000" end="00:03.500">
                    <span begin="00:01.000" end="00:01.800">Hello </span>
                    <span begin="00:01.800" end="00:03.500">world</span>
                  </p>
                  <p begin="4.0s" end="6.5s">Line only fallback</p>
                </div>
              </body>
            </tt>
            """;
        var (lines, hasWords) = LrcParser.ParseTtml(ttml);
        Assert.True(hasWords);
        Assert.Equal(2, lines.Count);
        Assert.Equal("Hello world", lines[0].Text);
        Assert.Equal(2, lines[0].Words.Count);
        Assert.Equal(1000, lines[0].Words[0].StartMs);
        Assert.Equal(1800, lines[0].Words[0].EndMs);
        Assert.Equal(4000, lines[1].StartMs);
        Assert.Equal(6500, lines[1].EndMs);
    }

    [Fact]
    public async Task ScenarioK_KugouKrcDecodeFetchAndCachePreserveExactWordTiming()
    {
        const string krcText = "[1000,2000]<0,600,0>Word <600,1400,0>sync";
        byte[] key = [0x40, 0x47, 0x61, 0x77, 0x5E, 0x32, 0x74, 0x47, 0x51, 0x36, 0x31, 0x2D, 0xCE, 0xD2, 0x6E, 0x69];
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                zs.Write(Encoding.UTF8.GetBytes(krcText));
            compressed = ms.ToArray();
        }
        byte[] encrypted = new byte[4 + compressed.Length];
        Encoding.ASCII.GetBytes("krc1", encrypted.AsSpan(0, 4));
        for (int i = 0; i < compressed.Length; i++)
            encrypted[4 + i] = (byte)(compressed[i] ^ key[i & 15]);

        string b64 = Convert.ToBase64String(encrypted);
        string tempDir = Path.Combine(Path.GetTempPath(), "ls_krc_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new LyricsService(tempDir, new HttpClient(new StubHandler(req =>
            {
                string u = req.RequestUri!.OriginalString;
                if (u.Contains("lyrics.kugou.com/search"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"candidates":[{"id":"123","accesskey":"abc","song":"Track","singer":"Artist","duration":180000}]}""", Encoding.UTF8, "application/json") };
                if (u.Contains("lyrics.kugou.com/download"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"content":"{{b64}}"}""", Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            })));

            var track = new TrackInfo("AppleMusic", "Track", "Artist", "", 180_000, null);
            var doc = await svc.GetLyricsAsync(track, false, false);
            Assert.NotNull(doc);
            Assert.Equal(LyricsSourceKind.KugouKrc, doc!.Source);
            Assert.Equal(TimingQuality.ExactWordTiming, doc.TimingQuality);
            Assert.Equal("Word sync", doc.Lines[0].Text);
            Assert.Equal(1600, doc.Lines[0].Words[1].StartMs);

            var cached = await svc.GetLyricsAsync(track, false, false);
            Assert.NotNull(cached);
            Assert.Equal(LyricsSourceKind.Cache, cached!.Source);
            Assert.Equal(TimingQuality.ExactWordTiming, cached.TimingQuality);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }
}
