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
            .SelectMany(t => t.MaterialGroups)).Distinct().ToArray();

    /// <param name="omitGroup">A tile's material group to leave out of the figure, so building that tile fails.</param>
    /// <param name="torsoSourceTurns">Quarter turns (counterclockwise) of the Torso quad's source UVs about the quad's centre (T11-6 frames).</param>
    /// <param name="mirrorLegsSource">Mirror the Legs quad's source UVs left to right (a flipped source frame).</param>
    public SyntheticSkinLibrary(string root, string? omitGroup = null, int torsoSourceTurns = 0, bool mirrorLegsSource = false)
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
