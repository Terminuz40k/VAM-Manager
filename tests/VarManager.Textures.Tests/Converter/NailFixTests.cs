using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-7 fingernail fix on a procedural fingertip (<see cref="SyntheticSkinLibrary"/> with
/// <c>finger: true</c>, no DAZ content): the nail island reads the source's fingertip nail area on
/// every map, every other texel stays bit-identical, the job is repeatable and can be switched off
/// and cancelled.
/// </summary>
public class NailFixTests : IDisposable
{
    private const int Resolution = 512;
    private const int MapSize = 256;

    /// <summary>The painted nail, the skin round it and the gutter of the source's limbs map.</summary>
    private static readonly float[] Nail = [0.9f, 0.3f, 0.4f], Skin = [0.8f, 0.6f, 0.5f], Gutter = [0.1f, 0.1f, 0.9f];

    private const float NailSpecular = 0.9f, OtherSpecular = 0.3f;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private SyntheticSkinLibrary Library() => new(_temp.File("daz"), finger: true);

    private static ConverterSource Source(SyntheticSkinLibrary library) =>
        ConverterSource.FromScan(DazLibraryScanner.Scan(library.Root), "v4");

    private static VamTile Limbs => VamTileTable.Default["limbs"];

    /// <summary>
    /// The LIMBS map: the ramp where the Legs quad reads, skin over the annulus, the nail painted in
    /// the annulus's hole (the source's fingertip nail area, outside every source triangle), and the
    /// gutter colour everywhere else, the nail quad's own empty area included.
    /// </summary>
    private static PlanarImage LimbsMap(bool specular = false)
    {
        var image = specular ? new PlanarImage(MapSize, MapSize, 1) : SyntheticSkinLibrary.Ramp(MapSize, 0.8f, (Gutter[0], Gutter[1], Gutter[2]));
        var hand = SyntheticSkinLibrary.HandSource;
        var area = SyntheticSkinLibrary.SourceNailArea;
        for (var y = 0; y < MapSize; y++)
        {
            for (var x = 0; x < MapSize; x++)
            {
                double u = (x + 0.5) / MapSize, v = 1 - (y + 0.5) / MapSize;
                var i = y * MapSize + x;
                var inHand = u >= hand.U - 0.01 && u <= hand.U + hand.Span + 0.01 && v >= hand.V - 0.01 && v <= hand.V + hand.Span + 0.01;
                var inNail = u >= area.U0 && u <= area.U1 && v >= area.V0 && v <= area.V1;
                if (specular)
                {
                    image[0][i] = inNail ? NailSpecular : OtherSpecular;
                    continue;
                }
                if (!inHand)
                    continue;
                var colour = inNail ? Nail : Skin;
                for (var c = 0; c < 3; c++)
                    image[c][i] = colour[c];
            }
        }
        return image;
    }

    private static SkinMaps SkinMaps()
    {
        var skin = new SkinMaps();
        skin.Add(MapType.Diffuse, "face", SyntheticSkinLibrary.Ramp(MapSize, 0.2f));
        skin.Add(MapType.Diffuse, "torso", SyntheticSkinLibrary.Ramp(MapSize, 0.5f));
        skin.Add(MapType.Diffuse, "limbs", LimbsMap());
        skin.Add(MapType.Specular, "face", new PlanarImage(MapSize, MapSize, 1));
        skin.Add(MapType.Specular, "torso", new PlanarImage(MapSize, MapSize, 1));
        skin.Add(MapType.Specular, "limbs", LimbsMap(specular: true));
        // A normal map for the limbs only (the others read as flat): flat, but tilted in the empty
        // area the nail reads without the fix. With the fix the nail must come out flat.
        var normal = new PlanarImage(MapSize, MapSize, 3);
        for (var i = 0; i < normal.PixelCount; i++)
        {
            var tilted = (i % MapSize + 0.5) / MapSize < 0.15;
            normal[0][i] = tilted ? 0.8f : 0.5f;
            normal[1][i] = 0.5f;
            normal[2][i] = tilted ? 0.9f : 1f;
        }
        skin.Add(MapType.Normal, "limbs", normal);
        return skin;
    }

    private static (ConvertedTile Tile, ConversionSummary Summary) Convert(ConverterSource source, NailFixOptions? fix, CancellationToken cancel = default)
    {
        ConvertedTile? tile = null;
        var summary = SkinConverter.Convert(source, SkinMaps(),
            new ConversionOptions { Resolution = Resolution, Tiles = [Limbs], NailFix = fix, Cancellation = cancel }, t => tile = t);
        return (tile!, summary);
    }

    private static bool[] NailTexels(ConverterSource source)
    {
        var maps = UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, Limbs, Resolution);
        var surface = Array.IndexOf(maps.SurfaceNames, NailFixOptions.DefaultNailSurface);
        return maps.Surface.Select(s => s == surface).ToArray();
    }

    /// <summary>Nail texels at least <paramref name="inset"/> texels from the island's edge (away from the rim and the smoothing's reach).</summary>
    private static IEnumerable<int> Inside(bool[] nails, int inset)
    {
        var eroded = TriangleRaster.Dilate(nails.Select(b => !b).ToArray(), Resolution, Resolution, inset);
        return Enumerable.Range(0, nails.Length).Where(i => nails[i] && !eroded[i]);
    }

    [Fact]
    public void Nails_read_the_source_fingertip_nail_area_on_every_map()
    {
        var source = Source(Library());
        var nails = NailTexels(source);
        var (off, _) = Convert(source, null);
        var (on, summary) = Convert(source, new NailFixOptions());

        var report = Assert.Single(summary.Nails);
        Assert.Null(report.Skipped);
        Assert.Equal("limbs", report.Map);
        Assert.Equal(nails.Count(b => b), report.Texels);
        // The nail reads inside the hole of the annulus in the source layout.
        var area = SyntheticSkinLibrary.SourceNailArea;
        Assert.InRange(report.SourceBox.U0, area.U0 - 0.01, area.U0 + 0.01);
        Assert.InRange(report.SourceBox.U1, area.U1 - 0.01, area.U1 + 0.01);
        Assert.InRange(report.SourceBox.V0, area.V0 - 0.01, area.V0 + 0.01);
        Assert.InRange(report.SourceBox.V1, area.V1 - 0.01, area.V1 + 0.01);

        var inside = Inside(nails, 8).ToList();
        Assert.True(inside.Count > 500, $"{inside.Count} inner nail texels");
        var specular = on.Layers[MapType.Specular];
        foreach (var i in inside)
        {
            for (var c = 0; c < 3; c++)
            {
                Assert.InRange(on.Image[c][i], Nail[c] - 0.02f, Nail[c] + 0.02f);
                Assert.InRange(off.Image[c][i], Gutter[c] - 0.05f, Gutter[c] + 0.05f); // without the fix: the empty area
            }
            Assert.InRange(specular[0][i], NailSpecular - 0.02f, NailSpecular + 0.02f); // texture rule 6: every map
            Assert.InRange(on.Layers[MapType.Normal][2][i], 0.99f, 1f);
            Assert.True(off.Layers[MapType.Normal][2][i] < 0.97f);
            Assert.True(on.Map[i] >= 0);
        }
    }

    [Fact]
    public void Texels_outside_the_nail_islands_and_their_padding_are_bit_identical_to_the_conversion_without_the_fix()
    {
        var source = Source(Library());
        var nails = NailTexels(source);
        var (off, _) = Convert(source, null);
        var (on, _) = Convert(source, new NailFixOptions());
        // Texture rule 4: the gutter within the pad width of a nail is padded again and blended into
        // the old gutter out to twice that; nothing else moves.
        var padded = TriangleRaster.Dilate(nails, Resolution, Resolution, 2 * EdgePadding.RadiusFor(Resolution));

        var images = new List<(string Name, PlanarImage Off, PlanarImage On)> { ("diffuse", off.Image, on.Image) };
        images.AddRange(off.Layers.Select(kv => (kv.Key.ToString(), kv.Value, on.Layers[kv.Key])));
        Assert.Equal(3, images.Count);
        foreach (var (name, a, b) in images)
        {
            int changedNails = 0, changedPad = 0;
            for (var c = 0; c < a.Channels; c++)
            {
                for (var i = 0; i < nails.Length; i++)
                {
                    if (BitConverter.SingleToInt32Bits(a[c][i]) == BitConverter.SingleToInt32Bits(b[c][i]))
                        continue;
                    Assert.True(padded[i], $"{name} texel {i} (x {i % Resolution}, y {i / Resolution}) outside the nail and its padding changed");
                    if (nails[i])
                        changedNails++;
                    else
                        changedPad++;
                }
            }
            Assert.True(changedNails > 0, $"{name}: the nail didn't change");
            Assert.True(changedPad > 0, $"{name}: the nail's gutter wasn't padded again");
        }
        for (var i = 0; i < nails.Length; i++)
        {
            if (!nails[i])
                Assert.Equal(off.Map[i], on.Map[i]);
        }
    }

    [Fact]
    public void The_fix_is_repeatable_and_smoothing_zero_reads_the_area_as_it_is()
    {
        var source = Source(Library());
        var (a, _) = Convert(source, new NailFixOptions());
        var (b, _) = Convert(Source(Library()), new NailFixOptions());
        for (var c = 0; c < 3; c++)
            Assert.Equal(a.Image[c], b.Image[c]);

        // No smoothing: the rim reads the skin round the nail area, the middle the painted nail.
        var nails = NailTexels(source);
        var (raw, _) = Convert(source, new NailFixOptions { SmoothingPx = 0 });
        Assert.All(Inside(nails, 8), i => Assert.InRange(raw.Image[0][i], Nail[0] - 0.02f, Nail[0] + 0.02f));
        Assert.Contains(Enumerable.Range(0, nails.Length), i => nails[i] && a.Image[1][i] != raw.Image[1][i]);
    }

    [Fact]
    public void Plan_finds_the_nail_from_the_uv_data_and_stops_when_cancelled()
    {
        var source = Source(Library());
        var target = UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, Limbs, Resolution);
        var c = source.Correspondence(Limbs, Resolution, null, null, target);
        var plan = NailFix.Plan(c, target, new NailFixOptions());
        Assert.Equal(NailTexels(source), plan.Nails);
        Assert.True(plan.Reports.Single().RingTexels > 50);

        // A fold ring narrower than a texel finds nothing: the nail is left as converted, and says why.
        var narrow = NailFix.Plan(c, target, new NailFixOptions { RingCm = 0.01 });
        Assert.Contains("no Hands texels", narrow.Reports.Single().Skipped);
        Assert.Equal(0, narrow.FilledTexels);

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => NailFix.Plan(c, target, new NailFixOptions(), cancel.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => Convert(source, new NailFixOptions(), cancel.Token));
    }

    [Fact]
    public void Repad_rewrites_only_the_gutter_within_the_pad_width_of_the_changed_texels()
    {
        const int n = 64;
        var image = new PlanarImage(n, n, 1);
        var known = new bool[n * n];
        var changed = new bool[n * n];
        for (var y = 20; y < 30; y++)
        {
            for (var x = 20; x < 30; x++)
            {
                known[y * n + x] = changed[y * n + x] = true;
                image[0][y * n + x] = 1f;
            }
        }
        for (var i = 0; i < n * n; i++)
        {
            if (!known[i])
                image[0][i] = 0.25f;
        }
        var before = (float[])image[0].Clone();
        var written = NailFix.RepadAround(image, known, changed);

        var radius = EdgePadding.RadiusFor(n);
        var pad = TriangleRaster.Dilate(changed, n, n, radius);
        var blend = TriangleRaster.Dilate(changed, n, n, 2 * radius);
        for (var i = 0; i < n * n; i++)
        {
            Assert.Equal(blend[i] && !known[i], written[i]);
            if (known[i])
                Assert.Equal(before[i], image[0][i]);
            else if (pad[i])
                Assert.Equal(1f, image[0][i]); // padded from the changed island
            else if (blend[i])
                Assert.InRange(image[0][i], 0.26f, 0.99f); // between the new padding and the old gutter: no step
            else
                Assert.Equal(before[i], image[0][i]);
        }
    }

    [Fact]
    public void Smoothing_keeps_each_nail_to_its_own_texels()
    {
        // Two nails 2 texels apart, each of one tone, in a bright gutter: a blur that let the gutter
        // or the other nail in would move the texels along their rims.
        const int n = 128;
        var image = new PlanarImage(n, n, 3);
        var islands = new int[n * n];
        Array.Fill(islands, -1);
        float[][] tones = [[0.8f, 0.2f, 0.2f], [0.2f, 0.2f, 0.8f]];
        for (var i = 0; i < n * n; i++)
        {
            int x = i % n, y = i / n;
            var island = y is >= 40 and < 80 ? x is >= 20 and < 60 ? 0 : x is >= 62 and < 102 ? 1 : -1 : -1;
            islands[i] = island;
            for (var c = 0; c < 3; c++)
                image[c][i] = island < 0 ? 1f : tones[island][c];
        }
        var empty = new sbyte[n * n];
        Array.Fill(empty, (sbyte)-1);
        var nan = Enumerable.Repeat(float.NaN, n * n).ToArray();
        var correspondence = new TileCorrespondence("v4", "limbs", n, ["limbs"], empty, nan, nan, [], empty, 0, GraftProjectionStats.None);
        var plan = new NailPlan(correspondence, islands,
            [new NailReport(0, 1600, 100, "limbs", default, null), new NailReport(1, 1600, 100, "limbs", default, null)]);
        var before = image.Clone();

        NailFix.Smooth(image, plan, 8f);

        for (var i = 0; i < n * n; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                if (islands[i] < 0)
                    Assert.Equal(before[c][i], image[c][i]); // the gutter isn't written
                else
                    Assert.InRange(image[c][i], tones[islands[i]][c] - 1e-4f, tones[islands[i]][c] + 1e-4f);
            }
        }
    }

    [Fact]
    public void The_fix_is_on_by_default_only_on_the_g9_route()
    {
        Assert.True(ConvertJob.NailFixByDefault("g9"));
        Assert.True(ConvertJob.NailFixByDefault("G9"));
        Assert.All(RouteRegistry.TileTables.Select(t => t.RouteId).Where(r => r != "g9"), r => Assert.False(ConvertJob.NailFixByDefault(r)));

        // A v4 job that doesn't name nailFix writes the same bytes as one with the fix off, not as one with it on.
        var library = Library();
        var unset = JobRunner.Run(Job(library, _temp.File("out-unset"), p => p.Remove("nailFix")), _temp.Path);
        var off = JobRunner.Run(Job(library, _temp.File("out-off"), p => p["nailFix"] = false), _temp.Path);
        var on = JobRunner.Run(Job(library, _temp.File("out-on")), _temp.Path);
        static List<string> Names(JobResult r) => r.Files.Where(f => !f.Path.EndsWith(".json", StringComparison.Ordinal)).Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Equal(Names(off), Names(unset));
        Assert.NotEqual(Names(on), Names(unset));
    }

    [Fact]
    public void Point_to_triangle_distance_matches_brute_force()
    {
        float[] triangle = [0, 0, 0, 2, 0, 0, 0, 2, 0];
        var random = new Random(3);
        for (var k = 0; k < 200; k++)
        {
            double px = random.NextDouble() * 6 - 2, py = random.NextDouble() * 6 - 2, pz = random.NextDouble() * 2 - 1;
            var best = double.MaxValue;
            for (var a = 0; a <= 400; a++)
            {
                for (var b = 0; a + b <= 400; b++)
                {
                    double x = 2.0 * a / 400, y = 2.0 * b / 400;
                    best = Math.Min(best, (x - px) * (x - px) + (y - py) * (y - py) + pz * pz);
                }
            }
            // The grid's nearest point is never nearer than the exact one, and at most half a step away.
            Assert.InRange(Math.Sqrt(best) - Math.Sqrt(NailFix.DistanceSquared(triangle, 0, px, py, pz)), -1e-9, 0.005);
        }
    }

    // ---- the convert job ----

    private JobFile Job(SyntheticSkinLibrary library, string output, Action<JsonObject>? edit = null)
    {
        var folder = _temp.File("skin");
        Directory.CreateDirectory(folder);
        var files = new List<string>();
        var maps = SkinMaps();
        foreach (var type in maps.Types)
        {
            foreach (var (name, image) in maps.Of(type))
            {
                var path = Path.Combine(folder, $"skin_{name}_{type}.png");
                if (!File.Exists(path))
                    ImageIO.SavePng(image, path, 16);
                files.Add(path);
            }
        }
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = files,
            Output = output,
            Seed = 7,
            Parameters = new JsonObject
            {
                ["route"] = "v4",
                ["maps"] = string.Join(",", maps.Types.SelectMany(t => maps.Of(t).Keys)),
                ["types"] = string.Join(",", maps.Types.SelectMany(t => maps.Of(t).Keys.Select(_ => t.ToString().ToLowerInvariant()))),
                ["daz"] = library.Root,
                ["resolution"] = Resolution,
                ["tiles"] = "limbs",
                ["review"] = false,
                ["nailFix"] = true,
            },
        };
        edit?.Invoke(job.Parameters);
        return job;
    }

    [Fact]
    public void Convert_job_runs_the_fix_from_its_parameters_repeatably_and_switches_it_off()
    {
        var library = Library();
        var a = JobRunner.Run(Job(library, _temp.File("out-a")), _temp.Path);
        var b = JobRunner.Run(Job(library, _temp.File("out-b")), _temp.Path);
        var off = JobRunner.Run(Job(library, _temp.File("out-off"), p => p["nailFix"] = false), _temp.Path);

        // Same job and seed, same bytes.
        Assert.Equal(a.Files.Count, b.Files.Count);
        foreach (var (fa, fb) in a.Files.Zip(b.Files).Where(p => !p.First.Path.EndsWith(".json", StringComparison.Ordinal)))
        {
            Assert.Equal(Path.GetFileName(fa.Path), Path.GetFileName(fb.Path));
            Assert.Equal(File.ReadAllBytes(fa.Path), File.ReadAllBytes(fb.Path));
        }
        var report = File.ReadAllText(a.Files.Single(f => f.Path.EndsWith(".txt", StringComparison.Ordinal)).Path);
        Assert.Contains("fingernail fix: on", report);
        Assert.Contains("fingertip nail area", report);
        Assert.DoesNotContain("fingernail fix", File.ReadAllText(off.Files.Single(f => f.Path.EndsWith(".txt", StringComparison.Ordinal)).Path));

        static PlanarImage Diffuse(JobResult r) => ImageIO.Load(r.Files.Single(f => Path.GetFileName(f.Path).StartsWith("converted_limbs_D_", StringComparison.Ordinal)).Path).Image;
        var nails = NailTexels(Source(library));
        var fixedImage = Diffuse(a);
        var asConverted = Diffuse(off);
        var inside = Inside(nails, 8).First();
        Assert.InRange(fixedImage[0][inside], Nail[0] - 0.02f, Nail[0] + 0.02f);
        Assert.InRange(asConverted[0][inside], Gutter[0] - 0.05f, Gutter[0] + 0.05f);
    }

    [Theory]
    [InlineData("nailFix", "maybe", "true or false")]
    [InlineData("nailSmoothing", "-1", "nailSmoothing")]
    [InlineData("nailSmoothing", "1000", "nailSmoothing")]
    public void Convert_job_validates_the_fix_parameters(string name, string value, string message)
    {
        var job = Job(Library(), _temp.File("out"), p => p[name] = value);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(message, e.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reports synchronously (unlike <see cref="Progress{T}"/>), so the test can cancel at a step.</summary>
    private sealed class CancelAt(string step, CancellationTokenSource cancel) : IProgress<JobProgress>
    {
        public List<string> Steps { get; } = [];

        public void Report(JobProgress value)
        {
            Steps.Add(value.Step);
            if (value.Step.StartsWith(step, StringComparison.Ordinal))
                cancel.Cancel();
        }
    }

    [Fact]
    public void A_cancelled_convert_job_stops_in_the_conversion_and_leaves_no_outputs()
    {
        var library = Library();
        using var cancel = new CancellationTokenSource();
        var progress = new CancelAt("Converting the tiles", cancel);
        var output = _temp.File("out-cancel");

        Assert.ThrowsAny<OperationCanceledException>(() => JobRunner.Run(Job(library, output), _temp.Path, null, progress, cancel.Token));

        // The conversion saw the cancel itself: no tile was finished.
        Assert.DoesNotContain(progress.Steps, s => s.StartsWith("Converted ", StringComparison.Ordinal));
        Assert.False(Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any());
    }
}
