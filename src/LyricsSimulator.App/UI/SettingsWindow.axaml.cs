using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LyricsSimulator.App.Platform;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;

namespace LyricsSimulator.App.UI;

public sealed record StyleCard(ILyricRenderer Renderer, string Tagline)
{
    public string Id => Renderer.Id;
    public string DisplayName => Renderer.DisplayName;
}

public partial class SettingsWindow : Window
{
    private readonly List<StyleCard> _styleCards;
    private readonly AppSettings _settings;
    private bool _previewLoopScheduled;
    private long _lastPreviewTicks;
    private double _previewMs = 4200;
    private bool _previewPlaying = true;
    private bool _loading = true;
    private bool _updatingScrub;
    private bool _disposed;

    private IReadOnlyList<LyricLine> _previewLines = SampleLyrics.PreviewLines;
    private uint _previewAccentArgb = StyleTheme.StudioDefault.AccentArgb;
    private uint _previewBackdropArgb = StyleTheme.StudioDefault.BackdropArgb;
    private bool _previewInstrumental;
    private LyricsLoadState _previewLoadState = LyricsLoadState.Ready;
    private string _previewTitle = "Midnight City";

    public event Action? SettingsChanged;
    public event Action? DragModeRequested;
    public event Action? ReloadLyricsRequested;
    public event Action? PaletteToggleRequested;
    public event Action? VisibilityToggleRequested;
    public event Action? FullscreenToggleRequested;
    public event Action? ResetPositionRequested;

    public SettingsWindow() : this(new AppSettings()) { }

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        _styleCards = RendererRegistry.All.Select(r => new StyleCard(r, GetTagline(r.Id))).ToList();
        StyleCombo.ItemsSource = _styleCards;
        StyleCombo.SelectedItem = _styleCards.FirstOrDefault(c => string.Equals(c.Id, settings.ActiveStyleId, StringComparison.OrdinalIgnoreCase)) ?? _styleCards[0];

        AlbumPaletteCheck.IsChecked = settings.UseAlbumPalette;
        VisualBackdropCheck.IsChecked = settings.UseVisualBackdrop;
        TransportHudCheck.IsChecked = settings.ShowTransportHud;
        FullscreenHideCheck.IsChecked = settings.HideInFullscreen;
        NetEaseCheck.IsChecked = settings.EnableNetEaseFallback;
        StartupCheck.IsChecked = settings.StartWithWindows;
        BezelEnabledCheck.IsChecked = settings.BezelEnabled;
        BezelNotchCheck.IsChecked = settings.BezelNotchCompensation;
        FontFamilyCombo.SelectedIndex = settings.FontFamily switch
        {
            "Segoe UI" => 1,
            "Cascadia Mono" => 2,
            "Consolas" => 3,
            "Georgia" => 4,
            "Bahnschrift" => 5,
            _ => 0
        };
        BezelAnimCombo.SelectedIndex = settings.BezelAnimationMode switch
        {
            "MusicSync" => 1,
            "Idle" => 2,
            "NoAnimation" => 3,
            _ => 0
        };
        FontScaleSlider.Value = settings.FontSizePx / 28f;
        OpacitySlider.Value = settings.BackdropOpacity;
        PlayerCombo.SelectedIndex = settings.PreferredPlayer switch
        {
            "Spotify" => 1,
            "Apple Music" => 2,
            _ => 0
        };
        FpsCombo.SelectedIndex = settings.MaxFps <= 30 ? 1 : 0;
        SyncVisibilityState(settings.OverlayVisible);

        UpdateReadouts();
        _loading = false;

        PropertyChanged += (_, args) =>
        {
            if (_disposed || args.Property != WindowStateProperty) return;
            if (WindowState != WindowState.Minimized && IsVisible)
            {
                RenderPreview();
                SchedulePreviewFrame();
            }
        };
        Opened += (_, _) =>
        {
            ClampSettingsWindowToScreen();
            RenderPreview();
            SchedulePreviewFrame();
        };
        Closed += (_, _) => _disposed = true;
    }

    private void ClampSettingsWindowToScreen()
    {
        var scr = Screens.ScreenFromWindow(this) ?? Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (scr == null) return;
        double scale = scr.Scaling > 0.1 ? scr.Scaling : 1.0;
        double maxW = scr.WorkingArea.Width / scale - 24;
        double maxH = scr.WorkingArea.Height / scale - 24;
        if (maxW >= 480 && Width > maxW)
        {
            MinWidth = Math.Min(MinWidth, maxW);
            Width = maxW;
        }
        if (maxH >= 360 && Height > maxH)
        {
            MinHeight = Math.Min(MinHeight, maxH);
            Height = maxH;
        }
        int x = (int)Math.Clamp(Position.X, scr.WorkingArea.X, scr.WorkingArea.Right - Width * scale);
        int y = (int)Math.Clamp(Position.Y, scr.WorkingArea.Y, scr.WorkingArea.Bottom - Height * scale);
        Position = new PixelPoint(x, y);
    }

    private void SchedulePreviewFrame()
    {
        if (_disposed || _previewLoopScheduled || !_previewPlaying || WindowState == WindowState.Minimized || !IsVisible)
            return;
        _previewLoopScheduled = true;
        _lastPreviewTicks = Stopwatch.GetTimestamp();
        RequestAnimationFrame(OnPreviewAnimationFrame);
    }

    private void OnPreviewAnimationFrame(TimeSpan _)
    {
        _previewLoopScheduled = false;
        if (_disposed || !_previewPlaying || WindowState == WindowState.Minimized || !IsVisible) return;

        long now = Stopwatch.GetTimestamp();
        double dtMs = Math.Clamp((now - _lastPreviewTicks) * 1000.0 / Stopwatch.Frequency, 1.0, 50.0);
        _lastPreviewTicks = now;

        double maxMs = _previewLines.Count > 0 ? Math.Max(2000, _previewLines[^1].EndMs) : 10200;
        _previewMs = (_previewMs + dtMs) % maxMs;
        _updatingScrub = true;
        ScrubSlider.Maximum = maxMs;
        ScrubSlider.Value = _previewMs;
        _updatingScrub = false;
        RenderPreview();

        _previewLoopScheduled = true;
        RequestAnimationFrame(OnPreviewAnimationFrame);
    }

    public void UpdateActiveSource(
        string label,
        IReadOnlyList<LyricLine>? liveLines = null,
        uint? accentArgb = null,
        bool isInstrumental = false,
        LyricsLoadState loadState = LyricsLoadState.Ready,
        string? trackTitle = null,
        uint? backdropArgb = null)
    {
        if (ActiveSourceLabel != null)
            ActiveSourceLabel.Text = label;

        _previewLines = liveLines is { Count: > 0 } ? liveLines : SampleLyrics.PreviewLines;
        _previewAccentArgb = accentArgb ?? StyleTheme.StudioDefault.AccentArgb;
        _previewBackdropArgb = backdropArgb ?? StyleTheme.StudioDefault.BackdropArgb;
        _previewInstrumental = isInstrumental;
        _previewLoadState = liveLines is { Count: > 0 } ? LyricsLoadState.Ready : loadState;
        _previewTitle = string.IsNullOrWhiteSpace(trackTitle) ? "Midnight City" : trackTitle;

        if (PreviewStageBorder != null)
        {
            uint bg = _settings.UseAlbumPalette ? _previewBackdropArgb : StyleTheme.StudioDefault.BackdropArgb;
            PreviewStageBorder.Background = new SolidColorBrush(Color.FromArgb(0x90, (byte)((bg >> 16) & 0xFF), (byte)((bg >> 8) & 0xFF), (byte)(bg & 0xFF)));
        }

        double maxMs = _previewLines.Count > 0 ? Math.Max(2000, _previewLines[^1].EndMs) : 10200;
        _updatingScrub = true;
        ScrubSlider.Maximum = maxMs;
        if (_previewMs > maxMs) _previewMs = 0;
        ScrubSlider.Value = _previewMs;
        _updatingScrub = false;
        RenderPreview();
    }

    public void SyncOffsetReadout() => UpdateReadouts();

    internal void SyncDragModeState(bool overlayLocked, HotkeyRegistrationResult hotkeys)
    {
        if (DragModeBtn != null)
            DragModeBtn.Content = overlayLocked ? "Drag Mode: Locked" : "Drag Mode: UNLOCKED";

        if (HotkeyStatusText != null)
        {
            HotkeyStatusText.Text = hotkeys.FormatStatus();
            HotkeyStatusText.Foreground = hotkeys.HasConflict
                ? Brush.Parse("#F59E0B")
                : Brush.Parse("#7A8190");
        }
    }

    public void SyncSelectedStyle(string styleId)
    {
        _loading = true;
        StyleCombo.SelectedItem = _styleCards.FirstOrDefault(c => string.Equals(c.Id, styleId, StringComparison.OrdinalIgnoreCase)) ?? _styleCards[0];
        _loading = false;
        RenderPreview();
    }

    public void SyncVisibilityState(bool visible)
    {
        if (VisibilityBtn != null)
            VisibilityBtn.Content = visible ? "Overlay: Visible" : "Overlay: Hidden";
    }

    public void SyncFullscreenState(bool fullscreen)
    {
        if (FullscreenBtn != null)
            FullscreenBtn.Content = fullscreen ? "Exit Full Screen" : "Full Screen";
    }

    public void SyncExternalSettings()
    {
        if (_disposed) return;
        _loading = true;
        try
        {
            AlbumPaletteCheck.IsChecked = _settings.UseAlbumPalette;
            VisualBackdropCheck.IsChecked = _settings.UseVisualBackdrop;
            TransportHudCheck.IsChecked = _settings.ShowTransportHud;
            FullscreenHideCheck.IsChecked = _settings.HideInFullscreen;
            NetEaseCheck.IsChecked = _settings.EnableNetEaseFallback;
            BezelEnabledCheck.IsChecked = _settings.BezelEnabled;
            BezelNotchCheck.IsChecked = _settings.BezelNotchCompensation;
            FontFamilyCombo.SelectedIndex = _settings.FontFamily switch
            {
                "Segoe UI" => 1,
                "Cascadia Mono" => 2,
                "Consolas" => 3,
                "Georgia" => 4,
                "Bahnschrift" => 5,
                _ => 0
            };
            BezelAnimCombo.SelectedIndex = _settings.BezelAnimationMode switch
            {
                "MusicSync" => 1,
                "Idle" => 2,
                "NoAnimation" => 3,
                _ => 0
            };
            PlayerCombo.SelectedIndex = _settings.PreferredPlayer switch
            {
                "Spotify" => 1,
                "Apple Music" => 2,
                _ => 0
            };
            FpsCombo.SelectedIndex = _settings.MaxFps <= 30 ? 1 : 0;
            FontScaleSlider.Value = Math.Clamp(_settings.FontSizePx / 28f, FontScaleSlider.Minimum, FontScaleSlider.Maximum);
            OpacitySlider.Value = Math.Clamp(_settings.BackdropOpacity, OpacitySlider.Minimum, OpacitySlider.Maximum);
            UpdateReadouts();
        }
        finally
        {
            _loading = false;
        }
        RenderPreview();
    }

    private static string GetTagline(string id) => id switch
    {
        "fisheye" => "Convex optical lens bulge & word zoom",
        "wall3d" => "Receding perspective lyric plane",
        "messages" => "Last 3 stacked pills & live active bubble",
        "codestyle" => "Monospace buffer, comments & cursor",
        "branches" => "Central trunk & haphazard lyric branches",
        "constellation" => "4-point star nodes & fading constellation links",
        "emojistream" => "Flowing beats & mood-reactive emojis",
        "retro-vinyl" => "Spinning album-art vinyl/CD disc & stacked lyrics",
        "kinetic-echo" => "3-row hero word echo trail & tilted pill badge",
        _ => "Visual lyric style"
    };

    private void RenderPreview()
    {
        if (_disposed) return;
        var renderer = RendererRegistry.GetById(_settings.ActiveStyleId);
        var frame = SampleLyrics.EvaluateAt(_previewMs, _previewPlaying, _previewLines) with
        {
            TrackTitle = _previewTitle,
            IsInstrumental = _previewInstrumental,
            LoadState = _previewLoadState
        };
        uint accent = _settings.UseAlbumPalette ? _previewAccentArgb : StyleTheme.StudioDefault.AccentArgb;
        uint backdrop = _settings.UseAlbumPalette ? _previewBackdropArgb : StyleTheme.StudioDefault.BackdropArgb;
        uint textPrimary = _settings.OverrideLyricColors && _settings.CustomPrimaryTextArgb != 0
            ? _settings.CustomPrimaryTextArgb
            : StyleTheme.StudioDefault.TextPrimaryArgb;
        uint textMuted = _settings.OverrideLyricColors && _settings.CustomSecondaryTextArgb != 0
            ? _settings.CustomSecondaryTextArgb
            : StyleTheme.StudioDefault.TextMutedArgb;
        if (_settings.OverrideLyricColors && _settings.CustomActiveWordArgb != 0)
            accent = _settings.CustomActiveWordArgb;
        var bezelAnim = Enum.TryParse<BezelAnimationMode>(_settings.BezelAnimationMode, true, out var ba) ? ba : BezelAnimationMode.Default;
        var vinylMode = Enum.TryParse<VinylAnimationMode>(_settings.VinylAnimationMode, true, out var vm) ? vm : VinylAnimationMode.Spin;
        var theme = StyleTheme.StudioDefault with
        {
            AccentArgb = accent,
            TextPrimaryArgb = textPrimary,
            TextMutedArgb = textMuted,
            BackdropArgb = backdrop,
            FontScale = (float)FontScaleSlider.Value,
            BackdropOpacity = (float)OpacitySlider.Value,
            FontFamily = _settings.FontFamily,
            VinylMode = vinylMode,
            UseVisualBackdrop = _settings.UseVisualBackdrop,
            BezelEnabled = _settings.BezelEnabled,
            BezelAnimation = bezelAnim,
            BezelThickness = _settings.BezelThickness,
            BezelGlow = _settings.BezelGlow,
            BezelNotchCompensation = _settings.BezelNotchCompensation
        };
        PreviewCanvas.UpdateState(renderer, in frame, in theme);
        double maxMs = Math.Max(1, ScrubSlider.Maximum);
        ScrubTimeText.Text = $"{TimeSpan.FromMilliseconds(_previewMs):mm\\:ss\\.f} / {TimeSpan.FromMilliseconds(maxMs):mm\\:ss\\.f}";
    }

    private void UpdateReadouts()
    {
        FontScaleText.Text = $"{FontScaleSlider.Value:0.00}x";
        OpacityText.Text = $"{OpacitySlider.Value * 100:0}%";
        SyncOffsetText.Text = _settings.GlobalOffsetMs >= 0
            ? $"+{_settings.GlobalOffsetMs} ms"
            : $"{_settings.GlobalOffsetMs} ms";
    }

    private void OnStyleSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (StyleCombo.SelectedItem is StyleCard card)
        {
            _settings.ActiveStyleId = card.Id;
            SettingsStore.Save(_settings);
            SettingsChanged?.Invoke();
            RenderPreview();
        }
    }

    private void OnCalibrationChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        _settings.FontSizePx = (float)(FontScaleSlider.Value * 28.0);
        _settings.BackdropOpacity = (float)OpacitySlider.Value;
        UpdateReadouts();
        SettingsStore.Save(_settings);
        SettingsChanged?.Invoke();
        RenderPreview();
    }

    private void OnOptionChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool paletteWas = _settings.UseAlbumPalette;
        _settings.UseAlbumPalette = AlbumPaletteCheck.IsChecked ?? true;
        _settings.UseVisualBackdrop = VisualBackdropCheck.IsChecked ?? false;
        _settings.ShowTransportHud = TransportHudCheck.IsChecked ?? true;
        _settings.HideInFullscreen = FullscreenHideCheck.IsChecked ?? true;
        _settings.EnableNetEaseFallback = NetEaseCheck.IsChecked ?? false;
        _settings.BezelEnabled = BezelEnabledCheck.IsChecked ?? false;
        _settings.BezelNotchCompensation = BezelNotchCheck.IsChecked ?? false;
        SettingsStore.Save(_settings);
        if (!paletteWas && _settings.UseAlbumPalette)
            PaletteToggleRequested?.Invoke();
        SettingsChanged?.Invoke();
        RenderPreview();
    }

    private void OnFontFamilyChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.FontFamily = (FontFamilyCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Segoe UI Variable Display";
        SettingsStore.Save(_settings);
        SettingsChanged?.Invoke();
        RenderPreview();
    }

    private void OnBezelAnimChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.BezelAnimationMode = (BezelAnimCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Default";
        SettingsStore.Save(_settings);
        SettingsChanged?.Invoke();
        RenderPreview();
    }

    private void OnPlayerSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.PreferredPlayer = PlayerCombo.SelectedIndex switch
        {
            1 => "Spotify",
            2 => "Apple Music",
            _ => "Auto"
        };
        SettingsStore.Save(_settings);
        SettingsChanged?.Invoke();
    }

    private void OnFpsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.MaxFps = FpsCombo.SelectedIndex == 1 ? 30 : 60;
        SettingsStore.Save(_settings);
        SettingsChanged?.Invoke();
    }

    private void OnStartupChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.StartWithWindows = StartupCheck.IsChecked ?? false;
        StartupRegistry.SetEnabled(_settings.StartWithWindows);
        SettingsStore.Save(_settings);
    }

    private void OnScrubChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingScrub) return;
        _previewMs = ScrubSlider.Value;
        RenderPreview();
    }

    private void OnTogglePreviewPlay(object? sender, RoutedEventArgs e)
    {
        _previewPlaying = !_previewPlaying;
        PreviewPlayBtn.Content = _previewPlaying ? "Pause" : "Play";
        if (_previewPlaying) SchedulePreviewFrame();
    }

    private void OnOffsetEarlier(object? sender, RoutedEventArgs e) => NudgeOffset(-50);
    private void OnOffsetLater(object? sender, RoutedEventArgs e) => NudgeOffset(50);
    private void OnOffsetReset(object? sender, RoutedEventArgs e) => NudgeOffset(-_settings.GlobalOffsetMs);

    private void NudgeOffset(int delta)
    {
        _settings.GlobalOffsetMs += delta;
        UpdateReadouts();
        SettingsStore.Save(_settings);
        SettingsChanged?.Invoke();
    }

    private void OnReloadLyrics(object? sender, RoutedEventArgs e) => ReloadLyricsRequested?.Invoke();

    private void OnOpenCacheFolder(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.CacheDir);
        string launcher = OperatingSystem.IsMacOS() ? "open" : (OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open");
        Process.Start(new ProcessStartInfo(launcher, SettingsStore.CacheDir) { UseShellExecute = true });
    }

    private void OnToggleDragMode(object? sender, RoutedEventArgs e) => DragModeRequested?.Invoke();
    private void OnToggleVisibility(object? sender, RoutedEventArgs e) => VisibilityToggleRequested?.Invoke();
    private void OnToggleFullscreen(object? sender, RoutedEventArgs e) => FullscreenToggleRequested?.Invoke();
    private void OnResetPosition(object? sender, RoutedEventArgs e) => ResetPositionRequested?.Invoke();
}
