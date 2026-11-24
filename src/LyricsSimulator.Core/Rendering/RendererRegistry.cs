using LyricsSimulator.Core.Rendering.Styles;

namespace LyricsSimulator.Core.Rendering;

public static class RendererRegistry
{
    public static IReadOnlyList<ILyricRenderer> All { get; } =
    [
        new FisheyeRenderer(),
        new Wall3DRenderer(),
        new MessagesRenderer()
        // Brother's Track (Mac M5): CodestyleRenderer, BranchesRenderer, ConstellationRenderer register here
    ];

    public static ILyricRenderer GetById(string? id)
    {
        foreach (var r in All)
        {
            if (string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))
                return r;
        }
        return All[0];
    }
}
