using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-11 eye surfaces on the synthetic V4 library (no DAZ content): an Irises and a Sclera quad, laid
/// out differently in VaM's eye map and in the source's. The eye map lands where the layouts say, the
/// "convert sclera" switch keeps the iris half only (neutral or transparent sclera), the job writes
/// the eye map beside the skin without changing the skin's bytes, and the same job gives the same bytes.
/// </summary>
public class EyeConverterTests : IDisposable
{
    private const int Res = 64;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private SyntheticSkinLibrary Library() => new(_temp.File("daz"));

    private static ConverterSource V4(SyntheticSkinLibrary library) => ConverterSource.FromScan(DazLibraryScanner.Scan(library.Root), "v4");

    /// <summary>The texel of VaM's eye map whose centre is nearest (u, v).</summary>
    private static int Texel(double u, double v) => (int)Math.Floor((1 - v) * Res) * Res + (int)Math.Floor(u * Res);

    private static (double U, double V) Centre(int texel) => ((texel % Res + 0.5) / Res, 1 - (texel / Res + 0.5) / Res);

    [Fact]
    public void Every_route_has_eye_surfaces_and_vam_has_an_eye_map_outside_the_skin_tiles()
    {
        var eyes = VamTileTable.Default.Eyes!;
        Assert.Equal(["Irises", "Pupils", "Sclera", "Cornea", "Lacrimals"], eyes.MaterialGroups);
        Assert.Equal(["Irises", "Pupils"], VamTileTable.Default.IrisGroups);
        Assert.DoesNotContain(VamTileTable.Default.Tiles, t => t.Name == eyes.Name);
        Assert.DoesNotContain(ConversionOptions.FigureTiles, t => t.Name == eyes.Name);

        foreach (var table in RouteRegistry.TileTables)
        {
            var surfaces = table.Eyes;
            Assert.True(surfaces is not null, $"route {table.RouteId} has no eye section");
            Assert.Equal(table.RouteId, surfaces!.Table.RouteId);
            Assert.NotEmpty(surfaces.ImageMaps);
            // The skin's own tables are untouched: no eye surface in them.
            Assert.DoesNotContain(table.Maps.SelectMany(m => m.FigureGroups), g => eyes.MaterialGroups.Contains(g));
        }
        // Hop A routes paint every G2F eye surface; the G3 kit sends the lacrimals to the head map's eye socket.
        foreach (var id in new[] { "g2f", "v4", "g3" })
        {
            var table = RouteRegistry.TilesFor(id)!.Eyes!.Table;
            foreach (var group in eyes.MaterialGroups)
                Assert.True(table.MapForFigureGroup(group) is not null, $"route {id} doesn't paint {group}");
        }
        var g3 = RouteRegistry.TilesFor("g3")!.Eyes!;
        Assert.Equal("head", g3.Table.MapForFigureGroup("Lacrimals"));
        Assert.Equal(["head"], g3.SkinMaps);
        // Hop B: hop A's eye maps sit in G8 UDIM 1006 (irises, pupils, sclera) and 1007 (cornea).
        Assert.Equal("eyes", g3.Table.MapForUdim(1006));
        Assert.Equal("cornea", g3.Table.MapForUdim(1007));
        Assert.Equal("eyes", RouteRegistry.TilesFor("g81")!.Eyes!.Table.MapForUdim(1007));
        Assert.Equal("eyes", RouteRegistry.TilesFor("g9")!.Eyes!.Table.MapForFigureGroup("Irises"));
        Assert.Equal("head", RouteRegistry.TilesFor("g9")!.Eyes!.Table.MapForFigureGroup("EyeSocket"));
    }

    [Theory]
    [InlineData(""" "eyes": { "maps": [ { "map": "e", "figureGroups": [ "Irises" ] } ] } """, "imageMaps")]
    [InlineData(""" "eyes": { "maps": [ { "map": "e", "figureGroups": [ "Irises" ] } ], "imageMaps": [ "x" ] } """, "image map x")]
    [InlineData(""" "eyes": { "maps": [], "imageMaps": [ "e" ] } """, "names no map")]
    [InlineData(""" "eyes": { "maps": [ { "map": "e", "figureGroups": [ "Irises" ] }, { "map": "f", "figureGroups": [ "irises" ] } ], "imageMaps": [ "e" ] } """, "Irises")]
    [InlineData(""" "eyes": { "maps": [ { "map": "e" } ], "imageMaps": [ "e" ], "image": 1 } """, "unknown property \"image\"")]
    public void A_bad_eye_section_is_refused_with_a_clear_message(string eyes, string expected)
    {
        var json = """{ "schemaVersion": 1, "routes": [ { "id": "x", "maps": [ { "map": "a", "figureGroups": [ "Face" ] } ], """ + eyes + " } ] }";
        var ex = Assert.Throws<InvalidDataException>(() => RouteRegistry.ParseTileTables(json));
        Assert.Contains("route x, eyes", ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void The_eye_map_lands_where_the_layouts_say_and_the_same_inputs_give_the_same_bytes()
    {
        var library = Library();
        var source = V4(library);
        var eyes = SyntheticSkinLibrary.EyeMap(Res);
        var before = eyes.Clone();

        var result = EyeConverter.Convert(source, eyes, null, new EyeOptions { Resolution = Res });

        Assert.Equal(Res, result.Image.Width);
        Assert.Equal(3, result.Image.Channels);
        Assert.Equal(eyes[0], before[0]); // the caller's image is never changed
        // Each texel of the iris quad reads its own place in the source's iris quad.
        var iris = SyntheticSkinLibrary.IrisBase;
        foreach (var (fu, fv) in new[] { (0.5, 0.5), (0.25, 0.7), (0.8, 0.2) })
        {
            var i = Texel(iris.U + fu * iris.Span, iris.V + fv * iris.Span);
            var (u, v) = Centre(i);
            Assert.Equal(0.8f, result.Image[0][i], 0.01f);
            Assert.Equal((u - iris.U) / iris.Span, result.Image[1][i], 0.01);
            Assert.Equal((v - iris.V) / iris.Span, result.Image[2][i], 0.01);
            Assert.Equal(0, result.Map[i]);
        }
        var sclera = SyntheticSkinLibrary.ScleraBase;
        var s = Texel(sclera.U + sclera.Span / 2, sclera.V + sclera.Span / 2);
        Assert.Equal(0.95f, result.Image[0][s], 0.01f);
        Assert.Equal(0.95f, result.Image[2][s], 0.01f);
        Assert.False(result.Coverage.Flagged, result.Coverage.ToString());
        Assert.Empty(result.Notes);

        var again = EyeConverter.Convert(source, eyes, null, new EyeOptions { Resolution = Res });
        Assert.Equal(ImageIO.EncodePng(result.Image), ImageIO.EncodePng(again.Image));
    }

    [Fact]
    public void Without_the_sclera_the_iris_half_stays_and_the_sclera_half_is_neutral_or_transparent()
    {
        var library = Library();
        var source = V4(library);
        var eyes = SyntheticSkinLibrary.EyeMap(Res);
        var full = EyeConverter.Convert(source, eyes, null, new EyeOptions { Resolution = Res });
        var neutral = EyeConverter.Convert(source, eyes, null, new EyeOptions { Resolution = Res, ConvertSclera = false });
        var transparent = EyeConverter.Convert(source, eyes, null, new EyeOptions { Resolution = Res, ConvertSclera = false, ScleraFill = ScleraFill.Transparent });

        var target = UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, VamTileTable.Default.Eyes!, Res);
        var irisTexels = EyeConverter.IrisTexels(target);
        var color = UvWire.ParseColor(EyeOptions.DefaultScleraColor)!.Value;
        Assert.Equal(4, transparent.Image.Channels);
        var irisCount = 0;
        var scleraCount = 0;
        for (var i = 0; i < irisTexels.Length; i++)
        {
            if (irisTexels[i])
            {
                // The iris half is the full conversion's, bit for bit.
                irisCount++;
                for (var c = 0; c < 3; c++)
                {
                    Assert.Equal(full.Image[c][i], neutral.Image[c][i]);
                    Assert.Equal(full.Image[c][i], transparent.Image[c][i]);
                }
                Assert.Equal(1f, transparent.Image[3][i]);
            }
            else if (target.Triangle[i] >= 0)
            {
                scleraCount++;
                Assert.Equal(color.R, neutral.Image[0][i]);
                Assert.Equal(color.G, neutral.Image[1][i]);
                Assert.Equal(color.B, neutral.Image[2][i]);
                Assert.Equal(-1, neutral.Map[i]);
            }
        }
        Assert.True(irisCount > 100 && scleraCount > 100, $"{irisCount} iris and {scleraCount} sclera texels");
        var sclera = SyntheticSkinLibrary.ScleraBase;
        Assert.Equal(0f, transparent.Image[3][Texel(sclera.U + sclera.Span / 2, sclera.V + sclera.Span / 2)]);
        Assert.Contains(neutral.Notes, n => n.Contains("isn't converted", StringComparison.Ordinal) && n.Contains("#D9D2CC", StringComparison.Ordinal));
    }

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> inputs, string output, Action<JsonObject> edit)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = output,
            Parameters = new JsonObject { ["route"] = "v4", ["daz"] = library.Root, ["resolution"] = Res, ["eyeResolution"] = Res, ["cache"] = "cache" },
        };
        edit(job.Parameters);
        return job;
    }

    private static Dictionary<string, byte[]> ByStem(JobResult result) =>
        result.Files.ToDictionary(f =>
        {
            var name = Path.GetFileNameWithoutExtension(f.Path);
            return name[..name.LastIndexOf('_')];
        }, f => File.ReadAllBytes(f.Path));

    [Fact]
    public void A_convert_job_writes_the_eye_map_beside_the_skin_and_leaves_the_skin_as_it_was()
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var eyeFile = _temp.File(Path.Combine("skin", "skin_EYES.png"));
        ImageIO.SavePng(SyntheticSkinLibrary.EyeMap(Res), eyeFile, 16);

        var plain = ByStem(JobRunner.Run(Job(library, skin, _temp.File("plain"), p => p["maps"] = "face,torso,limbs"), _temp.Path));
        var withEyes = ByStem(JobRunner.Run(Job(library, [.. skin, eyeFile], _temp.File("eyes"), p => p["maps"] = "face,torso,limbs,eyes"), _temp.Path));

        foreach (var stem in new[] { "converted_eyes_D", "converted_eyes_review", "converted_eyes_report" })
            Assert.True(withEyes.ContainsKey(stem), $"{stem} is missing; wrote {string.Join(", ", withEyes.Keys.Order())}");
        // The skin's files are the same bytes with or without the eye map (the job's own copy differs).
        foreach (var (stem, bytes) in plain.Where(f => f.Key != "job"))
            Assert.Equal(bytes, withEyes[stem]);
        Assert.Equal(plain.Count + 3, withEyes.Count);
        var report = Encoding.UTF8.GetString(withEyes["converted_eyes_report"]);
        Assert.Contains("eye map, route v4", report);
        Assert.Contains("sclera: converted", report);
        Assert.Equal(Res, ImageIO.Load(new MemoryStream(withEyes["converted_eyes_D"])).Image.Width);

        // An eye map alone converts too; same job, same bytes.
        var alone = ByStem(JobRunner.Run(Job(library, [eyeFile], _temp.File("alone"), p => p["maps"] = "eyes"), _temp.Path));
        Assert.Equal(["converted_eyes_D", "converted_eyes_report", "converted_eyes_review", "job"], alone.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(withEyes["converted_eyes_D"], alone["converted_eyes_D"]);

        // Per input "sclera" and the job's fill: the iris half only, transparent.
        var iris = ByStem(JobRunner.Run(Job(library, [eyeFile], _temp.File("iris"), p =>
        {
            p["maps"] = "eyes";
            p["sclera"] = "off";
            p["scleraFill"] = "transparent";
        }), _temp.Path));
        Assert.Contains("sclera: NOT converted", Encoding.UTF8.GetString(iris["converted_eyes_report"]));
        Assert.NotEqual(alone["converted_eyes_D"], iris["converted_eyes_D"]);
    }

    [Theory]
    [InlineData("eyes,eyes", null, "names eyes 2 times")]
    [InlineData("eyes,face", "scleraFill=blue", "scleraFill is neutral or transparent")]
    [InlineData("eyes,face", "sclera=off", "\"sclera\" has 1 entries")]
    [InlineData("eyes,face", "sclera=maybe,", "on, off or empty")]
    [InlineData("eyes,face", "scleraColor=white", "#rrggbb")]
    [InlineData("eyes,face", "eyeResolution=10", "eyeResolution 10 is out of range")]
    [InlineData("eyes,face", "variants=A,B", "can't name an eye map")]
    public void Bad_eye_parameters_are_refused(string maps, string? parameter, string expected)
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var ex = Assert.Throws<JobException>(() => JobRunner.Run(Job(library, [skin[1], skin[0]], _temp.File("out"), p =>
        {
            p["maps"] = maps;
            if (parameter is not null)
            {
                var equals = parameter.IndexOf('=');
                p[parameter[..equals]] = parameter[(equals + 1)..] is var value && int.TryParse(value, out var n) ? n : value;
            }
        }), _temp.Path));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Eye_registration_meets_pupil_edge_with_pupil_edge_and_iris_edge_with_iris_edge()
    {
        // Hop A's disc: pupil 0.075, iris from the pupil's edge to 0.233. The base layout's: a smaller
        // pupil (0.033), a gap to the iris (0.081) and a smaller iris (0.197), a little off centre.
        var a = new EyeDisc(0.25, 0.25, 0.075, 0.075, 0.233);
        var b = new EyeDisc(0.251, 0.254, 0.033, 0.081, 0.197);
        var registration = new EyeDiscRegistration("eyes", [a, a with { U = 0.75 }], [b, b with { U = 0.749 }]);

        static double Distance((double U, double V) a, double u, double v) => Math.Sqrt((a.U - u) * (a.U - u) + (a.V - v) * (a.V - v));
        Assert.Equal(0, Distance(registration.Apply(0.25, 0.25), 0.251, 0.254), 9);
        // Along +u: the pupil's edge, the middle of the iris and the iris's edge land on theirs.
        // Just inside the pupil's edge reads the base pupil's edge; just outside, the iris's inner edge
        // (the base layout's gap between them is a UV seam; the mesh has no surface there).
        Assert.Equal(0, Distance(registration.Apply(0.25 + 0.075 - 1e-12, 0.25), 0.251 + 0.033, 0.254), 9);
        Assert.Equal(0, Distance(registration.Apply(0.25 + 0.075 + 1e-12, 0.25), 0.251 + 0.081, 0.254), 9);
        Assert.Equal(0, Distance(registration.Apply(0.25 + 0.154, 0.25), 0.251 + 0.139, 0.254), 9);
        Assert.Equal(0, Distance(registration.Apply(0.25 + 0.233, 0.25), 0.251 + 0.197, 0.254), 9);
        // The second eye is its own disc.
        Assert.Equal(0, Distance(registration.Apply(0.75, 0.25 - 0.07), 0.749, 0.254 - 0.07 * 0.033 / 0.075), 9);
        // Past the iris the offset fades out: continuous at the edge, nothing moved beyond the fade.
        var justPast = registration.Apply(0.25 + 0.233 + 1e-9, 0.25);
        Assert.Equal(0, Distance(justPast, 0.251 + 0.197, 0.254), 6);
        var far = 0.25 + 0.233 * (1 + EyeDiscRegistration.FadeShare) + 1e-6; // along v, clear of the other eye
        Assert.Equal((0.25, far), registration.Apply(0.25, far));
        Assert.Equal((0.5, 0.75), registration.Apply(0.5, 0.75));
        // The radius only grows outward: no fold.
        var last = -1.0;
        for (var r = 0.0; r < 0.3; r += 0.001)
        {
            var mapped = Distance(registration.Apply(0.25 + r, 0.25), 0.251, 0.254);
            Assert.True(mapped >= last - 1e-12, $"r {r}: {mapped} after {last}");
            last = mapped;
        }
        Assert.Throws<ArgumentException>(() => new EyeDiscRegistration("eyes", [a], [b, b]));
    }
}
