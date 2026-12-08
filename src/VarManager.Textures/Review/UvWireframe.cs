using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Review;

/// <summary>A line in UV space, u and v in 0..1 for one tile (v = 1 is the top row of the image).</summary>
public readonly record struct UvSegment(float U0, float V0, float U1, float V1);

/// <summary>A UV triangle, u and v in 0..1 for one tile.</summary>
public readonly record struct UvTriangle(float U0, float V0, float U1, float V1, float U2, float V2);

/// <summary>
/// The UV wireframe overlay (docs/phase2/SPEC.md section 11): UV lines drawn over a tile, for
/// checking masks and islands. It takes plain UV triangles or segments; where they come from (a
/// DSF UV set, T2) is the caller's business, so this has no DAZ dependency.
/// </summary>
/// <remarks>
/// Coordinates are for one tile: u = 0..1 left to right, v = 0..1 bottom to top. Callers with UDIM
/// UVs subtract the tile offset first. Lines outside the tile are clipped.
/// </remarks>
public static class UvWireframe
{
    /// <summary>
    /// The edges of <paramref name="triangles"/>, each shared edge once, in first-seen order. Edges
    /// match when their ends are equal to about 1/65536 of the tile, in either direction.
    /// </summary>
    public static IReadOnlyList<UvSegment> Edges(IEnumerable<UvTriangle> triangles)
    {
        var seen = new HashSet<(long, long)>();
        var edges = new List<UvSegment>();
        void Add(float u0, float v0, float u1, float v1)
        {
            long a = Key(u0, v0), b = Key(u1, v1);
            var key = a <= b ? (a, b) : (b, a);
            if (seen.Add(key))
                edges.Add(new UvSegment(u0, v0, u1, v1));
        }
        foreach (var t in triangles)
        {
            Add(t.U0, t.V0, t.U1, t.V1);
            Add(t.U1, t.V1, t.U2, t.V2);
            Add(t.U2, t.V2, t.U0, t.V0);
        }
        return edges;
    }

    private static long Key(float u, float v) =>
        ((long)(uint)(int)MathF.Round(u * 65536f) << 32) | (uint)(int)MathF.Round(v * 65536f);

    /// <summary>
    /// A coverage plane (0..1) of <paramref name="segments"/> drawn one pixel wide, antialiased,
    /// on a <paramref name="width"/> × <paramref name="height"/> image. Deterministic: segments are
    /// drawn in order and overlapping coverage keeps the maximum.
    /// </summary>
    public static float[] Rasterize(IEnumerable<UvSegment> segments, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var coverage = new float[width * height];
        foreach (var s in segments)
        {
            // Texel centres sit at (x + 0.5) / width, so u maps to x = u·width − 0.5.
            DrawLine(coverage, width, height,
                s.U0 * width - 0.5f, (1f - s.V0) * height - 0.5f,
                s.U1 * width - 0.5f, (1f - s.V1) * height - 0.5f);
        }
        return coverage;
    }

    /// <summary>
    /// <paramref name="image"/> (any channel count; shown as RGB) with <paramref name="segments"/>
    /// drawn over it in <paramref name="colour"/> at <paramref name="opacity"/>. The image is not changed.
    /// </summary>
    public static PlanarImage Overlay(PlanarImage image, IEnumerable<UvSegment> segments, (float R, float G, float B) colour, float opacity = 1f)
    {
        var result = SheetImages.ToRgb(image);
        var coverage = Rasterize(segments, image.Width, image.Height);
        var colours = new[] { colour.R, colour.G, colour.B };
        for (var c = 0; c < 3; c++)
        {
            var plane = result[c];
            var value = colours[c];
            for (var i = 0; i < plane.Length; i++)
            {
                var a = coverage[i] * opacity;
                if (a > 0f)
                    plane[i] = plane[i] * (1f - a) + value * a;
            }
        }
        return result;
    }

    /// <summary>
    /// Reads UV lines from JSON: <c>{"triangles": [[u0, v0, u1, v1, u2, v2], …], "segments": [[u0, v0, u1, v1], …]}</c>,
    /// either list optional. Triangle edges come first (shared edges once), then the segments.
    /// Comments and trailing commas are allowed; numbers may be strings.
    /// </summary>
    public static IReadOnlyList<UvSegment> ParseJson(string json)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: options) as JsonObject
            ?? throw new FormatException("A UV file is a JSON object with \"triangles\" and/or \"segments\".");
        var triangles = new List<UvTriangle>();
        var segments = new List<UvSegment>();
        foreach (var (name, value) in root)
        {
            if (value is not JsonArray list)
                continue;
            if (name.Equals("triangles", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var item in list)
                {
                    var n = Numbers(item, 6, "triangle");
                    triangles.Add(new UvTriangle(n[0], n[1], n[2], n[3], n[4], n[5]));
                }
            }
            else if (name.Equals("segments", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var item in list)
                {
                    var n = Numbers(item, 4, "segment");
                    segments.Add(new UvSegment(n[0], n[1], n[2], n[3]));
                }
            }
        }
        return [.. Edges(triangles), .. segments];
    }

    private static float[] Numbers(JsonNode? item, int count, string what)
    {
        if (item is not JsonArray array || array.Count != count)
            throw new FormatException($"A UV {what} is a list of {count} numbers, not {item?.ToJsonString() ?? "null"}.");
        var result = new float[count];
        for (var i = 0; i < count; i++)
        {
            var node = array[i] as JsonValue;
            if (node is not null && node.TryGetValue<double>(out var d))
                result[i] = (float)d;
            else if (node is not null && node.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                result[i] = (float)d;
            else
                throw new FormatException($"A UV {what} holds {array[i]?.ToJsonString() ?? "null"}, which isn't a number.");
        }
        return result;
    }

    /// <summary>Xiaolin Wu's antialiased line, in pixel coordinates (texel centres at integers).</summary>
    private static void DrawLine(float[] coverage, int width, int height, float x0, float y0, float x1, float y1)
    {
        if (!float.IsFinite(x0) || !float.IsFinite(y0) || !float.IsFinite(x1) || !float.IsFinite(y1))
            return;
        var steep = Math.Abs(y1 - y0) > Math.Abs(x1 - x0);
        if (steep)
        {
            (x0, y0) = (y0, x0);
            (x1, y1) = (y1, x1);
        }
        if (x0 > x1)
        {
            (x0, x1) = (x1, x0);
            (y0, y1) = (y1, y0);
        }
        var dx = x1 - x0;
        var gradient = dx == 0f ? 0f : (y1 - y0) / dx;
        int major = steep ? height : width, minor = steep ? width : height;
        var start = Math.Max(0, (int)MathF.Round(x0));
        var end = Math.Min(major - 1, (int)MathF.Round(x1));
        for (var x = start; x <= end; x++)
        {
            var y = y0 + gradient * (x - x0);
            var yi = (int)MathF.Floor(y);
            var frac = y - yi;
            Plot(coverage, width, steep, x, yi, 1f - frac, minor);
            Plot(coverage, width, steep, x, yi + 1, frac, minor);
        }
    }

    private static void Plot(float[] coverage, int width, bool steep, int major, int minor, float value, int minorCount)
    {
        if (minor < 0 || minor >= minorCount || value <= 0f)
            return;
        var i = steep ? major * width + minor : minor * width + major;
        if (value > coverage[i])
            coverage[i] = value;
    }
}
