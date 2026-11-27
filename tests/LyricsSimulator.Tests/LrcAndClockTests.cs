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
    public void ParseLrc_HidesSimultaneousTranslationLinesByDefault_AndMergesWhenEnabled()
    {
        const string bilingual = """
            [00:36.92] yaara, tere sadke, ishq sikha
            [00:36.92] My beloved, I dedicate myself to you, teach me how to love
            [00:39.19] main to aayi jag taj ke, ishq sikha
            """;

        var hidden = LrcParser.ParseLrc(bilingual);
        Assert.Equal(2, hidden.Count);
        Assert.Equal("yaara, tere sadke, ishq sikha", hidden[0].Text);
        Assert.Equal(39190, hidden[0].EndMs);

        // eLRC primary line + plain translation still strips the translation cleanly
        var elrcWithTrans = LrcParser.ParseLrc("[00:10.00]<00:10.00>Hola <00:10.50>mundo\n[00:10.00]Hello world");
        Assert.Single(elrcWithTrans);
        Assert.Equal("Hola mundo", elrcWithTrans[0].Text);

        var merged = LrcParser.ParseLrc(bilingual, includeTranslations: true);
        Assert.Equal("yaara, tere sadke, ishq sikha / My beloved, I dedicate myself to you, teach me how to love", merged[0].Text);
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

        // New track snap clears previous anchor/slew and anchors cleanly on immediate timeline emit
        clock.ResetForNewTrack();
        clock.UpdateFromMedia(true, 350, 180_000, DateTimeOffset.MinValue);
        Assert.True(clock.IsPlaying);
        Assert.Equal(350, clock.GetPositionMs(), precision: 1);

        // Tight deadband (35ms) slews moderate 45ms drift back to exact sync
        clock.UpdateFromMedia(true, 395, 180_000, DateTimeOffset.MinValue);
        fakeTicks = 5250; // +250ms elapsed -> slew completed -> 395 + 250 = 645ms
        Assert.Equal(645, clock.GetPositionMs(), precision: 1);

        // Quantized 1s player jitter (400ms drift < 1200ms snap threshold) slews smoothly instead of snapping
        clock.UpdateFromMedia(true, 1045, 180_000, DateTimeOffset.MinValue);
        Assert.InRange(clock.GetPositionMs(), 640, 650);

        // Stale pause->play resume timestamp (e.g. Apple Music paused 3 mins ago) must NOT jump forward
        var stalePauseTime = DateTimeOffset.UtcNow.AddMinutes(-3);
        clock.UpdateFromMedia(false, 87_000, 180_000, stalePauseTime);
        clock.UpdateFromMedia(true, 87_000, 180_000, stalePauseTime);
        Assert.InRange(clock.GetPositionMs(), 86_990, 87_010);

        // Consecutive 1s-quantized updates track reportedPos + ageMs cleanly with direct slew
        clock.ResetForNewTrack();
        clock.UpdateFromMedia(true, 10_000, 180_000, DateTimeOffset.MinValue);
        fakeTicks += 1000;
        clock.UpdateFromMedia(true, 11_000, 180_000, DateTimeOffset.MinValue);
        fakeTicks += 600; // clock at 11_600
        clock.UpdateFromMedia(true, 12_000, 180_000, DateTimeOffset.MinValue); // +400ms slew (< 500ms snap)
        fakeTicks += 250; // Complete 200ms slew -> 12_000 + 250 = 12_250
        Assert.Equal(12_250, clock.GetPositionMs(), precision: 1);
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
        var parsed = LrcParser.ParseLrc(input, includeTranslations: true);
        // Zero-second group merges distinct simultaneous bodies in deterministic input order
        Assert.StartsWith("line-03 / line-06", parsed[0].Text);
        Assert.StartsWith("line-01 / line-04", parsed[1].Text);
    }

    [Fact]
    public void ParseLrc_HandlesTimestampsWithoutFractionsAndNegativeOffsetClamping()
    {
        const string lrc = """
            [offset:-5000]
            [00:02]clamped early
            [01:05]no fraction
            """;
        var lines = LrcParser.ParseLrc(lrc);
        Assert.Equal(2, lines.Count);
        Assert.Equal(0, lines[0].StartMs);
        Assert.Equal(60_000, lines[1].StartMs);

        Assert.Empty(LrcParser.ParseYrc("not valid yrc\n{json}\n[bad,data]text"));

        // Multi-syllable words get proportionally longer spans than 1-syllable words, and breath gaps compress naturally
        var words = LrcParser.SynthesizeWords("through beautiful", 0, 5000);
        Assert.Equal(2, words.Count);
        Assert.True((words[1].EndMs - words[1].StartMs) > (words[0].EndMs - words[0].StartMs));
        Assert.True(words[^1].EndMs < 5000);
    }
}
