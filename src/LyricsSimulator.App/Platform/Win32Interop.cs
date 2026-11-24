using System.Runtime.InteropServices;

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
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    public const int WmHotkey = 0x0312;
    public const int HotkeyDragId = 0xA001;
    public const int HotkeyHideId = 0xA002;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkL = 0x4C;
    private const uint VkH = 0x48;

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

    public static void ReassertTopMost(nint hwnd)
    {
        if (hwnd != 0)
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public static void RegisterOverlayHotkeys(nint hwnd)
    {
        if (hwnd == 0) return;
        RegisterHotKey(hwnd, HotkeyDragId, ModControl | ModAlt, VkL);
        RegisterHotKey(hwnd, HotkeyHideId, ModControl | ModAlt, VkH);
    }

    public static void UnregisterOverlayHotkeys(nint hwnd)
    {
        if (hwnd == 0) return;
        UnregisterHotKey(hwnd, HotkeyDragId);
        UnregisterHotKey(hwnd, HotkeyHideId);
    }

    /// <summary>
    /// Returns true when a D3D exclusive fullscreen app or presentation mode is active (QUNS 3 or 4).
    /// </summary>
    public static bool IsFullscreenAppActive()
    {
        try
        {
            if (SHQueryUserNotificationState(out int state) == 0)
                return state is 3 or 4; // QUNS_RUNNING_D3D_FULL_SCREEN (3) or QUNS_PRESENTATION_MODE (4)
        }
        catch
        {
            // Ignore shell query failures on non-standard sessions
        }
        return false;
    }
}
