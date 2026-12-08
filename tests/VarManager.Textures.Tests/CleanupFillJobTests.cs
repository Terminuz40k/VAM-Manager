using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>T3-3: the "cleanup-fill" job, which fills one mask on all maps of a tile together.</summary>
public class CleanupFillJobTests(ITestOutputHelper output) : IDisposable
{
    private const int Size = 128;
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Cleanup_fill_is_a_known_job_type()
    {
        Assert.Contains(CleanupFillJob.TypeName, JobRegistry.CreateDefault().Types);
    }

    [Fact]
    public void Every_map_is_written_and_texels_outside_the_dilated_mask_are_byte_identical()
    {
        var tile = ProceduralTile.Create(Size, seed: 2, islands: false);
        var inputs = WriteTile(tile);
        var job = Job(inputs.All, "diffuse,normal,specular,gloss,mask");
        job.Parameters["dilate"] = 3;
        job.Parameters["feather"] = 4;
        job.Parameters["donorRadius"] = 40;
        var first = JobRunner.Run(job, _temp.Path);
        job.Output = _temp.File("out2");
        var second = JobRunner.Run(job, _temp.Path);

        // Same job and seed, same bytes (the job record names its own output folder, so it differs).
        var outputs1 = first.Files.Where(f => !Path.GetFileName(f.Path).StartsWith("job_")).ToList();
        var outputs2 = second.Files.Where(f => !Path.GetFileName(f.Path).StartsWith("job_")).ToList();
        Assert.Equal(5, outputs1.Count); // four maps and the report
        Assert.Equal(outputs1.Select(f => Path.GetFileName(f.Path)), outputs2.Select(f => Path.GetFileName(f.Path)));
        foreach (var (a, b) in outputs1.Zip(outputs2))
            Assert.Equal(File.ReadAllBytes(a.Path), File.ReadAllBytes(b.Path));

        var grown = Morphology.Dilate(tile.Mask.Select(v => v > 0.5f ? 1f : 0f).ToArray(), Size, Size, 3);
        var changedInside = 0;
        foreach (var (name, source) in new[] { ("diffuse", tile.Diffuse), ("normal", tile.Normal), ("specular", tile.Specular), ("gloss", tile.Gloss) })
        {
            var after = Load(first, name + "_clean_");
            Assert.Equal(source.Channels, after.Channels);
            for (var i = 0; i < source.PixelCount; i++)
            {
                for (var c = 0; c < source.Channels; c++)
                {
                    if (grown[i] <= 0.5f)
                        Assert.Equal(ImageIO.Quantize8(source[c][i]), ImageIO.Quantize8(after[c][i]));
                    else if (ImageIO.Quantize8(source[c][i]) != ImageIO.Quantize8(after[c][i]))
                        changedInside++;
                }
            }
        }
        Assert.True(changedInside > 1000);
        var report = Report(first);
        Assert.Equal(0, (int)report["violations"]!);
        Assert.Equal(0, (int)report["unfilled"]!);
        Assert.False((bool)report["frameRule"]!);
        Assert.Equal(4, report["maps"]!.AsArray().Count);
        Assert.Equal("keep", (string)report["maps"]![1]!["policy"]!);
        Assert.Equal("replace", (string)report["maps"]![0]!["policy"]!);
    }

    [Fact]
    public void The_job_passes_other_edit_masks_and_exclusion_masks_to_the_donor_rules()
    {
        var tile = ProceduralTile.Create(Size, seed: 4, islands: false);
        var inputs = WriteTile(tile);
        // Another edit mask beside the hole and two exclusion masks: together they block most of
        // the donor radius; the free area (lower right) still donates.
        float cx = Size / 2f, cy = Size / 2f + Size / 10f;
        var edit = Save("edit.png", HarmonicFillTests.Disk(Size, Size, cx + 20, cy, 9));
        var excludeA = Save("excludeA.png", HarmonicFillTests.Plane(Size, Size, (x, y) => y < cy - 14 ? 1f : 0f));
        var excludeB = Save("excludeB.png", HarmonicFillTests.Plane(Size, Size, (x, y) => x < cx - 16 ? 1f : 0f));
        var job = Job([.. inputs.All, edit, excludeA, excludeB], "diffuse,normal,specular,gloss,mask,edit,exclude,exclude");
        job.Parameters["donorRadius"] = 60;
        job.Parameters["debug"] = true;
        var result = JobRunner.Run(job, _temp.Path);
        var report = Report(result);
        output.WriteLine(report.ToJsonString());
        Assert.Equal(3, (int)report["editAndExclusionMasks"]!);
        Assert.Equal(0, (int)report["donorsInMasks"]!);
        Assert.Equal(0, (int)report["violations"]!);
        Assert.Equal(0, (int)report["unfilled"]!);
        Assert.Contains(result.Files, f => Path.GetFileName(f.Path).StartsWith("mask_donors_"));

        // The same job without those masks takes donors from inside them (so the check above means something).
        var free = Job(inputs.All, "diffuse,normal,specular,gloss,mask");
        free.Parameters["donorRadius"] = 60;
        free.Output = _temp.File("free");
        var freeResult = JobRunner.Run(free, _temp.Path);
        Assert.Equal(0, (int)Report(freeResult)["donorsInMasks"]!); // nothing passed, nothing counted
        var blocked = new[] { edit, excludeA, excludeB }.Select(p => FillJob.MaskPlane(ImageIO.Load(p).Image)).ToArray();
        var engine = MultiMapFill.Fill(tile.Maps(), tile.Mask, new DonorConstraints { DonorRadius = 60 }, new MultiMapFillOptions { PatchMatch = new PatchMatchOptions { Seed = 0 } });
        Assert.Contains(engine.Match.Correspondence.Donor, d => d >= 0 && blocked.Any(m => m[d] > 0.5f));

        // Masks that leave no donor at all: refused, nothing written.
        var all = Save("everything.png", Enumerable.Repeat(1f, Size * Size).ToArray());
        var none = Job([.. inputs.All, all], "diffuse,normal,specular,gloss,mask,exclude");
        none.Output = _temp.File("none");
        var ex = Assert.Throws<JobException>(() => JobRunner.Run(none, _temp.Path));
        Assert.Contains("donate", ex.Message);
    }

    [Fact]
    public void The_job_passes_the_tiles_frame_map_to_the_donor_rules()
    {
        // A synthetic torso that folds 90 degrees halfway across its one UV island.
        var (figure, uvSet) = FoldSurface.Write(_temp.File("daz"));
        var tile = ProceduralTile.Create(Size, seed: 6, islands: false);
        var foldX = (int)(FoldSurface.FoldTexel * Size);
        var mask = HarmonicFillTests.Disk(Size, Size, foldX - 8, Size / 2f, 6);
        var inputs = WriteTile(tile, mask);
        var job = Job([figure, uvSet, .. inputs.All], "diffuse,normal,specular,gloss,mask");
        job.Parameters["tile"] = "torso";
        job.Parameters["donorRadius"] = 40;
        var result = JobRunner.Run(job, _temp.Path);
        var report = Report(result);
        output.WriteLine(report.ToJsonString());
        Assert.True((bool)report["frameRule"]!);
        Assert.Equal(0, (int)report["violations"]!);
        Assert.Equal(0, (int)report["unfilled"]!);
        Assert.InRange((double)report["maxFrameAngle"]!, 0, 20);
        Assert.Equal(0, (double)report["maxNormalRotation"]!); // rotation is off by default
        Assert.True((int)report["paddedTexels"]! >= 0);

        // With the angle limit lifted, donors come from across the fold: the limit is what kept them out.
        job.Parameters["maxAngle"] = 180;
        job.Output = _temp.File("loose");
        var loose = Report(JobRunner.Run(job, _temp.Path));
        output.WriteLine(loose.ToJsonString());
        Assert.True((double)loose["maxFrameAngle"]! > 20, "the control run should take donors across the fold");
    }

    [Fact]
    public void The_gutter_round_an_edit_at_an_island_edge_is_re_padded()
    {
        var (figure, uvSet) = FoldSurface.Write(_temp.File("daz"));
        var tile = ProceduralTile.Create(Size, seed: 8, islands: false);
        // Black gutter outside the UV island (0.05..0.95), as a real tile has.
        var lo = (int)(0.05f * Size) + 1;
        foreach (var image in tile.Sources)
        {
            for (var i = 0; i < Size * Size; i++)
            {
                int x = i % Size, y = i / Size;
                if (x < lo || y < lo || x >= Size - lo || y >= Size - lo)
                {
                    for (var c = 0; c < image.Channels; c++)
                        image[c][i] = 0f;
                }
            }
        }
        var mask = HarmonicFillTests.Disk(Size, Size, lo + 2, Size / 2f, 6);
        var inputs = WriteTile(tile, mask);
        var job = Job([figure, uvSet, .. inputs.All], "diffuse,normal,specular,gloss,mask");
        job.Parameters["tile"] = "torso";
        var result = JobRunner.Run(job, _temp.Path);
        var report = Report(result);
        Assert.True((int)report["paddedTexels"]! > 0);
        var after = Load(result, "diffuse_clean_");
        var padded = 0;
        for (var y = Size / 2 - 3; y <= Size / 2 + 3; y++)
        {
            if (after[1][y * Size + lo - 2] > 0)
                padded++;
        }
        Assert.True(padded > 0, "the gutter next to the edit should carry island colour");
        // Gutter far from the edit is untouched.
        Assert.Equal(0f, after[1][2 * Size + Size - 2]);
    }

    [Fact]
    public void Sixteen_bit_maps_stay_sixteen_bit()
    {
        var tile = ProceduralTile.Create(64, seed: 10, islands: false);
        Directory.CreateDirectory(_temp.File("in16"));
        var gloss = Path.Combine(_temp.File("in16"), "gloss16.png");
        ImageIO.SavePng(tile.Gloss, gloss, bitDepth: 16);
        var mask = Save("mask.png", tile.Mask);
        var job = Job([gloss, mask], "gloss,mask");
        var result = JobRunner.Run(job, _temp.Path);
        var loaded = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("gloss16_clean_")).Path);
        Assert.Equal(16, loaded.BitDepth);
    }

    [Fact]
    public void Bad_roles_and_parameters_are_refused()
    {
        var tile = ProceduralTile.Create(64, seed: 12, islands: false);
        var inputs = WriteTile(tile);
        var (figure, uvSet) = FoldSurface.Write(_temp.File("daz"));
        Directory.CreateDirectory(_temp.File("small"));
        var small = Path.Combine(_temp.File("small"), "small.png");
        ImageIO.SavePng(new PlanarImage(32, 32, 1), small);
        void Refused(string[] files, string? roles, params (string Name, object Value)[] parameters)
        {
            var job = Job(files, roles);
            foreach (var (name, value) in parameters)
                job.Parameters[name] = JsonValue.Create(value);
            Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path));
        }
        string[] maps = inputs.All;
        Refused(maps, null);
        Refused(maps, "diffuse,normal,specular,gloss");
        Refused(maps, "diffuse,normal,specular,gloss,mask,mask");
        Refused(maps, "diffuse,normal,specular,mask,mask");
        Refused(maps, "diffuse,diffuse,specular,gloss,mask");
        Refused(maps, "diffuse,normal,specular,gloss,hair");
        Refused([inputs.Mask, inputs.Mask], "mask,exclude");
        Refused([.. maps, small], "diffuse,normal,specular,gloss,mask,exclude");
        Refused([inputs.Diffuse, small, inputs.Mask], "diffuse,gloss,mask");
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("normalPolicy", "remove"));
        Refused([inputs.Diffuse, inputs.Mask], "diffuse,mask", ("normalPolicy", "keep"));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("normalConvention", "vulkan"));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("dilate", "NaN"));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("feather", -1));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("feather", 1000));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("padding", 99));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("maxAngle", 200));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("maxAngle", "NaN"));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("shapeSigma", -3));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("baseSigma", "Infinity"));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("donorRadius", -1));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("patchSize", 2));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("tolerance", 2));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("tile", "torso"));
        Refused(maps, "diffuse,normal,specular,gloss,mask", ("unknownParameter", 1));
        Refused([figure, uvSet, .. maps], "diffuse,normal,specular,gloss,mask");
        Refused([figure, uvSet, .. maps], "diffuse,normal,specular,gloss,mask", ("tile", "elbow"));
        Refused([figure, uvSet, .. maps, inputs.Mask], "diffuse,normal,specular,gloss,mask,valid", ("tile", "torso"));
        Refused([figure, .. maps], "diffuse,normal,specular,gloss,mask");
    }

    // --- helpers -------------------------------------------------------------------------------

    private sealed record TileFiles(string Diffuse, string Normal, string Specular, string Gloss, string Mask)
    {
        public string[] All => [Diffuse, Normal, Specular, Gloss, Mask];
    }

    private TileFiles WriteTile(ProceduralTile tile, float[]? mask = null)
    {
        var folder = _temp.File("in-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        string Write(string name, PlanarImage image)
        {
            var path = Path.Combine(folder, name);
            ImageIO.SavePng(image, path);
            return path;
        }
        return new TileFiles(
            Write("diffuse.png", tile.Diffuse),
            Write("normal.png", tile.Normal),
            Write("specular.png", tile.Specular),
            Write("gloss.png", tile.Gloss),
            Write("mask.png", PlanarImage.FromPlanes(tile.Diffuse.Width, tile.Diffuse.Height, mask ?? tile.Mask)));
    }

    private string Save(string name, float[] plane)
    {
        Directory.CreateDirectory(_temp.File("masks"));
        var path = Path.Combine(_temp.File("masks"), name);
        var size = (int)Math.Sqrt(plane.Length);
        ImageIO.SavePng(PlanarImage.FromPlanes(size, size, plane), path);
        return path;
    }

    private JobFile Job(string[] inputs, string? roles)
    {
        var job = new JobFile { Type = CleanupFillJob.TypeName, Output = _temp.File("out"), Inputs = [.. inputs], Seed = 3 };
        if (roles is not null)
            job.Parameters["roles"] = roles;
        return job;
    }

    private static PlanarImage Load(JobResult result, string prefix) =>
        ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix)).Path).Image;

    private static JsonNode Report(JobResult result) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).Contains("_clean-report_")).Path))!;
}

/// <summary>
/// A synthetic .dsf "torso" (material group Torso, so the torso tile takes it): one UV island
/// covering 0.05..0.95, flat for u below the middle and folded 90 degrees out of the plane above it,
/// so the frame's +U turns from x to z across the fold while +V stays y.
/// </summary>
internal static class FoldSurface
{
    private const int Cells = 16;

    /// <summary>The fold's position as a fraction of the tile width.</summary>
    public const float FoldTexel = 0.5f;

    public static (string Figure, string UvSet) Write(string folder)
    {
        Directory.CreateDirectory(folder);
        var vertices = new List<(float X, float Y, float Z)>();
        var uvs = new List<(float U, float V)>();
        const float size = 40f; // cm
        for (var j = 0; j <= Cells; j++)
        {
            for (var i = 0; i <= Cells; i++)
            {
                float s = i / (float)Cells, t = j / (float)Cells;
                vertices.Add(s <= 0.5f ? (s * size, t * size, 0f) : (0.5f * size, t * size, (s - 0.5f) * size));
                uvs.Add((0.05f + 0.9f * s, 0.05f + 0.9f * t));
            }
        }
        var polygons = new List<int[]>();
        for (var j = 0; j < Cells; j++)
        {
            for (var i = 0; i < Cells; i++)
            {
                int V(int a, int b) => b * (Cells + 1) + a;
                polygons.Add([V(i, j), V(i + 1, j), V(i + 1, j + 1), V(i, j + 1)]);
            }
        }
        var figure = new StringBuilder();
        figure.Append("""{ "geometry_library": [ { "id": "Fold", "vertices": { "count": """)
            .Append(vertices.Count).Append(""", "values": [ """)
            .AppendJoin(", ", vertices.Select(v => string.Create(CultureInfo.InvariantCulture, $"[{v.X}, {v.Y}, {v.Z}]")))
            .Append(""" ] }, "polygon_groups": { "count": 1, "values": [ "abdomen" ] },""")
            .Append(""" "polygon_material_groups": { "count": 6, "values": [ "Torso", "Ears", "Head", "Hips", "Neck", "Nipples" ] },""")
            .Append(""" "polylist": { "count": """).Append(polygons.Count).Append(""", "values": [ """)
            .AppendJoin(", ", polygons.Select(p => $"[0, 0, {string.Join(", ", p)}]"))
            .Append(" ] } } ] }");
        var uvSet = new StringBuilder();
        uvSet.Append("""{ "uv_set_library": [ { "id": "FoldUv", "vertex_count": """).Append(vertices.Count)
            .Append(""", "uvs": { "count": """).Append(uvs.Count).Append(""", "values": [ """)
            .AppendJoin(", ", uvs.Select(u => string.Create(CultureInfo.InvariantCulture, $"[{u.U}, {u.V}]")))
            .Append(""" ] }, "polygon_vertex_indices": [] } ] }""");
        var figurePath = Path.Combine(folder, "Fold.dsf");
        var uvPath = Path.Combine(folder, "FoldUv.dsf");
        File.WriteAllText(figurePath, figure.ToString());
        File.WriteAllText(uvPath, uvSet.ToString());
        return (figurePath, uvPath);
    }
}
