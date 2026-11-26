using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LyricsSimulator.App.Platform;
using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;

namespace LyricsSimulator.App.UI;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _saveDebounce;
    private nint _hwnd;
    private bool _locked = true;
    private bool _suppressPersist;
    private HotkeyRegistrationResult _hotkeys;
    private AppSettings _settings = new();
    private uint _lastTintArgb = StyleTheme.StudioDefault.BackdropArgb;
    private double _lastBackdropAlpha = -1;

    public nint Hwnd => _hwnd;
    internal HotkeyRegistrationResult HotkeyStatus => _hotkeys;
    public event Action<int>? OffsetNudged;
    public event Action? LockToggled;
    public event Action? HideRequested;
    public event Action? CycleStyleRequested;
    public event Action? RecenterRequested;

    public OverlayWindow()
    {
        InitializeComponent();
        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            SettingsStore.Save(_settings);
        };

        PointerPressed += OnWindowPointerPressed;
        PositionChanged += (_, _) => SchedulePersistBounds();
        SizeChanged += (_, _) => SchedulePersistBounds();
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
        UpdateStyleLabel(RendererRegistry.GetById(settings.ActiveStyleId).DisplayName);
        SyncBackdrop(settings.BackdropOpacity, StyleTheme.StudioDefault.BackdropArgb);
    }

    public void UpdateStyleLabel(string displayName)
    {
        if (StyleCycleBtn != null)
            StyleCycleBtn.Content = $"{displayName} ↻";
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        DragChrome.IsVisible = !locked;
        Win32Interop.ApplyOverlayStyle(_hwnd, locked);
    }

    public void RenderFrame(ILyricRenderer renderer, in LyricFrame frame, in StyleTheme theme)
    {
        SyncBackdrop(theme.BackdropOpacity, theme.BackdropArgb);
        Canvas.UpdateState(renderer, in frame, in theme);
    }

    private void SyncBackdrop(float backdropOpacity, uint backdropArgb)
    {
        if (FrostedBackdrop == null) return;
        bool show = backdropOpacity > 0.01f;
        if (FrostedBackdrop.IsVisible != show)
            FrostedBackdrop.IsVisible = show;
        double targetAlpha = Math.Clamp(backdropOpacity * 1.15, 0.0, 1.0);
        if (Math.Abs(_lastBackdropAlpha - targetAlpha) > 0.01)
        {
            _lastBackdropAlpha = targetAlpha;
            FrostedBackdrop.Opacity = targetAlpha;
        }
        if (_lastTintArgb != backdropArgb && FrostedBackdrop.Material is ExperimentalAcrylicMaterial mat)
        {
            _lastTintArgb = backdropArgb;
            byte r = (byte)((backdropArgb >> 16) & 0xFF);
            byte g = (byte)((backdropArgb >> 8) & 0xFF);
            byte b = (byte)(backdropArgb & 0xFF);
            var tint = Color.FromRgb(r, g, b);
            mat.TintColor = tint;
            mat.FallbackColor = Color.FromArgb(0xB8, r, g, b);
        }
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
        ClampToVisibleScreen();
    }

    protected override void OnClosed(EventArgs e)
    {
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
        if (_suppressPersist || !IsVisible || _hwnd == 0) return;
        _settings.HasCustomPosition = true;
        _settings.OverlayX = Position.X;
        _settings.OverlayY = Position.Y;
        _settings.OverlayWidth = Width;
        _settings.OverlayHeight = Height;
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    private void OnNudgeEarlier(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(-50);
    private void OnNudgeLater(object? sender, RoutedEventArgs e) => OffsetNudged?.Invoke(50);
    private void OnLockClicked(object? sender, RoutedEventArgs e) => LockToggled?.Invoke();
    private void OnHideClicked(object? sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void OnCycleStyle(object? sender, RoutedEventArgs e) => CycleStyleRequested?.Invoke();
    private void OnRecenter(object? sender, RoutedEventArgs e) => RecenterRequested?.Invoke();
}
