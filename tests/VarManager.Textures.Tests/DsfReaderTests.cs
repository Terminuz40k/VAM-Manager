using System.IO.Compression;
using System.Text;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Tests;

public class DsfReaderTests
{
    // A tiny figure: a quad (0,1,2,3) and a triangle (1,4,2), two material groups. Comments and a
    // trailing comma check the lenient parse; one vertex is stored as strings, like SimpleJSON does.
    private const string FigureJson = """
        {
          "file_version": "0.6.0.0",
          // geometry
          "geometry_library": [ {
            "id": "Tiny",
            "vertices": { "count": 5, "values": [ [0,0,0], [1,0,0], [1,1,0], [0,1,0], ["2","0.5","-1.25"] ] },
            "polygon_groups": { "count": 2, "values": [ "Front", "Back" ] },
            "polygon_material_groups": { "count": 2, "values": [ "Face", "Torso", ] },
            "polylist": { "count": 2, "values": [ [0, 0, 0, 1, 2, 3], [1, 1, 1, 4, 2] ] },
            "default_uv_set": "/data/Tiny/UV%20Sets/Base.dsf#Base"
          } ]
        }
        """;

    // UV set for the figure: vertex 2 is on a seam, so in polygon 1 it uses an extra UV (5).
    // Vertex 4 sits in UDIM tile 1. polygon_vertex_indices is a bare list, as DAZ writes it.
    private const string UvJson = """
        {
          "uv_set_library": [ {
            "id": "Base",
            "vertex_count": 5,
            "uvs": { "count": 6, "values": [ [0,0], [0.5,0], [0.5,0.5], [0,0.5], [1.75,0.25], [0.9,0.9] ] },
            "polygon_vertex_indices": [ [1, 2, 5] ]
          } ]
        }
        """;

    private const string GraftJson = """
        {
          "geometry_library": [ {
            "id": "Patch",
            "vertices": { "count": 3, "values": [ [0,0,0.1], [1,0,0.1], [1,1,0.1] ] },
            "polygon_material_groups": { "count": 1, "values": [ "Face" ] },
            "polylist": { "count": 1, "values": [ [0, 0, 0, 1, 2] ] },
            "graft": {
              "vertex_count": 5,
              "poly_count": 2,
              "vertex_pairs": { "count": 2, "values": [ [0, 0], [1, 1] ] },
              "hidden_polys": { "count": 1, "values": [ 0 ] }
            }
          } ]
        }
        """;

    private static string Write(TempDir dir, string name, string json, bool gzip = false, bool bom = false)
    {
        var path = dir.File(name);
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bom)
            bytes = [0xEF, 0xBB, 0xBF, .. bytes];
        if (gzip)
        {
            using var file = File.Create(path);
            using var zip = new GZipStream(file, CompressionLevel.Optimal);
            zip.Write(bytes);
        }
        else
        {
            File.WriteAllBytes(path, bytes);
        }
        return path;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LoadsGeometry_PlainGzipAndBom(bool gzip, bool bom)
    {
        using var dir = new TempDir();
        var g = DsfReader.LoadGeometry(Write(dir, "fig.dsf", FigureJson, gzip, bom));

        Assert.Equal("Tiny", g.Id);
        Assert.Equal(5, g.VertexCount);
        Assert.Equal(2, g.PolygonCount);
        Assert.Equal(7, g.CornerCount);
        Assert.Equal([0, 1, 2, 3, 1, 4, 2], g.CornerVertices);
        Assert.Equal([0, 4, 7], g.PolygonStart);
        Assert.Equal(["Face", "Torso"], g.MaterialGroups);
        Assert.Equal(["Front", "Back"], g.PolygonGroups);
        Assert.Equal([0, 1], g.MaterialGroup);
        Assert.Equal([0, 1], g.PolygonGroup);
        Assert.Equal(1, g.MaterialGroupIndex("torso"));
        Assert.Equal("/data/Tiny/UV%20Sets/Base.dsf#Base", g.DefaultUvSet);
        Assert.Equal([2f, 0.5f, -1.25f], g.Positions[12..15]);
        Assert.Null(g.Graft);
        Assert.Equal(4, g.CornersOf(0));
        Assert.Equal([1, 4, 2], g.PolygonCorners(1).ToArray());
    }

    [Fact]
    public void Triangulate_SplitsQuadsAs012And023()
    {
        using var dir = new TempDir();
        var g = DsfReader.LoadGeometry(Write(dir, "fig.dsf", FigureJson));
        var t = g.Triangulate();

        Assert.Equal(3, t.Count);
        // Corner indices: the quad is corners 0..3, the triangle corners 4..6.
        Assert.Equal([0, 1, 2, 0, 2, 3, 4, 5, 6], t.Corners);
        Assert.Equal([0, 0, 1], t.Polygon);
        Assert.Equal([0, 2, 3], t.Corners[3..6].Select(c => g.CornerVertices[c]).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UvSet_ResolvesOverridesPerCorner(bool gzip)
    {
        using var dir = new TempDir();
        var g = DsfReader.LoadGeometry(Write(dir, "fig.dsf", FigureJson));
        var uv = DsfReader.LoadUvSet(Write(dir, "uv.dsf", UvJson, gzip));

        Assert.Equal("Base", uv.Id);
        Assert.Equal(6, uv.UvCount);
        Assert.Equal(1, uv.OverrideCount);
        var corners = uv.CornerUvIndices(g);
        // Vertex 2 keeps UV 2 in the quad but uses UV 5 in the triangle.
        Assert.Equal([0, 1, 2, 3, 1, 4, 5], corners);
        Assert.Equal(0.9f, uv.U(corners[6]));
        Assert.Equal(1.75f, uv.U(4));
    }

    [Fact]
    public void Udim_SplitsTileAndFraction()
    {
        Assert.Equal(0, DsfUvSet.UdimTile(0.25f));
        Assert.Equal(1, DsfUvSet.UdimTile(1.75f));
        Assert.Equal(3, DsfUvSet.UdimTile(3f));
        Assert.Equal(-1, DsfUvSet.UdimTile(-0.25f));
        Assert.Equal(0.75f, DsfUvSet.TileU(1.75f), 6);
        Assert.Equal(0f, DsfUvSet.TileU(3f));
    }

    [Fact]
    public void LoadsGraft()
    {
        using var dir = new TempDir();
        var figure = DsfReader.LoadGeometry(Write(dir, "fig.dsf", FigureJson));
        var g = DsfReader.LoadGeometry(Write(dir, "graft.dsf", GraftJson, gzip: true));

        Assert.NotNull(g.Graft);
        Assert.Equal(5, g.Graft.TargetVertexCount);
        Assert.Equal(2, g.Graft.TargetPolygonCount);
        Assert.Equal([0, 1], g.Graft.GraftVertices);
        Assert.Equal([0, 1], g.Graft.FigureVertices);
        Assert.Equal([0], g.Graft.HiddenPolygons);
        Assert.True(g.Graft.Fits(figure));
        Assert.Empty(g.PolygonGroups);
    }

    [Fact]
    public void MissingFile_NamesTheFile()
    {
        using var dir = new TempDir();
        var path = dir.File("nope.dsf");
        var e = Assert.Throws<FileNotFoundException>(() => DsfReader.LoadGeometry(path));
        Assert.Contains(path, e.Message);
    }

    [Fact]
    public void InvalidJson_NamesTheFile()
    {
        using var dir = new TempDir();
        var path = Write(dir, "bad.dsf", "{ \"geometry_library\": [ ");
        var e = Assert.Throws<DsfFormatException>(() => DsfReader.LoadGeometry(path));
        Assert.Equal(path, e.FileName);
        Assert.Contains(path, e.Message);
        Assert.Contains("JSON", e.Message);
    }

    [Fact]
    public void WrongLibrary_NamesTheFile()
    {
        using var dir = new TempDir();
        var path = Write(dir, "uv.dsf", UvJson);
        var e = Assert.Throws<DsfFormatException>(() => DsfReader.LoadGeometry(path));
        Assert.Contains("geometry_library", e.Message);
        Assert.Contains(path, e.Message);
    }

    [Fact]
    public void DamagedGzip_Throws()
    {
        using var dir = new TempDir();
        var path = dir.File("broken.dsf");
        File.WriteAllBytes(path, [0x1F, 0x8B, 8, 0, 1, 2, 3, 4, 5, 6]);
        var e = Assert.Throws<DsfFormatException>(() => DsfReader.LoadUvSet(path));
        Assert.Contains(path, e.Message);
    }

    [Fact]
    public void VertexOutOfRange_Throws()
    {
        using var dir = new TempDir();
        var path = Write(dir, "fig.dsf", FigureJson.Replace("[1, 1, 1, 4, 2]", "[1, 1, 1, 9, 2]"));
        var e = Assert.Throws<DsfFormatException>(() => DsfReader.LoadGeometry(path));
        Assert.Contains("vertex 9", e.Message);
    }

    [Fact]
    public void MismatchedUvSet_Throws()
    {
        using var dir = new TempDir();
        var g = DsfReader.LoadGeometry(Write(dir, "fig.dsf", FigureJson));
        var wrongCount = DsfReader.LoadUvSet(Write(dir, "a.dsf", UvJson.Replace("\"vertex_count\": 5", "\"vertex_count\": 6")));
        Assert.Throws<DsfFormatException>(() => wrongCount.CornerUvIndices(g));
        var notACorner = DsfReader.LoadUvSet(Write(dir, "b.dsf", UvJson.Replace("[1, 2, 5]", "[1, 3, 5]")));
        var e = Assert.Throws<DsfFormatException>(() => notACorner.CornerUvIndices(g));
        Assert.Contains("vertex 3", e.Message);
        Assert.Contains("b.dsf", e.Message); // names the file, not just the set's id
    }

    [Fact]
    public void PolygonTile_KeepsEdgeCornersInTheirTile()
    {
        Assert.Equal(0, DsfUvSet.PolygonTile([0.9f, 1f, 1f]));
        Assert.Equal(1, DsfUvSet.PolygonTile([1f, 1.2f, 1.1f]));
        Assert.Equal(0, DsfUvSet.PolygonTile([-0.001f, 0.1f, 0.2f]));
        Assert.Equal(1f, DsfUvSet.UInTile(1f, 0));
        Assert.Equal(0f, DsfUvSet.UInTile(1f, 1));
    }

    [Theory]
    [InlineData("[ [0, 0], [1, 7] ]", "[ 0 ]", "figure vertex 7")]
    [InlineData("[ [0, 0], [1, 1] ]", "[ 30000 ]", "polygon 30000")]
    public void GraftIndexOutsideTheTarget_Throws(string pairs, string hidden, string expected)
    {
        using var dir = new TempDir();
        var json = GraftJson.Replace("[ [0, 0], [1, 1] ]", pairs).Replace("\"values\": [ 0 ]", "\"values\": " + hidden);
        var e = Assert.Throws<DsfFormatException>(() => DsfReader.LoadGeometry(Write(dir, "graft.dsf", json)));
        Assert.Contains(expected, e.Message);
        Assert.Contains("graft.dsf", e.Message);
    }

    [Fact]
    public void NonFiniteUv_Throws()
    {
        using var dir = new TempDir();
        var json = UvJson.Replace("1.75", "\"NaN\"");
        Assert.NotEqual(UvJson, json);
        Assert.Throws<DsfFormatException>(() => DsfReader.LoadUvSet(Write(dir, "uv.dsf", json)));
    }
}
