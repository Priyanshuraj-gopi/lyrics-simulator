using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using LyricsSimulator.App.Platform;
using LyricsSimulator.App.UI;
using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;

namespace LyricsSimulator.App;

public partial class App : Application
{
    private readonly PlaybackClock _clock = new();
    private readonly LyricsService _lyricsService = new(SettingsStore.CacheDir);

    private AppSettings _settings = new();
    private OverlayWindow? _overlay;
    private SettingsWindow? _settingsWindow;
    private MediaSessionService? _media;
    private TrayIcon? _tray;
    private NativeMenuItem? _trackMenuItem;
    private DispatcherTimer? _renderTimer;
    private CancellationTokenSource? _lyricsCts;

    private TrackInfo _currentTrack;
    private uint _accentArgb = StyleTheme.StudioDefault.AccentArgb;
    private IReadOnlyList<LyricLine> _activeLines = SampleLyrics.PreviewLines;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _settings = SettingsStore.Load();

            _overlay = new OverlayWindow();
            _overlay.BindSettings(_settings);
            _overlay.LockToggled += ToggleDragMode;
            _overlay.HideRequested += ToggleOverlayVisibility;
            _overlay.OffsetNudged += delta =>
            {
                _settings.GlobalOffsetMs += delta;
                SettingsStore.Save(_settings);
                _overlay.UpdateOffsetText();
            };

            SetupTray(desktop);

            if (_settings.OverlayVisible)
                _overlay.Show();
            _overlay.SetLocked(_settings.OverlayLocked);

            // 60Hz (or 30Hz) render gate — 0 FPS when paused, hidden, or fullscreen
            int intervalMs = _settings.MaxFps <= 30 ? 33 : 16;
            _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
            _renderTimer.Tick += (_, _) => TickRender();

            _media = new MediaSessionService();
            _media.SetPreferredPlayer(_settings.PreferredPlayer);
            _media.TrackChanged += OnTrackChanged;
            _media.PlaybackUpdated += OnPlaybackUpdated;
            _ = _media.StartAsync();

            _overlay.Screens.Changed += (_, _) => _overlay.ClampToVisibleScreen();
            desktop.Exit += (_, _) =>
            {
                _renderTimer?.Stop();
                _media?.Dispose();
                _tray?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _trackMenuItem = new NativeMenuItem("Idle — No active media") { IsEnabled = false };
        var toggleShow = new NativeMenuItem("Show / Hide Overlay (Ctrl+Alt+H)");
        toggleShow.Click += (_, _) => ToggleOverlayVisibility();

        var toggleDrag = new NativeMenuItem("Unlock / Drag Overlay (Ctrl+Alt+L)");
        toggleDrag.Click += (_, _) => ToggleDragMode();

        var resetPos = new NativeMenuItem("Reset Position to Primary");
        resetPos.Click += (_, _) =>
        {
            _settings.OverlayX = -1;
            _settings.OverlayY = -1;
            SettingsStore.Save(_settings);
            _overlay?.ClampToVisibleScreen();
        };

        var settingsItem = new NativeMenuItem("Settings & Studio Gallery...");
        settingsItem.Click += (_, _) => OpenSettings();

        var reloadItem = new NativeMenuItem("Reload Current Lyrics");
        reloadItem.Click += (_, _) => _ = FetchLyricsForCurrentTrackAsync(bypassCache: true);

        var quitItem = new NativeMenuItem("Quit");
        quitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Add(_trackMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(toggleShow);
        menu.Add(toggleDrag);
        menu.Add(resetPos);
        menu.Add(reloadItem);
        menu.Add(settingsItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(quitItem);

        WindowIcon? trayIcon = null;
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://LyricsSimulator.App/Assets/app.ico"));
            trayIcon = new WindowIcon(iconStream);
        }
        catch { }

        _tray = new TrayIcon
        {
            Icon = trayIcon,
            ToolTipText = "Lyrics Simulator",
            Menu = menu,
            IsVisible = true
        };
        _tray.Clicked += (_, _) => OpenSettings();
    }

    private void OnTrackChanged(TrackInfo track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            bool trackSwitched = track.NormalizedKey != _currentTrack.NormalizedKey;
            _currentTrack = track;
            string label = track.IsEmpty ? "Idle — No active media" : $"{track.Artist} — {track.Title}";
            if (_trackMenuItem != null)
                _trackMenuItem.Header = label;
            _settingsWindow?.UpdateActiveSource(track.IsEmpty ? "Sample Preview" : label);

            if (track.ThumbnailBytes is { Length: > 0 } && _settings.UseAlbumPalette)
                _accentArgb = AlbumPalette.ExtractAccentArgb(track.ThumbnailBytes, StyleTheme.StudioDefault.AccentArgb);
            else if (trackSwitched)
                _accentArgb = StyleTheme.StudioDefault.AccentArgb;

            if (trackSwitched)
            {
                _clock.Reset();
                _activeLines = track.IsEmpty ? SampleLyrics.PreviewLines : [];
                if (!track.IsEmpty)
                    _ = FetchLyricsForCurrentTrackAsync(bypassCache: false);
            }

            TickRender();
        });
    }

    private async Task FetchLyricsForCurrentTrackAsync(bool bypassCache)
    {
        var track = _currentTrack;
        if (track.IsEmpty) return;

        _lyricsCts?.Cancel();
        _lyricsCts?.Dispose();
        _lyricsCts = new CancellationTokenSource();
        var token = _lyricsCts.Token;

        try
        {
            var doc = await _lyricsService.GetLyricsAsync(track, bypassCache, _settings.EnableNetEaseFallback, token);
            if (token.IsCancellationRequested || track.NormalizedKey != _currentTrack.NormalizedKey) return;

            Dispatcher.UIThread.Post(() =>
            {
                _activeLines = doc?.Lines ?? [];
                string status = doc == null
                    ? $"{track.Artist} — {track.Title} (No lyrics)"
                    : $"{track.Artist} — {track.Title} [{doc.Source}]";
                _settingsWindow?.UpdateActiveSource(status);
                TickRender();
            });
        }
        catch (OperationCanceledException) { }
    }

    private void OnPlaybackUpdated(bool isPlaying, double posMs, double durMs, DateTimeOffset updated, double playbackRate)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _clock.UpdateFromMedia(isPlaying, posMs, durMs, updated, playbackRate);

            if (isPlaying && _settings.OverlayVisible)
                _renderTimer?.Start();
            else if (_settings.OverlayLocked)
                _renderTimer?.Stop();

            TickRender();
        });
    }

    private void TickRender()
    {
        if (_overlay == null || !_overlay.IsVisible) return;
        if (_settings.HideInFullscreen && Win32Interop.IsFullscreenAppActive()) return;

        double pos = _clock.GetPositionMs(_settings.GlobalOffsetMs);
        var frame = SampleLyrics.EvaluateAt(pos, _clock.IsPlaying, _activeLines) with
        {
            TrackTitle = _currentTrack.Title,
            Artist = _currentTrack.Artist,
            DurationMs = _clock.DurationMs > 0 ? _clock.DurationMs : 10200
        };

        var renderer = RendererRegistry.GetById(_settings.ActiveStyleId);
        var theme = StyleTheme.StudioDefault with
        {
            AccentArgb = _settings.UseAlbumPalette ? _accentArgb : StyleTheme.StudioDefault.AccentArgb,
            FontScale = _settings.FontSizePx / 28f,
            BackdropOpacity = _settings.BackdropOpacity
        };
        _overlay.RenderFrame(renderer, in frame, in theme);
    }

    private void ToggleDragMode()
    {
        if (_overlay == null) return;
        _settings.OverlayLocked = !_settings.OverlayLocked;
        SettingsStore.Save(_settings);
        _overlay.SetLocked(_settings.OverlayLocked);
        if (!_settings.OverlayLocked) _renderTimer?.Start();
        else if (!_clock.IsPlaying) _renderTimer?.Stop();
    }

    private void ToggleOverlayVisibility()
    {
        if (_overlay == null) return;
        _settings.OverlayVisible = !_settings.OverlayVisible;
        SettingsStore.Save(_settings);
        if (_settings.OverlayVisible)
        {
            _overlay.Show();
            if (_clock.IsPlaying) _renderTimer?.Start();
        }
        else
        {
            _overlay.Hide();
            _renderTimer?.Stop();
        }
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings) { Icon = _tray?.Icon };
        _settingsWindow.UpdateActiveSource(_currentTrack.IsEmpty ? "Sample Preview" : $"{_currentTrack.Artist} — {_currentTrack.Title}");
        _settingsWindow.SettingsChanged += () => TickRender();
        _settingsWindow.DragModeRequested += ToggleDragMode;
        _settingsWindow.Show();
    }
}
