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
    public void ParseLrc_ParsesEnhancedWordTags()
    {
        const string elrc = "[00:05.00]<00:05.00>night <00:05.50>city";
        var lines = LrcParser.ParseLrc(elrc);

        Assert.Single(lines);
        Assert.Equal("night city", lines[0].Text);
        Assert.Equal(2, lines[0].Words.Count);
        Assert.Equal(5000, lines[0].Words[0].StartMs);
        Assert.Equal(5500, lines[0].Words[1].StartMs);
    }

    [Fact]
    public void ParseYrc_ParsesNetEaseWordTimings()
    {
        const string yrc = "[1200,800](1200,300,0)neon (1500,500,0)lights";
        var lines = LrcParser.ParseYrc(yrc);

        Assert.Single(lines);
        Assert.Equal(1200, lines[0].StartMs);
        Assert.Equal(2000, lines[0].EndMs);
        Assert.Equal(2, lines[0].Words.Count);
        Assert.Equal("neon", lines[0].Words[0].Text);
        Assert.Equal(1500, lines[0].Words[1].StartMs);
    }

    [Fact]
    public void PlaybackClock_InterpolatesDeadbandSlewsAndSnaps()
    {
        long fakeTicks = 0;
        var clock = new PlaybackClock(() => fakeTicks, frequencyOverride: 1000); // 1 tick = 1 ms

        clock.UpdateFromMedia(true, 1000, 60_000, DateTimeOffset.MinValue);
        fakeTicks = 500;
        Assert.Equal(1500, clock.GetPositionMs(), precision: 1);

        // Minor drift (100 ms) -> slews smoothly over 200 ms rather than jumping instantly
        clock.UpdateFromMedia(true, 1600, 60_000, DateTimeOffset.MinValue);
        Assert.InRange(clock.GetPositionMs(), 1495, 1505);
        fakeTicks = 700; // +200ms elapsed + slew finished -> ~1800ms
        Assert.Equal(1800, clock.GetPositionMs(), precision: 1);

        // Large seek (>350 ms) -> snaps immediately
        clock.UpdateFromMedia(true, 20_000, 60_000, DateTimeOffset.MinValue);
        Assert.Equal(20_000, clock.GetPositionMs(), precision: 1);

        // Pause freezes position
        clock.UpdateFromMedia(false, 20_500, 60_000, DateTimeOffset.MinValue);
        fakeTicks = 5000;
        Assert.Equal(20_500, clock.GetPositionMs(), precision: 1);
    }
}
