using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using LyricsSimulator.Core.Models;
using LyricsSimulator.Core.Rendering;
using SkiaSharp;

namespace LyricsSimulator.App.UI;

/// <summary>
/// Shared SkiaSharp draw control used by both OverlayWindow and SettingsWindow live preview.
/// </summary>
public sealed class LyricCanvasControl : Control
{
    private readonly RenderScratch _scratch = new();
    private ILyricRenderer _renderer = RendererRegistry.All[0];
    private LyricFrame _frame = SampleLyrics.EvaluateAt(4200, isPlaying: false);
    private StyleTheme _theme = StyleTheme.StudioDefault;

    public void UpdateState(ILyricRenderer renderer, in LyricFrame frame, in StyleTheme theme)
    {
        _renderer = renderer;
        _frame = frame;
        _theme = theme;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.Custom(new LyricDrawOp(new Rect(Bounds.Size), _renderer, _frame, _theme, _scratch));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _scratch.Dispose();
    }

    private sealed class LyricDrawOp(
        Rect bounds,
        ILyricRenderer renderer,
        LyricFrame frame,
        StyleTheme theme,
        RenderScratch scratch) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature == null) return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            canvas.Save();
            // Avalonia's Skia lease is already in logical DIPs on Windows, keep explicit scale guard if needed:
            var size = new SKSize((float)bounds.Width, (float)bounds.Height);
            if (size.Width > 1 && size.Height > 1)
                renderer.Render(in frame, canvas, size, in theme, scratch);
            canvas.Restore();
        }
    }
}
