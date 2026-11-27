using System.Diagnostics;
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
#if WINDOWS
    private MediaSessionService? _media;
#else
    private MacMediaSessionService? _media;
#endif
    private TrayIcon? _tray;
    private NativeMenuItem? _trackMenuItem;
    private readonly Dictionary<string, NativeMenuItem> _styleMenuItems = new(StringComparer.OrdinalIgnoreCase);

    private bool _renderActive;
    private bool _renderScheduled;
    private long _lastRenderTicks;
    private DispatcherTimer? _fullscreenTimer;
    private CancellationTokenSource? _lyricsCts;
    private readonly FetchCoordinator _fetchCoordinator = new();
    private bool _fullscreenPaused;
    private bool _isAppFullscreen;
    private bool _isAppMaximized;
    private bool _shuttingDown;
    private IClassicDesktopStyleApplicationLifetime? _desktop;

    private TrackInfo _currentTrack = TrackInfo.Empty;
    private double _fetchedDurationMs;
    private bool _fetchedWithZeroDuration;
    private int _trackOffsetMs;
    private TimingQuality _timingQuality = TimingQuality.EstimatedWordTiming;
    private LyricsSourceKind _lyricSourceKind = LyricsSourceKind.None;
    private double _lastMediaPosMs;
    private DateTimeOffset _lastMediaUpdatedUtc;
    private double _lastMediaRate = 1.0;
    private long _lastClockUpdatedTicks;
    public bool DiagnosticsEnabled { get; set; }
    public SyncDiagnosticSnapshot LastSyncDiagnostics { get; private set; }
    private uint _accentArgb = StyleTheme.StudioDefault.AccentArgb;
    private uint _backdropArgb = StyleTheme.StudioDefault.BackdropArgb;
    private AdaptivePalette _adaptivePalette = new(
        StyleTheme.StudioDefault.AccentArgb,
        StyleTheme.StudioDefault.SecondaryArgb,
        StyleTheme.StudioDefault.BackdropArgb,
        StyleTheme.StudioDefault.TextPrimaryArgb,
        StyleTheme.StudioDefault.TextMutedArgb,
        IsLightArtwork: false);
    private bool _isInstrumental;
    private LyricsLoadState _loadState = LyricsLoadState.Idle;
    private string _sourceStatus = "Sample Preview";
    private IReadOnlyList<LyricLine> _activeLines = SampleLyrics.PreviewLines;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _settings = SettingsStore.Load();

            _overlay = new OverlayWindow();
            _overlay.BindSettings(_settings);
            _overlay.LockToggled += ToggleDragMode;
            _overlay.HideRequested += ToggleOverlayVisibility;
            _overlay.StyleSelected += SelectStyle;
            _overlay.FullscreenToggled += ToggleFullscreen;
            _overlay.MaximizeChanged += maximized =>
            {
                _isAppMaximized = maximized;
                TickRender();
            };
            _overlay.RecenterRequested += ResetOverlayPosition;
            _overlay.OpenSettingsRequested += OpenSettings;
            _overlay.ReloadLyricsRequested += () => _ = FetchLyricsForCurrentTrackAsync(bypassCache: true);
            _overlay.SettingsAppliedFromOverlay += () =>
            {
                if (_settings.UseAlbumPalette && _currentTrack.ThumbnailBytes is { Length: > 0 } thumb)
                    _ = ExtractPaletteAsync(_currentTrack.NormalizedKey, thumb);
                ApplyUpdatedSettings();
            };
            _overlay.CloseRequested += () => _desktop?.Shutdown();
            _overlay.PropertyChanged += (_, args) =>
            {
                if (_shuttingDown || args.Property != Window.WindowStateProperty) return;
                bool visibleNow = _overlay.WindowState != WindowState.Minimized;
                if (_settings.OverlayVisible != visibleNow)
                {
                    _settings.OverlayVisible = visibleNow;
                    SettingsStore.Save(_settings);
                    _settingsWindow?.SyncVisibilityState(visibleNow);
                    if (visibleNow)
                    {
                        if (_clock.IsPlaying || !_settings.OverlayLocked || _isAppFullscreen) StartRenderLoop();
                        TickRender();
                    }
                    else
                    {
                        StopRenderLoop();
                    }
                }
            };
            _overlay.Closed += (_, _) => { if (!_shuttingDown) _desktop?.Shutdown(); };
            _overlay.OffsetNudged += delta =>
            {
                if (!_currentTrack.IsEmpty)
                {
                    _trackOffsetMs += delta;
                    _ = _lyricsService.SaveTrackOffsetAsync(_currentTrack, _trackOffsetMs);
                }
                else
                {
                    _settings.GlobalOffsetMs += delta;
                    SettingsStore.Save(_settings);
                }
                _overlay.UpdateOffsetText();
                _settingsWindow?.SyncOffsetReadout();
                TickRender();
            };
            _overlay.OffsetResetRequested += () =>
            {
                _trackOffsetMs = 0;
                if (!_currentTrack.IsEmpty)
                    _ = _lyricsService.SaveTrackOffsetAsync(_currentTrack, 0);
                _settings.GlobalOffsetMs = 0;
                SettingsStore.Save(_settings);
                _overlay.UpdateOffsetText();
                _settingsWindow?.SyncOffsetReadout();
                TickRender();
            };

            SetupTray(desktop);

            // Show overlay in Taskbar even when starting minimized so user can restore or close it anytime
            if (!_settings.OverlayVisible)
                _overlay.WindowState = WindowState.Minimized;
            _overlay.Show();
            _overlay.SetLocked(_settings.OverlayLocked);
            if (_tray != null && _overlay.HotkeyStatus.HasConflict)
                _tray.ToolTipText = $"Lyrics Simulator — {_overlay.HotkeyStatus.FormatStatus()}";
            if (_settings.OverlayVisible)
            {
                TickRender();
                if (!_settings.OverlayLocked) StartRenderLoop();
            }

            // 1 Hz fullscreen watcher stops animation frames & hides overlay (true 0 FPS in fullscreen)
            _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _fullscreenTimer.Tick += (_, _) => CheckFullscreenState();
            if (_settings.HideInFullscreen && _settings.OverlayVisible)
                _fullscreenTimer.Start();

#if WINDOWS
            _media = new MediaSessionService();
#else
            _media = new MacMediaSessionService();
#endif
            _media.SetPreferredPlayer(_settings.PreferredPlayer);
            _media.TrackChanged += OnTrackChanged;
            _media.PlaybackUpdated += OnPlaybackUpdated;
            _media.CapabilitiesChanged += caps => Dispatcher.UIThread.Post(() => _overlay?.UpdateTransportState(_clock.IsPlaying, caps));
            _overlay.PlayPauseRequested += () => _ = _media?.TryTogglePlayPauseAsync();
            _overlay.PreviousTrackRequested += () => _ = _media?.TrySkipPreviousAsync();
            _overlay.NextTrackRequested += () => _ = _media?.TrySkipNextAsync();
            _overlay.SeekRelativeRequested += deltaMs => _ = _media?.TrySeekRelativeAsync(deltaMs);
            _overlay.UpdateTransportState(false, PlaybackCapabilities.None);
            _ = _media.StartAsync();

            _overlay.Screens.Changed += (_, _) => _overlay.ClampToVisibleScreen();
            desktop.Exit += (_, _) =>
            {
                _shuttingDown = true;
                _fetchCoordinator.Invalidate();
                StopRenderLoop();
                _fullscreenTimer?.Stop();
                try { _lyricsCts?.Cancel(); } catch (ObjectDisposedException) { }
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

        var toggleFs = new NativeMenuItem("Toggle Full Screen (F11 / Esc)");
        toggleFs.Click += (_, _) => ToggleFullscreen();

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
        resetPos.Click += (_, _) => ResetOverlayPosition();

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
        menu.Add(toggleFs);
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
        _overlay?.UpdateStyleSelection(styleId);
        _settingsWindow?.SyncSelectedStyle(styleId);
        TickRender();
    }

    private void ResetOverlayPosition()
    {
        _settings.HasCustomPosition = false;
        _settings.OverlayX = -1;
        _settings.OverlayY = -1;
        SettingsStore.Save(_settings);
        _overlay?.ClampToVisibleScreen();
    }

    private void CheckFullscreenState()
    {
        if (_shuttingDown || _isAppFullscreen || !_settings.HideInFullscreen || !_settings.OverlayVisible || _overlay == null) return;
        nint settingsHwnd = _settingsWindow?.TryGetPlatformHandle()?.Handle ?? 0;
        bool fs = Win32Interop.IsFullscreenAppActive(_overlay.Hwnd, settingsHwnd);

        if (fs && !_fullscreenPaused)
        {
            _fullscreenPaused = true;
            StopRenderLoop();
            _overlay.Hide();
        }
        else if (!fs && _fullscreenPaused)
        {
            ResumeFromFullscreenPause();
        }
    }

    private void ResumeFromFullscreenPause()
    {
        _fullscreenPaused = false;
        if (_shuttingDown || !_settings.OverlayVisible || _overlay == null) return;
        _overlay.Show();
        if (_overlay.WindowState == WindowState.Minimized)
            _overlay.WindowState = WindowState.Normal;
        _overlay.SetLocked(_settings.OverlayLocked);
        if (_clock.IsPlaying || !_settings.OverlayLocked)
            StartRenderLoop();
        TickRender();
    }

    private void OnTrackChanged(TrackInfo track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_shuttingDown) return;
            bool trackSwitched = track.NormalizedKey != _currentTrack.NormalizedKey;
            _currentTrack = track;
            string label = track.IsEmpty ? "Idle — No active media" : $"{track.Artist} — {track.Title}";
            if (_trackMenuItem != null)
                _trackMenuItem.Header = label;

            if (trackSwitched)
            {
                _fetchCoordinator.Invalidate();
                try { _lyricsCts?.Cancel(); } catch (ObjectDisposedException) { }
                if (track.IsEmpty)
                    _clock.Reset();
                else
                    _clock.ResetForNewTrack();
                _fetchedDurationMs = track.DurationMs;
                _fetchedWithZeroDuration = track.DurationMs <= 1000;
                _trackOffsetMs = 0;
                _isInstrumental = false;
                _accentArgb = StyleTheme.StudioDefault.AccentArgb;
                _backdropArgb = StyleTheme.StudioDefault.BackdropArgb;
                _adaptivePalette = new AdaptivePalette(
                    StyleTheme.StudioDefault.AccentArgb,
                    StyleTheme.StudioDefault.SecondaryArgb,
                    StyleTheme.StudioDefault.BackdropArgb,
                    StyleTheme.StudioDefault.TextPrimaryArgb,
                    StyleTheme.StudioDefault.TextMutedArgb,
                    IsLightArtwork: false);
                _activeLines = track.IsEmpty ? SampleLyrics.PreviewLines : [];
                _loadState = track.IsEmpty ? LyricsLoadState.Idle : LyricsLoadState.Searching;
                _sourceStatus = track.IsEmpty ? "Sample Preview" : $"{label} — Searching...";
                if (!track.IsEmpty)
                    _ = FetchLyricsForCurrentTrackAsync(bypassCache: false);
            }

            if (track.ThumbnailBytes is { Length: > 0 } thumb && _settings.UseAlbumPalette)
                _ = ExtractPaletteAsync(track.NormalizedKey, thumb);

            _settingsWindow?.UpdateActiveSource(_sourceStatus, _activeLines, _accentArgb, _isInstrumental, _loadState, _currentTrack.Title, _backdropArgb);
            TickRender();
        });
    }

    private async Task ExtractPaletteAsync(string trackKey, byte[] thumbBytes)
    {
        var palette = await Task.Run(() => AlbumPalette.ExtractAdaptivePalette(
            thumbBytes,
            StyleTheme.StudioDefault.AccentArgb,
            StyleTheme.StudioDefault.BackdropArgb));
        Dispatcher.UIThread.Post(() =>
        {
            if (_shuttingDown || trackKey != _currentTrack.NormalizedKey) return;
            _adaptivePalette = palette;
            _accentArgb = palette.AccentArgb;
            _backdropArgb = palette.BackdropArgb;
            _settingsWindow?.UpdateActiveSource(_sourceStatus, _activeLines, _accentArgb, _isInstrumental, _loadState, _currentTrack.Title, _backdropArgb);
            TickRender();
        });
    }

    private async Task FetchLyricsForCurrentTrackAsync(bool bypassCache)
    {
        var track = _currentTrack;
        if (track.IsEmpty)
        {
            _sourceStatus = "Idle — No active media (Sample preview)";
            _settingsWindow?.UpdateActiveSource(_sourceStatus, _activeLines, _accentArgb, _isInstrumental, LyricsLoadState.Idle);
            return;
        }

        long gen = _fetchCoordinator.BeginFetch();
        var prevCts = _lyricsCts;
        var cts = new CancellationTokenSource();
        _lyricsCts = cts;
        try { prevCts?.Cancel(); } catch (ObjectDisposedException) { }
        var token = cts.Token;

        _loadState = LyricsLoadState.Searching;
        _sourceStatus = $"{track.Artist} — {track.Title} — Searching...";
        _settingsWindow?.UpdateActiveSource(_sourceStatus, _activeLines, _accentArgb, _isInstrumental, _loadState, track.Title);
        TickRender();

        try
        {
            var (doc, outcomeState) = await _lyricsService.GetLyricsWithStateAsync(track, bypassCache, _settings.EnableNetEaseFallback, token);
            if (_shuttingDown || !_fetchCoordinator.ShouldApplyCompletion(gen, track.NormalizedKey, _currentTrack.NormalizedKey, token.IsCancellationRequested))
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_shuttingDown || !_fetchCoordinator.ShouldApplyCompletion(gen, track.NormalizedKey, _currentTrack.NormalizedKey, token.IsCancellationRequested))
                    return;

                _isInstrumental = doc?.IsInstrumental ?? (outcomeState == LyricsLoadState.Instrumental);
                _loadState = outcomeState;
                _trackOffsetMs = doc?.TrackOffsetMs ?? 0;
                _timingQuality = doc?.TimingQuality ?? TimingQuality.LineOnlyTiming;
                _lyricSourceKind = doc?.Source ?? LyricsSourceKind.None;
                _activeLines = doc?.Lines ?? [];
                _sourceStatus = doc != null
                    ? $"{track.Artist} — {track.Title} [{doc.Source}]"
                    : outcomeState == LyricsLoadState.Failed
                        ? $"{track.Artist} — {track.Title} (Fetch failed)"
                        : $"{track.Artist} — {track.Title} (No lyrics found)";
                _settingsWindow?.UpdateActiveSource(_sourceStatus, _activeLines, _accentArgb, _isInstrumental, _loadState, track.Title, _backdropArgb);
                TickRender();
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_lyricsCts, cts))
                _lyricsCts = null;
            cts.Dispose();
        }
    }

    private void OnPlaybackUpdated(bool isPlaying, double posMs, double durMs, DateTimeOffset updated, double playbackRate)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_shuttingDown) return;
            _lastMediaPosMs = posMs;
            _lastMediaUpdatedUtc = updated;
            _lastMediaRate = playbackRate;
            _lastClockUpdatedTicks = Stopwatch.GetTimestamp();
            _clock.UpdateFromMedia(isPlaying, posMs, durMs, updated, playbackRate);

            // Re-fetch once with exact duration if lyrics missed or were fetched before EndTime was populated
            if (!_currentTrack.IsEmpty && _fetchedDurationMs <= 1000 && durMs > 1000)
            {
                _currentTrack = _currentTrack with { DurationMs = durMs };
                bool shouldRefetch = FetchCoordinator.ShouldRefetchForLateDuration(_fetchedDurationMs, durMs, _loadState)
                    || (_fetchedWithZeroDuration && _loadState != LyricsLoadState.Searching);
                if (shouldRefetch)
                {
                    _fetchedDurationMs = durMs;
                    _fetchedWithZeroDuration = false;
                    _ = FetchLyricsForCurrentTrackAsync(bypassCache: false);
                }
                else if (_loadState is LyricsLoadState.Ready or LyricsLoadState.Instrumental)
                {
                    _fetchedDurationMs = durMs;
                }
            }

            if (isPlaying && _settings.OverlayVisible && !_fullscreenPaused)
            {
                StartRenderLoop();
            }
            else if (_settings.OverlayLocked)
            {
                StopRenderLoop();
            }

            _overlay?.UpdateTransportState(isPlaying, _media?.CurrentCapabilities ?? PlaybackCapabilities.None);
            TickRender();
        });
    }

    private void StartRenderLoop()
    {
        _renderActive = true;
        if (_renderScheduled || _shuttingDown || _overlay == null) return;
        _renderScheduled = true;
        _overlay.RequestAnimationFrame(OnAnimationFrame);
    }

    private void StopRenderLoop() => _renderActive = false;

    private void OnAnimationFrame(TimeSpan _)
    {
        _renderScheduled = false;
        if (_shuttingDown || !_renderActive || _overlay == null || !_overlay.IsVisible || _fullscreenPaused)
            return;

        long now = Stopwatch.GetTimestamp();
        double minStepMs = _settings.MaxFps <= 30 ? 31.0 : 0.0;
        double elapsedMs = (now - _lastRenderTicks) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs >= minStepMs)
        {
            _lastRenderTicks = now;
            TickRender();
        }

        _renderScheduled = true;
        _overlay.RequestAnimationFrame(OnAnimationFrame);
    }

    private void TickRender()
    {
        if (_shuttingDown || _overlay == null || !_overlay.IsVisible || _fullscreenPaused) return;

        double pos = _clock.GetPositionMs(_settings.GlobalOffsetMs + _trackOffsetMs);
        var frame = SampleLyrics.EvaluateAt(pos, _clock.IsPlaying, _activeLines) with
        {
            TrackTitle = _currentTrack.Title,
            Artist = _currentTrack.Artist,
            DurationMs = _clock.DurationMs > 0 ? _clock.DurationMs : 10200,
            IsInstrumental = _isInstrumental,
            LoadState = _currentTrack.IsEmpty ? LyricsLoadState.Idle : (_activeLines.Count > 0 ? LyricsLoadState.Ready : _loadState),
            ThumbnailBytes = _currentTrack.ThumbnailBytes,
            TrackKey = _currentTrack.NormalizedKey,
            TimingQuality = _timingQuality
        };

        if (DiagnosticsEnabled)
        {
            long calcTicks = Stopwatch.GetTimestamp();
            double frameIntervalMs = _lastRenderTicks > 0 ? (calcTicks - _lastRenderTicks) * 1000.0 / Stopwatch.Frequency : 0;
            LastSyncDiagnostics = new SyncDiagnosticSnapshot(
                Track: $"{_currentTrack.Artist} — {_currentTrack.Title}",
                MediaSource: _currentTrack.SourceAppId,
                PlaybackPositionMs: _lastMediaPosMs,
                LastTimelineUpdateUtc: _lastMediaUpdatedUtc,
                PlaybackRate: _lastMediaRate,
                ClockExtrapolatedMs: pos,
                GlobalOffsetMs: _settings.GlobalOffsetMs,
                TrackOffsetMs: _trackOffsetMs,
                EffectiveOffsetMs: _settings.GlobalOffsetMs + _trackOffsetMs,
                ActiveLineIndex: frame.ActiveLineIndex,
                ActiveWordIndex: frame.ActiveWordIndex,
                ActiveWordProgress: frame.ActiveWordProgress,
                TimingQuality: _timingQuality,
                LyricSource: _lyricSourceKind,
                RendererId: _settings.ActiveStyleId,
                RenderFrameIntervalMs: frameIntervalMs,
                ClockUpdatedTicks: _lastClockUpdatedTicks,
                FrameCalculatedTicks: calcTicks,
                RendererInvokedTicks: calcTicks);
        }

        var renderer = RendererRegistry.GetById(_settings.ActiveStyleId);
        float fsScale = (_isAppFullscreen || _isAppMaximized) ? (float)Math.Clamp(_overlay.Height / 340.0, 1.25, 2.35) : 1.0f;

        var basePalette = _settings.UseAlbumPalette
            ? _adaptivePalette
            : new AdaptivePalette(
                StyleTheme.StudioDefault.AccentArgb,
                StyleTheme.StudioDefault.SecondaryArgb,
                StyleTheme.StudioDefault.BackdropArgb,
                StyleTheme.StudioDefault.TextPrimaryArgb,
                StyleTheme.StudioDefault.TextMutedArgb,
                IsLightArtwork: false);

        var (accentArgb, textPrimaryArgb, textMutedArgb) = AlbumPalette.ApplyColorOverrides(
            basePalette,
            _settings.OverrideLyricColors,
            _settings.CustomActiveWordArgb,
            _settings.CustomPrimaryTextArgb,
            _settings.CustomSecondaryTextArgb);

        var bezelAnim = Enum.TryParse<BezelAnimationMode>(_settings.BezelAnimationMode, true, out var ba)
            ? ba
            : BezelAnimationMode.Default;
        var vinylMode = Enum.TryParse<VinylAnimationMode>(_settings.VinylAnimationMode, true, out var vm)
            ? vm
            : VinylAnimationMode.Spin;

        var theme = StyleTheme.StudioDefault with
        {
            AccentArgb = accentArgb,
            SecondaryArgb = basePalette.SecondaryArgb,
            TextPrimaryArgb = textPrimaryArgb,
            TextMutedArgb = textMutedArgb,
            BackdropArgb = basePalette.BackdropArgb,
            FontScale = (_settings.FontSizePx / 28f) * fsScale,
            BackdropOpacity = _settings.BackdropOpacity,
            IsFullScreen = _isAppFullscreen,
            IsLightBackdrop = _settings.UseAlbumPalette && basePalette.IsLightArtwork && !_settings.OverrideLyricColors,
            UseVisualBackdrop = _settings.UseVisualBackdrop,
            FontFamily = _settings.FontFamily,
            VinylMode = vinylMode,
            MessagesShowNotificationCard = _settings.MessagesShowNotificationCard,
            BezelEnabled = _settings.BezelEnabled,
            BezelAnimation = bezelAnim,
            BezelThickness = _settings.BezelThickness,
            BezelGlow = _settings.BezelGlow,
            BezelNotchCompensation = _settings.BezelNotchCompensation,
            BezelPrimaryArgb = _settings.BezelOverrideColor ? _settings.BezelPrimaryArgb : 0u,
            BezelSecondaryArgb = _settings.BezelOverrideColor ? _settings.BezelSecondaryArgb : 0u
        };
        _overlay.RenderFrame(renderer, in frame, in theme);
    }

    private void ApplyUpdatedSettings()
    {
        _media?.SetPreferredPlayer(_settings.PreferredPlayer);

        if (_settings.HideInFullscreen && _settings.OverlayVisible)
        {
            if (_fullscreenTimer is { IsEnabled: false }) _fullscreenTimer.Start();
        }
        else
        {
            _fullscreenTimer?.Stop();
            if (_fullscreenPaused)
                ResumeFromFullscreenPause();
        }

        foreach (var kv in _styleMenuItems)
            kv.Value.IsChecked = string.Equals(kv.Key, _settings.ActiveStyleId, StringComparison.OrdinalIgnoreCase);
        _overlay?.UpdateStyleSelection(_settings.ActiveStyleId);
        _overlay?.UpdateTransportState(_clock.IsPlaying, _media?.CurrentCapabilities ?? PlaybackCapabilities.None);
        _settingsWindow?.SyncExternalSettings();

        TickRender();
    }

    private void ToggleDragMode()
    {
        if (_overlay == null) return;
        _settings.OverlayLocked = !_settings.OverlayLocked;
        SettingsStore.Save(_settings);
        _overlay.SetLocked(_settings.OverlayLocked);
        _settingsWindow?.SyncDragModeState(_settings.OverlayLocked, _overlay.HotkeyStatus);
        if (!_settings.OverlayLocked)
        {
            StartRenderLoop();
        }
        else if (!_clock.IsPlaying)
        {
            StopRenderLoop();
        }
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
            _overlay.WindowState = WindowState.Normal;
            _overlay.SetLocked(_settings.OverlayLocked);
            if (_clock.IsPlaying || !_settings.OverlayLocked || _isAppFullscreen)
                StartRenderLoop();
            TickRender();
            if (_settings.HideInFullscreen && _fullscreenTimer is { IsEnabled: false }) _fullscreenTimer.Start();
        }
        else
        {
            _fullscreenTimer?.Stop();
            _overlay.WindowState = WindowState.Minimized;
            StopRenderLoop();
        }
        _settingsWindow?.SyncVisibilityState(_settings.OverlayVisible);
    }

    private void ToggleFullscreen()
    {
        if (_overlay == null) return;
        _isAppFullscreen = !_isAppFullscreen;
        if (_isAppFullscreen && !_settings.OverlayVisible)
        {
            _settings.OverlayVisible = true;
            SettingsStore.Save(_settings);
            ResumeFromFullscreenPause();
            _settingsWindow?.SyncVisibilityState(true);
        }
        _overlay.SetFullscreen(_isAppFullscreen);
        _settingsWindow?.SyncFullscreenState(_isAppFullscreen);
        if (_isAppFullscreen)
            StartRenderLoop();
        else if (!_clock.IsPlaying && _settings.OverlayLocked)
            StopRenderLoop();
        TickRender();
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings) { Icon = _tray?.Icon };
        _settingsWindow.UpdateActiveSource(_sourceStatus, _activeLines, _accentArgb, _isInstrumental, _loadState, _currentTrack.Title, _backdropArgb);
        _settingsWindow.SyncVisibilityState(_settings.OverlayVisible);
        _settingsWindow.SyncFullscreenState(_isAppFullscreen);
        if (_overlay != null)
            _settingsWindow.SyncDragModeState(_settings.OverlayLocked, _overlay.HotkeyStatus);
        _settingsWindow.SettingsChanged += ApplyUpdatedSettings;
        _settingsWindow.DragModeRequested += ToggleDragMode;
        _settingsWindow.VisibilityToggleRequested += ToggleOverlayVisibility;
        _settingsWindow.FullscreenToggleRequested += ToggleFullscreen;
        _settingsWindow.ResetPositionRequested += ResetOverlayPosition;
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
