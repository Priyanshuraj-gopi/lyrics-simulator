using LyricsSimulator.Core.Engine;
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
    }
}
