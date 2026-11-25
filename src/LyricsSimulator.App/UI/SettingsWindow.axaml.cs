using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LyricsSimulator.App.Platform;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;

namespace LyricsSimulator.App.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _previewTimer;
    private double _previewMs = 4200;
    private bool _previewPlaying = true;
    private bool _loading = true;
    private bool _updatingScrub;

    private IReadOnlyList<LyricLine> _previewLines = SampleLyrics.PreviewLines;
    private uint _previewAccentArgb = StyleTheme.StudioDefault.AccentArgb;
    private bool _previewInstrumental;

    public event Action? SettingsChanged;
    public event Action? DragModeRequested;
    public event Action? ReloadLyricsRequested;
    public event Action? PaletteToggleRequested;

    public SettingsWindow() : this(new AppSettings()) { }

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        StyleList.ItemsSource = RendererRegistry.All;
        StyleList.SelectedItem = RendererRegistry.GetById(settings.ActiveStyleId);

        AlbumPaletteCheck.IsChecked = settings.UseAlbumPalette;
        FullscreenHideCheck.IsChecked = settings.HideInFullscreen;
        NetEaseCheck.IsChecked = settings.EnableNetEaseFallback;
        StartupCheck.IsChecked = settings.StartWithWindows;
        FontScaleSlider.Value = settings.FontSizePx / 28f;
        OpacitySlider.Value = settings.BackdropOpacity;
        PlayerCombo.SelectedIndex = settings.PreferredPlayer switch
        {
            "Spotify" => 1,
            "Apple Music" => 2,
            _ => 0
        };
        FpsCombo.SelectedIndex = settings.MaxFps <= 30 ? 1 : 0;

        UpdateReadouts();
        _loading = false;

        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _previewTimer.Tick += (_, _) =>
        {
            if (!_previewPlaying) return;
            double maxMs = _previewLines.Count > 0 ? Math.Max(2000, _previewLines[^1].EndMs) : 10200;
            _previewMs = (_previewMs + 33) % maxMs;
            _updatingScrub = true;
            ScrubSlider.Maximum = maxMs;
            ScrubSlider.Value = _previewMs;
            _updatingScrub = false;
            RenderPreview();
        };
        Opened += (_, _) => { RenderPreview(); _previewTimer.Start(); };
        Closed += (_, _) => _previewTimer.Stop();
    }

    public void UpdateActiveSource(string label, IReadOnlyList<LyricLine>? liveLines = null, uint? accentArgb = null, bool isInstrumental = false)
    {
        if (ActiveSourceLabel != null)
            ActiveSourceLabel.Text = label;

        _previewLines = liveLines is { Count: > 0 } ? liveLines : SampleLyrics.PreviewLines;
        _previewAccentArgb = accentArgb ?? StyleTheme.StudioDefault.AccentArgb;
        _previewInstrumental = isInstrumental;

        double maxMs = _previewLines.Count > 0 ? Math.Max(2000, _previewLines[^1].EndMs) : 10200;
        _updatingScrub = true;
        ScrubSlider.Maximum = maxMs;
        if (_previewMs > maxMs) _previewMs = 0;
        ScrubSlider.Value = _previewMs;
        _updatingScrub = false;
        RenderPreview();
    }

    public void SyncSelectedStyle(string styleId)
    {
        _loading = true;
        StyleList.SelectedItem = RendererRegistry.GetById(styleId);
        _loading = false;
        RenderPreview();
    }

    private void RenderPreview()
    {
        var renderer = RendererRegistry.GetById(_settings.ActiveStyleId);
        var frame = SampleLyrics.EvaluateAt(_previewMs, _previewPlaying, _previewLines) with
        {
            IsInstrumental = _previewInstrumental
        };
        uint accent = _settings.UseAlbumPalette ? _previewAccentArgb : StyleTheme.StudioDefault.AccentArgb;
        var theme = StyleTheme.StudioDefault with
        {
            AccentArgb = accent,
            FontScale = (float)FontScaleSlider.Value,
            BackdropOpacity = (float)OpacitySlider.Value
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
        if (StyleList.SelectedItem is ILyricRenderer r)
        {
            _settings.ActiveStyleId = r.Id;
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
        _settings.HideInFullscreen = FullscreenHideCheck.IsChecked ?? true;
        _settings.EnableNetEaseFallback = NetEaseCheck.IsChecked ?? false;
        SettingsStore.Save(_settings);
        if (!paletteWas && _settings.UseAlbumPalette)
            PaletteToggleRequested?.Invoke();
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
        Process.Start(new ProcessStartInfo("explorer.exe", SettingsStore.CacheDir) { UseShellExecute = true });
    }

    private void OnToggleDragMode(object? sender, RoutedEventArgs e) => DragModeRequested?.Invoke();
}
