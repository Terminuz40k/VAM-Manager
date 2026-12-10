using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// The clean job's overlay (docs/phase2/SPEC.md 8.1, 11): what a clean run would change, drawn
/// over the diffuse (or the relit normal map) so the spots can be reviewed before anything is
/// written. Detected blemishes are outlined and ringed in the colours of <see cref="BlemishOverlay"/>
/// (yellow darker, cyan redder, magenta both, orange normal map only); pubic hair regions are tinted
/// magenta with a yellow edge as in <see cref="PubicHairOverlay"/>; a candidate switched off by id is
/// drawn in grey; the user's fix masks are outlined in white; the protect mask is tinted green with a
/// green edge. No text, so it is a plain image output.
/// </summary>
public static class CleanOverlay
{
    public static readonly (float R, float G, float B) DisabledColor = (0.55f, 0.55f, 0.55f);
    public static readonly (float R, float G, float B) FixColor = (1f, 1f, 1f);
    public static readonly (float R, float G, float B) ProtectColor = (0.1f, 0.85f, 0.2f);

    /// <summary>One candidate as the overlay draws it.</summary>
    public sealed record Mark(int[] Texels, float X, float Y, float RadiusPx, (float R, float G, float B) Color, bool Region, bool Enabled);

    /// <summary>The overlay over the whole tile: 3 planes, sRGB.</summary>
    /// <param name="background">The diffuse, or any image of the tile's size.</param>
    /// <param name="marks">The candidates.</param>
    /// <param name="fix">The user's fix masks (any task), or null.</param>
    /// <param name="protect">The protect mask (including switched-off candidates), or null.</param>
    public static PlanarImage Render(PlanarImage background, IReadOnlyList<Mark> marks, float[]? fix, float[]? protect)
    {
        int w = background.Width, h = background.Height, n = w * h;
        var image = new PlanarImage(w, h, 3);
        for (var c = 0; c < 3; c++)
        {
            var source = background[Math.Min(c, background.Channels - 1)];
            var target = image[c];
            for (var i = 0; i < n; i++)
                target[i] = float.IsFinite(source[i]) ? Math.Clamp(source[i], 0f, 1f) : 0f;
        }
        if (protect is not null)
        {
            for (var i = 0; i < n; i++)
            {
                if (protect[i] > 0.5f)
                    Blend(image, i, ProtectColor, Edge(protect, w, h, i) ? 1f : 0.3f);
            }
        }
        var scale = w / (float)BlemishOptions.ReferenceResolution;
        var line = MathF.Max(0.6f, 1.5f * scale);
        // Regions first (tints), then the outlined spots over them; disabled ones last so they show.
        foreach (var mark in marks.Where(m => m.Region).OrderBy(m => m.Enabled ? 0 : 1))
        {
            var inside = new HashSet<int>(mark.Texels);
            var color = mark.Enabled ? PubicHairOverlay.MaskColor : DisabledColor;
            var edge = mark.Enabled ? PubicHairOverlay.EdgeColor : DisabledColor;
            foreach (var i in mark.Texels)
            {
                if (IsEdge(inside, w, h, i))
                    Blend(image, i, edge, 1f);
                else
                    Blend(image, i, color, PubicHairOverlay.Tint);
            }
        }
        foreach (var mark in marks.Where(m => !m.Region).OrderBy(m => m.Enabled ? 0 : 1))
        {
            var color = mark.Enabled ? mark.Color : DisabledColor;
            var inside = new HashSet<int>(mark.Texels);
            foreach (var i in mark.Texels)
            {
                if (IsEdge(inside, w, h, i))
                    Blend(image, i, color, 0.8f);
            }
            var radius = MathF.Max(mark.RadiusPx * 2f + 3f * scale, 6f * scale + 2f);
            Ring(image, mark.X, mark.Y, radius, line, color);
        }
        if (fix is not null)
        {
            for (var i = 0; i < n; i++)
            {
                if (fix[i] > 0.5f && Edge(fix, w, h, i))
                    Blend(image, i, FixColor, 1f);
            }
        }
        return image;
    }

    private static bool IsEdge(HashSet<int> inside, int w, int h, int i)
    {
        int x = i % w, y = i / w;
        return x == 0 || y == 0 || x == w - 1 || y == h - 1
            || !inside.Contains(i - 1) || !inside.Contains(i + 1) || !inside.Contains(i - w) || !inside.Contains(i + w);
    }

    private static bool Edge(float[] plane, int w, int h, int i)
    {
        int x = i % w, y = i / w;
        return x == 0 || y == 0 || x == w - 1 || y == h - 1
            || !(plane[i - 1] > 0.5f) || !(plane[i + 1] > 0.5f) || !(plane[i - w] > 0.5f) || !(plane[i + w] > 0.5f);
    }

    private static void Blend(PlanarImage image, int i, (float R, float G, float B) color, float alpha)
    {
        image[0][i] += alpha * (color.R - image[0][i]);
        image[1][i] += alpha * (color.G - image[1][i]);
        image[2][i] += alpha * (color.B - image[2][i]);
    }

    private static void Ring(PlanarImage image, float cx, float cy, float radius, float width, (float R, float G, float B) color)
    {
        var outer = radius + width;
        int x0 = Math.Max(0, (int)MathF.Floor(cx - outer)), x1 = Math.Min(image.Width - 1, (int)MathF.Ceiling(cx + outer));
        int y0 = Math.Max(0, (int)MathF.Floor(cy - outer)), y1 = Math.Min(image.Height - 1, (int)MathF.Ceiling(cy + outer));
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (d >= radius && d <= outer)
                {
                    var i = y * image.Width + x;
                    image[0][i] = color.R;
                    image[1][i] = color.G;
                    image[2][i] = color.B;
                }
            }
        }
    }
}
