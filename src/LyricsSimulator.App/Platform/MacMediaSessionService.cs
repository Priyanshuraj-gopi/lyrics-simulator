using System.Diagnostics;
using System.Globalization;
using LyricsSimulator.Core.Models;

namespace LyricsSimulator.App.Platform;

/// <summary>
/// macOS media-session adapter using native /usr/bin/osascript for Apple Music (Music.app) and Spotify.app.
/// </summary>
public sealed class MacMediaSessionService : IMediaSessionSource, IMediaTransportController
{
    private static readonly HttpClient ArtHttp = new() { Timeout = TimeSpan.FromSeconds(4) };
    private readonly Lock _lock = new();
    private CancellationTokenSource? _pollCts;
    private bool _disposed;
    private string _preferredPlayer = "Auto";
    private string _activeApp = string.Empty;
    private string _lastTrackKey = string.Empty;
    private byte[]? _lastThumb;
    private PlaybackCapabilities _caps = PlaybackCapabilities.None;

    public event Action<TrackInfo>? TrackChanged;
    public event Action<bool, double, double, DateTimeOffset, double>? PlaybackUpdated;
    public event Action<PlaybackCapabilities>? CapabilitiesChanged;

    public PlaybackCapabilities CurrentCapabilities
    {
        get { lock (_lock) return _caps; }
    }

    public void SetPreferredPlayer(string preferred)
    {
        lock (_lock) _preferredPlayer = preferred;
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsMacOS()) return Task.CompletedTask;
        lock (_lock)
        {
            if (_disposed || ct.IsCancellationRequested) return Task.CompletedTask;
            _pollCts?.Cancel();
            _pollCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _ = PollLoopAsync(_pollCts.Token);
        }
        return Task.CompletedTask;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await PollOnceAsync(ct);
        }
        catch (OperationCanceledException) { }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        string preferred;
        lock (_lock) preferred = _preferredPlayer;

        const string script = """
            on queryApp(appName)
                if application appName is running then
                    tell application appName
                        set st to (player state as string)
                        if st is "playing" or st is "paused" then
                            set t to ""
                            set a to ""
                            set al to ""
                            set d to 0
                            set p to 0
                            try
                                set t to (name of current track as string)
                                set a to (artist of current track as string)
                                set al to (album of current track as string)
                                set d to (duration of current track)
                                set p to (player position)
                            end try
                            return appName & tab & st & tab & t & tab & a & tab & al & tab & d & tab & p
                        end if
                    end tell
                end if
                return ""
            end queryApp
            set mRes to my queryApp("Music")
            set sRes to my queryApp("Spotify")
            return mRes & linefeed & sRes
            """;

        string? raw = await RunOsaScriptAsync(script, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            EmitIdleIfNeeded();
            return;
        }

        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        (string App, bool Playing, string Title, string Artist, string Album, double DurMs, double PosMs)? best = null;
        int bestScore = -1;

        foreach (string line in lines)
        {
            string[] parts = line.Split('\t');
            if (parts.Length < 7) continue;
            string app = parts[0];
            bool playing = string.Equals(parts[1], "playing", StringComparison.OrdinalIgnoreCase);
            string title = parts[2];
            string artist = parts[3];
            string album = parts[4];
            if (string.IsNullOrWhiteSpace(title)) continue;

            _ = double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double durRaw);
            _ = double.TryParse(parts[6], NumberStyles.Float, CultureInfo.InvariantCulture, out double posSec);
            // Spotify returns duration in ms (>10000 for tracks), Music.app returns seconds
            double durMs = app == "Spotify" && durRaw > 1000 ? durRaw : durRaw * 1000.0;
            double posMs = Math.Max(0, posSec * 1000.0);

            int score = playing ? 100 : 0;
            if (preferred.Equals("Apple Music", StringComparison.OrdinalIgnoreCase) && app == "Music") score += 200;
            else if (preferred.Equals("Spotify", StringComparison.OrdinalIgnoreCase) && app == "Spotify") score += 200;

            if (score > bestScore)
            {
                bestScore = score;
                best = (app, playing, title, artist, album, durMs, posMs);
            }
        }

        if (best == null)
        {
            EmitIdleIfNeeded();
            return;
        }

        var b = best.Value;
        var caps = new PlaybackCapabilities(true, true, true, true, true);
        bool capsChanged;
        lock (_lock)
        {
            _activeApp = b.App;
            capsChanged = caps != _caps;
            _caps = caps;
        }
        if (capsChanged) CapabilitiesChanged?.Invoke(caps);

        var probe = TrackInfo.FromMediaProperties(b.App, b.Title, b.Artist, b.Album, b.DurMs, null);
        bool newTrack;
        lock (_lock) newTrack = probe.NormalizedKey != _lastTrackKey;
        if (newTrack)
        {
            byte[]? art = await TryFetchArtworkAsync(b.App, ct);
            lock (_lock)
            {
                _lastTrackKey = probe.NormalizedKey;
                _lastThumb = art;
            }
            TrackChanged?.Invoke(probe with { ThumbnailBytes = art });
        }

        PlaybackUpdated?.Invoke(b.Playing, b.PosMs, b.DurMs, DateTimeOffset.UtcNow, 1.0);
    }

    private void EmitIdleIfNeeded()
    {
        bool emit = false;
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_lastTrackKey) || _caps.HasSession)
            {
                _activeApp = string.Empty;
                _lastTrackKey = string.Empty;
                _lastThumb = null;
                _caps = PlaybackCapabilities.None;
                emit = true;
            }
        }
        if (!emit) return;
        CapabilitiesChanged?.Invoke(PlaybackCapabilities.None);
        TrackChanged?.Invoke(TrackInfo.Empty);
        PlaybackUpdated?.Invoke(false, 0, 0, DateTimeOffset.UtcNow, 1.0);
    }

    private static async Task<byte[]?> TryFetchArtworkAsync(string app, CancellationToken ct)
    {
        try
        {
            if (app == "Spotify")
            {
                string? url = (await RunOsaScriptAsync("""tell application "Spotify" to return artwork url of current track""", ct))?.Trim();
                if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    return await ArtHttp.GetByteArrayAsync(uri, ct);
            }
            else if (app == "Music")
            {
                string tmp = Path.Combine(Path.GetTempPath(), $"ls_art_{Guid.NewGuid():N}.img");
                try
                {
                    string script = $"""
                        tell application "Music"
                            set d to raw data of artwork 1 of current track
                        end tell
                        set f to open for access POSIX file "{tmp}" with write permission
                        set eof of f to 0
                        write d to f
                        close access f
                        """;
                    await RunOsaScriptAsync(script, ct);
                    if (File.Exists(tmp)) return await File.ReadAllBytesAsync(tmp, ct);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }
        catch { }
        return null;
    }

    public Task<bool> TryTogglePlayPauseAsync(CancellationToken ct = default) => RunControlAsync("playpause", ct);
    public Task<bool> TrySkipNextAsync(CancellationToken ct = default) => RunControlAsync("next track", ct);
    public Task<bool> TrySkipPreviousAsync(CancellationToken ct = default) => RunControlAsync("previous track", ct);

    public async Task<bool> TrySeekRelativeAsync(double deltaMs, CancellationToken ct = default)
    {
        string app;
        lock (_lock) app = _activeApp;
        if (string.IsNullOrEmpty(app)) return false;
        string deltaSec = (deltaMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
        string script = $"tell application \"{app}\" to set player position to (player position + ({deltaSec}))";
        return await RunOsaScriptAsync(script, ct) != null;
    }

    private async Task<bool> RunControlAsync(string command, CancellationToken ct)
    {
        string app;
        lock (_lock) app = _activeApp;
        if (string.IsNullOrEmpty(app)) return false;
        return await RunOsaScriptAsync($"tell application \"{app}\" to {command}", ct) != null;
    }

    private static async Task<string?> RunOsaScriptAsync(string script, CancellationToken ct)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo("/usr/bin/osascript")
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (!proc.Start()) return null;
            await proc.StandardInput.WriteAsync(script.AsMemory(), ct);
            proc.StandardInput.Close();
            string output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            try { _pollCts?.Cancel(); _pollCts?.Dispose(); } catch (ObjectDisposedException) { }
            _pollCts = null;
        }
    }
}
