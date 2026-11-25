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
    private readonly Dictionary<string, NativeMenuItem> _styleMenuItems = new(StringComparer.OrdinalIgnoreCase);

    private DispatcherTimer? _renderTimer;
    private DispatcherTimer? _fullscreenTimer;
    private CancellationTokenSource? _lyricsCts;
    private bool _fullscreenPaused;

    private TrackInfo _currentTrack;
    private double _fetchedDurationMs;
    private uint _accentArgb = StyleTheme.StudioDefault.AccentArgb;
    private bool _isInstrumental;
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
                TickRender();
            };

            SetupTray(desktop);

            // Create native HWND at launch so Ctrl+Alt+H hotkey registers even if starting hidden
            if (_settings.OverlayVisible)
            {
                _overlay.Show();
            }
            else
            {
                _overlay.Opacity = 0;
                _overlay.Show();
                _overlay.Hide();
                _overlay.Opacity = 1;
            }
            _overlay.SetLocked(_settings.OverlayLocked);

            _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_settings.MaxFps <= 30 ? 33 : 16) };
            _renderTimer.Tick += (_, _) => TickRender();

            // 1 Hz fullscreen watcher actually stops _renderTimer & hides overlay (true 0 FPS in fullscreen)
            _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _fullscreenTimer.Tick += (_, _) => CheckFullscreenState();
            if (_settings.HideInFullscreen && _settings.OverlayVisible)
                _fullscreenTimer.Start();

            _media = new MediaSessionService();
            _media.SetPreferredPlayer(_settings.PreferredPlayer);
            _media.TrackChanged += OnTrackChanged;
            _media.PlaybackUpdated += OnPlaybackUpdated;
            _ = _media.StartAsync();

            _overlay.Screens.Changed += (_, _) => _overlay.ClampToVisibleScreen();
            desktop.Exit += (_, _) =>
            {
                _renderTimer?.Stop();
                _fullscreenTimer?.Stop();
                _lyricsCts?.Cancel();
                _lyricsCts?.Dispose();
                _media?.Dispose();
                _tray?.Dispose();
                _settingsWindow?.Close();
                _overlay?.Close();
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

        var styleMenu = new NativeMenu();
        foreach (var renderer in RendererRegistry.All)
        {
            string id = renderer.Id;
            var item = new NativeMenuItem(renderer.DisplayName)
            {
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(id, _settings.ActiveStyleId, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => SelectStyle(id);
            _styleMenuItems[id] = item;
            styleMenu.Add(item);
        }
        var stylesRoot = new NativeMenuItem("Visual Style") { Menu = styleMenu };

        var resetPos = new NativeMenuItem("Reset Position to Primary");
        resetPos.Click += (_, _) =>
        {
            _settings.OverlayX = -1;
            _settings.OverlayY = -1;
            SettingsStore.Save(_settings);
            _overlay?.ClampToVisibleScreen();
        };

        var reloadItem = new NativeMenuItem("Reload Current Lyrics");
        reloadItem.Click += (_, _) => _ = FetchLyricsForCurrentTrackAsync(bypassCache: true);

        var settingsItem = new NativeMenuItem("Settings & Studio Gallery...");
        settingsItem.Click += (_, _) => OpenSettings();

        var quitItem = new NativeMenuItem("Quit");
        quitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Add(_trackMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(toggleShow);
        menu.Add(toggleDrag);
        menu.Add(stylesRoot);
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

    private void SelectStyle(string styleId)
    {
        _settings.ActiveStyleId = styleId;
        foreach (var kv in _styleMenuItems)
            kv.Value.IsChecked = string.Equals(kv.Key, styleId, StringComparison.OrdinalIgnoreCase);
        SettingsStore.Save(_settings);
        _settingsWindow?.SyncSelectedStyle(styleId);
        TickRender();
    }

    private void CheckFullscreenState()
    {
        if (!_settings.HideInFullscreen || !_settings.OverlayVisible || _overlay == null) return;
        nint settingsHwnd = _settingsWindow?.TryGetPlatformHandle()?.Handle ?? 0;
        bool fs = Win32Interop.IsFullscreenAppActive(_overlay.Hwnd, settingsHwnd);

        if (fs && !_fullscreenPaused)
        {
            _fullscreenPaused = true;
            _renderTimer?.Stop();
            _overlay.Hide();
        }
        else if (!fs && _fullscreenPaused)
        {
            _fullscreenPaused = false;
            _overlay.Show();
            if (_clock.IsPlaying || !_settings.OverlayLocked) _renderTimer?.Start();
            TickRender();
        }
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

            if (trackSwitched)
            {
                _clock.Reset();
                _fetchedDurationMs = track.DurationMs;
                _isInstrumental = false;
                _accentArgb = StyleTheme.StudioDefault.AccentArgb;
                _activeLines = track.IsEmpty ? SampleLyrics.PreviewLines : [];
                if (!track.IsEmpty)
                    _ = FetchLyricsForCurrentTrackAsync(bypassCache: false);
            }

            if (track.ThumbnailBytes is { Length: > 0 } thumb && _settings.UseAlbumPalette)
                _ = ExtractPaletteAsync(track.NormalizedKey, thumb);

            _settingsWindow?.UpdateActiveSource(track.IsEmpty ? "Sample Preview" : label, _activeLines, _accentArgb, _isInstrumental);
            TickRender();
        });
    }

    private async Task ExtractPaletteAsync(string trackKey, byte[] thumbBytes)
    {
        uint extracted = await Task.Run(() => AlbumPalette.ExtractAccentArgb(thumbBytes, StyleTheme.StudioDefault.AccentArgb));
        Dispatcher.UIThread.Post(() =>
        {
            if (trackKey != _currentTrack.NormalizedKey) return;
            _accentArgb = extracted;
            _settingsWindow?.UpdateActiveSource(
                _currentTrack.IsEmpty ? "Sample Preview" : $"{_currentTrack.Artist} — {_currentTrack.Title}",
                _activeLines,
                _accentArgb,
                _isInstrumental);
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
                _isInstrumental = doc?.IsInstrumental ?? false;
                _activeLines = doc?.Lines ?? [];
                string status = doc == null
                    ? $"{track.Artist} — {track.Title} (No lyrics)"
                    : $"{track.Artist} — {track.Title} [{doc.Source}]";
                _settingsWindow?.UpdateActiveSource(status, _activeLines, _accentArgb, _isInstrumental);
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

            // Re-fetch once with exact duration if initial MediaPropertiesChanged arrived before TimelineProperties
            if (!_currentTrack.IsEmpty && _fetchedDurationMs <= 0 && durMs > 1000)
            {
                _fetchedDurationMs = durMs;
                _currentTrack = _currentTrack with { DurationMs = durMs };
                _ = FetchLyricsForCurrentTrackAsync(bypassCache: false);
            }

            if (isPlaying && _settings.OverlayVisible && !_fullscreenPaused)
                _renderTimer?.Start();
            else if (_settings.OverlayLocked)
                _renderTimer?.Stop();

            TickRender();
        });
    }

    private void TickRender()
    {
        if (_overlay == null || !_overlay.IsVisible || _fullscreenPaused) return;

        double pos = _clock.GetPositionMs(_settings.GlobalOffsetMs);
        var frame = SampleLyrics.EvaluateAt(pos, _clock.IsPlaying, _activeLines) with
        {
            TrackTitle = _currentTrack.Title,
            Artist = _currentTrack.Artist,
            DurationMs = _clock.DurationMs > 0 ? _clock.DurationMs : 10200,
            IsInstrumental = _isInstrumental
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

    private void ApplyUpdatedSettings()
    {
        _media?.SetPreferredPlayer(_settings.PreferredPlayer);
        if (_renderTimer != null)
            _renderTimer.Interval = TimeSpan.FromMilliseconds(_settings.MaxFps <= 30 ? 33 : 16);

        if (_settings.HideInFullscreen && _settings.OverlayVisible)
            _fullscreenTimer?.Start();
        else
        {
            _fullscreenTimer?.Stop();
            if (_fullscreenPaused && _settings.OverlayVisible)
            {
                _fullscreenPaused = false;
                _overlay?.Show();
            }
        }

        foreach (var kv in _styleMenuItems)
            kv.Value.IsChecked = string.Equals(kv.Key, _settings.ActiveStyleId, StringComparison.OrdinalIgnoreCase);

        TickRender();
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
            _fullscreenPaused = false;
            _overlay.Show();
            if (_settings.HideInFullscreen) _fullscreenTimer?.Start();
            if (_clock.IsPlaying) _renderTimer?.Start();
            TickRender();
        }
        else
        {
            _fullscreenTimer?.Stop();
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
        string label = _currentTrack.IsEmpty ? "Sample Preview" : $"{_currentTrack.Artist} — {_currentTrack.Title}";
        _settingsWindow.UpdateActiveSource(label, _activeLines, _accentArgb, _isInstrumental);
        _settingsWindow.SettingsChanged += ApplyUpdatedSettings;
        _settingsWindow.DragModeRequested += ToggleDragMode;
        _settingsWindow.ReloadLyricsRequested += () => _ = FetchLyricsForCurrentTrackAsync(bypassCache: true);
        _settingsWindow.PaletteToggleRequested += () =>
        {
            if (_currentTrack.ThumbnailBytes is { Length: > 0 } thumb)
                _ = ExtractPaletteAsync(_currentTrack.NormalizedKey, thumb);
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }
}
