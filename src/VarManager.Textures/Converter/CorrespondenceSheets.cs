using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>
/// Debug images of a <see cref="TileCorrespondence"/> for visual review (CLAUDE.md "Visual review"),
/// made before any skin is sampled. A correct correspondence is smooth inside each island and
/// continuous across graft borders; a wrong one shows jumps, folds or the wrong map's colour.
/// </summary>
public static class CorrespondenceSheets
{
    /// <summary>
    /// Source UV as colour: red = u, green = v (fractional part, so a UDIM offset doesn't saturate),
    /// blue = source map index. Gutter and unmapped texels are black. With
    /// <paramref name="highlightGrafts"/>, figure texels are dimmed and graft borders drawn white,
    /// so the graft areas stand out.
    /// </summary>
    public static PlanarImage UvSheet(TileCorrespondence c, bool highlightGrafts = false)
    {
        var n = c.Resolution;
        var image = new PlanarImage(n, n, 3);
        var mapScale = c.Maps.Count > 1 ? 1f / (c.Maps.Count - 1) : 0f;
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (c.Map[i] < 0)
                    continue;
                float r = Frac(c.U[i]), g = Frac(c.V[i]), b = 0.15f + 0.85f * c.Map[i] * mapScale;
                if (highlightGrafts)
                {
                    if (GraftBorder(c, x, y))
                        r = g = b = 1;
                    else if (c.Graft[i] < 0)
                    {
                        r *= 0.35f;
                        g *= 0.35f;
                        b *= 0.35f;
                    }
                }
                image[0][i] = r;
                image[1][i] = g;
                image[2][i] = b;
            }
        });
        return image;
    }

    /// <summary>
    /// A checkerboard laid out in source UV space (<paramref name="cellsPerUnit"/> cells per UV unit),
    /// tinted per source map, with graft borders in white. Checker lines must run straight on
    /// through a graft border; a step or a kink there is a correspondence error.
    /// </summary>
    public static PlanarImage CheckerSheet(TileCorrespondence c, int cellsPerUnit = 64)
    {
        var n = c.Resolution;
        var image = new PlanarImage(n, n, 3);
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (c.Map[i] < 0)
                    continue;
                var (hr, hg, hb) = Hue(c.Map[i] * 0.618034f % 1f);
                var odd = (((int)MathF.Floor(c.U[i] * cellsPerUnit) + (int)MathF.Floor(c.V[i] * cellsPerUnit)) & 1) == 1;
                var k = odd ? 0.95f : 0.45f;
                float r = hr * k, g = hg * k, b = hb * k;
                if (GraftBorder(c, x, y))
                    r = g = b = 1;
                image[0][i] = r;
                image[1][i] = g;
                image[2][i] = b;
            }
        });
        return image;
    }

    /// <summary>The bounding box (x0, y0, x1, y1) of each graft's texels in the tile; null for a graft with none.</summary>
    public static (int X0, int Y0, int X1, int Y1)?[] GraftBounds(TileCorrespondence c)
    {
        var bounds = new (int X0, int Y0, int X1, int Y1)?[c.Grafts.Count];
        var n = c.Resolution;
        for (var i = 0; i < c.TexelCount; i++)
        {
            var g = c.Graft[i];
            if (g < 0)
                continue;
            int x = i % n, y = i / n;
            bounds[g] = bounds[g] is { } b ? (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y)) : (x, y, x, y);
        }
        return bounds;
    }

    /// <summary>True for a graft texel next to a mapped texel of another graft or of the figure: where continuity is checked.</summary>
    public static bool GraftBorder(TileCorrespondence c, int x, int y)
    {
        var n = c.Resolution;
        var i = y * n + x;
        var g = c.Graft[i];
        if (g < 0)
            return false;
        return Differs(x - 1, y) || Differs(x + 1, y) || Differs(x, y - 1) || Differs(x, y + 1);

        bool Differs(int nx, int ny)
        {
            if ((uint)nx >= (uint)n || (uint)ny >= (uint)n)
                return false;
            var j = ny * n + nx;
            return c.Map[j] >= 0 && c.Graft[j] != g;
        }
    }

    private static float Frac(float value) => value - MathF.Floor(value);

    private static (float, float, float) Hue(float h)
    {
        var k = h * 6;
        return (Math.Clamp(Math.Abs(k - 3) - 1, 0, 1), Math.Clamp(2 - Math.Abs(k - 2), 0, 1), Math.Clamp(2 - Math.Abs(k - 4), 0, 1));
    }
}
