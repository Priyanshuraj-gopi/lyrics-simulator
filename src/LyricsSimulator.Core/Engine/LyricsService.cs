using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LyricsSimulator.Core.Models;

namespace LyricsSimulator.Core.Engine;

public sealed partial class LyricsService : ILyricsService
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan NetEaseBreakerDuration = TimeSpan.FromMinutes(15);

    private readonly HttpClient _http;
    private long _netEaseBlockedUntilUtcTicks;
    private long _kugouBlockedUntilUtcTicks;

    public string CacheDirectory { get; }

    public LyricsService(string? cacheDirectory = null, HttpClient? httpClient = null)
    {
        CacheDirectory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LyricsSimulator",
            "cache");

        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("LyricsSimulator/1.0 (https://github.com/Priyanshuraj-gopi/lyrics-simulator)");
    }

    [GeneratedRegex(@"\s*[\(\[](feat\.?|ft\.?|from\s+[^\)\]]+|remaster(ed)?|deluxe|explicit|live|radio\s*edit|bonus\s*track|original\s+motion\s+picture[^\)\]]*|version)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseTagRegex();

    [GeneratedRegex(@"\s+-\s+(remaster(ed)?|live|single|radio\s*edit|deluxe).*$", RegexOptions.IgnoreCase)]
    private static partial Regex DashSuffixRegex();

    [GeneratedRegex(@"\s*[,&/]\s*|\s+(?:feat\.?|ft\.?|with|x)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistSplitRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        string s = NoiseTagRegex().Replace(title, "");
        s = DashSuffixRegex().Replace(s, "");
        s = MultiSpaceRegex().Replace(s, " ");
        return s.Trim();
    }

    public static string ExtractPrimaryArtist(string? artist)
    {
        string clean = NormalizeTitle(artist);
        if (string.IsNullOrEmpty(clean)) return string.Empty;
        var parts = ArtistSplitRegex().Split(clean);
        return parts.Length > 0 ? parts[0].Trim() : clean;
    }

    public bool IsNetEaseBreakerOpen => DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _netEaseBlockedUntilUtcTicks);

    private void TripNetEaseBreaker() =>
        Interlocked.Exchange(ref _netEaseBlockedUntilUtcTicks, (DateTimeOffset.UtcNow + NetEaseBreakerDuration).UtcTicks);

    public bool IsKugouBreakerOpen => DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _kugouBlockedUntilUtcTicks);

    private void TripKugouBreaker() =>
        Interlocked.Exchange(ref _kugouBlockedUntilUtcTicks, (DateTimeOffset.UtcNow + NetEaseBreakerDuration).UtcTicks);

    public async Task<LyricDocument?> GetLyricsAsync(TrackInfo track, bool bypassCache, bool enableNetEase, CancellationToken ct = default) =>
        (await GetLyricsWithStateAsync(track, bypassCache, enableNetEase, ct)).Doc;

    public async Task<(LyricDocument? Doc, LyricsLoadState State)> GetLyricsWithStateAsync(TrackInfo track, bool bypassCache, bool enableNetEase, CancellationToken ct = default)
    {
        if (track.IsEmpty) return (null, LyricsLoadState.Idle);

        Directory.CreateDirectory(CacheDirectory);
        string basePath = GetCacheBasePath(track);
        string legacyLrcPath = GetLegacyBasePath(track) + ".lrc";
        string lrcPath = basePath + ".lrc";
        string ttmlPath = basePath + ".ttml";
        string metaPath = basePath + ".meta.json";
        string missPath = basePath + ".miss";

        if (!bypassCache)
        {
            TrackMeta? meta = await TryReadMetaAsync(metaPath, ct);
            int savedOffsetMs = meta?.OffsetMs ?? 0;

            // 1. Richness priority: TTML / KRC / NetEase YRC word-level metadata outranks .lrc
            if (meta != null && !string.IsNullOrWhiteSpace(meta.RawTtml))
            {
                var (ttmlLines, hasWords) = LrcParser.ParseTtml(meta.RawTtml);
                if (ttmlLines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, ttmlLines, savedOffsetMs, hasWords ? TimingQuality.ExactWordTiming : TimingQuality.EstimatedWordTiming), LyricsLoadState.Ready);
            }
            if (File.Exists(ttmlPath))
            {
                string rawTtml = await File.ReadAllTextAsync(ttmlPath, ct);
                var (ttmlLines, hasWords) = LrcParser.ParseTtml(rawTtml);
                if (ttmlLines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, ttmlLines, savedOffsetMs, hasWords ? TimingQuality.ExactWordTiming : TimingQuality.EstimatedWordTiming), LyricsLoadState.Ready);
            }
            if (meta != null && !string.IsNullOrWhiteSpace(meta.RawKrc))
            {
                var krcLines = LrcParser.ParseKrc(meta.RawKrc);
                if (krcLines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, krcLines, savedOffsetMs, TimingQuality.ExactWordTiming), LyricsLoadState.Ready);
            }
            if (meta != null && !string.IsNullOrWhiteSpace(meta.RawYrc))
            {
                var yrcLines = LrcParser.ParseYrc(meta.RawYrc);
                if (yrcLines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, yrcLines, savedOffsetMs, TimingQuality.ExactWordTiming), LyricsLoadState.Ready);
            }

            // 2. Bucketed .lrc (user-editable synced sidecar)
            if (File.Exists(lrcPath))
            {
                string cached = await File.ReadAllTextAsync(lrcPath, ct);
                var parsed = LrcParser.ParseLrc(cached, track.DurationMs);
                if (parsed.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, parsed, savedOffsetMs, DetectLrcTimingQuality(cached)), LyricsLoadState.Ready);
            }

            // 3. Bucketed instrumental or plain metadata
            if (meta != null)
            {
                if (meta.IsInstrumental)
                    return (new LyricDocument(track.NormalizedKey, false, true, LyricsSourceKind.Cache, [], savedOffsetMs, TimingQuality.LineOnlyTiming), LyricsLoadState.Instrumental);
                if (!string.IsNullOrWhiteSpace(meta.RawPlain))
                {
                    var plainLines = LrcParser.ParsePlain(meta.RawPlain, track.DurationMs);
                    if (plainLines.Count > 0)
                        return (new LyricDocument(track.NormalizedKey, false, false, LyricsSourceKind.Cache, plainLines, savedOffsetMs, TimingQuality.LineOnlyTiming), LyricsLoadState.Ready);
                }
            }

            // 4. Duration-validated legacy unhashed .lrc (read-only last positive fallback)
            if (File.Exists(legacyLrcPath))
            {
                string legacyCached = await File.ReadAllTextAsync(legacyLrcPath, ct);
                var rawTimingCheck = LrcParser.ParseLrc(legacyCached);
                if (rawTimingCheck.Count > 0 && (track.DurationMs <= 10_000 || rawTimingCheck[^1].StartMs <= track.DurationMs + 5000.0))
                {
                    var parsedLegacy = LrcParser.ParseLrc(legacyCached, track.DurationMs);
                    if (parsedLegacy.Count > 0)
                        return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, parsedLegacy), LyricsLoadState.Ready);
                }
            }

            // 5. Negative cache (.miss)
            if (File.Exists(missPath))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(missPath);
                if (age < NegativeCacheTtl) return (null, LyricsLoadState.NotFound);
                TryDeleteFile(missPath);
            }
        }

        // 1. Tokenless Kugou .krc word-level source (circuit-broken)
        if (track.DurationMs > 1000 && !IsKugouBreakerOpen)
        {
            var (krcDoc, rawKrc) = await TryFetchKugouKrcAsync(track, ct);
            if (krcDoc != null)
            {
                ct.ThrowIfCancellationRequested();
                await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(new TrackMeta
                {
                    Source = "kugou",
                    DurationSec = track.DurationMs / 1000.0,
                    RawKrc = rawKrc
                }, AppJsonContext.Default.TrackMeta), ct);
                TryDeleteFile(lrcPath);
                TryDeleteFile(missPath);
                return (krcDoc, LyricsLoadState.Ready);
            }
        }

        // 2. Optional NetEase .yrc word-level source (circuit-broken)
        if (enableNetEase && !IsNetEaseBreakerOpen)
        {
            var (yrcDoc, rawYrc) = await TryFetchNetEaseAsync(track, ct);
            if (yrcDoc != null)
            {
                ct.ThrowIfCancellationRequested();
                await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(new TrackMeta
                {
                    Source = "netease",
                    DurationSec = track.DurationMs / 1000.0,
                    RawYrc = rawYrc
                }, AppJsonContext.Default.TrackMeta), ct);
                TryDeleteFile(lrcPath);
                TryDeleteFile(missPath);
                return (yrcDoc, LyricsLoadState.Ready);
            }
        }

        // 2. Primary: LRCLIB (/api/get -> normalized /api/search)
        var outcome = await TryFetchLrcLibAsync(track, ct);
        if (outcome.Doc != null)
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(outcome.RawLrc))
            {
                await WriteAtomicAsync(lrcPath, outcome.RawLrc, ct);
                await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(new TrackMeta
                {
                    Source = "lrclib",
                    DurationSec = track.DurationMs / 1000.0
                }, AppJsonContext.Default.TrackMeta), ct);
                TryDeleteFile(missPath);
            }
            else if (outcome.Doc.IsInstrumental || !string.IsNullOrWhiteSpace(outcome.RawPlain))
            {
                await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(new TrackMeta
                {
                    Source = "lrclib",
                    DurationSec = track.DurationMs / 1000.0,
                    IsInstrumental = outcome.Doc.IsInstrumental,
                    RawPlain = outcome.RawPlain
                }, AppJsonContext.Default.TrackMeta), ct);
                TryDeleteFile(lrcPath);
                TryDeleteFile(missPath);
            }
            return (outcome.Doc, outcome.Doc.IsInstrumental ? LyricsLoadState.Instrumental : LyricsLoadState.Ready);
        }

        // Only write 24h .miss (and invalidate stale positive cache on bypassCache) after confirmed 404
        if (outcome.ConfirmedNotFound)
        {
            ct.ThrowIfCancellationRequested();
            if (bypassCache)
            {
                TryDeleteFile(lrcPath);
                TryDeleteFile(metaPath);
            }
            await WriteAtomicAsync(missPath, DateTime.UtcNow.ToString("O"), ct);
            return (null, LyricsLoadState.NotFound);
        }

        return (null, LyricsLoadState.Failed);
    }

    public async Task SaveTrackOffsetAsync(TrackInfo track, int offsetMs, CancellationToken ct = default)
    {
        if (track.IsEmpty) return;
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            string metaPath = GetCacheBasePath(track) + ".meta.json";
            var meta = await TryReadMetaAsync(metaPath, ct) ?? new TrackMeta { DurationSec = track.DurationMs / 1000.0 };
            meta.OffsetMs = offsetMs;
            await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(meta, AppJsonContext.Default.TrackMeta), ct);
        }
        catch { }
    }

    private static async Task<TrackMeta?> TryReadMetaAsync(string metaPath, CancellationToken ct)
    {
        if (!File.Exists(metaPath)) return null;
        try
        {
            return JsonSerializer.Deserialize(await File.ReadAllTextAsync(metaPath, ct), AppJsonContext.Default.TrackMeta);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private async Task<(LyricDocument? Doc, string? RawLrc, string? RawPlain, bool ConfirmedNotFound)> TryFetchLrcLibAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            string title = track.Title ?? string.Empty;
            string artist = track.Artist ?? string.Empty;
            string album = track.Album ?? string.Empty;
            string t = Uri.EscapeDataString(title);
            string a = Uri.EscapeDataString(artist);
            string al = Uri.EscapeDataString(album);
            int durSec = (int)Math.Round(track.DurationMs / 1000.0);

            if (durSec > 0)
            {
                string getUrl = $"https://lrclib.net/api/get?track_name={t}&artist_name={a}&album_name={al}&duration={durSec}";
                using var resp = await _http.GetAsync(getUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var json = await ReadBoundedJsonAsync(resp, ct);
                    if (json != null)
                    {
                        var hit = ParseLrcLibItem(json.RootElement, track);
                        if (hit.Doc != null) return (hit.Doc, hit.RawLrc, hit.RawPlain, false);
                    }
                }
            }

            string normTitle = NormalizeTitle(title);
            string normArtist = NormalizeTitle(artist);
            string primaryArtist = ExtractPrimaryArtist(artist);
            string nt = Uri.EscapeDataString(normTitle);
            string na = Uri.EscapeDataString(string.IsNullOrEmpty(primaryArtist) ? normArtist : primaryArtist);

            string[] searchUrls = string.IsNullOrEmpty(na)
                ? [$"https://lrclib.net/api/search?track_name={nt}"]
                : [
                    $"https://lrclib.net/api/search?track_name={nt}&artist_name={na}",
                    $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{normTitle} {primaryArtist}")}"
                  ];

            bool sawConfirmedSearchMiss = false;
            foreach (string searchUrl in searchUrls)
            {
                using var sResp = await _http.GetAsync(searchUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!sResp.IsSuccessStatusCode)
                {
                    if (sResp.StatusCode == HttpStatusCode.NotFound) sawConfirmedSearchMiss = true;
                    continue;
                }

                using var sJson = await ReadBoundedJsonAsync(sResp, ct);
                if (sJson == null || sJson.RootElement.ValueKind != JsonValueKind.Array)
                    continue;

                sawConfirmedSearchMiss = true;

                JsonElement? best = null;
                double bestScore = double.MaxValue;

                foreach (var item in sJson.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string? itemTitle = item.TryGetProperty("trackName", out var tn) && tn.ValueKind == JsonValueKind.String ? tn.GetString() : null;
                    string? itemArtist = item.TryGetProperty("artistName", out var an) && an.ValueKind == JsonValueKind.String ? an.GetString() : null;
                    if (!IsMetadataCompatible(normTitle, itemTitle) || (!string.IsNullOrEmpty(normArtist) && !IsArtistCompatible(normArtist, itemArtist)))
                        continue;

                    string? syncedRaw = item.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == JsonValueKind.String ? sl.GetString() : null;
                    bool hasSynced = !string.IsNullOrWhiteSpace(syncedRaw);
                    bool hasWordTags = hasSynced && syncedRaw!.Contains('<') && syncedRaw.Contains('>');
                    bool isInst = item.TryGetProperty("instrumental", out var ie) && ie.ValueKind == JsonValueKind.True;
                    double itemDur = item.TryGetProperty("duration", out var d) && d.TryGetDouble(out double dv) ? dv : 0;
                    double delta = durSec > 0 && itemDur > 0 ? Math.Abs(itemDur - durSec) : (durSec > 0 ? 6.0 : 0);
                    if (durSec > 0 && itemDur > 0 && delta > 8.0) continue;

                    double exactBonus = string.Equals(NormalizeTitle(itemTitle), normTitle, StringComparison.OrdinalIgnoreCase) ? 0 : 12.0;
                    double kindPenalty = hasSynced ? (hasWordTags ? -8.0 : 0.0) : (isInst ? 50.0 : 100.0);
                    double score = delta + exactBonus + kindPenalty;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = item;
                    }
                }

                if (best.HasValue)
                {
                    var parsed = ParseLrcLibItem(best.Value, track);
                    if (parsed.Doc != null)
                        return (parsed.Doc, parsed.RawLrc, parsed.RawPlain, false);
                }
            }

            return (null, null, null, sawConfirmedSearchMiss);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return (null, null, null, false);
        }
    }

    private static bool IsMetadataCompatible(string expectedNorm, string? candidateRaw)
    {
        if (string.IsNullOrEmpty(expectedNorm) || string.IsNullOrEmpty(candidateRaw)) return true;
        string cand = NormalizeTitle(candidateRaw);
        if (string.IsNullOrEmpty(cand)) return true;
        return cand.Contains(expectedNorm, StringComparison.OrdinalIgnoreCase)
            || expectedNorm.Contains(cand, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsArtistCompatible(string expectedNorm, string? candidateRaw)
    {
        if (IsMetadataCompatible(expectedNorm, candidateRaw)) return true;
        string expectedPrimary = ExtractPrimaryArtist(expectedNorm);
        string candPrimary = ExtractPrimaryArtist(candidateRaw);
        if (string.IsNullOrEmpty(expectedPrimary) || string.IsNullOrEmpty(candPrimary)) return true;
        return candPrimary.Contains(expectedPrimary, StringComparison.OrdinalIgnoreCase)
            || expectedPrimary.Contains(candPrimary, StringComparison.OrdinalIgnoreCase);
    }

    private static (LyricDocument? Doc, string? RawLrc, string? RawPlain) ParseLrcLibItem(JsonElement el, TrackInfo track)
    {
        if (el.TryGetProperty("instrumental", out var inst) && inst.ValueKind == JsonValueKind.True)
            return (new LyricDocument(track.NormalizedKey, false, true, LyricsSourceKind.LrcLib, [], 0, TimingQuality.LineOnlyTiming), null, null);

        if (el.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
        {
            string? raw = synced.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var lines = LrcParser.ParseLrc(raw, track.DurationMs);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.LrcLib, lines, 0, DetectLrcTimingQuality(raw)), raw, null);
            }
        }

        if (el.TryGetProperty("plainLyrics", out var plain) && plain.ValueKind == JsonValueKind.String)
        {
            string? rawPlain = plain.GetString();
            if (!string.IsNullOrWhiteSpace(rawPlain))
            {
                var lines = LrcParser.ParsePlain(rawPlain, track.DurationMs);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, false, false, LyricsSourceKind.Plain, lines, 0, TimingQuality.LineOnlyTiming), null, rawPlain);
            }
        }

        return (null, null, null);
    }

    public static TimingQuality DetectLrcTimingQuality(string rawLrc) =>
        !string.IsNullOrEmpty(rawLrc) && EnhancedTagDetectRegex().IsMatch(rawLrc)
            ? TimingQuality.ExactWordTiming
            : TimingQuality.EstimatedWordTiming;

    [GeneratedRegex(@"<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>")]
    private static partial Regex EnhancedTagDetectRegex();

    private async Task<(LyricDocument? Doc, string? RawYrc)> TryFetchNetEaseAsync(TrackInfo track, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(3500));

        try
        {
            string normTitle = NormalizeTitle(track.Title);
            string normArtist = NormalizeTitle(track.Artist);
            string q = Uri.EscapeDataString($"{normArtist} {normTitle}");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/search/get/web?s={q}&type=1&limit=5");
            req.Headers.Referrer = new Uri("https://music.163.com/");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests || !resp.IsSuccessStatusCode)
            {
                TripNetEaseBreaker();
                return (null, null);
            }

            using var searchJson = await ReadBoundedJsonAsync(resp, cts.Token);
            if (searchJson == null ||
                !searchJson.RootElement.TryGetProperty("result", out var res) ||
                !res.TryGetProperty("songs", out var songs) ||
                songs.ValueKind != JsonValueKind.Array ||
                songs.GetArrayLength() == 0)
                return (null, null);

            long matchedId = -1;
            double bestDelta = double.MaxValue;
            foreach (var song in songs.EnumerateArray())
            {
                if (!TryReadPositiveInt64(song, "id", out long id)) continue;

                double songDurMs = song.TryGetProperty("duration", out var durEl) && durEl.TryGetDouble(out double dv) ? dv : 0;
                double delta = track.DurationMs > 0 && songDurMs > 0 ? Math.Abs(songDurMs - track.DurationMs) : 0;
                if (track.DurationMs > 0 && songDurMs > 0 && delta > 5000.0) continue;

                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    matchedId = id;
                }
            }

            if (matchedId <= 0) return (null, null);

            using var lyrReq = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/song/lyric?id={matchedId}&lv=1&tv=1&yv=1");
            lyrReq.Headers.Referrer = new Uri("https://music.163.com/");

            using var lyrResp = await _http.SendAsync(lyrReq, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!lyrResp.IsSuccessStatusCode)
            {
                TripNetEaseBreaker();
                return (null, null);
            }

            using var lyrJson = await ReadBoundedJsonAsync(lyrResp, cts.Token);
            if (lyrJson != null &&
                lyrJson.RootElement.TryGetProperty("yrc", out var yrcObj) &&
                yrcObj.TryGetProperty("lyric", out var yrcStr) &&
                yrcStr.ValueKind == JsonValueKind.String)
            {
                string rawYrc = yrcStr.GetString() ?? "";
                var lines = LrcParser.ParseYrc(rawYrc);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.NetEaseYrc, lines), rawYrc);
            }

            return (null, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TripNetEaseBreaker();
            return (null, null);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            TripNetEaseBreaker();
            return (null, null);
        }
    }

    private async Task<(LyricDocument? Doc, string? RawKrc)> TryFetchKugouKrcAsync(TrackInfo track, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(2800));

        try
        {
            string normTitle = NormalizeTitle(track.Title);
            string normArtist = NormalizeTitle(track.Artist);
            string primaryArtist = ExtractPrimaryArtist(track.Artist);
            string kw = Uri.EscapeDataString(string.IsNullOrEmpty(primaryArtist) ? normTitle : $"{normTitle} {primaryArtist}");
            long durMs = (long)Math.Round(track.DurationMs);

            using var searchResp = await _http.GetAsync(
                $"https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword={kw}&duration={durMs}",
                HttpCompletionOption.ResponseHeadersRead,
                cts.Token);
            if (searchResp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                TripKugouBreaker();
                return (null, null);
            }
            if (!searchResp.IsSuccessStatusCode) return (null, null);

            using var searchJson = await ReadBoundedJsonAsync(searchResp, cts.Token);
            if (searchJson == null ||
                !searchJson.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array)
                return (null, null);

            string? bestId = null;
            string? bestKey = null;
            double bestDelta = double.MaxValue;

            foreach (var cand in candidates.EnumerateArray())
            {
                if (cand.ValueKind != JsonValueKind.Object) continue;
                string? id = cand.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
                string? key = cand.TryGetProperty("accesskey", out var keyEl) && keyEl.ValueKind == JsonValueKind.String ? keyEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(key)) continue;

                string? song = cand.TryGetProperty("song", out var sEl) && sEl.ValueKind == JsonValueKind.String ? sEl.GetString() : null;
                string? singer = cand.TryGetProperty("singer", out var sgEl) && sgEl.ValueKind == JsonValueKind.String ? sgEl.GetString() : null;
                if (!IsMetadataCompatible(normTitle, song) || (!string.IsNullOrEmpty(normArtist) && !IsArtistCompatible(normArtist, singer)))
                    continue;

                double candDur = cand.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out double dv) ? dv : 0;
                double delta = candDur > 0 ? Math.Abs(candDur - track.DurationMs) : 4000.0;
                if (candDur > 0 && delta > 8000.0) continue;

                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    bestId = id;
                    bestKey = key;
                }
            }

            if (bestId == null || bestKey == null) return (null, null);

            using var dlResp = await _http.GetAsync(
                $"https://lyrics.kugou.com/download?ver=1&client=pc&id={Uri.EscapeDataString(bestId)}&accesskey={Uri.EscapeDataString(bestKey)}&fmt=krc&charset=utf8",
                HttpCompletionOption.ResponseHeadersRead,
                cts.Token);
            if (!dlResp.IsSuccessStatusCode) return (null, null);

            using var dlJson = await ReadBoundedJsonAsync(dlResp, cts.Token);
            if (dlJson == null ||
                !dlJson.RootElement.TryGetProperty("content", out var contentEl) ||
                contentEl.ValueKind != JsonValueKind.String)
                return (null, null);

            string? b64 = contentEl.GetString();
            if (string.IsNullOrWhiteSpace(b64)) return (null, null);

            byte[] encrypted = Convert.FromBase64String(b64);
            string? rawKrc = LrcParser.DecodeKrcBytes(encrypted);
            if (string.IsNullOrWhiteSpace(rawKrc)) return (null, null);

            var lines = LrcParser.ParseKrc(rawKrc);
            if (lines.Count == 0) return (null, null);

            return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.KugouKrc, lines, 0, TimingQuality.ExactWordTiming), rawKrc);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TripKugouBreaker();
            return (null, null);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return (null, null);
        }
    }

    private static bool TryReadPositiveInt64(JsonElement obj, string propName, out long id)
    {
        id = -1;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propName, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number) return el.TryGetInt64(out id) && id > 0;
        if (el.ValueKind == JsonValueKind.String)
            return long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0;
        return false;
    }

    private static async Task<JsonDocument?> ReadBoundedJsonAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.Content.Headers.ContentLength > MaxResponseBytes) return null;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        byte[] buf = new byte[8192];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            total += read;
            if (total > MaxResponseBytes) return null;
            ms.Write(buf, 0, read);
        }
        ms.Position = 0;
        return JsonDocument.Parse(ms);
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken ct)
    {
        string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tmp, content, ct);
        File.Move(tmp, path, overwrite: true);
    }

    private string GetCacheBasePath(TrackInfo track)
    {
        int durBucket = (int)Math.Round(track.DurationMs / 5000.0);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{track.NormalizedKey}|{durBucket}")))[..8].ToLowerInvariant();
        string safePrefix = $"{SanitizeFileName(track.Artist)} - {SanitizeFileName(track.Title)}";
        if (safePrefix.Length > 70) safePrefix = safePrefix[..70];
        if (string.IsNullOrWhiteSpace(safePrefix.Trim('-', ' ', '_'))) safePrefix = "track";
        return Path.Combine(CacheDirectory, $"{safePrefix} [{hash}]");
    }

    private string GetLegacyBasePath(TrackInfo track)
    {
        string name = $"{SanitizeFileName(track.Artist)} - {SanitizeFileName(track.Title)}";
        if (name.Length > 100) name = name[..100];
        return Path.Combine(CacheDirectory, name);
    }

    private static string SanitizeFileName(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        string trimmed = value.Length > 120 ? value[..120] : value;
        char[] invalid = Path.GetInvalidFileNameChars();
        Span<char> buf = stackalloc char[trimmed.Length];
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            buf[i] = Array.IndexOf(invalid, c) >= 0 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : c;
        }
        return new string(buf).Trim();
    }
}
