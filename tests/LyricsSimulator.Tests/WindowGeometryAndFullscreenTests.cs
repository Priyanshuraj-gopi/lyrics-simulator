using LyricsSimulator.Core.Engine;
using LyricsSimulator.Core.Models;
using Xunit;

namespace LyricsSimulator.Tests;

public sealed class WindowGeometryAndFullscreenTests
{
    private static readonly ScreenRect Monitor1080 = new(0, 0, 1920, 1080);
    private static readonly ScreenRect Work1080 = new(0, 0, 1920, 1032);

    [Fact]
    public void FullscreenClassifier_IgnoresMaximizedWindowsIncludingAutoHideAndDwmBorders()
    {
        const nint wsCaption = 0x00C00000;
        const nint wsThickFrame = 0x00040000;
        const nint wsPopup = unchecked((int)0x80000000);
        const nint wsExTool = 0x00000080;

        // Normal maximized Win11 browser with auto-hide taskbar (workArea == monitorBounds) and -8px DWM frame
        Assert.False(FullscreenClassifier.IsFullscreenAppActive(
            qunsFullscreen: false,
            className: "Chrome_WidgetWin_1",
            style: wsCaption | wsThickFrame,
            exStyle: 0,
            isZoomed: true,
            winRect: new(-8, -8, 1928, 1088),
            extendedBounds: Monitor1080,
            monitorBounds: Monitor1080,
            workArea: Monitor1080));

        // Custom-chrome maximized Electron app without WS_CAPTION
        Assert.False(FullscreenClassifier.IsFullscreenAppActive(
            false, "Chrome_WidgetWin_1", wsThickFrame, 0, isZoomed: true,
            new(-8, -8, 1928, 1088), Monitor1080, Monitor1080, Monitor1080));

        // Near-fullscreen restored window
        Assert.False(FullscreenClassifier.IsFullscreenAppActive(
            false, "SomeWindow", wsPopup, 0, isZoomed: false,
            new(10, 0, 1910, 1080), new(10, 0, 1910, 1080), Monitor1080, Work1080));

        // Tool window & shell classes never trigger fullscreen
        Assert.False(FullscreenClassifier.IsFullscreenAppActive(
            false, "TopTool", wsPopup, wsExTool, false, Monitor1080, Monitor1080, Monitor1080, Monitor1080));
        Assert.False(FullscreenClassifier.IsFullscreenAppActive(
            false, "Shell_SecondaryTrayWnd", wsPopup, 0, false, Monitor1080, Monitor1080, Monitor1080, Monitor1080));

        // Invalid geometry returns false safely
        Assert.False(FullscreenClassifier.IsFullscreenAppActive(
            false, "Bad", 0, 0, false, new(0, 0, 0, 0), new(0, 0, 0, 0), Monitor1080, Monitor1080));

        // True borderless fullscreen (F11 / game) returns true; D3D QUNS returns true
        Assert.True(FullscreenClassifier.IsFullscreenAppActive(
            false, "SDL_app", wsPopup, 0, isZoomed: false, Monitor1080, Monitor1080, Monitor1080, Work1080));
        Assert.True(FullscreenClassifier.IsFullscreenAppActive(
            true, "Progman", 0, 0, false, default, default, default, default));
    }

    [Fact]
    public void OverlayLayoutCalculator_PreservesNegativeMultiMonitorCoordsAndClampsOversized()
    {
        var screens = new (ScreenRect WorkingArea, double Scaling)[]
        {
            (new(-1920, 0, 0, 1040), 1.0),    // Left secondary monitor (X < 0)
            (new(0, -1080, 1920, 0), 1.5),    // Top secondary monitor (Y < 0, 150% DPI)
            (new(0, 0, 1280, 752), 1.0)       // Primary (index 2)
        };

        // Unset default keeps PersistBounds=false so (-1, -1) sentinel is not overwritten
        var unset = OverlayLayoutCalculator.ComputeBounds(screens, primaryIndex: 2, hasCustomPosition: false, -1, -1, 820, 210);
        Assert.False(unset.PersistBounds);
        Assert.Equal(230, unset.X);

        // Left monitor negative X stays preserved across restart
        var leftMon = OverlayLayoutCalculator.ComputeBounds(screens, primaryIndex: 2, hasCustomPosition: true, -1400, 300, 820, 210);
        Assert.False(leftMon.PersistBounds);
        Assert.Equal(-1400, leftMon.X);
        Assert.Equal(300, leftMon.Y);

        // Top monitor negative Y stays preserved with mixed DPI scaling
        var topMon = OverlayLayoutCalculator.ComputeBounds(screens, primaryIndex: 2, hasCustomPosition: true, 200, -500, 820, 210);
        Assert.False(topMon.PersistBounds);
        Assert.Equal(-500, topMon.Y);

        // Oversized dimensions clamp even when hostScreen exists (including scaled narrow screens)
        var oversized = OverlayLayoutCalculator.ComputeBounds(screens, primaryIndex: 2, hasCustomPosition: true, 100, 100, 2000, 900);
        Assert.True(oversized.PersistBounds);
        Assert.True(oversized.WidthDip <= 1280);
        Assert.True(oversized.HeightDip <= 752);

        // Disconnected monitor coordinates snap safely back inside nearest working area
        var unplugged = OverlayLayoutCalculator.ComputeBounds(screens, primaryIndex: 2, hasCustomPosition: true, 5000, 4000, 820, 210);
        Assert.True(unplugged.PersistBounds);
        Assert.InRange(unplugged.X, 0, 1280 - 820);
        Assert.InRange(unplugged.Y, 0, 752 - 210);
    }

    [Fact]
    public async Task LyricsService_GetLyricsWithStateDistinguishesNotFoundFailedAndInstrumental()
    {
        var track = new TrackInfo("Spotify", "Song", "Artist", "", 200_000, null);
        Assert.True(OverlayLayoutCalculator.ResolveHasCustomPosition(null, -500, 100));
        Assert.False(OverlayLayoutCalculator.ResolveHasCustomPosition(null, -1, -1));
        Assert.True(OverlayLayoutCalculator.ResolveHasCustomPosition(true, -1, -1));

        string dir = Path.Combine(Path.GetTempPath(), "ls_state_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svcInst = new LyricsService(dir, new HttpClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"instrumental":true}""", System.Text.Encoding.UTF8, "application/json")
            })));
            var (_, instState) = await svcInst.GetLyricsWithStateAsync(track, false, false);
            Assert.Equal(LyricsLoadState.Instrumental, instState);

            var svc404 = new LyricsService(dir, new HttpClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound))));
            var (_, nfState) = await svc404.GetLyricsWithStateAsync(track with { Title = "Missing" }, false, false);
            Assert.Equal(LyricsLoadState.NotFound, nfState);

            var svc500 = new LyricsService(dir, new HttpClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError))));
            var (_, failState) = await svc500.GetLyricsWithStateAsync(track with { Title = "Err" }, false, false);
            Assert.Equal(LyricsLoadState.Failed, failState);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void FetchCoordinator_RejectsStaleTrackAndGuardsLateDurationRefetch()
    {
        var coord = new FetchCoordinator();
        long genA = coord.BeginFetch();
        long genB = coord.BeginFetch();

        // Track A finishing after Track B started must be rejected
        Assert.False(coord.ShouldApplyCompletion(genA, "artist|track a", "artist|track b", isCanceled: false));
        Assert.False(coord.ShouldApplyCompletion(genA, "artist|track a", "artist|track a", isCanceled: false));
        Assert.True(coord.ShouldApplyCompletion(genB, "artist|track b", "artist|track b", isCanceled: false));
        Assert.False(coord.ShouldApplyCompletion(genB, "artist|track b", "artist|track b", isCanceled: true));

        // Invalidating on shutdown/switch rejects pending completion cleanly
        coord.Invalidate();
        Assert.False(coord.ShouldApplyCompletion(genB, "artist|track b", "artist|track b", isCanceled: false));

        // Late duration > 1000 only re-fetches if lyrics are not yet Ready/Instrumental/Searching
        Assert.False(FetchCoordinator.ShouldRefetchForLateDuration(0, 240_000, LyricsLoadState.Ready));
        Assert.False(FetchCoordinator.ShouldRefetchForLateDuration(0, 240_000, LyricsLoadState.Instrumental));
        Assert.False(FetchCoordinator.ShouldRefetchForLateDuration(0, 240_000, LyricsLoadState.Searching));
        Assert.False(FetchCoordinator.ShouldRefetchForLateDuration(200_000, 240_000, LyricsLoadState.NotFound));
        Assert.True(FetchCoordinator.ShouldRefetchForLateDuration(0, 240_000, LyricsLoadState.NotFound));
        Assert.True(FetchCoordinator.ShouldRefetchForLateDuration(0, 240_000, LyricsLoadState.Failed));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }
}
