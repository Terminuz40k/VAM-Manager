using System.Globalization;
using System.Text;
using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// A made-up "body" as .dsf text, for region mask tests: a front surface 20 × 30 cm, gently
/// curved back toward the sides, built as two halves (x ≥ 0 left, x ≤ 0 right) that meet on the
/// midline. It has what the landmark finders look for:
/// <list type="bullet">
/// <item>a dent on the midline at (0, 10): the navel;</item>
/// <item>a Nipples patch around (±5, 20);</item>
/// <item>a hole in the skin at (±4, 27) with a Sclera quad behind it: the eyes.</item>
/// </list>
/// The UV layout is deliberately not mirror-symmetric: the left half sits at the bottom left of
/// the texture, the right half at the top right, flipped upside down, so mirroring has to go
/// through 3D.
/// </summary>
internal static class SyntheticBody
{
    public const float NavelY = 10;
    public const float NippleX = 5, NippleY = 20;
    public const float EyeX = 4, EyeY = 27;

    public static readonly VamTile Tile = new("body", VamTile.FigureMesh, ["Torso", "Nipples"]);

    public static readonly string[] SkinGroups = ["Torso", "Nipples"];

    public static float Z(float x, float y, float navelDepth = 0.6f) =>
        5f - 0.03f * x * x - navelDepth * MathF.Exp(-(x * x + (y - NavelY) * (y - NavelY)) / 0.8f);

    /// <summary>(u, v) of a point on a half: left (side +1) or right (side −1).</summary>
    public static (float U, float V) Uv(float x, float y, int side) => side > 0
        ? (0.05f + 0.04f * x, 0.05f + 0.028f * y)
        : (0.55f + 0.04f * -x, 0.95f - 0.028f * y);

    private static float Dist(float x0, float y0, float x1, float y1) => MathF.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));

    /// <param name="rightEyeShift">Moves the right eyeball quad sideways (cm): an asymmetric mesh for the landmark checks.</param>
    /// <param name="navelDepth">How deep the navel dent is (cm).</param>
    /// <param name="midlineSeam">
    /// The right half's polygons use the left half's midline vertices (with the right half's UVs,
    /// through <c>polygon_vertex_indices</c>), so the two halves are joined on the mesh and the
    /// midline is a UV seam. Off by default: the halves are separate pieces of mesh.
    /// </param>
    public static (string Figure, string UvSet) Json(float rightEyeShift = 0, float navelDepth = 0.6f, bool midlineSeam = false)
    {
        var overrides = new List<(int Polygon, int Vertex, int Uv)>();
        var vertices = new List<(float X, float Y, float Z)>();
        var uvs = new List<(float U, float V)>();
        var polygons = new List<(int Group, int Material, int[] Corners)>();
        const int torso = 0, nipples = 1, sclera = 2;

        foreach (var side in new[] { 1, -1 })
        {
            var start = vertices.Count;
            for (var y = 0; y <= 30; y++)
            {
                for (var i = 0; i <= 10; i++)
                {
                    var x = side * i;
                    vertices.Add((x, y, Z(x, y, navelDepth)));
                    uvs.Add(Uv(x, y, side));
                }
            }
            int V(int i, int y) => start + y * 11 + i;
            for (var y = 0; y < 30; y++)
            {
                for (var i = 0; i < 10; i++)
                {
                    float cx = side * (i + 0.5f), cy = y + 0.5f;
                    if (Dist(cx, cy, side * EyeX, EyeY) < 1.0f)
                        continue; // the eye opening
                    var material = Dist(cx, cy, side * NippleX, NippleY) < 1.2f ? nipples : torso;
                    // Counter-clockwise seen from the front on both halves.
                    var corners = side > 0
                        ? new[] { V(i, y), V(i + 1, y), V(i + 1, y + 1), V(i, y + 1) }
                        : new[] { V(i + 1, y), V(i, y), V(i, y + 1), V(i + 1, y + 1) };
                    if (midlineSeam && side < 0 && i == 0)
                    {
                        // The left half's midline vertex (index y * 11, the left half starts at 0),
                        // with this half's own UV at its own (otherwise unused) vertex index.
                        for (var k = 0; k < corners.Length; k++)
                        {
                            if (corners[k] == V(0, y) || corners[k] == V(0, y + 1))
                            {
                                var own = corners[k];
                                var row = own == V(0, y) ? y : y + 1;
                                corners[k] = row * 11;
                                overrides.Add((polygons.Count, corners[k], own));
                            }
                        }
                    }
                    polygons.Add((0, material, corners));
                }
            }

            // The eyeball behind the opening.
            var s = vertices.Count;
            foreach (var (dx, dy) in new[] { (-0.5f, -0.5f), (0.5f, -0.5f), (0.5f, 0.5f), (-0.5f, 0.5f) })
            {
                vertices.Add((side * EyeX + dx + (side < 0 ? rightEyeShift : 0), EyeY + dy, Z(side * EyeX, EyeY) - 1));
                uvs.Add((0.48f + dx * 0.01f, 0.5f + dy * 0.01f));
            }
            polygons.Add((1, sclera, [s, s + 1, s + 2, s + 3]));
        }

        var figure = new StringBuilder();
        figure.Append("""{ "geometry_library": [ { "id": "SyntheticBody", "vertices": { "count": """)
            .Append(vertices.Count).Append(""", "values": [ """)
            .AppendJoin(", ", vertices.Select(v => string.Create(CultureInfo.InvariantCulture, $"[{v.X}, {v.Y}, {v.Z}]")))
            .Append(""" ] }, "polygon_groups": { "count": 2, "values": [ "abdomen", "eyes" ] },""")
            .Append(""" "polygon_material_groups": { "count": 7, "values": [ "Torso", "Nipples", "Sclera", "Ears", "Head", "Hips", "Neck" ] },""")
            .Append(""" "polylist": { "count": """).Append(polygons.Count).Append(""", "values": [ """)
            .AppendJoin(", ", polygons.Select(p => $"[{p.Group}, {p.Material}, {string.Join(", ", p.Corners)}]"))
            .Append(" ] } } ] }");

        var uvSet = new StringBuilder();
        uvSet.Append("""{ "uv_set_library": [ { "id": "SyntheticUv", "vertex_count": """).Append(vertices.Count)
            .Append(""", "uvs": { "count": """).Append(uvs.Count).Append(""", "values": [ """)
            .AppendJoin(", ", uvs.Select(u => string.Create(CultureInfo.InvariantCulture, $"[{u.U}, {u.V}]")))
            .Append(""" ] }, "polygon_vertex_indices": [ """)
            .AppendJoin(", ", overrides.Select(o => $"[{o.Polygon}, {o.Vertex}, {o.Uv}]"))
            .Append(" ] } ] }");
        return (figure.ToString(), uvSet.ToString());
    }

    public static (DsfGeometry Geometry, DsfUvSet UvSet) Load(float rightEyeShift = 0, float navelDepth = 0.6f)
    {
        var (figure, uv) = Json(rightEyeShift, navelDepth);
        return (DsfReader.LoadGeometry(new MemoryStream(Encoding.UTF8.GetBytes(figure)), "SyntheticBody.dsf"),
            DsfReader.LoadUvSet(new MemoryStream(Encoding.UTF8.GetBytes(uv)), "SyntheticUv.dsf"));
    }

    /// <summary>Writes the two .dsf files into a folder; returns their paths.</summary>
    public static (string Figure, string UvSet) Write(string folder, bool midlineSeam = false)
    {
        Directory.CreateDirectory(folder);
        var (figure, uv) = Json(midlineSeam: midlineSeam);
        var figurePath = Path.Combine(folder, "SyntheticBody.dsf");
        var uvPath = Path.Combine(folder, "SyntheticUv.dsf");
        File.WriteAllText(figurePath, figure);
        File.WriteAllText(uvPath, uv);
        return (figurePath, uvPath);
    }

    /// <summary>The texel (x, y) at the surface point above (x, y) cm on the given half.</summary>
    public static (int X, int Y) Texel(float x, float y, int resolution)
    {
        var (u, v) = Uv(x, y, x >= 0 ? 1 : -1);
        return ((int)(u * resolution), (int)((1 - v) * resolution));
    }

    /// <summary>Rules for the synthetic body, written like region-masks.json.</summary>
    public const string Rules = """
        {
          "landmarks": {
            "nipple": { "method": "groupCentroid", "sided": true, "groups": [ "Nipples" ], "above": [ "navel" ] },
            "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ], "above": [ "nipple" ] },
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ], "midline": 1.0, "inner": 1.5, "outer": 4.0 },
          },
          "masks": [
            { "name": "areola", "tiles": [ "body" ], "feather": 0.5, "regions": [ [ { "group": [ "Nipples" ], "grow": 0.5 } ] ] },
            { "name": "nipples", "tiles": [ "body" ], "regions": [ [ { "group": "Nipples" } ] ] },
            { "name": "brow", "tiles": [ "body" ], "sided": true, "feather": 0.4,
              "regions": [ [ { "box": "eye", "lateral": [ -1.5, 1.5 ], "up": [ 1.2, 2.5 ] }, { "group": [ "Torso" ] } ] ] },
            { "name": "eye_ring", "tiles": [ "body" ], "feather": 0.2, "regions": [ [ { "near": "eye", "radius": 0.5 } ] ] },
            { "name": "belly_ring", "tiles": [ "body" ], "feather": 0.5,
              "regions": [ [ { "near": "navel", "radius": 4 } ] ], "exclude": [ [ { "near": "navel", "radius": 1.5 } ] ] },
            { "name": "below_navel", "tiles": [ "body" ], "feather": 0.5,
              "regions": [ [ { "box": "navel", "lateral": [ 0, 3 ], "up": [ -8, -2 ] }, { "halfspace": "navel", "normal": [ 1, 0, 0 ], "offset": 2 } ] ] },
            { "name": "features", "tiles": [ "body" ], "feather": 0.2, "regions": [ [ { "mask": "brow" } ], [ { "mask": "eye_ring" } ] ] },
            { "name": "later", "tiles": [ "body" ], "skip": "not yet" },
          ],
        }
        """;
}
