using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LyricsSimulator.Core.Models;

namespace LyricsSimulator.Core.Engine;

public static partial class LrcParser
{
    private const double MaxLineActiveMs = 8000.0;

    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex LineTagRegex();

    [GeneratedRegex(@"\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetTagRegex();

    [GeneratedRegex(@"<(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?>([^<\r\n]*)")]
    private static partial Regex EnhancedWordRegex();

    [GeneratedRegex(@"^\[(\d+),(\d+)\](.+)$")]
    private static partial Regex YrcLineRegex();

    [GeneratedRegex(@"\((\d+),(\d+),\d+\)([^\(]*)")]
    private static partial Regex YrcWordRegex();

    public static IReadOnlyList<LyricLine> ParseLrc(string raw, double fallbackDurationMs = 0, bool includeTranslations = false)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        int globalOffsetMs = 0;
        var offsetMatch = OffsetTagRegex().Match(raw);
        if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out int parsedOffset))
            globalOffsetMs = parsedOffset;

        var entries = new List<(double StartMs, int Order, string Body)>();

        foreach (string rawLine in raw.TrimStart('\uFEFF').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;

            var matches = LineTagRegex().Matches(line);
            if (matches.Count == 0) continue;

            int lastEnd = matches[^1].Index + matches[^1].Length;
            string body = line[lastEnd..].Trim();

            foreach (Match m in matches)
            {
                double ts = ParseTimestampMs(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) + globalOffsetMs;
                entries.Add((Math.Max(0, ts), entries.Count, body));
            }
        }

        if (entries.Count == 0) return [];
        entries.Sort((a, b) =>
        {
            int cmp = a.StartMs.CompareTo(b.StartMs);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        // Group simultaneous duet/translation timestamps (preserving source order) before parsing tokens
        var groups = new List<(double StartMs, List<string> Bodies)>(entries.Count);
        foreach (var e in entries)
        {
            if (groups.Count > 0 && Math.Abs(groups[^1].StartMs - e.StartMs) <= 50.0)
            {
                if (!string.IsNullOrWhiteSpace(e.Body) && !groups[^1].Bodies.Contains(e.Body, StringComparer.Ordinal))
                    groups[^1].Bodies.Add(e.Body);
            }
            else
            {
                var bodies = new List<string>(2);
                if (!string.IsNullOrWhiteSpace(e.Body))
                    bodies.Add(e.Body);
                groups.Add((e.StartMs, bodies));
            }
        }

        var result = new List<LyricLine>(groups.Count);
        for (int i = 0; i < groups.Count; i++)
        {
            double start = groups[i].StartMs;
            double nextStart = i + 1 < groups.Count
                ? groups[i + 1].StartMs
                : (fallbackDurationMs > start ? fallbackDurationMs : start + 4000.0);
            double end = Math.Max(start + 200.0, nextStart);
            var bodies = groups[i].Bodies;

            if (bodies.Count == 0)
            {
                result.Add(new LyricLine(start, end, string.Empty, []));
                continue;
            }

            if (bodies.Count == 1)
            {
                var (text, words, _) = ParseLrcBody(bodies[0], start, end, globalOffsetMs);
                result.Add(new LyricLine(start, end, text, words));
                continue;
            }

            // Parse each simultaneous line independently first; drop untagged secondary translation lines unless requested
            var parsedParts = new List<(string Text, List<WordSpan> Words, bool HasElrc)>(bodies.Count);
            bool anyElrc = false;
            foreach (string partBody in bodies)
            {
                var parsed = ParseLrcBody(partBody, start, end, globalOffsetMs);
                if (string.IsNullOrWhiteSpace(parsed.Text)) continue;
                if (parsedParts.Count > 0 && !includeTranslations && !parsed.HasElrc)
                    continue;
                anyElrc |= parsed.HasElrc;
                parsedParts.Add(parsed);
            }

            if (parsedParts.Count == 0)
            {
                result.Add(new LyricLine(start, end, string.Empty, []));
                continue;
            }

            if (parsedParts.Count == 1)
            {
                result.Add(new LyricLine(start, end, parsedParts[0].Text, parsedParts[0].Words));
                continue;
            }

            string mergedText = string.Join(" / ", parsedParts.Select(p => p.Text));
            if (!anyElrc)
            {
                result.Add(new LyricLine(start, end, mergedText, SynthesizeWords(mergedText, start, end)));
                continue;
            }

            var mergedWords = new List<WordSpan>(parsedParts.Sum(p => p.Words.Count) + parsedParts.Count);
            for (int p = 0; p < parsedParts.Count; p++)
            {
                var part = parsedParts[p];
                if (p > 0 && mergedWords.Count > 0)
                {
                    mergedWords[^1] = mergedWords[^1] with { TrailingSpace = true };
                    double sepTime = mergedWords[^1].EndMs;
                    mergedWords.Add(new WordSpan("/", sepTime, sepTime, TrailingSpace: true));
                }

                // Bound an untagged singer before a later eLRC singer so EvaluateAt sweeps both sequentially
                if (!part.HasElrc && p + 1 < parsedParts.Count && parsedParts[p + 1].Words.Count > 0 && parsedParts[p + 1].Words[0].StartMs > start + 150.0)
                {
                    double capEnd = Math.Min(end, parsedParts[p + 1].Words[0].StartMs);
                    mergedWords.AddRange(SynthesizeWords(part.Text, start, capEnd));
                }
                else
                {
                    mergedWords.AddRange(part.Words);
                }
            }

            result.Add(new LyricLine(start, end, mergedText, mergedWords));
        }

        return result;
    }

    private static (string Text, List<WordSpan> Words, bool HasElrc) ParseLrcBody(string body, double start, double end, int globalOffsetMs)
    {
        var eMatches = EnhancedWordRegex().Matches(body);
        if (eMatches.Count == 0)
            return (body, [.. SynthesizeWords(body, start, end)], false);

        var words = new List<WordSpan>(eMatches.Count + 4);
        int firstIdx = eMatches[0].Index;
        if (firstIdx > 0)
        {
            string rawPrefix = body[..firstIdx];
            string trimmedPrefix = rawPrefix.Trim();
            if (trimmedPrefix.Length > 0)
            {
                double firstTagStart = Math.Max(start, ParseTimestampMs(eMatches[0].Groups[1].Value, eMatches[0].Groups[2].Value, eMatches[0].Groups[3].Value) + globalOffsetMs);
                double prefixEnd = firstTagStart > start ? Math.Min(end, firstTagStart) : Math.Min(end, start + 250.0);
                var prefixWords = SynthesizeWords(trimmedPrefix, start, prefixEnd);
                if (prefixWords.Count > 0)
                {
                    words.AddRange(prefixWords);
                    words[^1] = words[^1] with { TrailingSpace = char.IsWhiteSpace(rawPrefix[^1]) };
                }
            }
        }

        for (int w = 0; w < eMatches.Count; w++)
        {
            var wm = eMatches[w];
            double wStart = Math.Max(start, ParseTimestampMs(wm.Groups[1].Value, wm.Groups[2].Value, wm.Groups[3].Value) + globalOffsetMs);
            double rawEnd = w + 1 < eMatches.Count
                ? Math.Max(wStart + 40.0, ParseTimestampMs(eMatches[w + 1].Groups[1].Value, eMatches[w + 1].Groups[2].Value, eMatches[w + 1].Groups[3].Value) + globalOffsetMs)
                : Math.Max(wStart + 40.0, end);
            double wEnd = Math.Max(wStart + 40.0, Math.Min(end, rawEnd));

            string rawToken = wm.Groups[4].Value;
            bool hasSpace = rawToken.Length > 0 && char.IsWhiteSpace(rawToken[^1]);
            string token = rawToken.Trim();
            if (token.Length == 0) continue;

            if (token.Contains(' '))
            {
                var split = SynthesizeWords(token, wStart, wEnd);
                if (split.Count > 0)
                {
                    words.AddRange(split);
                    words[^1] = words[^1] with { TrailingSpace = hasSpace && w < eMatches.Count - 1 };
                }
            }
            else
            {
                words.Add(new WordSpan(token, wStart, wEnd, hasSpace && w < eMatches.Count - 1));
            }
        }

        string reconstructed = JoinWords(words);
        return (string.IsNullOrEmpty(reconstructed) ? body : reconstructed, words, true);
    }

    public static IReadOnlyList<LyricLine> ParseYrc(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var result = new List<LyricLine>();
        foreach (string rawLine in raw.TrimStart('\uFEFF').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '{') continue; // Skip YRC JSON credit header lines
            var lm = YrcLineRegex().Match(line);
            if (!lm.Success) continue;

            double start = double.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture);
            double dur = Math.Max(100.0, double.Parse(lm.Groups[2].Value, CultureInfo.InvariantCulture));
            string body = lm.Groups[3].Value;

            var matches = YrcWordRegex().Matches(body);
            var words = new List<WordSpan>(matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                var wm = matches[i];
                double wStart = double.Parse(wm.Groups[1].Value, CultureInfo.InvariantCulture);
                double wDur = Math.Max(30.0, double.Parse(wm.Groups[2].Value, CultureInfo.InvariantCulture));
                string rawToken = wm.Groups[3].Value;
                bool hasSpace = rawToken.Length > 0 && char.IsWhiteSpace(rawToken[^1]);
                string token = rawToken.Trim();
                if (token.Length > 0)
                    words.Add(new WordSpan(token, wStart, wStart + wDur, hasSpace && i < matches.Count - 1));
            }

            if (words.Count > 0)
                result.Add(new LyricLine(start, start + dur, JoinWords(words), words));
        }

        return result;
    }

    public static IReadOnlyList<LyricLine> ParsePlain(string plainText, double durationMs)
    {
        if (string.IsNullOrWhiteSpace(plainText)) return [];
        string[] lines = plainText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return [];

        double total = durationMs > 5000 ? durationMs : lines.Length * 3500.0;
        double step = total / lines.Length;
        var result = new List<LyricLine>(lines.Length);

        for (int i = 0; i < lines.Length; i++)
        {
            double start = i * step;
            double end = (i + 1) * step;
            result.Add(new LyricLine(start, end, lines[i], SynthesizeWords(lines[i], start, end)));
        }

        return result;
    }

    public static IReadOnlyList<WordSpan> SynthesizeWords(string text, double lineStartMs, double lineEndMs)
    {
        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return [];

        double rawGap = Math.Max(150.0, lineEndMs - lineStartMs);
        double span = Math.Clamp(rawGap, 150.0, MaxLineActiveMs);
        double[] weights = new double[tokens.Length];
        double totalWeight = 0;
        int totalSyllables = 0;
        double totalPauseUnits = 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            int syl = CountSyllables(t);
            double pause = t.EndsWith(',') || t.EndsWith(';') || t.EndsWith(':') ? 0.65
                : (t.EndsWith('.') || t.EndsWith('!') || t.EndsWith('?') || t.EndsWith(')') ? 1.1 : 0.0);
            weights[i] = syl + pause;
            totalWeight += weights[i];
            totalSyllables += syl;
            totalPauseUnits += pause;
        }

        // Compress trailing breath/instrumental gaps on normal lines so word highlights finish with the vocal
        if (rawGap > 1800.0 && rawGap <= 12_000.0)
        {
            double naturalVocalMs = Math.Max(900.0, totalSyllables * 310.0 + totalPauseUnits * 220.0);
            if (naturalVocalMs < span)
                span = Math.Max(naturalVocalMs, span * 0.70);
        }

        var words = new List<WordSpan>(tokens.Length);
        double cursor = lineStartMs;
        for (int i = 0; i < tokens.Length; i++)
        {
            double wDur = span * (weights[i] / totalWeight);
            double wEnd = cursor + wDur;
            words.Add(new WordSpan(tokens[i], cursor, wEnd, TrailingSpace: i < tokens.Length - 1));
            cursor = wEnd;
        }

        return words;
    }

    private static int CountSyllables(string token)
    {
        int vowels = 0;
        bool prevVowel = false;
        int cjkCount = 0;
        foreach (char ch in token)
        {
            if (ch >= 0x4E00 && ch <= 0x9FFF) { cjkCount++; continue; }
            char c = char.ToLowerInvariant(ch);
            bool isVowel = c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';
            if (isVowel && !prevVowel) vowels++;
            prevVowel = isVowel;
        }
        if (cjkCount > 0) return Math.Max(1, cjkCount + vowels);
        if (token.Length > 2 && token.EndsWith("e", StringComparison.OrdinalIgnoreCase) && vowels > 1)
            vowels--;
        return Math.Max(1, vowels);
    }

    private static string JoinWords(IReadOnlyList<WordSpan> words)
    {
        if (words.Count == 0) return string.Empty;
        var sb = new StringBuilder(words.Count * 6);
        for (int i = 0; i < words.Count; i++)
        {
            sb.Append(words[i].Text);
            if (words[i].TrailingSpace && i < words.Count - 1)
                sb.Append(' ');
        }
        return sb.ToString();
    }

    private static double ParseTimestampMs(string minStr, string secStr, string fracStr)
    {
        int min = int.Parse(minStr, CultureInfo.InvariantCulture);
        int sec = int.Parse(secStr, CultureInfo.InvariantCulture);
        int ms = 0;
        if (fracStr.Length == 1) ms = int.Parse(fracStr, CultureInfo.InvariantCulture) * 100;
        else if (fracStr.Length == 2) ms = int.Parse(fracStr, CultureInfo.InvariantCulture) * 10;
        else if (fracStr.Length == 3) ms = int.Parse(fracStr, CultureInfo.InvariantCulture);
        return (min * 60.0 + sec) * 1000.0 + ms;
    }
}
