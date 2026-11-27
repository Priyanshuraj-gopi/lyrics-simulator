using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LyricsSimulator.App.Platform;
using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;

namespace LyricsSimulator.App.UI;

public sealed record StyleOption(string Id, string DisplayName);

public partial class OverlayWindow : Window
{
    private readonly List<StyleOption> _styleOptions;
    private readonly DispatcherTimer _saveDebounce;
    private readonly DispatcherTimer _hoverHitTimer;
    private nint _hwnd;
    private bool _locked = true;
    private bool _suppressPersist;
    private bool _syncingStyle;
    private bool _tempClickThroughReleased;
    private bool _menuFlyoutOpen;
    private bool _isFullscreen;
    private bool _isMaximized;
    private double _preFsW;
    private double _preFsH;
    private int _preFsX;
    private int _preFsY;
    private bool? _lastFrostEnabled;
    private HotkeyRegistrationResult _hotkeys;
    private AppSettings _settings = new();

    public nint Hwnd => _hwnd;
    internal HotkeyRegistrationResult HotkeyStatus => _hotkeys;
    public event Action<int>? OffsetNudged;
    public event Action? OffsetResetRequested;
    public event Action? LockToggled;
    public event Action? HideRequested;
    public event Action<string>? StyleSelected;
    public event Action? FullscreenToggled;
    public event Action<bool>? MaximizeChanged;
    public event Action? RecenterRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ReloadLyricsRequested;
    public event Action? SettingsAppliedFromOverlay;
    public event Action? CloseRequested;

    public OverlayWindow()
    {
        InitializeComponent();
        _styleOptions = RendererRegistry.All.Select(r => new StyleOption(r.Id, r.DisplayName)).ToList();
        OverlayStyleCombo.ItemsSource = _styleOptions;

        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            SettingsStore.Save(_settings);
        };

        _hoverHitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        _hoverHitTimer.Tick += (_, _) => UpdateHoverClickThrough();

        PointerPressed += OnWindowPointerPressed;
        PositionChanged += (_, _) => SchedulePersistBounds();
        SizeChanged += (_, _) => SchedulePersistBounds();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                if (WindowState == WindowState.Minimized)
                    _hoverHitTimer.Stop();
                else if (_locked && IsVisible && _hwnd != 0 && !_hoverHitTimer.IsEnabled)
                    _hoverHitTimer.Start();
            }
        };
    }

    public void BindSettings(AppSettings settings)
    {
        _settings = settings;
        _suppressPersist = true;
        try
        {
            Width = Math.Max(360, settings.OverlayWidth);
            Height = Math.Max(120, settings.OverlayHeight);
        }
        finally
        {
            _suppressPersist = false;
        }
        UpdateOffsetText();
        UpdateStyleSelection(settings.ActiveStyleId);
    }

    public void UpdateStyleSelection(string styleId)
    {
        _syncingStyle = true;
        try
        {
            var match = _styleOptions.FirstOrDefault(o => string.Equals(o.Id, styleId, StringComparison.OrdinalIgnoreCase)) ?? _styleOptions[0];
            if (OverlayStyleCombo != null) OverlayStyleCombo.SelectedItem = match;
        }
        finally
        {
            _syncingStyle = false;
        }
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        _tempClickThroughReleased = false;
        DragChrome.IsVisible = !locked;
        DragHandleBadge.IsVisible = !locked;
        ResizeGrip.IsVisible = !locked && !_isFullscreen && !_isMaximized;
        double chromeOpacity = locked ? 0.22 : 1.0;
        if (TopControlsBar != null) TopControlsBar.Opacity = chromeOpacity;
        if (TransportDock != null) TransportDock.Opacity = chromeOpacity;
        Win32Interop.ApplyOverlayStyle(_hwnd, locked);
        if (locked && IsVisible && _hwnd != 0)
            _hoverHitTimer.Start();
        else
            _hoverHitTimer.Stop();
    }

    public void SetFullscreen(bool fullscreen)
    {
        if (_isFullscreen == fullscreen) return;
        if (fullscreen && !_isMaximized)
        {
            _preFsW = Width;
            _preFsH = Height;
            _preFsX = Position.X;
            _preFsY = Position.Y;
        }

        _isFullscreen = fullscreen;
        if (fullscreen) _isMaximized = false;

        ApplyWindowSpanState();
        MaximizeChanged?.Invoke(_isMaximized);
    }

    private void ToggleMaximizeFit()
    {
        if (_isFullscreen)
        {
            FullscreenToggled?.Invoke();
            return;
        }
        if (!_isMaximized)
        {
            _preFsW = Width;
            _preFsH = Height;
            _preFsX = Position.X;
            _preFsY = Position.Y;
        }
        _isMaximized = !_isMaximized;
        ApplyWindowSpanState();
        MaximizeChanged?.Invoke(_isMaximized);
    }

    private void ApplyWindowSpanState()
    {
        bool expanded = _isFullscreen || _isMaximized;
        _suppressPersist = true;
        try
        {
            if (expanded)
            {
                CanResize = false;
                var scr = Screens.ScreenFromWindow(this) ?? Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
                double scale = scr is { Scaling: > 0.1 } ? scr.Scaling : 1.0;

                if (Win32Interop.TryGetMonitorBoundsPixels(_hwnd, out var mon, out var work))
                {
                    var target = _isFullscreen ? mon : work;
                    Position = new PixelPoint(target.Left, target.Top);
                    Width = target.Width / scale;
                    Height = target.Height / scale;
                    Win32Interop.SetWindowBoundsPixels(_hwnd, target.Left, target.Top, target.Width, target.Height);
                }
                else if (scr != null)
                {
                    var targetRect = _isFullscreen ? scr.Bounds : scr.WorkingArea;
                    Position = targetRect.Position;
                    Width = targetRect.Width / scale;
                    Height = targetRect.Height / scale;
                }
            }
            else
            {
                CanResize = true;
                if (_preFsW >= 360 && _preFsH >= 120)
                {
                    Width = _preFsW;
                    Height = _preFsH;
                    Position = new PixelPoint(_preFsX, _preFsY);
                }
            }
        }
        finally
        {
            _suppressPersist = false;
        }

        if (ResizeGrip != null) ResizeGrip.IsVisible = !_locked && !expanded;
        if (MaximizeIcon != null)
        {
            MaximizeIcon.Data = global::Avalonia.Media.Geometry.Parse(expanded
                ? "M 0,3 L 6,3 L 6,9 L 0,9 Z M 2,3 L 2,1 L 8,1 L 8,7 L 6,7"
                : "M 0,1 L 8,1 L 8,9 L 0,9 Z");
        }
        if (DragChrome != null) DragChrome.CornerRadius = new CornerRadius(expanded ? 0 : 12);

        if (_hwnd != 0)
            Win32Interop.ApplyAppleFrostBackdrop(_hwnd, _lastFrostEnabled ?? (_settings.BackdropOpacity > 0.01f), rounded: !expanded);

        if (!expanded) ClampToVisibleScreen();
    }

    public void RenderFrame(ILyricRenderer renderer, in LyricFrame frame, in StyleTheme theme)
    {
        bool frost = theme.BackdropOpacity > 0.01f;
        if (_hwnd != 0 && _lastFrostEnabled != frost)
        {
            _lastFrostEnabled = frost;
            Win32Interop.ApplyAppleFrostBackdrop(_hwnd, frost, rounded: !(_isFullscreen || _isMaximized));
        }
        Canvas.UpdateState(renderer, in frame, in theme);
    }

    public void UpdateOffsetText() => SyncMenuState();

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_hwnd == 0)
        {
            _hwnd = TryGetPlatformHandle()?.Handle ?? 0;
            _hotkeys = Win32Interop.RegisterOverlayHotkeys(_hwnd);
#if WINDOWS
            Win32Properties.AddWndProcHookCallback(this, WndProcHook);
#endif
        }
        Win32Interop.ApplyOverlayStyle(_hwnd, _locked);
        _lastFrostEnabled = _settings.BackdropOpacity > 0.01f;
        Win32Interop.ApplyAppleFrostBackdrop(_hwnd, _lastFrostEnabled.Value, rounded: !(_isFullscreen || _isMaximized));
        if (_locked && IsVisible) _hoverHitTimer.Start();
        ClampToVisibleScreen();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _isFullscreen)
        {
            e.Handled = true;
            FullscreenToggled?.Invoke();
        }
        else if (e.Key == Key.F11)
        {
            e.Handled = true;
            FullscreenToggled?.Invoke();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _hoverHitTimer.Stop();
        if (_saveDebounce.IsEnabled)
        {
            _saveDebounce.Stop();
            SettingsStore.Save(_settings);
        }
        Win32Interop.UnregisterOverlayHotkeys(_hwnd, _hotkeys);
#if WINDOWS
        Win32Properties.RemoveWndProcHookCallback(this, WndProcHook);
#endif
        base.OnClosed(e);
    }

    public void ClampToVisibleScreen()
    {
        if (_isFullscreen || _isMaximized || WindowState == WindowState.Minimized) return;
        var all = Screens.All;
        if (all.Count == 0) return;

        var primary = Screens.Primary ?? all[0];
        int primaryIdx = 0;
        var rects = new (ScreenRect WorkingArea, double Scaling)[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            if (ReferenceEquals(all[i], primary)) primaryIdx = i;
            var wa = all[i].WorkingArea;
            rects[i] = (new ScreenRect(wa.X, wa.Y, wa.Right, wa.Bottom), all[i].Scaling);
        }

        bool hasCustom = OverlayLayoutCalculator.ResolveHasCustomPosition(
            _settings.HasCustomPosition, _settings.OverlayX, _settings.OverlayY);
        var result = OverlayLayoutCalculator.ComputeBounds(
            rects,
            primaryIdx,
            hasCustom,
            _settings.OverlayX,
            _settings.OverlayY,
            Width,
            Height,
            MinWidth,
            MinHeight);

        _suppressPersist = true;
        try
        {
            if (Math.Abs(Width - result.WidthDip) > 0.5) Width = result.WidthDip;
            if (Math.Abs(Height - result.HeightDip) > 0.5) Height = result.HeightDip;
            Position = new PixelPoint(result.X, result.Y);
        }
        finally
        {
            _suppressPersist = false;
        }

        if (result.PersistBounds)
        {
            _settings.HasCustomPosition = true;
            _settings.OverlayX = result.X;
            _settings.OverlayY = result.Y;
            _settings.OverlayWidth = result.WidthDip;
            _settings.OverlayHeight = result.HeightDip;
            _saveDebounce.Stop();
            _saveDebounce.Start();
        }
    }

#if WINDOWS
    private nint WndProcHook(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Interop.WmHotkey)
        {
            int id = (int)wParam;
            if (id == Win32Interop.HotkeyDragId) { LockToggled?.Invoke(); handled = true; }
            else if (id == Win32Interop.HotkeyHideId) { HideRequested?.Invoke(); handled = true; }
        }
        return 0;
    }
#endif

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_locked && !_isFullscreen && !_isMaximized && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_locked && !_isFullscreen && !_isMaximized && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            BeginResizeDrag(WindowEdge.SouthEast, e);
        }
    }

    private void SchedulePersistBounds()
    {
        if (_suppressPersist || _isFullscreen || _isMaximized || WindowState == WindowState.Minimized || !IsVisible || _hwnd == 0) return;
        _settings.HasCustomPosition = true;
        _settings.OverlayX = Position.X;
        _settings.OverlayY = Position.Y;
        _settings.OverlayWidth = Width;
        _settings.OverlayHeight = Height;
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    private void UpdateHoverClickThrough()
    {
        if (!_locked || _hwnd == 0 || !IsVisible) return;
        bool shouldAccept = OverlayStyleCombo.IsDropDownOpen || _menuFlyoutOpen
            || IsCursorOverElement(TopControlsBar)
            || IsCursorOverElement(TransportDock);
        if (shouldAccept != _tempClickThroughReleased)
        {
            _tempClickThroughReleased = shouldAccept;
            Win32Interop.ApplyOverlayStyle(_hwnd, clickThrough: !shouldAccept);
        }
        double chromeOpacity = (!_locked || shouldAccept) ? 1.0 : 0.22;
        if (TopControlsBar != null) TopControlsBar.Opacity = chromeOpacity;
        if (TransportDock != null) TransportDock.Opacity = chromeOpacity;
    }

    private static bool IsCursorOverElement(Control? element)
    {
        if (element == null || !element.IsVisible || element.Bounds.Width <= 1 || element.Bounds.Height <= 1)
            return false;
        if (!Win32Interop.TryGetCursorPos(out int cx, out int cy))
            return false;
        var tl = element.PointToScreen(new Point(0, 0));
        var br = element.PointToScreen(new Point(element.Bounds.Width, element.Bounds.Height));
        return cx >= tl.X - 4 && cx <= br.X + 4 && cy >= tl.Y - 4 && cy <= br.Y + 4;
    }

    public void UpdateTransportState(bool isPlaying, PlaybackCapabilities caps)
    {
        if (TransportDock != null)
            TransportDock.IsVisible = _settings.ShowTransportHud;
        if (PlayPauseBtn != null)
        {
            PlayPauseBtn.IsEnabled = caps.HasSession && caps.CanPlayPause;
            PlayPauseBtn.Opacity = PlayPauseBtn.IsEnabled ? 1.0 : 0.42;
        }
        if (PrevTrackBtn != null)
        {
            PrevTrackBtn.IsEnabled = caps.HasSession && caps.CanPrevious;
            PrevTrackBtn.Opacity = PrevTrackBtn.IsEnabled ? 1.0 : 0.35;
        }
        if (NextTrackBtn != null)
        {
            NextTrackBtn.IsEnabled = caps.HasSession && caps.CanNext;
            NextTrackBtn.Opacity = NextTrackBtn.IsEnabled ? 1.0 : 0.35;
        }
        bool canSeek = caps.HasSession && caps.CanSeek;
        if (SeekBackBtn != null)
        {
            SeekBackBtn.IsEnabled = canSeek;
            SeekBackBtn.Opacity = canSeek ? 1.0 : 0.35;
        }
        if (SeekFwdBtn != null)
        {
            SeekFwdBtn.IsEnabled = canSeek;
            SeekFwdBtn.Opacity = canSeek ? 1.0 : 0.35;
        }
        if (PlayPauseIcon != null)
        {
            PlayPauseIcon.Data = global::Avalonia.Media.Geometry.Parse(isPlaying
                ? "M 1,1 L 3.5,1 L 3.5,9 L 1,9 Z M 6.5,1 L 9,1 L 9,9 L 6.5,9 Z"
                : "M 2,1 L 9,5 L 2,9 Z");
        }
    }

    private void SyncMenuState()
    {
        if (MenuSyncResetItem == null) return;
        string offsetStr = _settings.GlobalOffsetMs >= 0 ? $"+{_settings.GlobalOffsetMs} ms" : $"{_settings.GlobalOffsetMs} ms";
        MenuSyncResetItem.Header = $"Reset Sync ({offsetStr})";
        MenuAlbumThemeItem.Header = $"{(_settings.UseAlbumPalette ? "✓ " : "   ")}Album Art Theme";
        if (MenuVisualBackdropItem != null)
            MenuVisualBackdropItem.Header = $"{(_settings.UseVisualBackdrop ? "✓ " : "   ")}Visual Backdrop (Album Blur)";
        if (MenuTransportHudItem != null)
            MenuTransportHudItem.Header = $"{(_settings.ShowTransportHud ? "✓ " : "   ")}Show Transport HUD";
        if (MenuBezelEnabledItem != null)
            MenuBezelEnabledItem.Header = $"{(_settings.BezelEnabled ? "✓ " : "   ")}Ambient Edge Bezel";
        if (MenuBezelNotchItem != null)
            MenuBezelNotchItem.Header = $"{(_settings.BezelNotchCompensation ? "✓ " : "   ")}Notch Compensation";
        MenuFsPauseItem.Header = $"{(_settings.HideInFullscreen ? "✓ " : "   ")}Pause in Fullscreen Apps";
        MenuNetEaseItem.Header = $"{(_settings.EnableNetEaseFallback ? "✓ " : "   ")}NetEase .yrc Fallback";
        MenuDragModeItem.Header = _locked ? "Unlock & Drag (Ctrl+Alt+L)" : "Lock Overlay (Ctrl+Alt+L)";
        MenuFullscreenItem.Header = $"{(_isFullscreen ? "✓ " : "   ")}Full Screen (F11 / Esc)";
        MenuMaximizeItem.Header = _isMaximized ? "Restore Window Size" : "Fit Screen (Maximize)";
    }

    private void OnMenuFlyoutOpened(object? sender, EventArgs e)
    {
        _menuFlyoutOpen = true;
        SyncMenuState();
        UpdateHoverClickThrough();
    }

    private void OnMenuFlyoutClosed(object? sender, EventArgs e)
    {
        _menuFlyoutOpen = false;
        UpdateHoverClickThrough();
    }

    private void OnOverlayStyleSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingStyle) return;
        if (sender is ComboBox { SelectedItem: StyleOption opt })
        {
            UpdateStyleSelection(opt.Id);
            StyleSelected?.Invoke(opt.Id);
        }
    }

    private void OnOverlayStyleDropDownClosed(object? sender, EventArgs e) => UpdateHoverClickThrough();

    private void OnMenuSelectBackdrop(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: not null } item && double.TryParse(item.Tag.ToString(), CultureInfo.InvariantCulture, out double op))
        {
            _settings.BackdropOpacity = (float)Math.Clamp(op, 0.0, 0.85);
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuSelectFontScale(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: not null } item && double.TryParse(item.Tag.ToString(), CultureInfo.InvariantCulture, out double scale))
        {
            _settings.FontSizePx = (float)Math.Clamp(scale * 28.0, 18.0, 48.0);
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuToggleAlbumTheme(object? sender, RoutedEventArgs e)
    {
        _settings.UseAlbumPalette = !_settings.UseAlbumPalette;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuToggleFullscreenPause(object? sender, RoutedEventArgs e)
    {
        _settings.HideInFullscreen = !_settings.HideInFullscreen;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuToggleNetEase(object? sender, RoutedEventArgs e)
    {
        _settings.EnableNetEaseFallback = !_settings.EnableNetEaseFallback;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuToggleVisualBackdrop(object? sender, RoutedEventArgs e)
    {
        _settings.UseVisualBackdrop = !_settings.UseVisualBackdrop;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuSelectFontFamily(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string family } && !string.IsNullOrWhiteSpace(family))
        {
            _settings.FontFamily = family;
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuSelectVinylMode(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string mode } && !string.IsNullOrWhiteSpace(mode))
        {
            _settings.VinylAnimationMode = mode;
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuSelectColorPreset(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string preset }) return;
        switch (preset)
        {
            case "WhiteGold":
                _settings.OverrideLyricColors = true;
                _settings.CustomPrimaryTextArgb = 0xFFFFFFFF;
                _settings.CustomActiveWordArgb = 0xFFFFC857;
                _settings.CustomSecondaryTextArgb = 0xFF9CA3AF;
                break;
            case "IceCyan":
                _settings.OverrideLyricColors = true;
                _settings.CustomPrimaryTextArgb = 0xFFF3F8FF;
                _settings.CustomActiveWordArgb = 0xFF38BDF8;
                _settings.CustomSecondaryTextArgb = 0xFF94A3B8;
                break;
            case "Charcoal":
                _settings.OverrideLyricColors = true;
                _settings.CustomPrimaryTextArgb = 0xFF111318;
                _settings.CustomActiveWordArgb = 0xFFD97706;
                _settings.CustomSecondaryTextArgb = 0xFF4B5563;
                break;
            default:
                _settings.OverrideLyricColors = false;
                _settings.CustomPrimaryTextArgb = 0;
                _settings.CustomActiveWordArgb = 0;
                _settings.CustomSecondaryTextArgb = 0;
                break;
        }
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuToggleTransportHud(object? sender, RoutedEventArgs e)
    {
        _settings.ShowTransportHud = !_settings.ShowTransportHud;
        if (TransportDock != null) TransportDock.IsVisible = _settings.ShowTransportHud;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuToggleBezel(object? sender, RoutedEventArgs e)
    {
        _settings.BezelEnabled = !_settings.BezelEnabled;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuSelectBezelAnimation(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string mode } && !string.IsNullOrWhiteSpace(mode))
        {
            _settings.BezelAnimationMode = mode;
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuSelectBezelThickness(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: not null } item && float.TryParse(item.Tag.ToString(), CultureInfo.InvariantCulture, out float px))
        {
            _settings.BezelThickness = Math.Clamp(px, 4f, 48f);
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuSelectBezelGlow(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: not null } item && float.TryParse(item.Tag.ToString(), CultureInfo.InvariantCulture, out float glow))
        {
            _settings.BezelGlow = Math.Clamp(glow, 0f, 1f);
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuSelectPlayer(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string player } && !string.IsNullOrWhiteSpace(player))
        {
            _settings.PreferredPlayer = player;
            SettingsStore.Save(_settings);
            SettingsAppliedFromOverlay?.Invoke();
        }
    }

    private void OnMenuToggleBezelNotch(object? sender, RoutedEventArgs e)
    {
        _settings.BezelNotchCompensation = !_settings.BezelNotchCompensation;
        SettingsStore.Save(_settings);
        SettingsAppliedFromOverlay?.Invoke();
    }

    private void OnMenuOpenSettings(object? sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
    private void OnMenuOpenCache(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.CacheDir);
        string launcher = OperatingSystem.IsMacOS() ? "open" : (OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(launcher, SettingsStore.CacheDir) { UseShellExecute = true });
    }
    private void OnMenuResetSync(object? sender, RoutedEventArgs e) => OffsetResetRequested?.Invoke();
    private void OnReloadLyrics(object? sender, RoutedEventArgs e) => ReloadLyricsRequested?.Invoke();
    private void OnToggleFullscreen(object? sender, RoutedEventArgs e) => FullscreenToggled?.Invoke();
    private void OnToggleMaximize(object? sender, RoutedEventArgs e) => ToggleMaximizeFit();
    private void OnCloseClicked(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private void OnNudgeEarlier1s(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(-1000);
    private void OnNudgeEarlier(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(-50);
    private void OnNudgeLater(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(50);
    private void OnNudgeLater1s(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(1000);
    private void OnLockClicked(object? sender, RoutedEventArgs e) => LockToggled?.Invoke();
    private void OnHideClicked(object? sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void OnRecenter(object? sender, RoutedEventArgs e) => RecenterRequested?.Invoke();

    public event Action? PlayPauseRequested;
    public event Action? PreviousTrackRequested;
    public event Action? NextTrackRequested;
    public event Action<double>? SeekRelativeRequested;

    private void OnPlayPauseClicked(object? sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();
    private void OnPrevTrackClicked(object? sender, RoutedEventArgs e) => PreviousTrackRequested?.Invoke();
    private void OnNextTrackClicked(object? sender, RoutedEventArgs e) => NextTrackRequested?.Invoke();
    private void OnSeekBackClicked(object? sender, RoutedEventArgs e) => SeekRelativeRequested?.Invoke(-10_000);
    private void OnSeekFwdClicked(object? sender, RoutedEventArgs e) => SeekRelativeRequested?.Invoke(10_000);
}
