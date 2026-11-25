using System.Runtime.InteropServices;
using System.Text;

namespace LyricsSimulator.App.Platform;

internal static partial class Win32Interop
{
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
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
    private static partial bool GetWindowRect(nint hWnd, out Rect lpRect);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    public static void ApplyOverlayStyle(nint hwnd, bool clickThrough)
    {
        if (hwnd == 0) return;
        nint ex = GetWindowLongPtr(hwnd, GwlExStyle);
        ex |= WsExLayered | WsExToolWindow | WsExNoActivate;
        if (clickThrough)
            ex |= WsExTransparent;
        else
            ex &= ~(WsExTransparent | WsExNoActivate);

        SetWindowLongPtr(hwnd, GwlExStyle, ex);
        SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);
    }

    public static (bool DragOk, bool HideOk) RegisterOverlayHotkeys(nint hwnd)
    {
        if (hwnd == 0) return (false, false);
        bool drag = RegisterHotKey(hwnd, HotkeyDragId, ModControl | ModAlt, VkL);
        bool hide = RegisterHotKey(hwnd, HotkeyHideId, ModControl | ModAlt, VkH);
        return (drag, hide);
    }

    public static void UnregisterOverlayHotkeys(nint hwnd)
    {
        if (hwnd == 0) return;
        UnregisterHotKey(hwnd, HotkeyDragId);
        UnregisterHotKey(hwnd, HotkeyHideId);
    }

    /// <summary>
    /// Detects exclusive Direct3D fullscreen (QUNS 3/4) AND borderless fullscreen foreground apps.
    /// </summary>
    public static bool IsFullscreenAppActive(nint ownOverlayHwnd = 0, nint ownSettingsHwnd = 0)
    {
        try
        {
            if (SHQueryUserNotificationState(out int state) == 0 && state is 3 or 4)
                return true;

            nint fg = GetForegroundWindow();
            if (fg == 0 || fg == ownOverlayHwnd || fg == ownSettingsHwnd) return false;

            var cls = new StringBuilder(64);
            if (GetClassName(fg, cls, cls.Capacity) > 0)
            {
                string className = cls.ToString();
                if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow")
                    return false;
            }

            if (!GetWindowRect(fg, out Rect winRect)) return false;
            nint mon = MonitorFromWindow(fg, MonitorDefaultToNearest);
            if (mon == 0) return false;

            var mi = new MonitorInfo { cbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(mon, ref mi)) return false;

            var m = mi.rcMonitor;
            return winRect.Left <= m.Left && winRect.Top <= m.Top &&
                   winRect.Right >= m.Right && winRect.Bottom >= m.Bottom;
        }
        catch
        {
            return false;
        }
    }
}
