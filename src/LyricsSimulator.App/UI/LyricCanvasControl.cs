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
    private readonly Lock _sync = new();
    private RenderScratch? _scratch;
    private bool _detached;
    private ILyricRenderer _renderer = RendererRegistry.All[0];
    private LyricFrame _frame = SampleLyrics.EvaluateAt(4200, isPlaying: false);
    private StyleTheme _theme = StyleTheme.StudioDefault;

    public void UpdateState(ILyricRenderer renderer, in LyricFrame frame, in StyleTheme theme)
    {
        lock (_sync)
        {
            _renderer = renderer;
            _frame = frame;
            _theme = theme;
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        ILyricRenderer renderer;
        LyricFrame frame;
        StyleTheme theme;
        lock (_sync)
        {
            renderer = _renderer;
            frame = _frame;
            theme = _theme;
        }
        context.Custom(new LyricDrawOp(new Rect(Bounds.Size), renderer, frame, theme, this));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        lock (_sync)
        {
            _detached = false;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        lock (_sync)
        {
            _detached = true;
            _scratch?.Dispose();
            _scratch = null;
        }
    }

    private RenderScratch GetOrCreateScratch()
    {
        return _scratch ??= new RenderScratch();
    }

    private sealed class LyricDrawOp(
        Rect bounds,
        ILyricRenderer renderer,
        LyricFrame frame,
        StyleTheme theme,
        LyricCanvasControl owner) : ICustomDrawOperation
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
            var size = new SKSize((float)bounds.Width, (float)bounds.Height);
            if (size.Width <= 1 || size.Height <= 1) return;

            lock (owner._sync)
            {
                if (owner._detached) return;
                var scratch = owner.GetOrCreateScratch();
                canvas.Save();
                renderer.Render(in frame, canvas, size, in theme, scratch);
                AmbientBezelRenderer.Render(canvas, size, in frame, in theme, scratch);
                canvas.Restore();
            }
        }
    }
}
