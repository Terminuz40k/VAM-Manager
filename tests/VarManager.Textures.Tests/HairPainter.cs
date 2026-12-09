using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// Paints procedural hair strands into a diffuse (and, optionally, their relief into a slope map)
/// for the pubic hair detection tests (T7-3). Strands are short curved strokes, seeded, so a
/// painted image is the same every run. Nothing here comes from real data.
/// </summary>
internal static class HairPainter
{
    /// <summary>A patch of strands: centre, radii of the ellipse the roots fall in, count and look.</summary>
    /// <param name="Opacity">How far a strand texel moves from the skin to <paramref name="Color"/> (0..1).</param>
    /// <param name="Width">Strand half-width in texels (the stroke covers distance ≤ Width, antialiased).</param>
    /// <param name="Length">Strand length range in texels.</param>
    /// <param name="Direction">Mean strand direction in radians (image coordinates, y down); π/2 is straight down.</param>
    public sealed record Patch(float X, float Y, float RadiusX, float RadiusY, int Count, float Opacity, (float R, float G, float B) Color,
        float Width, (float Min, float Max) Length, float Direction = MathF.PI / 2, float Spread = 0.6f);

    public static readonly (float R, float G, float B) Dark = (0.22f, 0.15f, 0.11f);

    public static readonly (float R, float G, float B) Blonde = (0.62f, 0.5f, 0.33f);

    /// <summary>
    /// Paints <paramref name="patch"/> into <paramref name="image"/> (sRGB, in place); returns the
    /// strand coverage (0..1) over the image. With <paramref name="slopes"/>, each strand also adds a
    /// small ridge across its direction (slope ± <paramref name="relief"/> on its two flanks).
    /// </summary>
    public static float[] Paint(PlanarImage image, Patch patch, int seed, PlanarImage? slopes = null, float relief = 0f)
    {
        int w = image.Width, h = image.Height;
        var coverage = new float[w * h];
        var random = new Random(seed);
        var ridgeX = slopes is null ? null : new float[w * h];
        var ridgeY = slopes is null ? null : new float[w * h];
        for (var k = 0; k < patch.Count; k++)
        {
            double px, py;
            do
            {
                px = random.NextDouble() * 2 - 1;
                py = random.NextDouble() * 2 - 1;
            }
            while (px * px + py * py >= 1);
            var sx = patch.X + (float)px * patch.RadiusX;
            var sy = patch.Y + (float)py * patch.RadiusY;
            var angle = patch.Direction - (float)px * 0.5f + (float)Normal(random) * patch.Spread;
            var length = patch.Length.Min + (float)random.NextDouble() * (patch.Length.Max - patch.Length.Min);
            var bend = (float)Normal(random) * 0.4f;
            var steps = Math.Max(2, (int)(length * 2));
            float x = sx, y = sy;
            for (var j = 0; j <= steps; j++)
            {
                var a = angle + bend * j / steps;
                Stamp(coverage, ridgeX, ridgeY, w, h, x, y, patch.Width, MathF.Cos(a), MathF.Sin(a));
                x += MathF.Cos(a) * length / steps;
                y += MathF.Sin(a) * length / steps;
            }
        }
        var channels = Math.Min(3, image.Channels);
        var color = new[] { patch.Color.R, patch.Color.G, patch.Color.B };
        for (var c = 0; c < channels; c++)
        {
            var plane = image[c];
            for (var i = 0; i < plane.Length; i++)
            {
                var t = coverage[i] * patch.Opacity;
                if (t > 0)
                    plane[i] += (color[c] - plane[i]) * t;
            }
        }
        if (slopes is not null)
        {
            for (var i = 0; i < w * h; i++)
            {
                slopes[0][i] += relief * ridgeX![i];
                slopes[1][i] += relief * ridgeY![i];
            }
        }
        return coverage;
    }

    /// <summary>Antialiased disk of radius <paramref name="r"/> at (x, y); the ridge is the signed offset across the strand.</summary>
    private static void Stamp(float[] coverage, float[]? ridgeX, float[]? ridgeY, int w, int h, float x, float y, float r, float dx, float dy)
    {
        var reach = (int)MathF.Ceiling(r + 1);
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        for (var ty = cy - reach; ty <= cy + reach; ty++)
        {
            if (ty < 0 || ty >= h)
                continue;
            for (var tx = cx - reach; tx <= cx + reach; tx++)
            {
                if (tx < 0 || tx >= w)
                    continue;
                float ex = tx + 0.5f - x, ey = ty + 0.5f - y;
                var d = MathF.Sqrt(ex * ex + ey * ey);
                var c = Math.Clamp(r - d + 0.5f, 0f, 1f);
                var i = ty * w + tx;
                if (c <= coverage[i])
                    continue;
                coverage[i] = c;
                if (ridgeX is not null)
                {
                    // Across the strand (normal to its direction): one flank rises, the other falls.
                    var across = ex * -dy + ey * dx;
                    var s = Math.Clamp(across / MathF.Max(r, 0.5f), -1f, 1f) * c;
                    ridgeX[i] = -dy * s;
                    ridgeY![i] = dx * s;
                }
            }
        }
    }

    private static double Normal(Random random)
    {
        var u1 = 1.0 - random.NextDouble();
        var u2 = random.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
