using Avalonia;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;
using SkiaSharp;

namespace LyricsSimulator.App;

internal static class Program
{
    private static Mutex? _instanceMutex;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
            return RunSelfTest();

        _instanceMutex = new Mutex(true, @"Local\LyricsSimulator.SingleInstance", out bool createdNew);
        if (!createdNew) return 0;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        finally
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if WINDOWS
            .With(new Win32PlatformOptions
            {
                // Explicit composition chain: exclude LowLatencyDxgiSwapChain so Transparent overlays never turn black.
                CompositionMode =
                [
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface
                ],
                RenderingMode =
                [
                    Win32RenderingMode.AngleEgl,
                    Win32RenderingMode.Software
                ]
            })
#else
            .With(new MacOSPlatformOptions { ShowInDock = true })
#endif
            .LogToTrace();

    private static int RunSelfTest()
    {
        using var surface = SKSurface.Create(new SKImageInfo(820, 210));
        using var scratch = new RenderScratch();
        var frame = SampleLyrics.EvaluateAt(4200);
        var theme = StyleTheme.StudioDefault;
        foreach (var renderer in RendererRegistry.All)
            renderer.Render(in frame, surface.Canvas, new SKSize(820, 210), in theme, scratch);

        Console.WriteLine($"Self-test passed ({RendererRegistry.All.Count} renderers).");
        return 0;
    }
}
