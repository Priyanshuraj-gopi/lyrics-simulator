using LyricsSimulator.Core.Models;
using SkiaSharp;

namespace LyricsSimulator.Core.Engine;

public readonly record struct ThemePalette(uint AccentArgb, uint BackdropArgb);

/// <summary>
/// Deterministic 32x32 64-bucket histogram + 5-iteration k-means accent and dynamic backdrop extractor with WCAG AA contrast clamp.
/// </summary>
public static class AlbumPalette
{
    private static readonly SKColor StudioBackdrop = new(16, 17, 20);

    public static uint ExtractAccentArgb(byte[]? thumbnailBytes, uint fallbackArgb = 0xFFE5A93C) =>
        ExtractThemePalette(thumbnailBytes, fallbackArgb, 0xFF101218).AccentArgb;

    public static ThemePalette ExtractThemePalette(
        byte[]? thumbnailBytes,
        uint fallbackAccent = 0xFFE5A93C,
        uint fallbackBackdrop = 0xFF101218)
    {
        if (thumbnailBytes == null || thumbnailBytes.Length == 0)
            return new ThemePalette(fallbackAccent, fallbackBackdrop);

        try
        {
            using var decoded = SKBitmap.Decode(thumbnailBytes);
            if (decoded == null) return new ThemePalette(fallbackAccent, fallbackBackdrop);

            using var small = decoded.Resize(new SKImageInfo(32, 32, SKColorType.Rgba8888, SKAlphaType.Premul), SKSamplingOptions.Default);
            if (small == null) return new ThemePalette(fallbackAccent, fallbackBackdrop);

            Span<int> counts = stackalloc int[64];
            Span<float> sumR = stackalloc float[64];
            Span<float> sumG = stackalloc float[64];
            Span<float> sumB = stackalloc float[64];

            var samples = new List<(float R, float G, float B)>(256);

            for (int y = 0; y < small.Height; y++)
            {
                for (int x = 0; x < small.Width; x++)
                {
                    var c = small.GetPixel(x, y);
                    if (c.Alpha < 128) continue;

                    c.ToHsl(out _, out float s, out float l);
                    if (l < 10f || l > 90f || s < 18f) continue;

                    int bin = ((c.Red >> 6) << 4) | ((c.Green >> 6) << 2) | (c.Blue >> 6);
                    counts[bin]++;
                    sumR[bin] += c.Red;
                    sumG[bin] += c.Green;
                    sumB[bin] += c.Blue;
                    samples.Add((c.Red, c.Green, c.Blue));
                }
            }

            if (samples.Count == 0) return new ThemePalette(fallbackAccent, fallbackBackdrop);

            // Pick top 4 deterministic bucket centroids
            var centroids = new List<(float R, float G, float B)>(4);
            Span<bool> used = stackalloc bool[64];
            for (int k = 0; k < 4; k++)
            {
                int bestBin = -1;
                int bestCount = 0;
                for (int b = 0; b < 64; b++)
                {
                    if (!used[b] && counts[b] > bestCount)
                    {
                        bestCount = counts[b];
                        bestBin = b;
                    }
                }
                if (bestBin < 0) break;
                used[bestBin] = true;
                centroids.Add((sumR[bestBin] / bestCount, sumG[bestBin] / bestCount, sumB[bestBin] / bestCount));
            }

            if (centroids.Count == 0) return new ThemePalette(fallbackAccent, fallbackBackdrop);

            // 5 deterministic k-means iterations
            Span<float> cR = stackalloc float[4];
            Span<float> cG = stackalloc float[4];
            Span<float> cB = stackalloc float[4];
            Span<int> cN = stackalloc int[4];

            for (int iter = 0; iter < 5; iter++)
            {
                cR.Clear(); cG.Clear(); cB.Clear(); cN.Clear();
                foreach (var p in samples)
                {
                    int nearest = 0;
                    float bestDist = float.MaxValue;
                    for (int k = 0; k < centroids.Count; k++)
                    {
                        float dr = p.R - centroids[k].R;
                        float dg = p.G - centroids[k].G;
                        float db = p.B - centroids[k].B;
                        float d = dr * dr + dg * dg + db * db;
                        if (d < bestDist) { bestDist = d; nearest = k; }
                    }
                    cR[nearest] += p.R;
                    cG[nearest] += p.G;
                    cB[nearest] += p.B;
                    cN[nearest]++;
                }
                for (int k = 0; k < centroids.Count; k++)
                {
                    if (cN[k] > 0)
                        centroids[k] = (cR[k] / cN[k], cG[k] / cN[k], cB[k] / cN[k]);
                }
            }

            // Pick accent by saturation * sqrt(pop), and backdrop by largest atmospheric cluster
            SKColor chosen = new(fallbackAccent);
            SKColor ambientSource = chosen;
            float bestScore = -1f;
            int largestCluster = -1;
            for (int k = 0; k < centroids.Count; k++)
            {
                var candidate = new SKColor((byte)centroids[k].R, (byte)centroids[k].G, (byte)centroids[k].B);
                candidate.ToHsl(out _, out float s, out _);
                float score = s * MathF.Sqrt(Math.Max(1, cN[k]));
                if (score > bestScore)
                {
                    bestScore = score;
                    chosen = candidate;
                }
                if (cN[k] > largestCluster)
                {
                    largestCluster = cN[k];
                    ambientSource = candidate;
                }
            }

            ambientSource.ToHsl(out float bh, out float bs, out _);
            var backdropTint = SKColor.FromHsl(bh, Math.Clamp(bs * 1.15f, 48f, 84f), 27f);
            uint accentArgb = ClampWcagContrast(chosen, backdropTint, 4.5);
            // Also ensure accent stays WCAG-safe against dark studio backdrop
            accentArgb = ClampWcagContrast(new SKColor(accentArgb), StudioBackdrop, 4.5);
            return new ThemePalette(accentArgb, (uint)backdropTint);
        }
        catch
        {
            return new ThemePalette(fallbackAccent, fallbackBackdrop);
        }
    }

    public static uint ClampWcagContrast(SKColor color, SKColor backdrop, double minRatio = 4.5)
    {
        color.ToHsl(out float h, out float s, out float l);
        s = Math.Clamp(s, 45f, 92f);
        l = Math.Clamp(l, 55f, 88f);

        for (int step = 0; step < 12; step++)
        {
            var candidate = SKColor.FromHsl(h, s, l);
            if (ComputeContrastRatio(candidate, backdrop) >= minRatio)
                return (uint)candidate;
            l = Math.Min(92f, l + 4f);
        }

        return (uint)SKColor.FromHsl(h, s, 85f);
    }

    public static double ComputeContrastRatio(SKColor a, SKColor b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double lighter = Math.Max(la, lb);
        double darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(SKColor c)
    {
        static double Lin(byte channel)
        {
            double srgb = channel / 255.0;
            return srgb <= 0.03928 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.Red) + 0.7152 * Lin(c.Green) + 0.0722 * Lin(c.Blue);
    }
}
