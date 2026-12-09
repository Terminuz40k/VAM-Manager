using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// The blemish candidate overlay (docs/phase2/SPEC.md 8.2, 11): the diffuse with the left-out
/// texels (exclusions and gutter) tinted blue, each candidate's footprint outlined and a ring
/// around it, coloured by channel: yellow = darker (L*), cyan = redder (a*), magenta = both. No
/// text, so it is a plain image output.
/// </summary>
public static class BlemishOverlay
{
    public static readonly (float R, float G, float B) DarkColor = (1f, 0.9f, 0.1f);
    public static readonly (float R, float G, float B) RedColor = (0.1f, 0.95f, 1f);
    public static readonly (float R, float G, float B) BothColor = (1f, 0.2f, 0.9f);
    public static readonly (float R, float G, float B) ExcludedColor = (0.15f, 0.35f, 1f);

    public static (float R, float G, float B) ColorOf(string channel) => channel switch
    {
        BlemishChannel.Red => RedColor,
        BlemishChannel.Both => BothColor,
        _ => DarkColor,
    };

    /// <summary>The overlay over the whole tile: 3 planes, sRGB.</summary>
    public static PlanarImage Render(PlanarImage diffuse, BlemishDetection detection)
    {
        int w = detection.Width, h = detection.Height;
        var image = new PlanarImage(w, h, 3);
        var grey = diffuse.Channels < 3;
        for (var c = 0; c < 3; c++)
        {
            float[] source = diffuse[grey ? 0 : c], target = image[c];
            for (var i = 0; i < target.Length; i++)
                target[i] = float.IsFinite(source[i]) ? Math.Clamp(source[i], 0f, 1f) : 0f;
        }
        for (var i = 0; i < w * h; i++)
        {
            if (detection.Excluded[i] > 0)
                Blend(image, i, ExcludedColor, 0.35f);
        }

        var scale = w / (float)BlemishOptions.ReferenceResolution;
        var line = MathF.Max(0.6f, 1.5f * scale);
        foreach (var candidate in detection.Candidates)
        {
            var color = ColorOf(candidate.Channel);
            var inside = new HashSet<int>(candidate.Texels);
            foreach (var i in candidate.Texels)
            {
                int x = i % w, y = i / w;
                var edge = x == 0 || y == 0 || x == w - 1 || y == h - 1
                    || !inside.Contains(i - 1) || !inside.Contains(i + 1) || !inside.Contains(i - w) || !inside.Contains(i + w);
                if (edge)
                    Blend(image, i, color, 0.8f);
            }
            var radius = MathF.Max(candidate.RadiusPx * 2f + 3f * scale, 6f * scale + 2f);
            Ring(image, candidate.X, candidate.Y, radius, line, color);
        }
        return image;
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
