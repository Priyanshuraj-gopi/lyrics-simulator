using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Rendering;

public interface ILyricRenderer
{
    string Id { get; }
    string DisplayName { get; }
    void Render(in LyricFrame frame, SKCanvas canvas, SKSize size, in StyleTheme theme, RenderScratch scratch);
}

public static class SampleLyrics
{
    public static readonly IReadOnlyList<LyricLine> PreviewLines =
    [
        new(0, 3200, "waiting in a car, waiting for a ride in the dark",
        [
            new("waiting", 0, 650),
            new("in", 650, 880),
            new("a", 880, 1050),
            new("car,", 1050, 1550),
            new("waiting", 1550, 2100),
            new("for", 2100, 2320),
            new("a", 2320, 2480),
            new("ride", 2480, 2800),
            new("in", 2800, 2950),
            new("the", 2950, 3080),
            new("dark", 3080, 3200)
        ]),
        new(3200, 6800, "the night city grows and the sodium lights bleed",
        [
            new("the", 3200, 3450),
            new("night", 3450, 3900),
            new("city", 3900, 4400),
            new("grows", 4400, 4950),
            new("and", 4950, 5200),
            new("the", 5200, 5400),
            new("sodium", 5400, 5950),
            new("lights", 5950, 6400),
            new("bleed", 6400, 6800)
        ]),
        new(6800, 10200, "before we forget how to speak",
        [
            new("before", 6800, 7450),
            new("we", 7450, 7800),
            new("forget", 7800, 8600),
            new("how", 8600, 9100),
            new("to", 9100, 9450),
            new("speak", 9450, 10200)
        ])
    ];

    public static LyricFrame EvaluateAt(double positionMs, bool isPlaying = true, IReadOnlyList<LyricLine>? lines = null)
    {
        var list = lines ?? PreviewLines;
        int lineIdx = -1;
        int wordIdx = -1;
        float progress = 0f;

        for (int i = 0; i < list.Count; i++)
        {
            if (positionMs >= list[i].StartMs && positionMs < list[i].EndMs)
            {
                lineIdx = i;
                break;
            }
        }
        if (lineIdx < 0 && list.Count > 0 && positionMs >= list[^1].EndMs)
            lineIdx = list.Count - 1;

        if (lineIdx >= 0)
        {
            var words = list[lineIdx].Words;
            for (int w = 0; w < words.Count; w++)
            {
                bool inWord = w == words.Count - 1
                    ? (positionMs >= words[w].StartMs && positionMs <= words[w].EndMs)
                    : (positionMs >= words[w].StartMs && positionMs < words[w].EndMs);
                if (inWord)
                {
                    wordIdx = w;
                    double dur = Math.Max(1.0, words[w].EndMs - words[w].StartMs);
                    progress = (float)Math.Clamp((positionMs - words[w].StartMs) / dur, 0.0, 1.0);
                    break;
                }
                if (positionMs > words[w].EndMs)
                {
                    wordIdx = w;
                    progress = 1f;
                }
            }
        }

        return new LyricFrame(
            PositionMs: positionMs,
            DurationMs: list.Count > 0 ? list[^1].EndMs : 10200,
            IsPlaying: isPlaying,
            TrackTitle: "Midnight City",
            Artist: "M83",
            ActiveLineIndex: lineIdx,
            ActiveWordIndex: wordIdx,
            ActiveWordProgress: progress,
            Lines: list,
            LoadState: list.Count == 0 ? LyricsLoadState.Idle : LyricsLoadState.Ready);
    }
}
