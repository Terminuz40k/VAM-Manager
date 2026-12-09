using System.IO.Compression;
using VarManager.Textures.Daz;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The reader on the user's own DAZ files in samples/ (git-ignored). Each test is skipped when
/// samples/ is absent, and fails when samples/ is there but its file is missing. Geograft kits that
/// ship as .rar are expected extracted under samples/kits/.
/// </summary>
[Collection(LargeImages.Name)]
public class DsfRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<DsfRealFileTests>>
{
    private const string G2FUvSets = "Genesis 2/Female/UV Sets/";

    /// <summary>The first file under samples/ whose path (with forward slashes) ends with <paramref name="suffix"/>.</summary>
    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        var name = Path.GetFileName(suffix);
        return Directory.EnumerateFiles(root, name, SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The file under samples/ ending with <paramref name="suffix"/>; fails the test when it's missing.</summary>
    private static string Require(string suffix) =>
        FindPath(suffix) ?? throw new Xunit.Sdk.XunitException($"\"{suffix}\" not found under samples/.");

    private static DsfGeometry LoadG2F() => DsfReader.LoadGeometry(Require("Genesis 2/Female/Genesis2Female.dsf"));

    [SamplesFact]
    public void Genesis2Female_Counts()
    {
        var g = LoadG2F();
        output.WriteLine($"vertices {g.VertexCount}, polygons {g.PolygonCount}, material groups {g.MaterialGroups.Length}, corners {g.CornerCount}, polygon groups {g.PolygonGroups.Length}");
        Assert.Equal(21556, g.VertexCount);
        Assert.Equal(21098, g.PolygonCount);
        Assert.Equal(28, g.MaterialGroups.Length);
        Assert.Contains("Face", g.MaterialGroups);
        Assert.Contains("Torso", g.MaterialGroups);
        Assert.Contains("/Base%20Female", g.DefaultUvSet);
        Assert.All(Enumerable.Range(0, g.PolygonCount), p => Assert.InRange(g.CornersOf(p), 3, 4));
        Assert.Equal(g.CornerCount - 2 * g.PolygonCount, g.Triangulate().Count);
        // A standing figure in cm: about 1.7 m tall.
        var heights = Enumerable.Range(0, g.VertexCount).Select(v => g.Positions[3 * v + 1]).ToArray();
        Assert.InRange(heights.Max() - heights.Min(), 150, 200);
    }

    [SamplesFact]
    public void BaseFemale_UvSet()
    {
        var g = LoadG2F();
        var path = Require(G2FUvSets + "DAZ 3D/Base/Base Female.dsf");
        CheckUvSet(g, DsfReader.LoadUvSet(path), maxU: 1);
    }

    [SamplesFact]
    public void Victoria4_UvSet_FromProductZip()
    {
        var g = LoadG2F();
        var zipPath = Samples.Find("Victoria4", "*Victoria4forGenesis2Female.zip");
        Assert.NotNull(zipPath);
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.Entries.Single(e => e.FullName.Replace('\\', '/')
            .EndsWith(G2FUvSets + "DAZ 3D/Victoria 4/Victoria 4.dsf", StringComparison.OrdinalIgnoreCase));
        using var stream = entry.Open();
        CheckUvSet(g, DsfReader.LoadUvSet(stream, entry.FullName), maxU: 1);
    }

    [SamplesFact]
    public void Genesis3Female_UvSet()
    {
        var g = LoadG2F();
        var path = Require(G2FUvSets + "Cayman/Genesis 3 UVs/Genesis 3 Female.dsf");
        CheckUvSet(g, DsfReader.LoadUvSet(path), maxU: 1);
    }

    [SamplesFact]
    public void Genesis8Female_UdimUvSet()
    {
        var figurePath = Require("Genesis 8/Female/Genesis8Female.dsf");
        var uvPath = Require("Genesis 8/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        var g = DsfReader.LoadGeometry(figurePath);
        var uv = DsfReader.LoadUvSet(uvPath);
        output.WriteLine($"G8F: vertices {g.VertexCount}, polygons {g.PolygonCount}, material groups {g.MaterialGroups.Length}");
        // G8 keeps its tiles side by side in u: the skin tiles 0..4 (SPEC 15.3), plus more for the
        // other surfaces (Base Female goes up to tile 6).
        CheckUvSet(g, uv, maxU: 7);
        var tiles = Enumerable.Range(0, uv.UvCount).Select(i => DsfUvSet.UdimTile(uv.U(i))).Distinct().Order().ToArray();
        output.WriteLine($"  UDIM tiles: {string.Join(", ", tiles)}");
        Assert.True(tiles.Length > 1, "expected several UDIM tiles");
        Assert.All(tiles, t => Assert.InRange(t, 0, 6));
    }

    [SamplesFact]
    public void CaymanGrafts()
    {
        var figure = LoadG2F();
        // The Genesis 3 UVs kit's head, shoulder and leg grafts (gg_head_989.dsf and so on).
        var grafts = Directory.EnumerateFiles(Samples.Root!, "gg_*.dsf", SearchOption.AllDirectories).Order().ToList();
        Assert.NotEmpty(grafts);
        foreach (var path in grafts)
            CheckGraft(figure, path);
    }

    private void CheckGraft(DsfGeometry figure, string path)
    {
        var g = DsfReader.LoadGeometry(path);
        var graft = g.Graft;
        Assert.NotNull(graft);
        output.WriteLine($"{Path.GetFileName(path)}: vertices {g.VertexCount}, polygons {g.PolygonCount}, material groups [{string.Join(", ", g.MaterialGroups)}], " +
            $"target {graft.TargetVertexCount}/{graft.TargetPolygonCount}, vertex pairs {graft.GraftVertices.Length}, hidden polys {graft.HiddenPolygons.Length}");
        Assert.Equal(21556, graft.TargetVertexCount);
        Assert.Equal(21098, graft.TargetPolygonCount);
        Assert.True(graft.Fits(figure));
        Assert.NotEmpty(graft.HiddenPolygons);
        Assert.NotEmpty(graft.GraftVertices);
        Assert.All(graft.HiddenPolygons, p => Assert.InRange(p, 0, figure.PolygonCount - 1));
        Assert.Equal(graft.HiddenPolygons.Length, graft.HiddenPolygons.Distinct().Count());
        Assert.All(graft.FigureVertices, v => Assert.InRange(v, 0, figure.VertexCount - 1));
        Assert.All(graft.GraftVertices, v => Assert.InRange(v, 0, g.VertexCount - 1));
        // Welded vertices sit where the figure's do (same base shape, cm).
        for (var i = 0; i < graft.GraftVertices.Length; i++)
        {
            var a = graft.GraftVertices[i];
            var b = graft.FigureVertices[i];
            var d = MathF.Sqrt(Sq(g.Positions[3 * a] - figure.Positions[3 * b])
                + Sq(g.Positions[3 * a + 1] - figure.Positions[3 * b + 1])
                + Sq(g.Positions[3 * a + 2] - figure.Positions[3 * b + 2]));
            Assert.True(d < 0.5f, $"pair {i}: {d} cm apart");
        }

        // The graft's own UV set (next to it under UV Sets/) resolves against the graft mesh.
        var uvFolder = Path.Combine(Path.GetDirectoryName(path)!, "UV Sets");
        Assert.True(Directory.Exists(uvFolder), $"{Path.GetFileName(path)} has no UV Sets folder next to it");
        var uvPath = Directory.EnumerateFiles(uvFolder, "*.dsf", SearchOption.AllDirectories).Order().FirstOrDefault();
        Assert.NotNull(uvPath);
        CheckUvSet(g, DsfReader.LoadUvSet(uvPath), maxU: 1);
    }

    private static float Sq(float x) => x * x;

    /// <summary>
    /// A UV set fits the figure: one UV per corner, every index valid, every UV finite and in a
    /// plausible range, every UV used, and no override pointing at a corner that isn't there
    /// (CornerUvIndices throws on that).
    /// </summary>
    private void CheckUvSet(DsfGeometry g, DsfUvSet uv, int maxU)
    {
        var corners = uv.CornerUvIndices(g);
        Assert.Equal(g.CornerCount, corners.Length);
        Assert.All(corners, c => Assert.InRange(c, 0, uv.UvCount - 1));
        Assert.Equal(g.VertexCount, uv.VertexCount);
        float minU = float.MaxValue, maxUSeen = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
        for (var i = 0; i < uv.UvCount; i++)
        {
            Assert.True(float.IsFinite(uv.U(i)) && float.IsFinite(uv.V(i)));
            minU = Math.Min(minU, uv.U(i));
            maxUSeen = Math.Max(maxUSeen, uv.U(i));
            minV = Math.Min(minV, uv.V(i));
            maxV = Math.Max(maxV, uv.V(i));
        }
        var used = corners.Distinct().Count();
        var changed = corners.Where((c, i) => c != g.CornerVertices[i]).Count();
        output.WriteLine($"{uv.Id}: uvs {uv.UvCount}, overrides {uv.OverrideCount}, corners {corners.Length}, changed corners {changed}, distinct uvs used {used}, u [{minU:0.###}, {maxUSeen:0.###}], v [{minV:0.###}, {maxV:0.###}]");
        Assert.InRange(minU, -0.01f, maxU + 0.01f);
        Assert.InRange(maxUSeen, -0.01f, maxU + 0.01f);
        Assert.InRange(minV, -0.01f, 1.01f);
        Assert.InRange(maxV, -0.01f, 1.01f);
        Assert.Equal(uv.UvCount, used);
        Assert.True(changed >= uv.OverrideCount, "every override changes at least one corner");

        // Most triangles have area in UV space; a set scrambled by wrong overrides would not.
        var tris = g.Triangulate();
        var degenerate = 0;
        for (var t = 0; t < tris.Count; t++)
        {
            int a = corners[tris.Corners[3 * t]], b = corners[tris.Corners[3 * t + 1]], c = corners[tris.Corners[3 * t + 2]];
            var area = (uv.U(b) - uv.U(a)) * (uv.V(c) - uv.V(a)) - (uv.U(c) - uv.U(a)) * (uv.V(b) - uv.V(a));
            if (MathF.Abs(area) < 1e-12f)
                degenerate++;
        }
        output.WriteLine($"  triangles {tris.Count}, degenerate in UV {degenerate}");
        Assert.True(degenerate == 0, $"{degenerate} of {tris.Count} triangles are degenerate in UV space");
    }
}
