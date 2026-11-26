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
    private bool _isFullscreen;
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
    public event Action? LockToggled;
    public event Action? HideRequested;
    public event Action<string>? StyleSelected;
    public event Action? FullscreenToggled;
    public event Action? RecenterRequested;

    public OverlayWindow()
    {
        InitializeComponent();
        _styleOptions = RendererRegistry.All.Select(r => new StyleOption(r.Id, r.DisplayName)).ToList();
        OverlayStyleCombo.ItemsSource = _styleOptions;
        DragStyleCombo.ItemsSource = _styleOptions;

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
            if (DragStyleCombo != null) DragStyleCombo.SelectedItem = match;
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
        if (FloatingBar != null) FloatingBar.IsVisible = locked;
        Win32Interop.ApplyOverlayStyle(_hwnd, locked);
        if (locked && IsVisible && _hwnd != 0)
            _hoverHitTimer.Start();
        else
            _hoverHitTimer.Stop();
    }

    public void SetFullscreen(bool fullscreen)
    {
        if (_isFullscreen == fullscreen) return;
        _isFullscreen = fullscreen;
        _suppressPersist = true;
        try
        {
            if (fullscreen)
            {
                _preFsW = Width;
                _preFsH = Height;
                _preFsX = Position.X;
                _preFsY = Position.Y;
                CanResize = false;

                var scr = Screens.ScreenFromWindow(this) ?? Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
                if (scr != null)
                {
                    double scale = scr.Scaling > 0.1 ? scr.Scaling : 1.0;
                    Position = scr.Bounds.Position;
                    Width = scr.Bounds.Width / scale;
                    Height = scr.Bounds.Height / scale;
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

        if (FullscreenBtn != null) FullscreenBtn.Content = fullscreen ? "✕ Exit" : "⛶ Full";
        if (DragFullscreenBtn != null) DragFullscreenBtn.Content = fullscreen ? "Exit Full" : "Full Screen";

        if (_hwnd != 0)
            Win32Interop.ApplyAppleFrostBackdrop(_hwnd, _lastFrostEnabled ?? (_settings.BackdropOpacity > 0.01f), rounded: !fullscreen);

        if (!fullscreen) ClampToVisibleScreen();
    }

    public void RenderFrame(ILyricRenderer renderer, in LyricFrame frame, in StyleTheme theme)
    {
        bool frost = theme.BackdropOpacity > 0.01f;
        if (_hwnd != 0 && _lastFrostEnabled != frost)
        {
            _lastFrostEnabled = frost;
            Win32Interop.ApplyAppleFrostBackdrop(_hwnd, frost, rounded: !_isFullscreen);
        }
        Canvas.UpdateState(renderer, in frame, in theme);
    }

    public void UpdateOffsetText()
    {
        if (OffsetReadout != null)
            OffsetReadout.Text = _settings.GlobalOffsetMs >= 0
                ? $"+{_settings.GlobalOffsetMs} ms"
                : $"{_settings.GlobalOffsetMs} ms";
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_hwnd == 0)
        {
            _hwnd = TryGetPlatformHandle()?.Handle ?? 0;
            _hotkeys = Win32Interop.RegisterOverlayHotkeys(_hwnd);
            Win32Properties.AddWndProcHookCallback(this, WndProcHook);
        }
        Win32Interop.ApplyOverlayStyle(_hwnd, _locked);
        _lastFrostEnabled = _settings.BackdropOpacity > 0.01f;
        Win32Interop.ApplyAppleFrostBackdrop(_hwnd, _lastFrostEnabled.Value, rounded: !_isFullscreen);
        if (_locked && IsVisible) _hoverHitTimer.Start();
        ClampToVisibleScreen();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_isFullscreen && e.Key is Key.Escape or Key.F11)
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
        Win32Properties.RemoveWndProcHookCallback(this, WndProcHook);
        base.OnClosed(e);
    }

    public void ClampToVisibleScreen()
    {
        if (_isFullscreen) return;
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

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_locked && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_locked && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            BeginResizeDrag(WindowEdge.SouthEast, e);
        }
    }

    private void SchedulePersistBounds()
    {
        if (_suppressPersist || _isFullscreen || !IsVisible || _hwnd == 0) return;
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
        bool shouldAccept = OverlayStyleCombo.IsDropDownOpen || IsCursorOverFloatingBar();
        if (shouldAccept != _tempClickThroughReleased)
        {
            _tempClickThroughReleased = shouldAccept;
            Win32Interop.ApplyOverlayStyle(_hwnd, clickThrough: !shouldAccept);
        }
    }

    private bool IsCursorOverFloatingBar()
    {
        if (FloatingBar == null || !FloatingBar.IsVisible || FloatingBar.Bounds.Width <= 1)
            return false;
        if (!Win32Interop.TryGetCursorPos(out int cx, out int cy))
            return false;
        var tl = FloatingBar.PointToScreen(new Point(0, 0));
        var br = FloatingBar.PointToScreen(new Point(FloatingBar.Bounds.Width, FloatingBar.Bounds.Height));
        return cx >= tl.X - 4 && cx <= br.X + 4 && cy >= tl.Y - 4 && cy <= br.Y + 4;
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

    private void OnToggleFullscreen(object? sender, RoutedEventArgs e) => FullscreenToggled?.Invoke();
    private void OnNudgeEarlier(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(-50);
    private void OnNudgeLater(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(50);
    private void OnLockClicked(object? sender, RoutedEventArgs e) => LockToggled?.Invoke();
    private void OnHideClicked(object? sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void OnRecenter(object? sender, RoutedEventArgs e) => RecenterRequested?.Invoke();
}
