using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;

namespace VarManager.Textures.Tests;

public class ReviewSheetTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A raised Gaussian bump in the middle of a size × size tile, as slopes.</summary>
    internal static PlanarImage Bump(int size = 64, float sigma = 6f, float strength = 20f)
    {
        var height = new float[size * size];
        var c = (size - 1) / 2f;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                height[y * size + x] = MathF.Exp(-((x - c) * (x - c) + (y - c) * (y - c)) / (2 * sigma * sigma));
        }
        return NormalSlopes.FromHeight(height, size, size, strength);
    }

    private static float Luma(PlanarImage rgb, int x, int y) =>
        0.2126f * rgb.Get(0, x, y) + 0.7152f * rgb.Get(1, x, y) + 0.0722f * rgb.Get(2, x, y);

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void The_side_of_a_bump_that_faces_the_light_is_lit(double azimuth)
    {
        const int size = 64;
        var lit = Relight.Render(Bump(size), azimuth);

        // Image x runs with +u; image y runs against +v, so the light's direction in rows is −sin.
        var dx = (int)Math.Round(Math.Cos(azimuth * Math.PI / 180));
        var dy = -(int)Math.Round(Math.Sin(azimuth * Math.PI / 180));
        int c = size / 2, r = 6;
        var towards = Luma(lit, c + dx * r, c + dy * r);
        var away = Luma(lit, c - dx * r, c - dy * r);
        var flat = Luma(lit, 2, 2);
        var side1 = Luma(lit, c + dy * r, c + dx * r); // 90° off the light: both sides alike, between the two
        var side2 = Luma(lit, c - dy * r, c - dx * r);

        Assert.True(towards > flat + 0.1f, $"facing the light {towards} vs flat {flat}");
        Assert.True(away < flat - 0.1f, $"facing away {away} vs flat {flat}");
        Assert.Equal(side1, side2, 0.02f);
        Assert.InRange(side1, away, towards);
    }

    [Fact]
    public void A_flat_surface_looks_the_same_from_every_azimuth_and_albedo_tints_it()
    {
        var flat = new PlanarImage(8, 8, 2);
        var renders = Relight.RenderSheetLights(flat);
        foreach (var render in renders.Skip(1))
            Assert.Equal(renders[0][1], render[1]);
        Assert.All(renders[0][0], v => Assert.Equal(renders[0][0][0], v));

        var red = new PlanarImage(8, 8, 3);
        Array.Fill(red[0], 0.8f);
        Array.Fill(red[1], 0.2f);
        Array.Fill(red[2], 0.2f);
        var tinted = Relight.Render(flat, 0, red);
        Assert.True(tinted[0][0] > tinted[1][0] + 0.3f);
        Assert.Throws<ArgumentException>(() => Relight.Render(flat, 0, new PlanarImage(4, 4, 3)));
    }

    [Fact]
    public void Relit_sheet_adds_rows_for_each_region()
    {
        var bump = Bump(64);
        var plain = ReviewSheets.Relit("t", bump, cellSize: 64);
        var withRegion = ReviewSheets.Relit("t", bump, cellSize: 64, regions: [new ReviewRegion("middle", 16, 16, 32, 32)]);
        Assert.Equal(plain.Height + 22 + 64 + 8, withRegion.Height);
    }

    [Fact]
    public void Relit_renders_are_deterministic()
    {
        var bump = Bump(128);
        var a = ImageIO.EncodePng(ReviewSheets.Relit("t", bump, cellSize: 128));
        var b = ImageIO.EncodePng(ReviewSheets.Relit("t", bump, cellSize: 128));
        Assert.Equal(a, b);
    }

    [Fact]
    public void Heatmaps_measure_delta_e_and_angle()
    {
        var grey = new PlanarImage(4, 4, 3);
        foreach (var plane in grey.Planes)
            Array.Fill(plane, 0.5f);
        Assert.All(Heatmap.DeltaE(grey, grey.Clone()), v => Assert.Equal(0f, v));

        var lighter = grey.Clone();
        foreach (var plane in lighter.Planes)
            plane[5] = 0.6f;
        var deltaE = Heatmap.DeltaE(grey, lighter);
        Assert.Equal(0f, deltaE[0]);
        Assert.InRange(deltaE[5], 9.5f, 10.2f); // sRGB 0.5 → 0.6 grey is about 9.8 L*

        var flat = new PlanarImage(4, 4, 2);
        var tilted = flat.Clone();
        Array.Fill(tilted[0], MathF.Tan(10f * MathF.PI / 180f));
        Assert.All(Heatmap.AngleDegrees(flat, tilted), v => Assert.Equal(10f, v, 0.01f));

        Assert.Equal((0f, 0f, 0f), Heatmap.Color(0f));
        Assert.Equal(Heatmap.Color(1f), Heatmap.Color(5f));
        var map = Heatmap.Colorize([0f, 5f, 10f, 20f], 2, 2, 10f);
        Assert.Equal(0f, map[0][0]);
        Assert.Equal(map[0][2], map[0][3]);
        Assert.True(map[1][2] > map[1][1]); // brighter as the difference grows
    }

    [Fact]
    public void Triangle_edges_are_shared_once()
    {
        var edges = UvWireframe.Edges([new UvTriangle(0, 0, 1, 0, 1, 1), new UvTriangle(0, 0, 1, 1, 0, 1)]);
        Assert.Equal(5, edges.Count);
    }

    [Fact]
    public void Wireframe_lines_land_where_u_and_v_say()
    {
        const int size = 16;
        // u = 0.5 is the boundary between columns 7 and 8; v = 0.75 is a quarter down from the top.
        var coverage = UvWireframe.Rasterize([new UvSegment(0.5f, 0f, 0.5f, 1f), new UvSegment(0f, 0.75f, 1f, 0.75f)], size, size);
        for (var y = 0; y < size; y++)
        {
            Assert.Equal(1f, coverage[y * size + 7] + coverage[y * size + 8], 0.01f);
            if (y is not (3 or 4))
                Assert.Equal(0f, coverage[y * size + 2]);
        }
        Assert.Equal(1f, coverage[3 * size + 2] + coverage[4 * size + 2], 0.01f);
        Assert.Equal(0f, coverage[12 * size + 2]);

        // Lines outside the tile are clipped, not wrapped or thrown on.
        var outside = UvWireframe.Rasterize([new UvSegment(-1f, -1f, 2f, -1f), new UvSegment(float.NaN, 0, 1, 1)], size, size);
        Assert.All(outside, v => Assert.Equal(0f, v));

        var image = new PlanarImage(size, size, 1);
        var overlay = UvWireframe.Overlay(image, [new UvSegment(0f, 0.75f, 1f, 0.75f)], (0f, 1f, 1f));
        Assert.Equal(3, overlay.Channels);
        Assert.True(overlay[1][3 * size + 5] > 0.3f);
        Assert.Equal(0f, image[0][3 * size + 5]); // the input is untouched
    }

    [Fact]
    public void Uv_json_is_read_leniently()
    {
        var segments = UvWireframe.ParseJson("""
            // one quad as two triangles, plus a loose line
            { "Triangles": [[0,0, 1,0, 1,1], [0,0, 1,1, 0,1],], "segments": [["0.1", 0.2, 0.3, 0.4]] }
            """);
        Assert.Equal(6, segments.Count);
        Assert.Equal(new UvSegment(0.1f, 0.2f, 0.3f, 0.4f), segments[^1]);
        Assert.Throws<FormatException>(() => UvWireframe.ParseJson("""{ "triangles": [[0, 0, 1]] }"""));
        Assert.Throws<FormatException>(() => UvWireframe.ParseJson("[]"));
    }

    [Fact]
    public void Sheet_layout_fits_tiles_by_whole_factors_and_draws_labels()
    {
        var big = new PlanarImage(300, 100, 3);
        var small = new PlanarImage(10, 20, 1);
        Assert.Equal((100, 34), (SheetImages.Fit(big, 128, 128).Width, SheetImages.Fit(big, 128, 128).Height));
        Assert.Equal((60, 120), (SheetImages.Fit(small, 128, 128).Width, SheetImages.Fit(small, 128, 128).Height));

        var sheet = new ReviewSheet("Title", columns: 2, cellSize: 128).Add("a", big).Add("b", small).Add("c", small).Render();
        Assert.Equal(8 + 2 * (128 + 8), sheet.Width);
        Assert.Equal(34 + 2 * (22 + 128 + 8) + 8, sheet.Height);
        Assert.Contains(sheet[0].Take(sheet.Width * 30), v => v > 0.6f); // title text
    }

    [Fact]
    public void Compare_sheet_has_a_row_per_region_and_refuses_regions_off_the_tile()
    {
        var before = Bump(64);
        var after = Bump(64, strength: 10f);
        var pair = new ComparePair { BeforeSlopes = before, AfterSlopes = after, BeforeDiffuse = new PlanarImage(64, 64, 3), AfterDiffuse = new PlanarImage(64, 64, 3) };
        var one = ReviewSheets.Compare("t", pair, cellSize: 64);
        var two = ReviewSheets.Compare("t", pair, [new ReviewRegion("a", 0, 0, 32, 32), new ReviewRegion("b", 16, 16, 32, 32)], cellSize: 64);
        Assert.Equal(one.Width, two.Width);
        Assert.Equal(8 + 6 * (64 + 8), one.Width);
        Assert.Equal(one.Height + 22 + 64 + 8, two.Height);

        Assert.Throws<ArgumentException>(() => ReviewSheets.Compare("t", pair, [new ReviewRegion("off", 64, 0, 8, 8)]));
        Assert.Throws<ArgumentException>(() => ReviewSheets.Compare("t", new ComparePair { BeforeSlopes = before }));
    }

    [Fact]
    public void Sheet_job_writes_each_kind_and_checks_its_parameters()
    {
        var normal = _temp.File(Path.Combine("in", "bumpN.png"));
        var flatNormal = _temp.File(Path.Combine("in", "flatN.png"));
        var diffuse = _temp.File(Path.Combine("in", "skinD.png"));
        var uv = _temp.File(Path.Combine("in", "uv.json"));
        ImageIO.SavePng(NormalSlopes.Encode(Bump(64)), normal);
        ImageIO.SavePng(NormalSlopes.Encode(new PlanarImage(64, 64, 2)), flatNormal);
        ImageIO.SavePng(JobTests.Gradient(64, 64, 3), diffuse);
        File.WriteAllText(uv, """{ "triangles": [[0.1, 0.1, 0.9, 0.1, 0.5, 0.9]] }""");
        var output = _temp.File("review");

        JobResult Run(string kind, params string[] inputs)
        {
            var job = new JobFile { Type = "sheet", Inputs = [.. inputs], Output = output };
            job.Parameters["kind"] = kind;
            job.Parameters["cell"] = 64;
            if (inputs.Length == 2 && kind == "compare")
                job.Parameters["map"] = "normal";
            return JobRunner.Run(job, _temp.Path);
        }

        var relit = Run("relit", normal, diffuse);
        var compare = Run("compare", flatNormal, normal);
        var compare4 = Run("compare", diffuse, diffuse, flatNormal, normal);
        var uvSheet = Run("uv", diffuse, uv);

        Assert.StartsWith("bumpN_relit_", Path.GetFileName(relit.Files[0].Path));
        Assert.StartsWith("flatN_compare_", Path.GetFileName(compare.Files[0].Path));
        Assert.StartsWith("skinD_uv_", Path.GetFileName(uvSheet.Files[0].Path));
        var relitImage = ImageIO.Load(relit.Files[0].Path).Image;
        Assert.Equal((8 + 4 * 72, 34 + 2 * (22 + 64 + 8) + 8), (relitImage.Width, relitImage.Height));
        Assert.Equal(8 + 6 * 72, ImageIO.Load(compare4.Files[0].Path).Image.Width);

        // Same job again: the same bytes, so the files are left alone.
        Assert.False(Run("relit", normal, diffuse).Files[0].Written);

        Assert.Throws<JobException>(() => Run("bogus", normal));
        Assert.Throws<JobException>(() => Run("compare", normal));
        Assert.Throws<JobException>(() => Run("uv", diffuse, diffuse));
        var offTile = new JobFile { Type = "sheet", Inputs = [normal], Output = output };
        offTile.Parameters["regions"] = System.Text.Json.Nodes.JsonNode.Parse("""[{ "x": 100, "y": 0, "width": 8, "height": 8 }]""");
        Assert.Throws<JobException>(() => JobRunner.Run(offTile, _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(new JobFile { Type = "sheet", Inputs = [normal], Output = _temp.File("in") }, _temp.Path));

        JobFile With(string name, System.Text.Json.Nodes.JsonNode value)
        {
            var job = new JobFile { Type = "sheet", Inputs = [normal], Output = output };
            job.Parameters[name] = value;
            return job;
        }
        Assert.Contains("elevaton", Assert.Throws<JobException>(() => JobRunner.Run(With("elevaton", 20), _temp.Path)).Message);
        Assert.Throws<JobException>(() => JobRunner.Run(With("elevation", "NaN"), _temp.Path));
        Assert.Throws<JobException>(() => JobRunner.Run(With("elevation", 0.001), _temp.Path));
        var nanScale = new JobFile { Type = "sheet", Inputs = [flatNormal, normal], Output = output };
        nanScale.Parameters["kind"] = "compare";
        nanScale.Parameters["map"] = "normal";
        nanScale.Parameters["maxAngle"] = "NaN";
        Assert.Throws<JobException>(() => JobRunner.Run(nanScale, _temp.Path));
    }

    [Fact]
    public void A_sheet_too_large_to_hold_is_refused_before_rendering()
    {
        var sheet = new ReviewSheet("big", columns: 6, cellSize: 4096);
        var tile = new PlanarImage(4, 4, 3);
        var ex = Assert.Throws<ArgumentException>(() =>
        {
            for (var i = 0; i < 6 * 41; i++)
                sheet.Add("x", tile);
        });
        Assert.Contains("million", ex.Message);
    }
}
