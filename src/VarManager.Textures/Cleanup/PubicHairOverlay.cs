using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// The pubic hair overlay (docs/phase2/SPEC.md 8.4, 11): the background (the diffuse, or the relit
/// normal map) with the search area outlined green and the hair mask tinted magenta with a yellow
/// outline. No text, so it is a plain image output.
/// </summary>
public static class PubicHairOverlay
{
    public static readonly (float R, float G, float B) SearchColor = (0.2f, 1f, 0.3f);
    public static readonly (float R, float G, float B) MaskColor = (1f, 0.15f, 0.85f);
    public static readonly (float R, float G, float B) EdgeColor = (1f, 0.9f, 0.1f);

    /// <summary>Tint strength of the mask over the background.</summary>
    public const float Tint = 0.35f;

    /// <summary>The overlay over the whole tile: 3 planes, sRGB.</summary>
    public static PlanarImage Render(PlanarImage background, float[] search, float[] mask)
    {
        int w = background.Width, h = background.Height;
        if (search.Length != w * h || mask.Length != w * h)
            throw new ArgumentException("The masks must be the background's size.");
        var image = new PlanarImage(w, h, 3);
        for (var c = 0; c < 3; c++)
        {
            var source = background[Math.Min(c, background.Channels - 1)];
            var target = image[c];
            for (var i = 0; i < target.Length; i++)
                target[i] = float.IsFinite(source[i]) ? Math.Clamp(source[i], 0f, 1f) : 0f;
        }
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (mask[i] > 0.5f)
                {
                    if (Edge(mask, w, h, x, y))
                        Set(image, i, EdgeColor, 1f);
                    else
                        Set(image, i, MaskColor, Tint);
                }
                else if (search[i] > 0 && Edge(search, w, h, x, y))
                {
                    Set(image, i, SearchColor, 1f);
                }
            }
        });
        return image;
    }

    /// <summary>A texel inside the plane (above 0) with a 4-neighbour outside it (or the image border).</summary>
    private static bool Edge(float[] plane, int w, int h, int x, int y) =>
        x == 0 || y == 0 || x == w - 1 || y == h - 1
        || !(plane[y * w + x - 1] > 0) || !(plane[y * w + x + 1] > 0)
        || !(plane[(y - 1) * w + x] > 0) || !(plane[(y + 1) * w + x] > 0);

    private static void Set(PlanarImage image, int i, (float R, float G, float B) color, float alpha)
    {
        image[0][i] += (color.R - image[0][i]) * alpha;
        image[1][i] += (color.G - image[1][i]) * alpha;
        image[2][i] += (color.B - image[2][i]) * alpha;
    }
}
