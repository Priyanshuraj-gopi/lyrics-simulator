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
    private DateTimeOffset _netEaseBlockedUntil = DateTimeOffset.MinValue;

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

    [GeneratedRegex(@"\s*[\(\[](feat\.?|ft\.?|remaster(ed)?|deluxe|explicit|live|radio\s*edit|bonus\s*track|version)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseTagRegex();

    [GeneratedRegex(@"\s+-\s+(remaster(ed)?|live|single|radio\s*edit|deluxe).*$", RegexOptions.IgnoreCase)]
    private static partial Regex DashSuffixRegex();

    public static string NormalizeTitle(string title)
    {
        string s = NoiseTagRegex().Replace(title ?? "", "");
        s = DashSuffixRegex().Replace(s, "");
        return s.Trim();
    }

    public async Task<LyricDocument?> GetLyricsAsync(TrackInfo track, bool bypassCache, bool enableNetEase, CancellationToken ct = default)
    {
        if (track.IsEmpty) return null;

        Directory.CreateDirectory(CacheDirectory);
        string basePath = GetCacheBasePath(track);
        string legacyPath = GetLegacyBasePath(track);
        string lrcPath = basePath + ".lrc";
        string metaPath = basePath + ".meta.json";
        string missPath = basePath + ".miss";

        if (!bypassCache)
        {
            string? existingLrc = File.Exists(lrcPath) ? lrcPath : (File.Exists(legacyPath + ".lrc") ? legacyPath + ".lrc" : null);
            if (existingLrc != null)
            {
                string cached = await File.ReadAllTextAsync(existingLrc, ct);
                var parsed = LrcParser.ParseLrc(cached, track.DurationMs);
                if (parsed.Count > 0)
                    return new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, parsed);
            }

            if (File.Exists(metaPath))
            {
                try
                {
                    var meta = JsonSerializer.Deserialize(await File.ReadAllTextAsync(metaPath, ct), AppJsonContext.Default.TrackMeta);
                    if (meta != null)
                    {
                        if (meta.IsInstrumental)
                            return new LyricDocument(track.NormalizedKey, false, true, LyricsSourceKind.Cache, []);
                        if (!string.IsNullOrWhiteSpace(meta.RawYrc))
                        {
                            var yrcLines = LrcParser.ParseYrc(meta.RawYrc);
                            if (yrcLines.Count > 0)
                                return new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, yrcLines);
                        }
                        if (!string.IsNullOrWhiteSpace(meta.RawPlain))
                        {
                            var plainLines = LrcParser.ParsePlain(meta.RawPlain, track.DurationMs);
                            if (plainLines.Count > 0)
                                return new LyricDocument(track.NormalizedKey, false, false, LyricsSourceKind.Cache, plainLines);
                        }
                    }
                }
                catch { /* Corrupt meta -> refetch cleanly */ }
            }

            if (File.Exists(missPath))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(missPath);
                if (age < NegativeCacheTtl) return null;
                File.Delete(missPath);
            }
        }

        // 1. Optional NetEase .yrc word-level source (circuit-broken)
        if (enableNetEase && DateTimeOffset.UtcNow >= _netEaseBlockedUntil)
        {
            var (yrcDoc, rawYrc) = await TryFetchNetEaseAsync(track, ct);
            if (yrcDoc != null)
            {
                await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(new TrackMeta
                {
                    Source = "netease",
                    DurationSec = track.DurationMs / 1000.0,
                    RawYrc = rawYrc
                }, AppJsonContext.Default.TrackMeta), ct);
                return yrcDoc;
            }
        }

        // 2. Primary: LRCLIB (/api/get -> normalized /api/search)
        var outcome = await TryFetchLrcLibAsync(track, ct);
        if (outcome.Doc != null)
        {
            if (!string.IsNullOrWhiteSpace(outcome.RawLrc))
            {
                await WriteAtomicAsync(lrcPath, outcome.RawLrc, ct);
                await WriteAtomicAsync(metaPath, JsonSerializer.Serialize(new TrackMeta
                {
                    Source = "lrclib",
                    DurationSec = track.DurationMs / 1000.0
                }, AppJsonContext.Default.TrackMeta), ct);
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
            }
            return outcome.Doc;
        }

        // Only write 24h .miss cache on confirmed 404 (never on offline/timeout/5xx)
        if (outcome.ConfirmedNotFound)
            await WriteAtomicAsync(missPath, DateTime.UtcNow.ToString("O"), ct);

        return null;
    }

    private async Task<(LyricDocument? Doc, string? RawLrc, string? RawPlain, bool ConfirmedNotFound)> TryFetchLrcLibAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            string t = Uri.EscapeDataString(track.Title);
            string a = Uri.EscapeDataString(track.Artist);
            string al = Uri.EscapeDataString(track.Album);
            int durSec = (int)Math.Round(track.DurationMs / 1000.0);
            bool saw404 = false;

            if (durSec > 0)
            {
                string getUrl = $"https://lrclib.net/api/get?track_name={t}&artist_name={a}&album_name={al}&duration={durSec}";
                using var resp = await _http.GetAsync(getUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == HttpStatusCode.NotFound) saw404 = true;
                else if (resp.IsSuccessStatusCode)
                {
                    using var json = await ReadBoundedJsonAsync(resp, ct);
                    if (json != null)
                    {
                        var hit = ParseLrcLibItem(json.RootElement, track);
                        if (hit.Doc != null) return (hit.Doc, hit.RawLrc, hit.RawPlain, false);
                    }
                }
            }

            string nt = Uri.EscapeDataString(NormalizeTitle(track.Title));
            string na = Uri.EscapeDataString(NormalizeTitle(track.Artist));
            string searchUrl = $"https://lrclib.net/api/search?track_name={nt}&artist_name={na}";
            using var sResp = await _http.GetAsync(searchUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!sResp.IsSuccessStatusCode)
                return (null, null, null, saw404 && sResp.StatusCode == HttpStatusCode.NotFound);

            using var sJson = await ReadBoundedJsonAsync(sResp, ct);
            if (sJson == null || sJson.RootElement.ValueKind != JsonValueKind.Array)
                return (null, null, null, false);

            JsonElement? best = null;
            double bestScore = double.MaxValue;

            foreach (var item in sJson.RootElement.EnumerateArray())
            {
                bool hasSynced = item.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sl.GetString());
                double itemDur = item.TryGetProperty("duration", out var d) && d.TryGetDouble(out double dv) ? dv : 0;
                double delta = durSec > 0 && itemDur > 0 ? Math.Abs(itemDur - durSec) : 0;
                if (durSec > 0 && delta > 8.0) continue;

                double score = delta + (hasSynced ? 0 : 100);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = item;
                }
            }

            if (best.HasValue)
            {
                var parsed = ParseLrcLibItem(best.Value, track);
                return (parsed.Doc, parsed.RawLrc, parsed.RawPlain, false);
            }

            return (null, null, null, true); // Search succeeded with 0 matching candidates
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return (null, null, null, false); // Transient network / timeout / 5xx -> never poison .miss
        }
    }

    private static (LyricDocument? Doc, string? RawLrc, string? RawPlain) ParseLrcLibItem(JsonElement el, TrackInfo track)
    {
        if (el.TryGetProperty("instrumental", out var inst) && inst.ValueKind == JsonValueKind.True)
            return (new LyricDocument(track.NormalizedKey, false, true, LyricsSourceKind.LrcLib, []), null, null);

        if (el.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
        {
            string? raw = synced.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var lines = LrcParser.ParseLrc(raw, track.DurationMs);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.LrcLib, lines), raw, null);
            }
        }

        if (el.TryGetProperty("plainLyrics", out var plain) && plain.ValueKind == JsonValueKind.String)
        {
            string? rawPlain = plain.GetString();
            if (!string.IsNullOrWhiteSpace(rawPlain))
            {
                var lines = LrcParser.ParsePlain(rawPlain, track.DurationMs);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, false, false, LyricsSourceKind.Plain, lines), null, rawPlain);
            }
        }

        return (null, null, null);
    }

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
                _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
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
                long id = song.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : -1;
                if (id <= 0) continue;

                double songDurMs = song.TryGetProperty("duration", out var durEl) && durEl.TryGetDouble(out double dv) ? dv : 0;
                double delta = track.DurationMs > 0 && songDurMs > 0 ? Math.Abs(songDurMs - track.DurationMs) : 0;
                if (track.DurationMs > 0 && delta > 5000.0) continue;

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
                _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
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
            _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
            return (null, null);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
            return (null, null);
        }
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

    private static string SanitizeFileName(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        Span<char> buf = stackalloc char[value.Length];
        for (int i = 0; i < value.Length; i++)
            buf[i] = Array.IndexOf(invalid, value[i]) >= 0 ? '_' : value[i];
        return new string(buf).Trim();
    }
}
