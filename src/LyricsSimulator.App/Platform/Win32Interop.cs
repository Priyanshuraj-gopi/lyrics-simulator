using System.Runtime.InteropServices;
using LyricsSimulator.Core.Engine;

namespace LyricsSimulator.App.Platform;

internal readonly record struct HotkeyRegistrationResult(bool DragOk, int DragError, bool HideOk, int HideError)
{
    public bool HasConflict => !DragOk || !HideOk;

    public string FormatStatus()
    {
        if (!HasConflict) return "Hotkeys: Ctrl+Alt+L / H ready";
        var missing = new List<string>(2);
        if (!DragOk) missing.Add($"Ctrl+Alt+L (err {DragError})");
        if (!HideOk) missing.Add($"Ctrl+Alt+H (err {HideError})");
        return $"Hotkey conflict: {string.Join(", ", missing)} — use Tray";
    }
}

internal static partial class Win32Interop
{
#if WINDOWS
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExAppWindow = 0x00040000;
    private const nint WsExLayered = 0x00080000;
    private const nint WsExNoActivate = 0x08000000;

    private static readonly nint HwndTopMost = -1;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    public const int WmHotkey = 0x0312;
    public const int HotkeyDragId = 0xA001;
    public const int HotkeyHideId = 0xA002;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkL = 0x4C;
    private const uint VkH = 0x48;

    private const uint MonitorDefaultToNearest = 0x00000002;
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindow = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X, Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out PointStruct lpPoint);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public ScreenRect ToScreenRect() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hWnd, int id);

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int pquns);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out Rect lpRect);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out Rect pvAttribute, int cbAttribute);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint hMonitor, ref MonitorInfo lpmi);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint hWnd, char* lpClassName, int nMaxCount);

    public static void ApplyOverlayStyle(nint hwnd, bool clickThrough)
    {
        if (hwnd == 0) return;
        nint ex = GetWindowLongPtr(hwnd, GwlExStyle);
        ex = (ex | WsExLayered | WsExAppWindow) & ~(WsExToolWindow | WsExNoActivate);
        if (clickThrough)
            ex |= WsExTransparent;
        else
            ex &= ~WsExTransparent;

        SetWindowLongPtr(hwnd, GwlExStyle, ex);
        SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);
    }

    public static void ApplyAppleFrostBackdrop(nint hwnd, bool enabled, bool rounded = true)
    {
        if (hwnd == 0) return;
        int dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        int corner = rounded ? DwmwcpRound : DwmwcpDoNotRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        int backdrop = enabled ? DwmsbtTransientWindow : DwmsbtNone;
        _ = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
    }

    public static bool TryGetCursorPos(out int x, out int y)
    {
        if (GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        x = y = 0;
        return false;
    }

    public static bool TryGetMonitorBoundsPixels(nint hwnd, out ScreenRect monitor, out ScreenRect workArea)
    {
        monitor = default;
        workArea = default;
        if (hwnd == 0) return false;
        nint hMon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (hMon == 0) return false;
        var mi = new MonitorInfo { cbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;
        monitor = mi.rcMonitor.ToScreenRect();
        workArea = mi.rcWork.ToScreenRect();
        return monitor.Width > 0 && monitor.Height > 0;
    }

    public static void SetWindowBoundsPixels(nint hwnd, int x, int y, int widthPx, int heightPx)
    {
        if (hwnd == 0 || widthPx <= 0 || heightPx <= 0) return;
        SetWindowPos(hwnd, HwndTopMost, x, y, widthPx, heightPx, SwpNoActivate | SwpFrameChanged);
    }

    public static HotkeyRegistrationResult RegisterOverlayHotkeys(nint hwnd)
    {
        if (hwnd == 0) return default;
        bool drag = RegisterHotKey(hwnd, HotkeyDragId, ModControl | ModAlt, VkL);
        int dragErr = drag ? 0 : Marshal.GetLastPInvokeError();
        bool hide = RegisterHotKey(hwnd, HotkeyHideId, ModControl | ModAlt, VkH);
        int hideErr = hide ? 0 : Marshal.GetLastPInvokeError();
        return new(drag, dragErr, hide, hideErr);
    }

    public static void UnregisterOverlayHotkeys(nint hwnd, HotkeyRegistrationResult owned)
    {
        if (hwnd == 0) return;
        if (owned.DragOk) UnregisterHotKey(hwnd, HotkeyDragId);
        if (owned.HideOk) UnregisterHotKey(hwnd, HotkeyHideId);
    }

    /// <summary>
    /// Detects exclusive Direct3D fullscreen (QUNS 3/4) and true borderless fullscreen apps, ignoring maximized windows.
    /// </summary>
    public static unsafe bool IsFullscreenAppActive(nint ownOverlayHwnd = 0, nint ownSettingsHwnd = 0)
    {
        try
        {
            bool qunsFs = SHQueryUserNotificationState(out int state) == 0 && state is 3 or 4;
            if (qunsFs) return true;

            nint fg = GetForegroundWindow();
            if (fg == 0 || fg == ownOverlayHwnd || fg == ownSettingsHwnd) return false;

            char* clsBuf = stackalloc char[64];
            int clsLen = GetClassName(fg, clsBuf, 64);
            string className = clsLen > 0 ? new string(clsBuf, 0, clsLen) : string.Empty;

            nint style = GetWindowLongPtr(fg, GwlStyle);
            nint exStyle = GetWindowLongPtr(fg, GwlExStyle);
            bool isZoomed = IsZoomed(fg);

            if (!GetWindowRect(fg, out Rect winRect)) return false;
            Rect extRect = DwmGetWindowAttribute(fg, DwmwaExtendedFrameBounds, out Rect dwmRect, Marshal.SizeOf<Rect>()) == 0
                ? dwmRect
                : default;

            nint mon = MonitorFromWindow(fg, MonitorDefaultToNearest);
            if (mon == 0) return false;

            var mi = new MonitorInfo { cbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(mon, ref mi)) return false;

            return FullscreenClassifier.IsFullscreenAppActive(
                false,
                className,
                style,
                exStyle,
                isZoomed,
                winRect.ToScreenRect(),
                extRect.ToScreenRect(),
                mi.rcMonitor.ToScreenRect(),
                mi.rcWork.ToScreenRect());
        }
        catch
        {
            return false;
        }
    }
#else
    public static void ApplyOverlayStyle(nint hwnd, bool clickThrough) { }
    public static void ApplyAppleFrostBackdrop(nint hwnd, bool enabled, bool rounded = true) { }
    public static bool TryGetCursorPos(out int x, out int y) { x = y = 0; return false; }
    public static bool TryGetMonitorBoundsPixels(nint hwnd, out ScreenRect monitor, out ScreenRect workArea) { monitor = default; workArea = default; return false; }
    public static void SetWindowBoundsPixels(nint hwnd, int x, int y, int widthPx, int heightPx) { }
    public static HotkeyRegistrationResult RegisterOverlayHotkeys(nint hwnd) => new(true, 0, true, 0);
    public static void UnregisterOverlayHotkeys(nint hwnd, HotkeyRegistrationResult owned) { }
    public static bool IsFullscreenAppActive(nint ownOverlayHwnd = 0, nint ownSettingsHwnd = 0) => false;
#endif
}
