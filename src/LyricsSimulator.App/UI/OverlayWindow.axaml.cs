using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LyricsSimulator.App.Platform;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;

namespace LyricsSimulator.App.UI;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _saveDebounce;
    private nint _hwnd;
    private bool _locked = true;
    private AppSettings _settings = new();

    public nint Hwnd => _hwnd;
    public event Action<int>? OffsetNudged;
    public event Action? LockToggled;
    public event Action? HideRequested;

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
        Width = Math.Max(360, settings.OverlayWidth);
        Height = Math.Max(120, settings.OverlayHeight);
        UpdateOffsetText();
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        DragChrome.IsVisible = !locked;
        Win32Interop.ApplyOverlayStyle(_hwnd, locked);
    }

    public void RenderFrame(ILyricRenderer renderer, in LyricFrame frame, in StyleTheme theme) =>
        Canvas.UpdateState(renderer, in frame, in theme);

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
            Win32Interop.RegisterOverlayHotkeys(_hwnd);
            Win32Properties.AddWndProcHookCallback(this, WndProcHook);
        }
        Win32Interop.ApplyOverlayStyle(_hwnd, _locked);
        ClampToVisibleScreen();
    }

    protected override void OnClosed(EventArgs e)
    {
        _saveDebounce.Stop();
        Win32Interop.UnregisterOverlayHotkeys(_hwnd);
        Win32Properties.RemoveWndProcHookCallback(this, WndProcHook);
        base.OnClosed(e);
    }

    public void ClampToVisibleScreen()
    {
        var screens = Screens;
        var primary = screens.Primary ?? screens.All.FirstOrDefault();
        if (primary == null) return;

        var area = primary.WorkingArea;
        if (_settings.OverlayX < 0 || _settings.OverlayY < 0)
        {
            int x = area.X + (int)((area.Width - Width * primary.Scaling) / 2);
            int y = area.Y + area.Height - (int)(Height * primary.Scaling) - 48;
            Position = new PixelPoint(x, y);
            return;
        }

        var target = new PixelPoint((int)_settings.OverlayX, (int)_settings.OverlayY);
        var hostScreen = screens.All.FirstOrDefault(s => s.WorkingArea.Contains(target));
        if (hostScreen == null)
        {
            Width = Math.Min(Width, area.Width / primary.Scaling - 40);
            Height = Math.Min(Height, area.Height / primary.Scaling - 40);
            Position = new PixelPoint(area.X + 40, area.Y + 40);
            SchedulePersistBounds();
            return;
        }

        var wa = hostScreen.WorkingArea;
        int maxX = wa.Right - (int)(Width * hostScreen.Scaling);
        int maxY = wa.Bottom - (int)(Height * hostScreen.Scaling);
        int clampedX = Math.Clamp(target.X, wa.X, Math.Max(wa.X, maxX));
        int clampedY = Math.Clamp(target.Y, wa.Y, Math.Max(wa.Y, maxY));
        Position = new PixelPoint(clampedX, clampedY);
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
        if (!IsVisible || _hwnd == 0) return;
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
}
