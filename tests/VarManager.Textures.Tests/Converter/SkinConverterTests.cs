using System.Text.Json.Nodes;
using VarManager.Textures.Cli;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-4 sampling, padding and the convert job on synthetic data (no DAZ content, no skins): the
/// building blocks against brute force, then a whole conversion on <see cref="SyntheticSkinLibrary"/>.
/// </summary>
public class SkinConverterTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // ---- building blocks ----

    [Fact]
    public void Bicubic_keeps_constants_follows_a_ramp_and_hits_texel_centres()
    {
        const int w = 16, h = 12;
        var ramp = new float[w * h];
        var constant = new float[w * h];
        for (var i = 0; i < ramp.Length; i++)
        {
            ramp[i] = 0.1f + 0.03f * (i % w) + 0.02f * (i / w);
            constant[i] = 0.37f;
        }
        var random = new Random(5);
        for (var k = 0; k < 500; k++)
        {
            double x = random.NextDouble() * (w - 4) + 1.5, y = random.NextDouble() * (h - 4) + 1.5;
            Assert.Equal(0.37f, Bicubic.Sample(constant, w, h, x, y), 5);
            // Keys' cubic with a = −0.75 (OpenCV's) follows a ramp closely but not exactly (only a = −0.5 does).
            Assert.InRange(Bicubic.Sample(ramp, w, h, x, y) - (0.1 + 0.03 * x + 0.02 * y), -0.003, 0.003);
        }
        for (var i = 0; i < ramp.Length; i++)
            Assert.Equal(ramp[i], Bicubic.Sample(ramp, w, h, i % w, i / w), 6);
        // Mirrored edges (edge texel repeated), and nothing outside the image is ever read.
        Assert.Equal([1, 0, 0, 1, 2], new[] { -2, -1, 0, 1, 2 }.Select(i => Bicubic.Reflect(i, 3)));
        Assert.Equal([2, 2, 1], new[] { 2, 3, 4 }.Select(i => Bicubic.Reflect(i, 3)));
        Assert.True(float.IsFinite(Bicubic.Sample(ramp, w, h, -3.7, 40.2)));
    }

    [Fact]
    public void Raster_covers_texel_centres_inside_a_triangle_and_dilation_is_chebyshev()
    {
        const int n = 40;
        float[] triangle = [0.1f, 0.1f, 0.9f, 0.2f, 0.3f, 0.85f];
        var mask = TriangleRaster.Coverage(triangle, n, n);
        for (var i = 0; i < mask.Length; i++)
        {
            double u = (i % n + 0.5) / n, v = 1 - (i / n + 0.5) / n;
            var inside = Side(0.1, 0.1, 0.9, 0.2, u, v) >= 0 && Side(0.9, 0.2, 0.3, 0.85, u, v) >= 0 && Side(0.3, 0.85, 0.1, 0.1, u, v) >= 0;
            var margin = Math.Min(Math.Abs(Side(0.1, 0.1, 0.9, 0.2, u, v)), Math.Min(Math.Abs(Side(0.9, 0.2, 0.3, 0.85, u, v)), Math.Abs(Side(0.3, 0.85, 0.1, 0.1, u, v))));
            if (margin > 1e-3)
                Assert.Equal(inside, mask[i]);
        }

        // A UDIM offset shifts the triangle back into the image.
        float[] shifted = triangle.Select((value, k) => k % 2 == 0 ? value + 2 : value).ToArray();
        Assert.Equal(mask, TriangleRaster.Coverage(shifted, n, n, tileU: 2));

        var dilated = TriangleRaster.Dilate(mask, n, n, 3);
        for (var i = 0; i < mask.Length; i++)
        {
            int x = i % n, y = i / n;
            var near = false;
            for (var j = 0; j < mask.Length && !near; j++)
                near = mask[j] && Math.Max(Math.Abs(j % n - x), Math.Abs(j / n - y)) <= 3;
            Assert.Equal(near, dilated[i]);
        }

        static double Side(double ax, double ay, double bx, double by, double px, double py) =>
            (bx - ax) * (py - ay) - (by - ay) * (px - ax);
    }

    [Fact]
    public void Push_pull_keeps_known_texels_fills_the_rest_smoothly_and_is_repeatable()
    {
        const int w = 37, h = 23;
        var image = new PlanarImage(w, h, 2);
        var known = new bool[w * h];
        for (var i = 0; i < known.Length; i++)
        {
            known[i] = i % w < 12;
            image[0][i] = known[i] ? 0.6f : float.NaN;
            image[1][i] = known[i] ? 0.05f * (i / w) : 99f;
        }
        var before = image.Clone();
        PushPull.Fill(image, known);
        var again = before.Clone();
        PushPull.Fill(again, known);

        for (var i = 0; i < known.Length; i++)
        {
            if (known[i])
            {
                Assert.Equal(before[0][i], image[0][i]);
                Assert.Equal(before[1][i], image[1][i]);
            }
            else
            {
                Assert.Equal(0.6f, image[0][i], 4); // a constant continues as itself
                Assert.InRange(image[1][i], 0f, 0.05f * (h - 1) + 1e-4f);
            }
        }
        Assert.Equal(image[0], again[0]);
        Assert.Equal(image[1], again[1]);
    }

    // ---- a conversion on the synthetic V4 library ----

    private SyntheticSkinLibrary Library() => new(_temp.File("daz"));

    private static Dictionary<string, PlanarImage> Skin(int size, (float, float, float)? gutter = null) => new()
    {
        ["face"] = SyntheticSkinLibrary.Ramp(size, 0.2f, gutter),
        ["torso"] = SyntheticSkinLibrary.Ramp(size, 0.5f, gutter),
        ["limbs"] = SyntheticSkinLibrary.Ramp(size, 0.8f, gutter),
    };

    private ConverterSource Source(SyntheticSkinLibrary library) =>
        ConverterSource.FromScan(DazLibraryScanner.Scan(library.Root), "v4");

    private static List<ConvertedTile> Convert(ConverterSource source, Dictionary<string, PlanarImage> skin, int resolution = 64, bool pad = true,
        CorrespondenceCache? cache = null)
    {
        var tiles = new List<ConvertedTile>();
        SkinConverter.Convert(source, skin, new ConversionOptions { Resolution = resolution, PadSource = pad }, tiles.Add, cache);
        return tiles;
    }

    [Fact]
    public void Every_island_texel_reads_its_own_surface_point_from_its_own_map()
    {
        const int n = 64;
        var tiles = Convert(Source(Library()), Skin(128));

        Assert.Equal(["face", "torso", "limbs"], tiles.Select(t => t.Tile.Name));
        float[] blue = [0.2f, 0.5f, 0.8f];
        for (var k = 0; k < 3; k++)
        {
            var t = tiles[k];
            Assert.Equal(0, t.Coverage.NoSourceTexels);
            Assert.False(t.Coverage.Flagged);
            var island = 0;
            for (var i = 0; i < n * n; i++)
            {
                double u = (i % n + 0.5) / n, v = 1 - (i / n + 0.5) / n;
                if (t.Map[i] < 0)
                {
                    // The gutter is padded: never left black.
                    Assert.True(t.Image[2][i] > 0.05f, $"{t.Tile.Name} gutter texel {i} not padded");
                    continue;
                }
                island++;
                Assert.InRange(t.Image[0][i] - SyntheticSkinLibrary.SourceOf(u), -0.004, 0.004);
                Assert.InRange(t.Image[1][i] - SyntheticSkinLibrary.SourceOf(v), -0.004, 0.004);
                Assert.Equal(blue[k], t.Image[2][i], 3);
            }
            Assert.Equal(island, t.Coverage.IslandTexels);
            Assert.True(island > 0.6 * n * n * 0.64);
        }
    }

    [Fact]
    public void Source_padding_keeps_gutter_colour_out_of_island_edges()
    {
        var red = (1f, 0f, 0f);
        var padded = Convert(Source(Library()), Skin(48, red));
        var raw = Convert(Source(Library()), Skin(48, red), pad: false);

        // The largest difference from the ramp the island should show (either sign: the cubic's
        // negative lobe pulls a bright gutter in as a dark fringe).
        static double MaxError(ConvertedTile t)
        {
            var n = t.Image.Width;
            var max = 0.0;
            for (var i = 0; i < t.Map.Length; i++)
            {
                if (t.Map[i] < 0)
                    continue;
                double u = (i % n + 0.5) / n, v = 1 - (i / n + 0.5) / n;
                max = Math.Max(max, Math.Max(Math.Abs(t.Image[0][i] - SyntheticSkinLibrary.SourceOf(u)), Math.Abs(t.Image[1][i] - SyntheticSkinLibrary.SourceOf(v))));
            }
            return max;
        }
        Assert.All(padded, t => Assert.True(MaxError(t) < 0.01, $"{t.Tile.Name}: gutter colour bled in despite padding ({MaxError(t):0.0000})"));
        Assert.Contains(raw, t => MaxError(t) > 0.02); // the test sees a bleed when there is one
    }

    [Fact]
    public void Conversion_is_repeatable_and_a_cache_gives_the_same_tiles_without_reading_the_dsf_again()
    {
        var library = Library();
        var log = new List<string>();
        var cache = new CorrespondenceCache(_temp.File("cache"), log.Add);
        var first = Convert(Source(library), Skin(64), cache: cache);
        log.Clear();
        var source = Source(library);
        var second = Convert(source, Skin(64), cache: cache);
        var uncached = Convert(Source(library), Skin(64));

        Assert.False(source.HopA!.AnyLoaded);
        Assert.Contains(log, l => l.StartsWith("source islands cache hit", StringComparison.Ordinal));
        for (var k = 0; k < 3; k++)
        {
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(first[k].Image[c], second[k].Image[c]);
                Assert.Equal(first[k].Image[c], uncached[k].Image[c]);
            }
        }
    }

    [Fact]
    public void A_damaged_islands_cache_file_is_rebuilt()
    {
        var library = Library();
        var cache = new CorrespondenceCache(_temp.File("cache"));
        var built = cache.GetOrBuildIslands(Source(library).HopA!);
        var file = Directory.GetFiles(_temp.File("cache"), "islands-*.bin").Single();
        var bytes = File.ReadAllBytes(file);
        bytes[^3] ^= 0x5A;
        File.WriteAllBytes(file, bytes);

        var log = new List<string>();
        var again = new CorrespondenceCache(_temp.File("cache"), log.Add).GetOrBuildIslands(Source(library).HopA!);
        Assert.Contains(log, l => l.StartsWith("source islands cache miss", StringComparison.Ordinal));
        Assert.Equal(built.Maps, again.Maps);
        for (var m = 0; m < built.Maps.Count; m++)
            Assert.Equal(built.Triangles(m), again.Triangles(m));
    }

    [Fact]
    public void Udim_maps_are_shifted_back_by_their_tile()
    {
        float[] tile2 = [2.1f, 0.1f, 2.9f, 0.1f, 2.5f, 0.9f, 2.2f, 0.2f, 2.8f, 0.2f, 2.5f, 0.7f];
        float[] mixed = [0.1f, 0.1f, 0.9f, 0.1f, 0.5f, 0.9f, 1.1f, 0.1f, 1.9f, 0.1f, 1.5f, 0.9f, 1.2f, 0.2f, 1.8f, 0.2f, 1.5f, 0.7f];
        var islands = new SourceIslands("test", ["a", "b"], [tile2, mixed]);
        Assert.Equal((2, 0), islands.TileOffset(0));
        Assert.Equal((1, 0), islands.TileOffset(1)); // the tile most triangles are in
        Assert.Contains(true, islands.Mask(0, 32, 32));
        Assert.Throws<InvalidDataException>(() => new SourceIslands("test", ["a"], [[0, 0, 1, 0, float.NaN, 1]]));
    }

    [Fact]
    public void Options_and_missing_maps_are_refused_with_a_clear_message()
    {
        var source = Source(Library());
        Assert.Throws<ArgumentOutOfRangeException>(() => Convert(source, Skin(32), resolution: 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => Convert(source, Skin(32), resolution: 16384));
        // T11-10: a map without a diffuse leaves out the tiles that read it; none at all is refused.
        var partial = Skin(32);
        partial.Remove("limbs");
        Assert.Equal(["face", "torso"], Convert(source, partial).Select(t => t.Tile.Name));
        Assert.Contains("at least one", Assert.Throws<ArgumentException>(() => Convert(source, [])).Message);
        var extra = Skin(32);
        extra["head"] = SyntheticSkinLibrary.Ramp(8, 0);
        Assert.Contains("head", Assert.Throws<ArgumentException>(() => Convert(source, extra)).Message);
    }

    [Fact]
    public void A_route_with_missing_files_names_each_file_and_product()
    {
        var library = Library();
        File.Delete(Path.Combine(library.Root, "data", "DAZ 3D", "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Victoria 4", "Victoria 4.dsf"));
        var scan = DazLibraryScanner.Scan(library.Root);
        var e = Assert.Throws<DazFilesMissingException>(() => ConverterSource.FromScan(scan, "v4"));
        Assert.Contains("Victoria 4/Victoria 4.dsf", e.Message);
        Assert.Contains("DAZ 16559", e.Message);
        // G9 runs through the G3 route: its message lists the G3 kit's files too.
        var g9 = Assert.Throws<DazFilesMissingException>(() => ConverterSource.FromScan(scan, "g9")).Message;
        Assert.Contains("Genesis 9.dsf", g9);
        Assert.Contains("Geograft_Head", g9);
    }

    [Fact]
    public void Texels_without_a_source_are_padded_counted_and_flag_the_tile_over_0_01_percent()
    {
        const int n = 64;
        var map = new sbyte[n * n];
        var u = new float[n * n];
        var v = new float[n * n];
        for (var i = 0; i < map.Length; i++)
        {
            u[i] = (i % n + 0.5f) / n;
            v[i] = 1 - (i / n + 0.5f) / n;
        }
        // Ten texels with a damaged (non-finite) UV: no source, out of 4096 island texels.
        for (var k = 0; k < 10; k++)
            u[1000 + 7 * k] = float.NaN;
        var c = new TileCorrespondence("test", "face", n, ["a"], map, u, v, [], Enumerable.Repeat((sbyte)-1, n * n).ToArray(), 0, GraftProjectionStats.None);
        var islands = new SourceIslands("test", ["a"], [[0, 0, 1, 0, 0, 1]]);
        var tile = SkinConverter.SampleTile(c, new VamTile("face", VamTile.FigureMesh, []), [SyntheticSkinLibrary.Ramp(32, 0.5f)], islands);

        Assert.Equal(n * n, tile.Coverage.IslandTexels);
        Assert.Equal(10, tile.Coverage.NoSourceTexels);
        Assert.True(tile.Coverage.Flagged);
        Assert.Contains("FLAGGED", tile.Coverage.ToString());
        Assert.All(Enumerable.Range(0, 10), k => Assert.InRange(tile.Image[2][1000 + 7 * k], 0.45f, 0.55f)); // filled by padding
        Assert.True(Program.ReportFlagged("coverage\n  face: ...\n" + ConvertJob.FlaggedLine + " more than 0.01 %\n"));
        Assert.False(Program.ReportFlagged("coverage\n  face: 0 without a source\n"));
    }

    // ---- the convert job ----

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> skin, string output, Action<JsonObject>? edit = null)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. skin],
            Output = output,
            Parameters = new JsonObject
            {
                ["route"] = "v4",
                ["maps"] = "face,torso,limbs",
                ["daz"] = library.Root,
                ["resolution"] = 64,
            },
        };
        edit?.Invoke(job.Parameters);
        return job;
    }

    [Fact]
    public void Convert_job_writes_tiles_sheet_and_report_and_the_same_job_gives_the_same_bytes()
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var a = JobRunner.Run(Job(library, skin, _temp.File("out-a"), p => p["cache"] = "cache"), _temp.Path);
        var b = JobRunner.Run(Job(library, skin, _temp.File("out-b")), _temp.Path);

        string[] names = ["converted_face_D", "converted_torso_D", "converted_limbs_D", "converted_review", "converted_report"];
        foreach (var name in names)
            Assert.Single(a.Files, f => Path.GetFileName(f.Path).StartsWith(name + "_", StringComparison.Ordinal));
        // Same job, same bytes; the cache only saves time.
        Assert.Equal(a.Files.Where(f => !f.Path.EndsWith(".json")).Select(f => Path.GetFileName(f.Path)),
            b.Files.Where(f => !f.Path.EndsWith(".json")).Select(f => Path.GetFileName(f.Path)));
        Assert.NotEmpty(Directory.GetFiles(_temp.File("cache"), "corr-*.bin"));

        var report = File.ReadAllText(a.Files.Single(f => f.Path.EndsWith(".txt")).Path);
        Assert.Contains("route v4", report);
        Assert.Contains("skin_FACE.png", report);
        Assert.Contains("face: ", report);
        Assert.Contains("0 without a source (0.0000 %)", report);
        Assert.DoesNotContain(_temp.Path, report); // file names only
        var tile = ImageIO.Load(a.Files[0].Path).Image;
        Assert.Equal(64, tile.Width);
    }

    [Theory]
    [InlineData("resolution", "10", "out of range")]
    [InlineData("resolution", "NaN", "whole number")]
    [InlineData("resolution", "2048.5", "whole number")]
    [InlineData("bitDepth", "12", "8 or 16")]
    [InlineData("route", "g7", "unknown route")]
    [InlineData("maps", "face,torso", "maps")]
    [InlineData("maps", "face,face,limbs", "twice")]
    [InlineData("maps", "face,torso,head", "no head map")]
    [InlineData("tiles", "genitals", "T11-8")]
    [InlineData("tiles", "feet", "No VaM tile")]
    [InlineData("padSource", "maybe", "true or false")]
    [InlineData("name", "a/b", "output name")]
    [InlineData("uvSet", "x.dsf", "g2f route")]
    [InlineData("daz", "", "DAZ files")]
    public void Convert_job_validates_its_parameters(string name, string value, string message)
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var job = Job(library, skin, _temp.File("out"), p => p[name] = value);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(message, e.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out")).Any());
    }

    [Fact]
    public void Convert_job_refuses_unknown_parameters_and_folders_in_the_daz_library()
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        Assert.Contains("resolutoin", Assert.Throws<JobException>(() =>
            JobRunner.Run(Job(library, skin, _temp.File("out"), p => p["resolutoin"] = 64), _temp.Path)).Message);
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(library, skin, Path.Combine(library.Root, "out")), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(library, skin, _temp.File("out"), p => p["cache"] = Path.Combine(library.Root, "data", "cache")), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(library, skin, _temp.File("out"), p => p["cache"] = _temp.Path), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(library, skin, _temp.File("out"), p => p["cache"] = _temp.File("skin")), _temp.Path));
        var missing = Assert.Throws<JobException>(() => JobRunner.Run(Job(library, [.. skin, skin[0]], _temp.File("out"), p =>
        {
            p["route"] = "g3";
            p["maps"] = "head,body,arms,legs";
        }), _temp.Path));
        Assert.Contains("Genesis 3 Female.dsf", missing.Message);
    }

    [Fact]
    public void A_tile_that_fails_leaves_no_output_of_the_tiles_before_it()
    {
        // The limbs tile names Toenails; without it the third tile fails after face and torso succeeded.
        var library = new SyntheticSkinLibrary(_temp.File("daz"), omitGroup: "Toenails");
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(library, skin, _temp.File("out")), _temp.Path));
        Assert.Contains("Toenails", e.Message);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFileSystemEntries(_temp.File("out")).Any(),
            "a failed conversion wrote files");
    }

    [Fact]
    public void Output_is_refused_in_the_folder_of_a_character_uv_set_outside_the_daz_folders()
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var characterFolder = _temp.File("character");
        Directory.CreateDirectory(characterFolder);
        var uvSet = Path.Combine(characterFolder, "Character.dsf");
        File.Copy(Path.Combine(library.Root, "data", "DAZ 3D", "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Victoria 4", "Victoria 4.dsf"), uvSet);
        void G2f(JsonObject p)
        {
            p["route"] = "g2f";
            p["uvSet"] = uvSet;
        }

        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(library, skin, Path.Combine(characterFolder, "out"), G2f), _temp.Path));
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(Job(library, skin, _temp.File("out"), p =>
        {
            G2f(p);
            p["cache"] = Path.Combine(characterFolder, "cache");
        }), _temp.Path));
        Assert.False(Directory.Exists(Path.Combine(characterFolder, "out")));
        // The same job with the output elsewhere runs.
        Assert.NotEmpty(JobRunner.Run(Job(library, skin, _temp.File("out"), G2f), _temp.Path).Files);
    }
}

/// <summary>vmtex convert through Main: the assignment it prints, the confirmation flags and the job it runs.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class ConvertCliTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private (int Code, string Out, string Error) Main(params string[] args)
    {
        var (oldOut, oldError) = (Console.Out, Console.Error);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            return (Program.Main(args), output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    [Fact]
    public void Convert_prints_the_assignment_and_converts_only_with_confirm()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        File.WriteAllText(_temp.File(Path.Combine("skin", "readme.txt")), "not an image");
        string[] common = ["convert", _temp.File("skin"), "--route", "v4", "--daz", library.Root, "--out", _temp.File("out"), "--resolution", "64"];

        // A dry run needs no output folder.
        var noOut = Main("convert", _temp.File("skin"), "--route", "v4", "--daz", library.Root);
        Assert.Equal(0, noOut.Code);
        Assert.Contains("Route v4: ready", noOut.Out);
        Assert.Equal(Program.ExitError, Main("convert", _temp.File("skin"), "--route", "v4", "--daz", library.Root, "--confirm").Code); // --confirm needs --out

        var dry = Main(common);
        Assert.Equal(0, dry.Code);
        Assert.Contains("Route v4: ready", dry.Out);
        Assert.Contains("skin_TORSO.png", dry.Out);
        Assert.Contains("--confirm", dry.Out);
        Assert.False(Directory.Exists(_temp.File("out")));

        var run = Main([.. common, "--confirm", "--save", _temp.File("job.json")]);
        Assert.Equal(0, run.Code);
        Assert.Matches(@"skin_LIMBS_[0-9a-f]{6}\.png", run.Out); // named after its source file
        Assert.Contains("coverage", run.Out);
        var job = JobFile.Load(_temp.File("job.json"));
        Assert.Equal("convert", job.Type);
        Assert.Equal("face,torso,limbs", new JobParameters(job.Parameters).GetString("maps", null));
        Assert.Equal(0, Main("run", _temp.File("job.json")).Code); // the saved job runs again to the same files
    }

    [Fact]
    public void Convert_stops_on_an_ambiguous_assignment_until_a_map_flag_chooses()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        var files = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        File.Copy(files[0], _temp.File(Path.Combine("skin", "skin_FACE_alt.png")));
        string[] common = ["convert", _temp.File("skin"), "--route", "v4", "--daz", library.Root, "--out", _temp.File("out"), "--res", "64", "--confirm"];

        var stopped = Main(common);
        Assert.Equal(Program.ExitError, stopped.Code);
        Assert.Contains("ERROR", stopped.Out);
        Assert.Contains("--map", stopped.Error);
        Assert.False(Directory.Exists(_temp.File("out")));

        var chosen = Main([.. common, "--map", "face=" + files[0]]);
        Assert.Equal(0, chosen.Code);
        Assert.Contains("chosen by you", chosen.Out);

        Assert.Equal(Program.ExitError, Main([.. common, "--map", "head=" + files[0]]).Code); // no head map on v4
        Assert.Equal(Program.ExitError, Main([.. common, "--map", "face:shiny=" + files[0]]).Code);
    }

    [Fact]
    public void Convert_takes_g8_as_the_g3_route_and_names_missing_daz_files()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        var skin = _temp.File("g8skin");
        Directory.CreateDirectory(skin);
        foreach (var name in new[] { "Head", "Body", "Arms", "Legs" })
            ImageIO.SavePng(SyntheticSkinLibrary.Ramp(16, 0.5f), Path.Combine(skin, $"x_{name}_D.png"));

        var result = Main("convert", skin, "--route", "g8", "--daz", library.Root, "--out", _temp.File("out"), "--confirm");
        Assert.Equal(Program.ExitError, result.Code);
        Assert.Contains("g3 route", result.Out);
        Assert.Contains("Genesis 3 UVs for Genesis 2 Female", result.Error);
    }
}
