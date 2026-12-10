using System.Numerics;
using System.Text;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>Region masks on the synthetic body (<see cref="SyntheticBody"/>): no DAZ files needed.</summary>
public class RegionMaskTests : IClassFixture<ReleaseAfterClass<RegionMaskTests>>
{
    private const int Resolution = 256;

    private static readonly ClassCache<(RegionMaskGenerator Generator, UvTileMaps Maps)> Body = new(() =>
    {
        var (geometry, uvSet) = SyntheticBody.Load();
        var maps = UvTileMapBuilder.Build(geometry, uvSet, SyntheticBody.Tile, Resolution);
        return (new RegionMaskGenerator(geometry, Rules(), SyntheticBody.SkinGroups), maps);
    });

    private static MaskRuleSet Rules() =>
        MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticBody.Rules)), "synthetic-rules.json", ["body"]);

    private static float At(float[] mask, float x, float y)
    {
        var (tx, ty) = SyntheticBody.Texel(x, y, Resolution);
        return mask[ty * Resolution + tx];
    }

    private static float[] Generate(string name) => Body.Value.Generator.Generate(Body.Value.Maps, name)[0];

    [Fact]
    public void DefaultRules_LoadAndCoverTheSpecMasks()
    {
        var rules = MaskRuleSet.Default;
        Assert.Equal(["areola", "pubic_search", "vulva", "normal_features"], rules.NamesFor("torso"));
        Assert.Equal(["brow_search_L", "brow_search_R", "face_features", "lips", "normal_features"], rules.NamesFor("face"));
        Assert.Equal(["fingernails", "toenails", "normal_features"], rules.NamesFor("limbs"));
        Assert.Contains("genital_mucosa", rules.NamesFor("genitals"));
        Assert.NotNull(rules.Find("genital_mucosa", out _).Skip);
        Assert.Same(rules.Find("brow_search", out _), rules.Find("brow_search_R", out var side));
        Assert.Equal(-1, side);
        Assert.Equal(64, rules.Hash.Length);
        Assert.Throws<KeyNotFoundException>(() => rules.Find("tattoo", out _));
    }

    [Fact]
    public void DefaultRules_HoldNoVertexIndicesOrCoordinates()
    {
        // Texture hard rule 7: landmarks are found by method and group name, never stored as numbers.
        foreach (var landmark in MaskRuleSet.Default.Landmarks.Values)
        {
            Assert.Contains(landmark.Method, new[] { LandmarkRule.GroupCentroid, LandmarkRule.Opening, LandmarkRule.MidlinePit });
            Assert.True(landmark.Groups.Count + landmark.PolygonGroups.Count > 0);
        }
    }

    private const string Nipple = """ "nipple": { "method": "groupCentroid", "sided": true, "groups": [ "Nipples" ] } """;
    private const string Navel = """ "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ] """;

    [Theory]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "near": "nowhere", "radius": 1 } ] ] } ] }""", "unknown landmark")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "mask": "b" } ] ] }, { "name": "b", "tiles": [ "torso" ], "regions": [ [ { "mask": "a" } ] ] } ] }""", "refers to itself")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "box": "x", "up": [ 2, 1 ] } ] ] } ] }""", "[min, max]")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "radius": 1 } ] ] } ] }""", "needs one of")]
    [InlineData("""{ "landmarks": { "x": { "method": "guess" } }, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "unknown method")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a b", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "letters, digits")]
    // Ranges: feather, grow and radius at least 0; midline more than 0; 0 <= inner < outer.
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "feather": -1, "regions": [ [ { "group": "A" } ] ] } ] }""", "feather")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A", "grow": -0.5 } ] ] } ] }""", "grow")]
    [InlineData("""{ "landmarks": {""" + Nipple + """}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "near": "nipple", "radius": -2 } ] ] } ] }""", "radius")]
    [InlineData("""{ "landmarks": {""" + Navel + """, "midline": 0 } }, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "midline")]
    [InlineData("""{ "landmarks": {""" + Navel + """, "inner": 4, "outer": 4 } }, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "inner < outer")]
    [InlineData("""{ "landmarks": {""" + Navel + """, "inner": -1 } }, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "inner < outer")]
    // Tiles must exist; every mask names one.
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "tors" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "unknown tile 'tors'")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "regions": [ [ { "group": "A" } ] ] } ] }""", "names no tiles")]
    // Misspelt keys anywhere are refused, not silently defaulted.
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "fether": 1, "regions": [ [ { "group": "A" } ] ] } ] }""", "unknown key 'fether'")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A", "grwo": 1 } ] ] } ] }""", "unknown key 'grwo'")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A", "radius": 1 } ] ] } ] }""", "unknown key 'radius'")]
    [InlineData("""{ "landmarks": {""" + Navel + """, "outter": 5 } }, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "unknown key 'outter'")]
    [InlineData("""{ "landmark": {}, "masks": [] }""", "unknown key 'landmark'")]
    // One kind per condition.
    [InlineData("""{ "landmarks": {""" + Nipple + """}, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A", "near": "nipple" } ] ] } ] }""", "one kind")]
    // Landmark order references must exist.
    [InlineData("""{ "landmarks": { "nipple": { "method": "groupCentroid", "sided": true, "groups": [ "Nipples" ], "above": [ "navel" ] } }, "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "group": "A" } ] ] } ] }""", "unknown landmark 'navel'")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "sided": "yes", "regions": [ [ { "group": "A" } ] ] } ] }""", "true or false")]
    [InlineData("""{ "landmarks": {}, "masks": [ { "name": "a", "tiles": [ "torso" ], "feather": "1", "regions": [ [ { "group": "A" } ] ] } ] }""", "finite number")]
    public void Rules_RejectBadFiles(string json, string message)
    {
        var e = Assert.Throws<FormatException>(() => MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)), "bad.json"));
        Assert.Contains("bad.json", e.Message);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Landmarks_FoundFromGroupsAndGeometry()
    {
        var landmarks = Body.Value.Generator.Landmarks;
        var nippleL = landmarks.Get("nipple", 1).Center;
        var nippleR = landmarks.Get("nipple", -1).Center;
        Assert.True(Vector2.Distance(new Vector2(nippleL.X, nippleL.Y), new Vector2(SyntheticBody.NippleX, SyntheticBody.NippleY)) < 0.01f);
        Assert.True(Vector2.Distance(new Vector2(nippleR.X, nippleR.Y), new Vector2(-SyntheticBody.NippleX, SyntheticBody.NippleY)) < 0.01f);

        var eye = landmarks.Get("eye", 1);
        Assert.True(Vector2.Distance(new Vector2(eye.Center.X, eye.Center.Y), new Vector2(SyntheticBody.EyeX, SyntheticBody.EyeY)) < 0.01f);
        Assert.Equal(8, eye.SegmentStarts.Length); // the 2 × 2 quad hole's rim
        Assert.Equal(1f, eye.DistanceTo(new Vector3(SyntheticBody.EyeX, SyntheticBody.EyeY + 2, eye.Center.Z)), 3);

        var navel = landmarks.Get("navel", 0).Center;
        Assert.Equal(0f, navel.X);
        Assert.Equal(SyntheticBody.NavelY, navel.Y);
        Assert.False(landmarks.IsSided("navel"));
        Assert.True(landmarks.IsSided("eye"));
    }

    [Fact]
    public void Landmarks_MissingGroupNamesTheGroup()
    {
        var (geometry, _) = SyntheticBody.Load();
        var rules = MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes("""
            { "landmarks": { "nipple": { "method": "groupCentroid", "sided": true, "groups": [ "Areolae" ] } },
              "masks": [ { "name": "a", "tiles": [ "torso" ], "regions": [ [ { "near": "nipple", "radius": 1 } ] ] } ] }
            """)), "r.json");
        var e = Assert.Throws<InvalidOperationException>(() => new RegionMaskGenerator(geometry, rules, SyntheticBody.SkinGroups));
        Assert.Contains("Areolae", e.Message);
    }

    [Fact]
    public void GroupMask_GrowsAndFeathersInCentimetres()
    {
        var areola = Generate("areola");
        Assert.Equal(1f, At(areola, SyntheticBody.NippleX, SyntheticBody.NippleY));
        Assert.Equal(1f, At(areola, -SyntheticBody.NippleX, SyntheticBody.NippleY));
        // The Nipples patch spans ±1 cm; grown 0.5 cm, feathered 0.5 cm more.
        Assert.Equal(1f, At(areola, SyntheticBody.NippleX + 1.3f, SyntheticBody.NippleY));
        var feather = At(areola, SyntheticBody.NippleX + 1.75f, SyntheticBody.NippleY);
        Assert.InRange(feather, 0.05f, 0.95f);
        Assert.Equal(0f, At(areola, SyntheticBody.NippleX + 2.2f, SyntheticBody.NippleY));
        Assert.Equal(0f, At(areola, 2, 5));

        // Unfeathered: exactly the group's texels, which the surface map also knows.
        var nipples = Generate("nipples");
        var maps = Body.Value.Maps;
        var group = Array.IndexOf(maps.SurfaceNames, "Nipples");
        for (var i = 0; i < maps.TexelCount; i++)
            Assert.Equal(maps.Surface[i] == group ? 1f : 0f, nipples[i]);
    }

    [Fact]
    public void Masks_AreZeroInTheGutter_AndTheSameEveryRun()
    {
        var maps = Body.Value.Maps;
        var first = Generate("areola");
        var second = Body.Value.Generator.Generate(maps, "areola")[0];
        Assert.Equal(first, second);
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (maps.Triangle[i] < 0)
                Assert.Equal(0f, first[i]);
        }
    }

    [Fact]
    public void SidedMask_StaysOnItsSide()
    {
        var left = Generate("brow_L");
        var right = Generate("brow_R");
        Assert.Equal(1f, At(left, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(0f, At(left, -SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(1f, At(right, -SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(0f, At(right, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(0f, At(left, SyntheticBody.EyeX, SyntheticBody.EyeY));
        Assert.Throws<ArgumentException>(() => Generate("brow"));
    }

    [Fact]
    public void NearExcludeHalfspaceAndReferences()
    {
        var ring = Generate("belly_ring");
        Assert.Equal(0f, At(ring, 0.3f, SyntheticBody.NavelY + 0.5f));
        Assert.Equal(1f, At(ring, 2.5f, SyntheticBody.NavelY));
        Assert.Equal(0f, At(ring, 5.5f, SyntheticBody.NavelY));

        // Lateral is |x| for a midline landmark, so the box is symmetric; the halfspace caps it at 2 cm.
        var below = Generate("below_navel");
        Assert.Equal(1f, At(below, 1.5f, SyntheticBody.NavelY - 4));
        Assert.Equal(1f, At(below, -1.5f, SyntheticBody.NavelY - 4));
        Assert.Equal(0f, At(below, 2.8f, SyntheticBody.NavelY - 4));
        Assert.Equal(0f, At(below, 0.5f, SyntheticBody.NavelY + 1));

        // features = brow (both halves) ∪ eye ring, with its own feather.
        var features = Generate("features");
        Assert.Equal(1f, At(features, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(1f, At(features, -SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(1f, At(features, SyntheticBody.EyeX + 1.3f, SyntheticBody.EyeY));
        Assert.Equal(0f, At(features, 0.5f, 15));
    }

    [Fact]
    public void SkippedMask_SaysWhy()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Generate("later"));
        Assert.Contains("not yet", e.Message);
    }

    [Fact]
    public void Mirror_GoesThroughTheSurface_NotTheImage()
    {
        // The UV halves are laid out differently (one flipped), so an image flip would miss.
        var maps = Body.Value.Maps;
        var left = Generate("brow_L");
        var right = Generate("brow_R");

        var moved = MaskMirror.Mirror(maps, left, MirrorMode.Only);
        Assert.True(Iou(moved, right) > 0.97, $"IoU {Iou(moved, right)}");
        Assert.Equal(0f, At(moved, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));

        var back = MaskMirror.Mirror(maps, moved, MirrorMode.Only);
        Assert.True(Iou(back, left) > 0.97);
        Assert.True(MeanDiff(back, left) < 0.02);

        var both = MaskMirror.Mirror(maps, left);
        Assert.Equal(1f, At(both, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(1f, At(both, -SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f), 2);
    }

    [Fact]
    public void Mirror_Replace_KeepsOneSideAndCopiesItOver()
    {
        var maps = Body.Value.Maps;
        var mask = Generate("brow_L");
        // Something on the right that replace must drop.
        var (rx, ry) = SyntheticBody.Texel(-7, 10, Resolution);
        mask[ry * Resolution + rx] = 1;

        var replaced = MaskMirror.Mirror(maps, mask, MirrorMode.Replace); // auto: the left has more
        Assert.Equal(0f, replaced[ry * Resolution + rx]);
        Assert.Equal(1f, At(replaced, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
        Assert.Equal(1f, At(replaced, -SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f), 2);

        var fromRight = MaskMirror.Mirror(maps, mask, MirrorMode.Replace, fromSide: -1);
        Assert.Equal(1f, fromRight[ry * Resolution + rx]);
        Assert.Equal(0f, At(fromRight, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f));
    }

    [Fact]
    public void Mirror_CentreLineMapsOntoItself()
    {
        var maps = Body.Value.Maps;
        var below = Generate("below_navel"); // symmetric about x = 0
        var mirrored = MaskMirror.Mirror(maps, below, MirrorMode.Only);
        Assert.True(MeanDiff(mirrored, below) < 0.02);
        Assert.Equal(1f, At(mirrored, 0.05f, SyntheticBody.NavelY - 4), 2);
    }

    [Fact]
    public void Mirror_RejectsAWrongSizedMask()
    {
        Assert.Throws<ArgumentException>(() => MaskMirror.Mirror(Body.Value.Maps, new float[10]));
        Assert.Equal(MirrorMode.Only, MaskMirror.ParseMode("reflect"));
        Assert.Throws<ArgumentException>(() => MaskMirror.ParseMode("flip"));
    }

    [Fact]
    public void TriangleIndex_MatchesBruteForce()
    {
        var random = new Random(7);
        var positions = new float[9 * 300];
        for (var t = 0; t < 300; t++)
        {
            var c = new Vector3(random.NextSingle() * 20, random.NextSingle() * 20, random.NextSingle() * 5);
            for (var k = 0; k < 3; k++)
            {
                positions[9 * t + 3 * k] = c.X + random.NextSingle();
                positions[9 * t + 3 * k + 1] = c.Y + random.NextSingle();
                positions[9 * t + 3 * k + 2] = c.Z + random.NextSingle();
            }
        }
        var subset = Enumerable.Range(0, 300).Where(t => t % 3 != 0).ToList();
        var index = new TriangleIndex(positions, subset);
        for (var i = 0; i < 500; i++)
        {
            var q = new Vector3(random.NextSingle() * 30 - 5, random.NextSingle() * 30 - 5, random.NextSingle() * 10 - 2);
            var expected = subset.Min(t => MathF.Sqrt(index.DistanceSquared(t, q, out _)));
            Assert.True(index.Nearest(q, 100, out var triangle, out var distance, out var w));
            Assert.Equal(expected, distance, 4);
            Assert.Contains(triangle, subset);
            Assert.Equal(1f, w.X + w.Y + w.Z, 4);
            Assert.Equal(Math.Min(expected, 2f), index.Distance(q, 2f), 4);
        }

        var candidates = new List<int>();
        index.Candidates(new Vector3(5), new Vector3(8), candidates);
        Assert.Equal(candidates.Order().Distinct(), candidates);
        Assert.All(candidates, t => Assert.Contains(t, subset));
    }

    [Fact]
    public void ManualMasks_AddSubtractReplace()
    {
        float[] generated = [0, 0.5f, 1, 1];
        float[] painted = [1, 0, 0.5f, 0];
        Assert.Equal([1, 0.5f, 1, 1], ManualMasks.Apply(generated, painted, ManualMaskOp.Add));
        Assert.Equal([0, 0.5f, 0.5f, 1], ManualMasks.Apply(generated, painted, ManualMaskOp.Subtract));
        Assert.Equal(painted, ManualMasks.Apply(generated, painted, ManualMaskOp.Replace));
        Assert.Equal(ManualMaskOp.Subtract, ManualMasks.ParseOp("Subtract"));
        Assert.Throws<ArgumentException>(() => ManualMasks.ParseOp("multiply"));
    }

    [Fact]
    public void ManualMasks_ReadGreyColourAlpha_AndResample()
    {
        var grey = PlanarImage.FromPlanes(2, 2, [0, 1, 0, 1]);
        Assert.Equal([0, 1, 0, 1], ManualMasks.ToPlane(grey, 2));

        var colour = PlanarImage.FromPlanes(2, 2, [1, 1, 1, 1], [0, 0, 0, 0], [0.5f, 0.5f, 0.5f, 0.5f]);
        Assert.Equal(0.5f, ManualMasks.ToPlane(colour, 2)[0], 5);

        var alpha = PlanarImage.FromPlanes(2, 2, [1, 1, 1, 1], [1, 1, 1, 1], [1, 1, 1, 1], [0, 0.25f, 1, 1]);
        Assert.Equal([0, 0.25f, 1, 1], ManualMasks.ToPlane(alpha, 2));

        var up = ManualMasks.ToPlane(grey, 4);
        Assert.Equal(16, up.Length);
        Assert.Equal(0f, up[0]);
        Assert.Equal(1f, up[3]);
    }

    [Fact]
    public void ManualMaskStore_PerUvSetAndPerLook()
    {
        using var dir = new TempDir();
        var store = new ManualMaskStore(dir.File("masks"));
        var n = 4;
        var paintAll = PlanarImage.FromPlanes(n, n, Enumerable.Repeat(1f, n * n).ToArray());
        var paintHalf = PlanarImage.FromPlanes(n, n, Enumerable.Range(0, n * n).Select(i => i < 8 ? 1f : 0f).ToArray());

        store.Save("Base Female", null, "face", "face_features", ManualMaskOp.Add, paintHalf);
        store.Save("Base Female", "Look A", "face", "face_features", ManualMaskOp.Subtract, paintAll);
        Assert.Single(store.For("Base Female", null, "face", "face_features"));
        Assert.Equal(2, store.For("Base Female", "Look A", "face", "face_features").Count);
        Assert.Empty(store.For("Other UV", null, "face", "face_features"));

        var generated = new float[n * n];
        var perUvSet = store.Apply(generated, n, "Base Female", null, "face", "face_features");
        Assert.Equal(8, perUvSet.Count(v => v == 1f));
        var perLook = store.Apply(generated, n, "Base Female", "Look A", "face", "face_features");
        Assert.All(perLook, v => Assert.Equal(0f, v));
        Assert.All(generated, v => Assert.Equal(0f, v));

        // Painting again replaces the scope's earlier painting and keeps it as .bak.
        var again = store.Save("Base Female", null, "face", "face_features", ManualMaskOp.Replace, paintAll);
        Assert.Equal(ManualMaskOp.Replace, Assert.Single(store.For("Base Female", null, "face", "face_features")).Op);
        Assert.True(File.Exists(Path.ChangeExtension(again.Path, null)[..^".replace".Length] + ".add.png.bak"));
        Assert.StartsWith(store.Folder, again.Path);
    }

    [Fact]
    public void MaskCache_HitGivesTheSameValues_AndReadsNoDsf()
    {
        using var dir = new TempDir();
        var (figure, uv) = SyntheticBody.Write(dir.File("daz"));
        var source = new UvMapSource(figure, uv);
        var rules = Rules();
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, SyntheticBody.Tile, 64);
        var cache = new RegionMaskCache(dir.File("cache"));
        // The default skin groups don't know the synthetic mesh's; the eye isn't needed for areola.
        var generated = cache.GetOrGenerate(source, SyntheticBody.Tile, maps, "areola", rules);

        var fresh = new UvMapSource(figure, uv);
        Assert.True(cache.Contains(fresh, SyntheticBody.Tile, 64, "areola", rules));
        var hit = cache.GetOrGenerate(fresh, SyntheticBody.Tile, maps, "areola", rules);
        Assert.False(fresh.AnyLoaded);
        Assert.Equal(generated[0], hit[0]);
        Assert.False(cache.Contains(fresh, SyntheticBody.Tile, 64, "nipples", rules));
        Assert.Throws<InvalidOperationException>(() => new RegionMaskCache(dir.File("daz")).Contains(fresh, SyntheticBody.Tile, 64, "areola", rules));
    }

    private static MaskRuleSet LandmarkRules(string landmarks) => MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(
        "{ \"landmarks\": { " + landmarks + " }, \"masks\": [ { \"name\": \"a\", \"tiles\": [ \"body\" ], \"regions\": [ [ { \"group\": \"Torso\" } ] ] } ] }")),
        "landmarks.json", ["body"]);

    [Theory]
    [InlineData(""" "eyeball": { "method": "groupCentroid", "sided": true, "groups": [ "Sclera" ] } """, 0.5f, 0.6f, "don't mirror")]
    [InlineData(""" "eyes": { "method": "groupCentroid", "groups": [ "Sclera" ] } """, 3f, 0.6f, "off the midline")]
    [InlineData(""" "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ] } """, 0f, 0.05f, "at least 0.1 cm deep")]
    [InlineData(""" "nipple": { "method": "groupCentroid", "sided": true, "groups": [ "Nipples" ], "above": [ "eye" ] }, "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ] } """, 0f, 0.6f, "should be above 'eye'")]
    public void Landmarks_ImplausibleOnesAreRefused_NamingTheLandmark(string landmarks, float rightEyeShift, float navelDepth, string message)
    {
        var (geometry, _) = SyntheticBody.Load(rightEyeShift, navelDepth);
        var e = Assert.Throws<InvalidOperationException>(() => new RegionMaskGenerator(geometry, LandmarkRules(landmarks), SyntheticBody.SkinGroups));
        Assert.Contains(message, e.Message);
        Assert.Contains("Landmark '", e.Message);
    }

    [Fact]
    public void Landmarks_PlausibleOnesPass()
    {
        var (geometry, _) = SyntheticBody.Load();
        var rules = LandmarkRules("""
            "navel": { "method": "midlinePit", "polygonGroups": [ "abdomen" ] },
            "nipple": { "method": "groupCentroid", "sided": true, "groups": [ "Nipples" ], "above": [ "navel" ] },
            "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ], "above": [ "nipple", "navel" ] }
            """);
        Assert.Equal(5, new RegionMaskGenerator(geometry, rules, SyntheticBody.SkinGroups).Landmarks.All.Count());
    }

    [Fact]
    public void ManualMaskStore_NamesNeverShareAFolder_AndCantClimbOut()
    {
        using var dir = new TempDir();
        var store = new ManualMaskStore(dir.File("masks"));
        var paint = PlanarImage.FromPlanes(4, 4, Enumerable.Repeat(1f, 16).ToArray());

        // Punctuation, spaces and non-ASCII letters all become _: the hash keeps the folders apart.
        var names = new[] { "Base Female", "Base_Female", "Base.Female", "B\u00e4se Female", "B\u00f6se Female" };
        var paths = names.Select(n => store.Save(n, null, "face", "lips", ManualMaskOp.Add, paint).Path).ToList();
        Assert.Equal(names.Length, paths.Select(p => Path.GetDirectoryName(Path.GetDirectoryName(p))).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var name in names)
            Assert.Single(store.For(name, null, "face", "lips"));
        // The same name in another case is the same folder (as on Windows).
        Assert.Single(store.For("BASE FEMALE", null, "face", "lips"));

        // Nothing climbs out of the store, whatever the names.
        foreach (var hostile in new[] { "..", "../..", "..\\..\\x", "C:\\Windows", "/etc" })
        {
            var stored = store.Save("uv", hostile, hostile, "lips", ManualMaskOp.Add, paint);
            Assert.StartsWith(store.Folder + Path.DirectorySeparatorChar, Path.GetFullPath(stored.Path));
        }
        Assert.Throws<ArgumentException>(() => store.Save("uv", null, "face", "../lips", ManualMaskOp.Add, paint));
        Assert.Throws<ArgumentException>(() => store.Save(" ", null, "face", "lips", ManualMaskOp.Add, paint));
    }

    [Fact]
    public void ManualMaskStore_DamagedPainting_FallsBackToBak_ThenNamesTheFile()
    {
        using var dir = new TempDir();
        var store = new ManualMaskStore(dir.File("masks"));
        var n = 4;
        var first = PlanarImage.FromPlanes(n, n, Enumerable.Range(0, n * n).Select(i => i < 8 ? 1f : 0f).ToArray());
        var second = PlanarImage.FromPlanes(n, n, Enumerable.Repeat(1f, n * n).ToArray());
        store.Save("uv", null, "face", "lips", ManualMaskOp.Add, first);
        var stored = store.Save("uv", null, "face", "lips", ManualMaskOp.Add, second); // first is now the .bak

        File.WriteAllBytes(stored.Path, [0x89, 0x50, 0x4e, 0x47, 1, 2, 3]); // a broken PNG
        var mask = store.Apply(new float[n * n], n, "uv", null, "face", "lips", out var applied);
        Assert.Equal(8, mask.Count(v => v == 1f)); // the previous painting
        var used = Assert.Single(applied);
        Assert.True(used.FromBackup);
        Assert.EndsWith(".bak", used.File);
        Assert.Equal(64, used.Sha256.Length);

        File.WriteAllBytes(stored.Path + ".bak", [1, 2, 3]);
        var e = Assert.Throws<InvalidDataException>(() => store.Apply(new float[n * n], n, "uv", null, "face", "lips"));
        Assert.Contains(stored.Path, e.Message);
    }

    [Fact]
    public void ManualMaskStore_OpChange_LeavesOnePainting_AndNoTempFiles()
    {
        using var dir = new TempDir();
        var store = new ManualMaskStore(dir.File("masks"));
        var paint = PlanarImage.FromPlanes(4, 4, Enumerable.Repeat(1f, 16).ToArray());
        var add = store.Save("uv", null, "face", "lips", ManualMaskOp.Add, paint);
        var subtract = store.Save("uv", null, "face", "lips", ManualMaskOp.Subtract, paint);

        Assert.Equal(ManualMaskOp.Subtract, Assert.Single(store.For("uv", null, "face", "lips")).Op);
        Assert.True(File.Exists(subtract.Path));
        Assert.False(File.Exists(add.Path));
        Assert.True(File.Exists(add.Path + ".bak"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(add.Path)!, "*.tmp"));

        // A save that fails (a one-plane check here) leaves the store as it was.
        Assert.Throws<ArgumentException>(() => store.Save("uv", null, "face", "lips", ManualMaskOp.Add, new PlanarImage(4, 4, 3)));
        Assert.Equal(ManualMaskOp.Subtract, Assert.Single(store.For("uv", null, "face", "lips")).Op);
    }

    private static double Iou(float[] a, float[] b)
    {
        int both = 0, either = 0;
        for (var i = 0; i < a.Length; i++)
        {
            bool sa = a[i] > 0.5f, sb = b[i] > 0.5f;
            if (sa && sb)
                both++;
            if (sa || sb)
                either++;
        }
        return either == 0 ? 1 : both / (double)either;
    }

    private static double MeanDiff(float[] a, float[] b)
    {
        double sum = 0;
        var count = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] <= 0 && b[i] <= 0)
                continue;
            sum += Math.Abs(a[i] - b[i]);
            count++;
        }
        return count == 0 ? 0 : sum / count;
    }
}
