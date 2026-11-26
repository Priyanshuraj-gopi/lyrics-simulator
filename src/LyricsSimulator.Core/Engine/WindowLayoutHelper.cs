using LyricsSimulator.Core.Models;

namespace LyricsSimulator.Core.Engine;

public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public long IntersectionArea(ScreenRect other)
    {
        long w = Math.Max(0, Math.Min(Right, other.Right) - Math.Max(Left, other.Left));
        long h = Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top));
        return w * h;
    }
}

public static class FullscreenClassifier
{
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsChild = 0x40000000;
    private const nint WsCaption = 0x00C00000;
    private const nint WsThickFrame = 0x00040000;

    public static bool IsFullscreenAppActive(
        bool qunsFullscreen,
        string? className,
        nint style,
        nint exStyle,
        bool isZoomed,
        ScreenRect winRect,
        ScreenRect extendedBounds,
        ScreenRect monitorBounds,
        ScreenRect workArea)
    {
        if (qunsFullscreen) return true;

        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "NotifyIconOverflowWindow")
            return false;

        if ((exStyle & WsExToolWindow) != 0 || (style & WsChild) != 0)
            return false;

        ScreenRect effective = extendedBounds.Width > 0 && extendedBounds.Height > 0 ? extendedBounds : winRect;
        if (effective.Width <= 0 || effective.Height <= 0 || monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
            return false;

        bool coversMonitor = effective.Left <= monitorBounds.Left + 1
            && effective.Top <= monitorBounds.Top + 1
            && effective.Right >= monitorBounds.Right - 1
            && effective.Bottom >= monitorBounds.Bottom - 1;
        if (!coversMonitor)
            return false;

        // Normal maximized windows (standard WS_CAPTION or custom-chrome WS_THICKFRAME under IsZoomed) are not fullscreen
        if (isZoomed && ((style & WsCaption) == WsCaption || (style & WsThickFrame) != 0))
            return false;

        return true;
    }
}

public static class OverlayLayoutCalculator
{
    public readonly record struct ClampResult(int X, int Y, double WidthDip, double HeightDip, bool PersistBounds);

    public static bool ResolveHasCustomPosition(bool? explicitFlag, double savedX, double savedY)
    {
        if (explicitFlag.HasValue) return explicitFlag.Value;
        // Legacy settings migration: (-1, -1) was the unset sentinel; non-sentinel coordinates stay custom
        return !(savedX == -1 && savedY == -1);
    }

    public static ClampResult ComputeBounds(
        IReadOnlyList<(ScreenRect WorkingArea, double Scaling)> screens,
        int primaryIndex,
        bool hasCustomPosition,
        double savedX,
        double savedY,
        double requestedWidthDip,
        double requestedHeightDip,
        double minWidthDip = 360,
        double minHeightDip = 120)
    {
        if (screens.Count == 0)
            return new((int)savedX, (int)savedY, requestedWidthDip, requestedHeightDip, false);

        int pIdx = Math.Clamp(primaryIndex, 0, screens.Count - 1);
        var (pWork, pScaleRaw) = screens[pIdx];
        double pScale = pScaleRaw > 0.1 ? pScaleRaw : 1.0;

        if (!hasCustomPosition)
        {
            double maxW = Math.Max(120.0, pWork.Width / pScale);
            double maxH = Math.Max(80.0, pWork.Height / pScale);
            double w = Math.Clamp(requestedWidthDip, Math.Min(minWidthDip, maxW), maxW);
            double h = Math.Clamp(requestedHeightDip, Math.Min(minHeightDip, maxH), maxH);
            int x = pWork.Left + (int)((pWork.Width - w * pScale) / 2.0);
            int y = Math.Max(pWork.Top, pWork.Bottom - (int)(h * pScale) - 48);
            return new(x, y, w, h, false);
        }

        int curX = (int)Math.Round(savedX);
        int curY = (int)Math.Round(savedY);
        int estW = Math.Max(1, (int)Math.Round(requestedWidthDip * pScale));
        int estH = Math.Max(1, (int)Math.Round(requestedHeightDip * pScale));
        var curRect = new ScreenRect(curX, curY, curX + estW, curY + estH);

        int hostIdx = -1;
        long bestOverlap = 0;
        for (int i = 0; i < screens.Count; i++)
        {
            long area = curRect.IntersectionArea(screens[i].WorkingArea);
            if (area > bestOverlap)
            {
                bestOverlap = area;
                hostIdx = i;
            }
        }

        if (hostIdx < 0)
        {
            long bestDist = long.MaxValue;
            int cx = curX + estW / 2;
            int cy = curY + estH / 2;
            for (int i = 0; i < screens.Count; i++)
            {
                var wa = screens[i].WorkingArea;
                long dx = cx < wa.Left ? wa.Left - cx : (cx > wa.Right ? cx - wa.Right : 0);
                long dy = cy < wa.Top ? wa.Top - cy : (cy > wa.Bottom ? cy - wa.Bottom : 0);
                long d = dx * dx + dy * dy;
                if (d < bestDist)
                {
                    bestDist = d;
                    hostIdx = i;
                }
            }
        }

        if (hostIdx < 0) hostIdx = pIdx;
        var (hostWork, hScaleRaw) = screens[hostIdx];
        double hScale = hScaleRaw > 0.1 ? hScaleRaw : 1.0;

        double maxHostW = Math.Max(120.0, hostWork.Width / hScale);
        double maxHostH = Math.Max(80.0, hostWork.Height / hScale);
        double finalW = Math.Clamp(requestedWidthDip, Math.Min(minWidthDip, maxHostW), maxHostW);
        double finalH = Math.Clamp(requestedHeightDip, Math.Min(minHeightDip, maxHostH), maxHostH);

        int finalWPx = (int)Math.Round(finalW * hScale);
        int finalHPx = (int)Math.Round(finalH * hScale);
        int maxX = Math.Max(hostWork.Left, hostWork.Right - finalWPx);
        int maxY = Math.Max(hostWork.Top, hostWork.Bottom - finalHPx);
        int clampedX = Math.Clamp(curX, hostWork.Left, maxX);
        int clampedY = Math.Clamp(curY, hostWork.Top, maxY);

        bool changed = clampedX != curX || clampedY != curY
            || Math.Abs(finalW - requestedWidthDip) > 0.5
            || Math.Abs(finalH - requestedHeightDip) > 0.5;
        return new(clampedX, clampedY, finalW, finalH, changed);
    }
}

public sealed class FetchCoordinator
{
    private long _generation;

    public long CurrentGeneration => Volatile.Read(ref _generation);

    public long BeginFetch() => Interlocked.Increment(ref _generation);

    public void Invalidate() => Interlocked.Increment(ref _generation);

    public bool ShouldApplyCompletion(long requestGeneration, string? requestTrackKey, string? activeTrackKey, bool isCanceled) =>
        !isCanceled
        && requestGeneration == Volatile.Read(ref _generation)
        && string.Equals(requestTrackKey, activeTrackKey, StringComparison.Ordinal);

    public static bool ShouldRefetchForLateDuration(double previousFetchedDurationMs, double newDurationMs, LyricsLoadState currentState) =>
        previousFetchedDurationMs <= 0
        && newDurationMs > 1000
        && currentState is Models.LyricsLoadState.Idle or Models.LyricsLoadState.NotFound or Models.LyricsLoadState.Failed;
}
