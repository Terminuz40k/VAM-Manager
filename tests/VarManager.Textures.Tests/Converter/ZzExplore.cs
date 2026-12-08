using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Uv;
using Xunit.Abstractions;
namespace VarManager.Textures.Tests.Converter;
public class ZzExplore(ITestOutputHelper o)
{
    void Groups(string label, DsfGeometry g, DsfUvSet uv)
    {
        var c = uv.CornerUvIndices(g);
        o.WriteLine($"{label}: {g.Id} verts {g.VertexCount} polys {g.PolygonCount} groups {string.Join(",", g.MaterialGroups)}");
        for (var m = 0; m < g.MaterialGroups.Length; m++)
        {
            float mn = 99, mx = -99, vmn = 99, vmx = -99; var tiles = new SortedSet<int>(); int n = 0;
            for (var p = 0; p < g.PolygonCount; p++) { if (g.MaterialGroup[p] != m) continue; n++;
                double su = 0; for (var k = g.PolygonStart[p]; k < g.PolygonStart[p + 1]; k++) { var uu = uv.U(c[k]); var vv = uv.V(c[k]); su += uu; mn = Math.Min(mn, uu); mx = Math.Max(mx, uu); vmn = Math.Min(vmn, vv); vmx = Math.Max(vmx, vv);} tiles.Add((int)Math.Floor(su / g.CornersOf(p))); }
            o.WriteLine($"  {g.MaterialGroups[m]}: {n} polys u {mn:0.000}..{mx:0.000} v {vmn:0.000}..{vmx:0.000} tiles {string.Join(",", tiles)}");
        }
    }
    [Fact]
    public void Explore()
    {
        var r = Samples.Root; if (r is null) return;
        var se = Path.Combine(r, "Starter essentials");
        var g8 = DsfReader.LoadGeometry(Path.Combine(se, "Genesis 8/Female/Genesis8Female.dsf"));
        Groups("g8 base", g8, DsfReader.LoadUvSet(Path.Combine(se, "Genesis 8/Female/UV Sets/DAZ 3D/Base/Base Female.dsf")));
        Groups("g81", g8, DsfReader.LoadUvSet(Path.Combine(se, "Genesis 8.1/Female 8_1/UV Sets/DAZ 3D/Base/Base 8.1 Female.dsf")));
        var k = Path.Combine(r, "kits/g9uv-g8/Content/data");
        Groups("g9", g8, DsfReader.LoadUvSet(Path.Combine(k, "DAZ 3D/Genesis 8/Female/UV Sets/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9.dsf")));
        var gd = Path.Combine(k, "Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts");
        var gg = DsfReader.LoadGeometry(Path.Combine(gd, "Geograft_G8F_BASE_1144.dsf"));
        Groups("graft default", gg, DsfReader.LoadUvSet(Path.Combine(gd, "UV Sets/Cayman/Base/default.dsf")));
        Groups("graft g9", gg, DsfReader.LoadUvSet(Path.Combine(gd, "UV Sets/Cayman/Base/Genesis 9.dsf")));
        o.WriteLine($"graft fits {gg.Graft!.Fits(g8)} hidden {gg.Graft.HiddenPolygons.Length} pairs {gg.Graft.GraftVertices.Length}");
        var hid = gg.Graft.HiddenPolygons.GroupBy(p => g8.MaterialGroups[g8.MaterialGroup[p]]).Select(x => $"{x.Key} {x.Count()}");
        o.WriteLine("hidden groups " + string.Join(", ", hid));
        var g2 = DsfReader.LoadGeometry(Path.Combine(se, "Genesis 2/Female/Genesis2Female.dsf"));
        Groups("g3 kit on g2f", g2, DsfReader.LoadUvSet(Path.Combine(r, "kits/g3uv-g2f/Content/data/DAZ 3D/Genesis 2/Female/UV Sets/Cayman/Genesis 3 UVs/Genesis 3 Female.dsf")));
    }
}
