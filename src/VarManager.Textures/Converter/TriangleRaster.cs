namespace VarManager.Textures.Converter;

/// <summary>
/// Rasterizes UV triangles onto texel centres (docs/phase2/SPEC.md 15.4, 15.8), as the prototype's
/// <c>bary_raster</c>: texel (x, y) has its centre at u = (x + 0.5) / width, v = 1 − (y + 0.5) / height,
/// and belongs to a triangle when all three barycentric weights are at least −<see cref="Tolerance"/>.
/// The small tolerance closes hairline cracks along shared edges.
/// </summary>
public static class TriangleRaster
{
    /// <summary>Barycentric slack, as the prototype (1e-4).</summary>
    public const double Tolerance = 1e-4;

    /// <summary>Called once per covered texel with its barycentric weights for corners 0, 1, 2.</summary>
    public delegate void Visitor(int x, int y, double w0, double w1, double w2);

    /// <summary>
    /// Visits every texel of a <paramref name="width"/> × <paramref name="height"/> image whose centre
    /// lies in the triangle (u0, v0), (u1, v1), (u2, v2). Degenerate and off-image triangles visit nothing.
    /// </summary>
    public static void Rasterize(double u0, double v0, double u1, double v1, double u2, double v2, int width, int height, Visitor visit)
    {
        double ax = u0 * width - 0.5, ay = (1 - v0) * height - 0.5;
        double bx = u1 * width - 0.5, by = (1 - v1) * height - 0.5;
        double cx = u2 * width - 0.5, cy = (1 - v2) * height - 0.5;
        if (!double.IsFinite(ax + ay + bx + by + cx + cy))
            return;
        var x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
        var y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
        var x1 = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
        var y1 = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
        if (x1 < x0 || y1 < y0)
            return;
        var d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
        if (Math.Abs(d) < 1e-12)
            return;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var l0 = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / d;
                var l1 = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / d;
                var l2 = 1 - l0 - l1;
                if (l0 >= -Tolerance && l1 >= -Tolerance && l2 >= -Tolerance)
                    visit(x, y, l0, l1, l2);
            }
        }
    }

    /// <summary>
    /// A coverage mask of the triangles in <paramref name="triangles"/> (6 values each: u, v per
    /// corner), shifted by the UDIM tile (<paramref name="tileU"/>, <paramref name="tileV"/>) first.
    /// Triangles are independent and only ever set texels, so the result doesn't depend on thread order.
    /// </summary>
    public static bool[] Coverage(float[] triangles, int width, int height, int tileU = 0, int tileV = 0)
    {
        var mask = new bool[checked(width * height)];
        Parallel.For(0, triangles.Length / 6, t =>
        {
            var o = 6 * t;
            Rasterize(triangles[o] - tileU, triangles[o + 1] - tileV, triangles[o + 2] - tileU, triangles[o + 3] - tileV,
                triangles[o + 4] - tileU, triangles[o + 5] - tileV, width, height,
                (x, y, _, _, _) => mask[y * width + x] = true);
        });
        return mask;
    }

    /// <summary>
    /// Grows <paramref name="mask"/> by <paramref name="radius"/> texels in every direction (a square,
    /// so 8-connected steps: the Chebyshev distance, as <see cref="Uv.EdgePadding"/> counts its rings).
    /// </summary>
    public static bool[] Dilate(bool[] mask, int width, int height, int radius)
    {
        if (radius <= 0)
            return (bool[])mask.Clone();
        var rows = new bool[mask.Length];
        Parallel.For(0, height, y =>
        {
            var row = y * width;
            var last = int.MinValue / 2; // last set column seen from the left
            for (var x = 0; x < width; x++)
            {
                if (mask[row + x])
                    last = x;
                rows[row + x] = x - last <= radius;
            }
            last = int.MaxValue / 2;
            for (var x = width - 1; x >= 0; x--)
            {
                if (mask[row + x])
                    last = x;
                if (last - x <= radius)
                    rows[row + x] = true;
            }
        });
        var result = new bool[mask.Length];
        Parallel.For(0, width, x =>
        {
            var last = int.MinValue / 2;
            for (var y = 0; y < height; y++)
            {
                if (rows[y * width + x])
                    last = y;
                result[y * width + x] = y - last <= radius;
            }
            last = int.MaxValue / 2;
            for (var y = height - 1; y >= 0; y--)
            {
                if (rows[y * width + x])
                    last = y;
                if (last - y <= radius)
                    result[y * width + x] = true;
            }
        });
        return result;
    }
}
