using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;
using Xunit;

namespace LyricsSimulator.Tests;

public sealed class LrcAndClockTests
{
    [Fact]
    public void ParseLrc_HandlesMultiTimestampOffsetAndWordSynthesis()
    {
        const string lrc = """
            [offset:100]
            [00:01.00][00:10.00]hello world,
            [00:04.50]second line
            """;

        var lines = LrcParser.ParseLrc(lrc, fallbackDurationMs: 15000);
        Assert.Equal(3, lines.Count);
        Assert.Equal(1100, lines[0].StartMs);
        Assert.Equal("hello world,", lines[0].Text);
        Assert.Equal(2, lines[0].Words.Count);
        Assert.True(lines[0].Words[1].EndMs <= lines[1].StartMs + 0.01);
        Assert.Equal(10100, lines[2].StartMs);
    }

    [Fact]
    public void ParseLrc_MergesSimultaneousDuetLinesInsteadOfCollapsing()
    {
        const string duet = """
            [00:10.00]Singer A line
            [00:10.00]Singer B translation
            [00:15.00]Next verse
            """;

        var lines = LrcParser.ParseLrc(duet);
        Assert.Equal(2, lines.Count);
        Assert.Equal("Singer A line / Singer B translation", lines[0].Text);
        Assert.Equal(15000, lines[0].EndMs);
    }

    [Fact]
    public void ParseLrc_CapsWordSynthesisAtEightSecondsForInstrumentalGap()
    {
        const string lrc = """
            [00:00.00]short phrase
            [00:30.00]after break
            """;

        var lines = LrcParser.ParseLrc(lrc);
        Assert.Equal(2, lines.Count);
        Assert.Equal(8000, lines[0].Words[^1].EndMs, precision: 1);
    }

    [Fact]
    public void ParseLrc_PreservesCjkWithoutInjectingSpaces()
    {
        const string elrcCjk = "[00:05.00]<00:05.00>你<00:05.50>好";
        var lines = LrcParser.ParseLrc(elrcCjk);

        Assert.Single(lines);
        Assert.Equal("你好", lines[0].Text);
        Assert.Equal(2, lines[0].Words.Count);
        Assert.False(lines[0].Words[0].TrailingSpace);
    }

    [Fact]
    public void ParseYrc_SkipsJsonHeadersAndParsesWordTimings()
    {
        const string yrc = """
            {"t":0,"c":[{"tx":"Lyricist"}]}
            [1200,800](1200,300,0)neon (1500,500,0)lights
            """;
        var lines = LrcParser.ParseYrc(yrc);

        Assert.Single(lines);
        Assert.Equal(1200, lines[0].StartMs);
        Assert.Equal(2000, lines[0].EndMs);
        Assert.Equal("neon lights", lines[0].Text);
        Assert.Equal(2, lines[0].Words.Count);
        Assert.True(lines[0].Words[0].TrailingSpace);
    }

    [Fact]
    public void PlaybackClock_RespectsPlaybackRateResetAndSnap()
    {
        long fakeTicks = 0;
        var clock = new PlaybackClock(() => fakeTicks, frequencyOverride: 1000);

        clock.UpdateFromMedia(true, 1000, 60_000, DateTimeOffset.MinValue, playbackRate: 1.5);
        fakeTicks = 1000; // 1000ms at 1.5x -> 1000 + 1500 = 2500ms
        Assert.Equal(2500, clock.GetPositionMs(), precision: 1);

        // Reset clears playing state cleanly on track change
        clock.Reset();
        Assert.False(clock.IsPlaying);
        Assert.Equal(0, clock.GetPositionMs(), precision: 1);

        // Large seek snaps immediately
        clock.UpdateFromMedia(true, 20_000, 60_000, DateTimeOffset.MinValue);
        Assert.Equal(20_000, clock.GetPositionMs(), precision: 1);

        // Minor drift (100ms) slews smoothly over 200ms rather than jumping
        clock.UpdateFromMedia(true, 20_100, 60_000, DateTimeOffset.MinValue);
        Assert.InRange(clock.GetPositionMs(), 19_995, 20_005);
        fakeTicks = 1200; // +200ms elapsed -> slew completed -> 20_300ms
        Assert.Equal(20_300, clock.GetPositionMs(), precision: 1);

        // Pause freezes position cleanly
        clock.UpdateFromMedia(false, 20_500, 60_000, DateTimeOffset.MinValue);
        fakeTicks = 5000;
        Assert.Equal(20_500, clock.GetPositionMs(), precision: 1);
    }

    [Fact]
    public void TrackInfo_DefaultStructIsSafeAndEmpty()
    {
        TrackInfo defaultTrack = default;
        Assert.True(defaultTrack.IsEmpty);
        Assert.Equal("|", defaultTrack.NormalizedKey);
        Assert.Equal(TrackInfo.Empty.NormalizedKey, defaultTrack.NormalizedKey);

        var spaced = new TrackInfo("Spotify", "  Night City ", " M83  ", "", 1000, null);
        Assert.False(spaced.IsEmpty);
        Assert.Equal("m83|night city", spaced.NormalizedKey);
    }

    [Fact]
    public void ParseLrc_PreservesUntaggedPrefixWordsBeforeEnhancedTags()
    {
        var singlePrefix = LrcParser.ParseLrc("[00:05.00]hello <00:05.50>world");
        Assert.Single(singlePrefix);
        Assert.Equal("hello world", singlePrefix[0].Text);
        Assert.Equal(2, singlePrefix[0].Words.Count);
        Assert.Equal("hello", singlePrefix[0].Words[0].Text);
        Assert.Equal(5000, singlePrefix[0].Words[0].StartMs);
        Assert.Equal("world", singlePrefix[0].Words[1].Text);
        Assert.Equal(5500, singlePrefix[0].Words[1].StartMs);

        var multiPrefix = LrcParser.ParseLrc("[00:05.00]oh baby <00:06.00>tonight");
        Assert.Equal("oh baby tonight", multiPrefix[0].Text);
        Assert.Equal(3, multiPrefix[0].Words.Count);
        Assert.Equal("oh", multiPrefix[0].Words[0].Text);
        Assert.Equal("baby", multiPrefix[0].Words[1].Text);
        Assert.Equal("tonight", multiPrefix[0].Words[2].Text);
    }

    [Fact]
    public void ParseLrc_MergesMixedAndDualElrcDuetsWithoutCorruptingTokens()
    {
        const string plainThenElrc = """
            [00:10.00]Singer A
            [00:10.00]<00:12.00>Singer <00:12.50>B
            [00:15.00]Next
            """;
        var mixed = LrcParser.ParseLrc(plainThenElrc);
        Assert.Equal(2, mixed.Count);
        Assert.Equal("Singer A / Singer B", mixed[0].Text);
        Assert.Contains(mixed[0].Words, w => w.Text == "Singer");
        Assert.Contains(mixed[0].Words, w => w.Text == "/");
        Assert.Contains(mixed[0].Words, w => w.Text == "B");
        var frameMid = SampleLyrics.EvaluateAt(12_200, true, mixed);
        Assert.Equal(0, frameMid.ActiveLineIndex);
        Assert.True(frameMid.ActiveWordIndex >= 0);

        const string dualElrc = """
            [00:10.00]<00:10.00>hi <00:10.50>there
            [00:10.00]<00:10.00>hey
            [00:15.00]End
            """;
        var dual = LrcParser.ParseLrc(dualElrc);
        Assert.Equal("hi there / hey", dual[0].Text);
        Assert.Equal(["hi", "there", "/", "hey"], dual[0].Words.Select(w => w.Text).ToArray());

        var literalSlash = LrcParser.ParseLrc("[00:05.00]AC / DC");
        Assert.Equal("AC / DC", literalSlash[0].Text);
    }

    [Fact]
    public void ParseLrc_PreservesInputOrderOnEqualTimestamps()
    {
        var input = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"[00:{i % 3:00}.00]line-{i:00}"));
        var parsed = LrcParser.ParseLrc(input);
        // Zero-second group merges distinct simultaneous bodies in deterministic input order
        Assert.StartsWith("line-03 / line-06", parsed[0].Text);
        Assert.StartsWith("line-01 / line-04", parsed[1].Text);
    }
}
