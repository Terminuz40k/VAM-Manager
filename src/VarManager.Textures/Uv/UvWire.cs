using System.Globalization;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Uv;

/// <summary>
/// Draws a UV wireframe and seam overlay for one tile (docs/phase2/SPEC.md 4.3 and 11): polygon
/// edges, island outlines and the seam table's samples on this tile, over white or over a picture
/// (a VaM UV template or a texture). For painting masks and for checking UV data by eye.
/// </summary>
/// <remarks>
/// Lines are one texel wide and not antialiased, so the sheet shows exactly which texels an edge
/// crosses. Seams are drawn as their samples (dots about <see cref="UvWireStyle.SeamRadius"/> wide),
/// so the sheet shows the table itself, not a redrawing of the mesh. Seams from the first naming
/// rules (face|torso, torso|limbs) are drawn last, on top.
/// </remarks>
public static class UvWire
{
    /// <summary>
    /// Renders the overlay at the tile's resolution. <paramref name="background"/>, if given, must
    /// be that size; a one- or two-channel picture is drawn as gray.
    /// </summary>
    public static PlanarImage Render(UvTileMaps maps, SeamTable? seams = null, PlanarImage? background = null, UvWireStyle? style = null)
    {
        style ??= new UvWireStyle();
        var n = maps.Resolution;
        var image = new PlanarImage(n, n, 3);
        if (background is not null)
        {
            if (background.Width != n || background.Height != n)
                throw new ArgumentException($"The background is {background.Width}x{background.Height}; the tile is {n}x{n}.", nameof(background));
            for (var c = 0; c < 3; c++)
                Array.Copy(background[background.Channels >= 3 ? c : 0], image[c], image.PixelCount);
        }
        else
        {
            for (var c = 0; c < 3; c++)
                Array.Fill(image[c], 1f);
            if (style.FillIslands)
            {
                for (var i = 0; i < image.PixelCount; i++)
                {
                    if (maps.Triangle[i] >= 0)
                        image[0][i] = image[1][i] = image[2][i] = 0.93f;
                }
            }
        }

        // Polygon edges: an edge two triangles of one polygon share is a triangulation diagonal (skipped);
        // an edge only one triangle of the tile has is an island outline.
        var edges = new Dictionary<(long, long), (int Count, int Polygon, bool Diagonal)>();
        var order = new List<(long, long)>();
        var uv = maps.TriangleUv;
        for (var t = 0; t < maps.TriangleCount; t++)
        {
            for (var k = 0; k < 3; k++)
            {
                var a = Point(uv, 6 * t + 2 * k);
                var b = Point(uv, 6 * t + 2 * ((k + 1) % 3));
                var key = a < b ? (a, b) : (b, a);
                if (edges.TryGetValue(key, out var e))
                    edges[key] = (e.Count + 1, e.Polygon, e.Diagonal || e.Polygon == maps.TrianglePolygon[t]);
                else
                {
                    edges[key] = (1, maps.TrianglePolygon[t], false);
                    order.Add(key);
                }
            }
        }
        foreach (var outline in new[] { false, true })
        {
            var color = outline ? style.OutlineColor : style.WireColor;
            if (color is null)
                continue;
            foreach (var key in order)
            {
                var e = edges[key];
                if (e.Diagonal || (e.Count == 1) != outline)
                    continue;
                DrawLine(image, Unpack(key.Item1), Unpack(key.Item2), color.Value);
            }
        }

        if (seams is not null && style.SeamRadius > 0)
        {
            var tile = seams.TileIndex(maps.Tile);
            for (var s = seams.Seams.Count - 1; s >= 0; s--)
            {
                var seam = seams.Seams[s];
                if (seam.TileA != tile && seam.TileB != tile)
                    continue;
                var color = ParseColor(seam.Color) ?? style.SeamColor;
                foreach (var i in seams.SamplesOf(seam))
                {
                    if (seams.TileA[i] == tile)
                        Dot(image, seams.UvA[2 * i], seams.UvA[2 * i + 1], style.SeamRadius, color);
                    if (seams.TileB[i] == tile)
                        Dot(image, seams.UvB[2 * i], seams.UvB[2 * i + 1], style.SeamRadius, color);
                }
            }
        }
        return image;
    }

    /// <summary>#rrggbb → 0..1 floats, or null for null or an unreadable value.</summary>
    public static (float R, float G, float B)? ParseColor(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#' || !int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return null;
        return (((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
    }

    /// <summary>A UV point packed for exact matching: the float bits of u and v.</summary>
    private static long Point(float[] uv, int o) =>
        ((long)BitConverter.SingleToInt32Bits(uv[o]) << 32) | (uint)BitConverter.SingleToInt32Bits(uv[o + 1]);

    private static (float U, float V) Unpack(long p) =>
        (BitConverter.Int32BitsToSingle((int)(p >> 32)), BitConverter.Int32BitsToSingle((int)(p & 0xffffffff)));

    private static void DrawLine(PlanarImage image, (float U, float V) a, (float U, float V) b, (float R, float G, float B) color)
    {
        var n = image.Width;
        double ax = a.U * n - 0.5, ay = (1 - a.V) * n - 0.5, bx = b.U * n - 0.5, by = (1 - b.V) * n - 0.5;
        var steps = (int)Math.Ceiling(Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay)) * 2) + 1;
        for (var s = 0; s <= steps; s++)
        {
            var t = s / (double)steps;
            Set(image, (int)Math.Floor(ax + (bx - ax) * t + 0.5), (int)Math.Floor(ay + (by - ay) * t + 0.5), color);
        }
    }

    private static void Dot(PlanarImage image, float u, float v, float radius, (float R, float G, float B) color)
    {
        var n = image.Width;
        double cx = u * n - 0.5, cy = (1 - v) * n - 0.5;
        var r = (int)Math.Ceiling(radius);
        int x0 = (int)Math.Floor(cx + 0.5), y0 = (int)Math.Floor(cy + 0.5);
        for (var y = y0 - r; y <= y0 + r; y++)
        {
            for (var x = x0 - r; x <= x0 + r; x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius)
                    Set(image, x, y, color);
            }
        }
    }

    private static void Set(PlanarImage image, int x, int y, (float R, float G, float B) color)
    {
        if ((uint)x >= (uint)image.Width || (uint)y >= (uint)image.Height)
            return;
        var i = y * image.Width + x;
        image[0][i] = color.R;
        image[1][i] = color.G;
        image[2][i] = color.B;
    }
}

/// <summary>Colors and sizes for <see cref="UvWire.Render"/>; null colors skip that layer.</summary>
public sealed class UvWireStyle
{
    /// <summary>Interior polygon edges.</summary>
    public (float R, float G, float B)? WireColor { get; init; } = (0.55f, 0.65f, 0.8f);

    /// <summary>Island outlines.</summary>
    public (float R, float G, float B)? OutlineColor { get; init; } = (0.1f, 0.2f, 0.6f);

    /// <summary>Seams whose naming rule has no color.</summary>
    public (float R, float G, float B) SeamColor { get; init; } = (1f, 0.55f, 0.1f);

    /// <summary>Seam dot radius in texels; 0 draws no seams.</summary>
    public float SeamRadius { get; init; } = 1.5f;

    /// <summary>Without a background, shade island texels light gray.</summary>
    public bool FillIslands { get; init; } = true;
}
