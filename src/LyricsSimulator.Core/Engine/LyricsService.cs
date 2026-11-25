using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using LyricsSimulator.Core.Models;

namespace LyricsSimulator.Core.Engine;

public sealed partial class LyricsService : ILyricsService
{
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
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("LyricsSimulator/1.0 (local-desktop)");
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
        string lrcPath = basePath + ".lrc";
        string missPath = basePath + ".miss";

        if (!bypassCache)
        {
            if (File.Exists(lrcPath))
            {
                string cached = await File.ReadAllTextAsync(lrcPath, ct);
                var parsed = LrcParser.ParseLrc(cached, track.DurationMs);
                if (parsed.Count > 0)
                    return new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.Cache, parsed);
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
            var yrcDoc = await TryFetchNetEaseAsync(track, ct);
            if (yrcDoc != null) return yrcDoc;
        }

        // 2. Primary: LRCLIB (/api/get -> normalized /api/search)
        var (doc, rawSynced) = await TryFetchLrcLibAsync(track, ct);
        if (doc != null)
        {
            if (!string.IsNullOrWhiteSpace(rawSynced))
            {
                await File.WriteAllTextAsync(lrcPath, rawSynced, ct);
                var meta = new TrackMeta { Source = "lrclib", DurationSec = track.DurationMs / 1000.0 };
                await File.WriteAllTextAsync(basePath + ".meta.json", JsonSerializer.Serialize(meta, AppJsonContext.Default.TrackMeta), ct);
            }
            return doc;
        }

        // Negative cache to avoid repeating 404s on podcasts/instrumentals
        await File.WriteAllTextAsync(missPath, DateTime.UtcNow.ToString("O"), ct);
        return null;
    }

    private async Task<(LyricDocument? Doc, string? RawLrc)> TryFetchLrcLibAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            string t = Uri.EscapeDataString(track.Title);
            string a = Uri.EscapeDataString(track.Artist);
            string al = Uri.EscapeDataString(track.Album);
            int durSec = (int)Math.Round(track.DurationMs / 1000.0);

            if (durSec > 0)
            {
                string getUrl = $"https://lrclib.net/api/get?track_name={t}&artist_name={a}&album_name={al}&duration={durSec}";
                using var resp = await _http.GetAsync(getUrl, ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var json = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync(ct));
                    var hit = ParseLrcLibItem(json.RootElement, track);
                    if (hit.Doc != null) return hit;
                }
            }

            string nt = Uri.EscapeDataString(NormalizeTitle(track.Title));
            string na = Uri.EscapeDataString(NormalizeTitle(track.Artist));
            string searchUrl = $"https://lrclib.net/api/search?track_name={nt}&artist_name={na}";
            using var sResp = await _http.GetAsync(searchUrl, ct);
            if (!sResp.IsSuccessStatusCode) return (null, null);

            using var sJson = JsonDocument.Parse(await sResp.Content.ReadAsStreamAsync(ct));
            if (sJson.RootElement.ValueKind != JsonValueKind.Array) return (null, null);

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

            return best.HasValue ? ParseLrcLibItem(best.Value, track) : (null, null);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return (null, null);
        }
    }

    private static (LyricDocument? Doc, string? RawLrc) ParseLrcLibItem(JsonElement el, TrackInfo track)
    {
        if (el.TryGetProperty("instrumental", out var inst) && inst.ValueKind == JsonValueKind.True)
            return (new LyricDocument(track.NormalizedKey, false, true, LyricsSourceKind.LrcLib, []), null);

        if (el.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
        {
            string? raw = synced.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var lines = LrcParser.ParseLrc(raw, track.DurationMs);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.LrcLib, lines), raw);
            }
        }

        if (el.TryGetProperty("plainLyrics", out var plain) && plain.ValueKind == JsonValueKind.String)
        {
            string? rawPlain = plain.GetString();
            if (!string.IsNullOrWhiteSpace(rawPlain))
            {
                var lines = LrcParser.ParsePlain(rawPlain, track.DurationMs);
                if (lines.Count > 0)
                    return (new LyricDocument(track.NormalizedKey, false, false, LyricsSourceKind.Plain, lines), null);
            }
        }

        return (null, null);
    }

    private async Task<LyricDocument?> TryFetchNetEaseAsync(TrackInfo track, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(3500));

        try
        {
            string q = Uri.EscapeDataString($"{NormalizeTitle(track.Artist)} {NormalizeTitle(track.Title)}");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/search/get/web?s={q}&type=1&limit=3");
            req.Headers.Referrer = new Uri("https://music.163.com/");

            using var resp = await _http.SendAsync(req, cts.Token);
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests || !resp.IsSuccessStatusCode)
            {
                _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
                return null;
            }

            using var searchJson = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync(cts.Token));
            if (!searchJson.RootElement.TryGetProperty("result", out var res) ||
                !res.TryGetProperty("songs", out var songs) ||
                songs.GetArrayLength() == 0)
                return null;

            long songId = songs[0].GetProperty("id").GetInt64();
            using var lyrReq = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/song/lyric?id={songId}&lv=1&tv=1&yv=1");
            lyrReq.Headers.Referrer = new Uri("https://music.163.com/");

            using var lyrResp = await _http.SendAsync(lyrReq, cts.Token);
            if (!lyrResp.IsSuccessStatusCode)
            {
                _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
                return null;
            }

            using var lyrJson = JsonDocument.Parse(await lyrResp.Content.ReadAsStreamAsync(cts.Token));
            if (lyrJson.RootElement.TryGetProperty("yrc", out var yrcObj) &&
                yrcObj.TryGetProperty("lyric", out var yrcStr) &&
                yrcStr.ValueKind == JsonValueKind.String)
            {
                var lines = LrcParser.ParseYrc(yrcStr.GetString() ?? "");
                if (lines.Count > 0)
                    return new LyricDocument(track.NormalizedKey, true, false, LyricsSourceKind.NetEaseYrc, lines);
            }

            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            _netEaseBlockedUntil = DateTimeOffset.UtcNow + NetEaseBreakerDuration;
            return null;
        }
    }

    private string GetCacheBasePath(TrackInfo track)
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
