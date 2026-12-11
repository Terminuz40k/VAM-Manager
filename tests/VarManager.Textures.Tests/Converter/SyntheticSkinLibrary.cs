using System.Globalization;
using System.Text;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// A made-up DAZ library for the V4 route (no DAZ content): a "figure" of three separate unit quads
/// in the material groups Face, Torso and Legs (one per VaM tile and V4 map), VaM's base layout
/// placing each quad at 0.1..0.9 of its tile, and a "Victoria 4" UV set placing it at
/// <see cref="SourceMin"/>..<see cref="SourceMax"/> of its map. The files sit at the paths
/// daz-requirements.json names, so the library scan finds the v4 route.
/// </summary>
internal sealed class SyntheticSkinLibrary
{
    public const double BaseMin = 0.1, BaseMax = 0.9, SourceMin = 0.2, SourceMax = 0.8;

    public static readonly string[] Groups = ["Face", "Torso", "Legs"];

    /// <summary>Every material group VaM's figure tiles name, so the tile rasterizer finds them all (only <see cref="Groups"/> have polygons).</summary>
    private static readonly string[] AllGroups =
        Groups.Concat(VarManager.Textures.Uv.VamTileTable.Default.Tiles.Where(t => t.Mesh == VarManager.Textures.Uv.VamTile.FigureMesh)
            .SelectMany(t => t.MaterialGroups)).Concat(VarManager.Textures.Uv.VamTileTable.Default.Eyes!.MaterialGroups).Distinct().ToArray();

    /// <param name="omitGroup">A tile's material group to leave out of the figure, so building that tile fails.</param>
    /// <param name="torsoSourceTurns">Quarter turns (counterclockwise) of the Torso quad's source UVs about the quad's centre (T11-6 frames).</param>
    /// <param name="mirrorLegsSource">Mirror the Legs quad's source UVs left to right (a flipped source frame).</param>
    /// <param name="finger">
    /// Adds a fingertip (T11-7): a Hands annulus round a square hole and a Fingernails quad just above
    /// the hole, as on G2F. In the source layout the annulus lies round <see cref="SourceNailArea"/>,
    /// which no source triangle covers (the source figure's own skin is there), and the nail reads an
    /// empty area of the map, as the G9 kit lays out G8's nails.
    /// </param>
    /// <param name="eyes">
    /// Adds an eye (T11-11): an Irises quad and a Sclera quad, in VaM's eye map at <see cref="IrisBase"/>
    /// and <see cref="ScleraBase"/>, in the V4 layout at <see cref="IrisSource"/> and <see cref="ScleraSource"/>.
    /// </param>
    /// <param name="lips">
    /// Adds a Lips quad (T11-15) on the face tile, at <see cref="LipsBase"/> in VaM's layout (beside the
    /// Face quad) and at <see cref="LipsSource"/> in the V4 face map (inside the rectangle
    /// <see cref="SetSyntheticExtras.Lips"/> paints).
    /// </param>
    public SyntheticSkinLibrary(string root, string? omitGroup = null, int torsoSourceTurns = 0, bool mirrorLegsSource = false, bool finger = false, bool eyes = true,
        bool lips = false)
    {
        var groups = AllGroups.Where(g => !string.Equals(g, omitGroup, StringComparison.OrdinalIgnoreCase)).ToArray();
        Root = root;
        var g2f = Path.Combine(root, "data", "DAZ 3D", "Genesis 2", "Female");
        Directory.CreateDirectory(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Base"));
        Directory.CreateDirectory(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Victoria 4"));

        var vertices = new List<string>();
        var polys = new List<string>();
        var baseUv = new List<string>();
        var sourceUv = new List<string>();
        for (var q = 0; q < Groups.Length; q++)
        {
            foreach (var (x, y) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
            {
                vertices.Add($"[{F(10 * q + 5 * x)}, {F(5 * y)}, 0]");
                baseUv.Add($"[{F(BaseMin + (BaseMax - BaseMin) * x)}, {F(BaseMin + (BaseMax - BaseMin) * y)}]");
                var (sx, sy) = (x, y);
                if (Groups[q] == "Torso")
                {
                    for (var turn = 0; turn < ((torsoSourceTurns % 4) + 4) % 4; turn++)
                        (sx, sy) = (1 - sy, sx);
                }
                if (Groups[q] == "Legs" && mirrorLegsSource)
                    sx = 1 - sx;
                sourceUv.Add($"[{F(SourceMin + (SourceMax - SourceMin) * sx)}, {F(SourceMin + (SourceMax - SourceMin) * sy)}]");
            }
            polys.Add($"[0, {q}, {4 * q}, {4 * q + 1}, {4 * q + 2}, {4 * q + 3}]");
        }
        if (finger)
        {
            var hands = Array.IndexOf(groups, "Hands");
            var nails = Array.IndexOf(groups, "Fingernails");
            var first = vertices.Count;
            // Outer corners 0-3 and hole corners 4-7 of the annulus (cm), then the nail's corners 8-11.
            (double X, double Y)[] square = [(-1, -1), (1, -1), (1, 1), (-1, 1)];
            foreach (var (x, y) in square)
                AddFinger(x, y, 0, hand: true);
            foreach (var (x, y) in square)
                AddFinger(x / 2, y / 2, 0, hand: true);
            foreach (var (x, y) in square)
                AddFinger(x / 2, y / 2, NailLiftCm, hand: false);
            for (var k = 0; k < 4; k++)
            {
                int o0 = first + k, o1 = first + (k + 1) % 4, i0 = first + 4 + k, i1 = first + 4 + (k + 1) % 4;
                polys.Add($"[0, {hands}, {o0}, {o1}, {i1}, {i0}]");
            }
            polys.Add($"[0, {nails}, {first + 8}, {first + 9}, {first + 10}, {first + 11}]");

            void AddFinger(double x, double y, double z, bool hand)
            {
                vertices.Add($"[{F(FingerX + x)}, {F(y)}, {F(z)}]");
                if (hand)
                {
                    baseUv.Add($"[{F(HandBase.U + HandBase.Span * (x + 1) / 2)}, {F(HandBase.V + HandBase.Span * (y + 1) / 2)}]");
                    sourceUv.Add($"[{F(HandSource.U + HandSource.Span * (x + 1) / 2)}, {F(HandSource.V + HandSource.Span * (y + 1) / 2)}]");
                }
                else
                {
                    baseUv.Add($"[{F(NailBase.U + NailBase.Span * (x + 0.5))}, {F(NailBase.V + NailBase.Span * (y + 0.5))}]");
                    sourceUv.Add($"[{F(NailSource.U + NailSource.Span * (x + 0.5))}, {F(NailSource.V + NailSource.Span * (y + 0.5))}]");
                }
            }
        }
        if (eyes)
        {
            foreach (var (group, b, src, x0) in new[] { ("Irises", IrisBase, IrisSource, 200.0), ("Sclera", ScleraBase, ScleraSource, 210.0) })
            {
                var first = vertices.Count;
                foreach (var (x, y) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
                {
                    vertices.Add($"[{F(x0 + 2 * x)}, {F(2 * y)}, 0]");
                    baseUv.Add($"[{F(b.U + b.Span * x)}, {F(b.V + b.Span * y)}]");
                    sourceUv.Add($"[{F(src.U + src.Span * x)}, {F(src.V + src.Span * y)}]");
                }
                polys.Add($"[0, {Array.IndexOf(groups, group)}, {first}, {first + 1}, {first + 2}, {first + 3}]");
            }
        }
        if (lips)
        {
            var first = vertices.Count;
            foreach (var (x, y) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
            {
                vertices.Add($"[{F(220 + 3 * x)}, {F(y)}, 0]");
                baseUv.Add($"[{F(LipsBase.U + LipsBase.SpanU * x)}, {F(LipsBase.V + LipsBase.SpanV * y)}]");
                sourceUv.Add($"[{F(LipsSource.U + LipsSource.SpanU * x)}, {F(LipsSource.V + LipsSource.SpanV * y)}]");
            }
            polys.Add($"[0, {Array.IndexOf(groups, "Lips")}, {first}, {first + 1}, {first + 2}, {first + 3}]");
        }
        File.WriteAllText(Path.Combine(g2f, "Genesis2Female.dsf"), $$"""
            { "geometry_library": [ { "id": "Genesis2Female",
              "vertices": { "values": [ {{string.Join(", ", vertices)}} ] },
              "polygon_material_groups": { "values": [ "{{string.Join("\", \"", groups)}}" ] },
              "polylist": { "values": [ {{string.Join(", ", polys)}} ] } } ] }
            """, Encoding.UTF8);
        WriteUvSet(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"), baseUv);
        WriteUvSet(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Victoria 4", "Victoria 4.dsf"), sourceUv);
    }

    public string Root { get; }

    // ---- the lips (lips: true) ----

    /// <summary>The Lips quad in VaM's face tile (lower-left corner and sides, UV units): right of the Face quad.</summary>
    public static readonly (double U, double V, double SpanU, double SpanV) LipsBase = (0.92, 0.3, 0.06, 0.3);

    /// <summary>The Lips quad in the V4 face map: inside the rectangle <see cref="SetSyntheticExtras.Lips"/> paints (u 0.4..0.6, v 0.22..0.32).</summary>
    public static readonly (double U, double V, double SpanU, double SpanV) LipsSource = (0.45, 0.25, 0.1, 0.04);

    // ---- the eye (eyes: true): VaM's eye map, the iris half at the bottom, the sclera half at the top ----

    /// <summary>The Irises quad in VaM's eye map (lower-left corner and side, UV units).</summary>
    public static readonly (double U, double V, double Span) IrisBase = (0.1, 0.1, 0.3);

    /// <summary>The Sclera quad in VaM's eye map.</summary>
    public static readonly (double U, double V, double Span) ScleraBase = (0.1, 0.6, 0.3);

    /// <summary>The Irises quad in the source's (V4) eye map: moved and smaller.</summary>
    public static readonly (double U, double V, double Span) IrisSource = (0.55, 0.05, 0.2);

    /// <summary>The Sclera quad in the source's eye map.</summary>
    public static readonly (double U, double V, double Span) ScleraSource = (0.55, 0.7, 0.2);

    /// <summary>
    /// A source eye map: the iris quad red = 0.8 with green and blue its own position in the quad
    /// (0..1), the sclera quad white, grey elsewhere.
    /// </summary>
    public static PlanarImage EyeMap(int size)
    {
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double u = (x + 0.5) / size, v = 1 - (y + 0.5) / size;
                var i = y * size + x;
                var m = 1.0 / size;
                (float R, float G, float B) c = (0.5f, 0.5f, 0.5f);
                if (u >= IrisSource.U - m && u <= IrisSource.U + IrisSource.Span + m && v >= IrisSource.V - m && v <= IrisSource.V + IrisSource.Span + m)
                    c = (0.8f, (float)((u - IrisSource.U) / IrisSource.Span), (float)((v - IrisSource.V) / IrisSource.Span));
                else if (u >= ScleraSource.U - m && u <= ScleraSource.U + ScleraSource.Span + m && v >= ScleraSource.V - m && v <= ScleraSource.V + ScleraSource.Span + m)
                    c = (0.95f, 0.95f, 0.95f);
                image[0][i] = c.R;
                image[1][i] = c.G;
                image[2][i] = c.B;
            }
        }
        return image;
    }

    // ---- the fingertip (finger: true), in the limbs tile and the LIMBS map, clear of the Legs quad ----

    /// <summary>The fingertip's x in cm, far from the three quads.</summary>
    public const double FingerX = 100;

    /// <summary>How far above the hole the nail quad lies (cm).</summary>
    public const double NailLiftCm = 0.05;

    /// <summary>The 2 cm annulus in VaM's layout (lower-left corner and side, UV units).</summary>
    public static readonly (double U, double V, double Span) HandBase = (0.905, 0.10, 0.09);

    /// <summary>The 1 cm nail quad in VaM's layout: twice the annulus's texel density, like G2F's nails.</summary>
    public static readonly (double U, double V, double Span) NailBase = (0.905, 0.40, 0.09);

    /// <summary>The annulus in the source layout.</summary>
    public static readonly (double U, double V, double Span) HandSource = (0.82, 0.02, 0.16);

    /// <summary>The nail in the source layout: an empty area of the map.</summary>
    public static readonly (double U, double V, double Span) NailSource = (0.02, 0.88, 0.08);

    /// <summary>The source's fingertip nail area: the hole of the annulus in the source layout (u0, v0, u1, v1).</summary>
    public static (double U0, double V0, double U1, double V1) SourceNailArea =>
        (HandSource.U + HandSource.Span / 4, HandSource.V + HandSource.Span / 4, HandSource.U + 3 * HandSource.Span / 4, HandSource.V + 3 * HandSource.Span / 4);

    /// <summary>The source UV a VaM base-layout UV corresponds to (the same affine map on every quad).</summary>
    public static double SourceOf(double baseUv) => SourceMin + (SourceMax - SourceMin) * (baseUv - BaseMin) / (BaseMax - BaseMin);

    /// <summary>
    /// A source map whose red and green are its own u and v (a linear ramp) and blue
    /// <paramref name="blue"/>, with <paramref name="gutter"/> outside the island when given.
    /// </summary>
    public static PlanarImage Ramp(int size, float blue, (float R, float G, float B)? gutter = null)
    {
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double u = (x + 0.5) / size, v = 1 - (y + 0.5) / size;
                var i = y * size + x;
                // The painted area reaches one texel past the island, as a painted skin's own edge does
                // (source padding keeps that ring: the island mask is grown by one texel).
                var m = 1.0 / size;
                var inside = u >= SourceMin - m && u <= SourceMax + m && v >= SourceMin - m && v <= SourceMax + m;
                if (gutter is { } g && !inside)
                {
                    image[0][i] = g.R;
                    image[1][i] = g.G;
                    image[2][i] = g.B;
                    continue;
                }
                image[0][i] = (float)u;
                image[1][i] = (float)v;
                image[2][i] = blue;
            }
        }
        return image;
    }

    /// <summary>Writes the three V4 maps as PNGs named like a skin (face, torso, limbs) into <paramref name="folder"/>.</summary>
    public static IReadOnlyList<string> WriteSkin(string folder, int size = 64, (float R, float G, float B)? gutter = null)
    {
        Directory.CreateDirectory(folder);
        var files = new List<string>();
        foreach (var (name, blue) in new[] { ("FACE", 0.2f), ("TORSO", 0.5f), ("LIMBS", 0.8f) })
        {
            var path = Path.Combine(folder, $"skin_{name}.png");
            ImageIO.SavePng(Ramp(size, blue, gutter), path, 16);
            files.Add(path);
        }
        return files;
    }

    private static void WriteUvSet(string path, List<string> uvs) =>
        File.WriteAllText(path, $$"""
            { "uv_set_library": [ { "id": "{{Path.GetFileNameWithoutExtension(path)}}", "vertex_count": {{uvs.Count}},
              "uvs": { "values": [ {{string.Join(", ", uvs)}} ] }, "polygon_vertex_indices": [] } ] }
            """, Encoding.UTF8);

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
