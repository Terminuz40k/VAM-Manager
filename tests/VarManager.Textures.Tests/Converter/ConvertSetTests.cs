using System.Text;
using System.Text.Json.Nodes;
using VarManager.Fixtures;
using VarManager.Textures.Cli;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-13 bulk set job: classes, the plan, and the convert job's <c>classes</c> on the synthetic V4
/// library (no DAZ content, no skins): every file in the set report with its class and result, the
/// make-up faces and lip maps as their own sets named after their files, the same bytes as a plain
/// conversion, same job same bytes, and old jobs unchanged.
/// </summary>
public class ConvertSetTests : IDisposable
{
    private static readonly TileTable V4 = RouteRegistry.TilesFor("v4")!;
    private static readonly TileTable G3 = RouteRegistry.TilesFor("g3")!;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // ---- classes ----

    [Theory]
    [InlineData("diffuse:face", "diffuse:face")]
    [InlineData(" MAKEUP : Face ", "makeup:face")]
    [InlineData("lips:face", "lips:face")]
    [InlineData("bump:torso", "bump:torso")]
    [InlineData("eyes", "eyes")]
    [InlineData("Skip", "skip")]
    public void A_class_reads_and_writes_as_kind_and_map(string text, string written)
    {
        Assert.Equal(written, SetClass.Parse(text, V4).ToString());
        Assert.Equal(SetClass.Parse(written, V4), SetClass.Parse(text, V4));
    }

    [Theory]
    [InlineData("face", "unknown class")]
    [InlineData("diffuse", "needs a map")]
    [InlineData("eyes:face", "takes no map")]
    [InlineData("diffuse:head", "has no head map")]
    [InlineData("3", "unknown class")]
    public void A_bad_class_says_what_is_wrong(string text, string message)
    {
        var e = Assert.Throws<FormatException>(() => SetClass.Parse(text, V4));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Every_class_of_a_route_is_listed_for_the_picker()
    {
        var all = SetClass.All(G3);
        Assert.Contains(new SetClass(SetKind.Makeup, "head"), all);
        Assert.Contains(new SetClass(SetKind.Bump, "legs"), all);
        Assert.Equal(SetClass.Skip, all[^1]);
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    private static List<SetImage> Named(params string[] names) => names.Select(n => new SetImage(n + ".jpg", n, null)).ToList();

    [Fact]
    public void Names_class_a_V4_set_with_makeups_lips_eyes_bump_and_specular()
    {
        var images = Named("skin_FACE", "skin_FACE_MU1", "skin_Face_MakeUp_2", "skin_FACE_Lips1", "skin_LIPS_2", "skin_EYES_Blue", "skin_Iris_Green",
            "skin_TEETH", "skin_TORSO", "skin_LIMBS", "skin_TORSO_Bump", "skin_FACE_S", "skin_TORSO_S", "skin_LIMBS_S", "skin_FACE_Eye_Shadow",
            "skin_FACE_Red", "skin_Eye_Lashes", "skin_FACE_SSS", "readme_banner");

        var c = SetClassifier.Classify(V4, images).ToDictionary(x => x.Image.Name, x => x.Class.ToString());

        Assert.Equal("diffuse:face", c["skin_FACE"]);
        Assert.Equal("makeup:face", c["skin_FACE_MU1"]);
        Assert.Equal("makeup:face", c["skin_Face_MakeUp_2"]);
        Assert.Equal("lips:face", c["skin_FACE_Lips1"]);
        Assert.Equal("lips:face", c["skin_LIPS_2"]);
        Assert.Equal("eyes", c["skin_EYES_Blue"]);
        Assert.Equal("eyes", c["skin_Iris_Green"]);
        Assert.Equal("skip", c["skin_TEETH"]);
        Assert.Equal("diffuse:torso", c["skin_TORSO"]);
        Assert.Equal("diffuse:limbs", c["skin_LIMBS"]);
        Assert.Equal("bump:torso", c["skin_TORSO_Bump"]);
        Assert.Equal("specular:face", c["skin_FACE_S"]);
        Assert.Equal("makeup:face", c["skin_FACE_Eye_Shadow"]);
        Assert.Equal("makeup:face", c["skin_FACE_Red"]); // a second plain face: the shorter name is the plain one
        Assert.Equal("skip", c["skin_Eye_Lashes"]);
        Assert.Equal("skip", c["skin_FACE_SSS"]);
        Assert.Equal("skip", c["readme_banner"]); // no map named, no image read
    }

    [Fact]
    public void Layout_classes_unnamed_lip_eye_and_make_up_images()
    {
        var face = SyntheticSkinLibrary.Ramp(256, 0.2f);
        var torso = SyntheticSkinLibrary.Ramp(256, 0.5f);
        // Some texture on the faces so their layouts differ from the torso's.
        for (var i = 0; i < face.PixelCount; i++)
            face[2][i] = 0.2f + 0.5f * MathF.Sin(i % 256 / 9f) * MathF.Cos(i / 256 / 13f);
        SetImage Image(string name, PlanarImage image) => new(name, name, SetImageStats.Measure(image));

        var c = SetClassifier.Classify(V4,
        [
            Image("skin_FACE", face), Image("skin_TORSO", torso),
            Image("img_01", SetSyntheticExtras.Lips(face, 0)),
            Image("img_02", SetSyntheticExtras.Eyes(256, 1)),
            Image("img_03", SetSyntheticExtras.Makeup(face, 2)),
            Image("img_04", new PlanarImage(256, 256, 3)), // all black: nothing
        ]);

        Assert.Equal(["diffuse:face", "diffuse:torso", "lips:face", "eyes", "makeup:face", "skip"], c.Select(x => x.Class.ToString()));
        Assert.All(c.Skip(2).Take(3), x => Assert.StartsWith("layout", x.Reason));
        // A face image that is black but for a small area is a lip map, whatever its name says.
        var named = SetClassifier.Classify(V4, [Image("skin_FACE", face), Image("skin_FACE_2", SetSyntheticExtras.Lips(face, 1))]);
        Assert.Equal("lips:face", named[1].Class.ToString());
    }

    [Fact]
    public void The_common_name_of_a_set_is_the_word_start_its_plain_images_share()
    {
        Assert.Equal("skin", SetClassifier.CommonName(["skin_FACE", "skin_TORSO", "skin_LIMBS"]));
        Assert.Equal("X2_Skin", SetClassifier.CommonName(["X2_SkinArms00", "X2_SkinBody00", "X2_SkinHead00"]));
        Assert.Equal("skin", SetClassifier.CommonName(["skin_FACE"]));
        Assert.Null(SetClassifier.CommonName(["Face", "Torso"]));
        Assert.Null(SetClassifier.CommonName([]));
    }

    // ---- the plan ----

    [Fact]
    public void The_plan_converts_the_base_set_and_each_makeup_and_lip_map_on_the_tiles_that_read_its_map()
    {
        string[] stems = ["skin_FACE", "skin_TORSO", "skin_LIMBS", "skin_FACE_MU1", "skin_FACE_Lips1", "skin_EYES", "skin_TEETH", "skin_TORSO_Bump", "skin_FACE_S"];
        var classes = new[] { "diffuse:face", "diffuse:torso", "diffuse:limbs", "makeup:face", "lips:face", "eyes", "skip", "bump:torso", "specular:face" }
            .Select(t => SetClass.Parse(t, V4)).ToList();

        var plan = SetPlan.Build(V4, classes, stems, ConversionOptions.FigureTiles, "skin");

        Assert.Equal(["skin", "skin_FACE_MU1", "skin_FACE_Lips1"], plan.Parts.Select(p => p.Name));
        Assert.Equal([0, 1, 2, 7], plan.Parts[0].Inputs.Select(i => i.Input));
        Assert.Equal(["face"], plan.Parts[1].Tiles.Select(t => t.Name)); // the V4 face tile reads only the face map
        Assert.Equal([3, 1, 2], plan.Parts[1].Inputs.Select(i => i.Input)); // its own image, then the other plain maps a graft may read
        Assert.Null(plan.Skipped[5]); // the eye map converts on its own (T11-11), named after its file
        Assert.Equal(("skin_EYES", 5), (plan.Eyes.Single().Name, plan.Eyes.Single().Input));
        Assert.Empty(plan.Eyes.Single().SkinInputs); // V4 paints the lacrimals on its eye map
        Assert.Equal(4, plan.Count);
        Assert.NotNull(plan.Skipped[6]);
        Assert.Contains("no specular image for limbs, torso", plan.Skipped[8]); // specular needs every converted map
        Assert.Null(plan.Skipped[7]);

        // On g3 the head map is read by the face tile and the torso tile (the ears): a head make-up
        // converts both, reading the plain body image for the torso.
        var g3 = SetPlan.Build(G3, new[] { "diffuse:head", "diffuse:body", "makeup:head" }.Select(t => SetClass.Parse(t, G3)).ToList(),
            ["a_Head", "a_Body", "a_Head_MU"], ConversionOptions.FigureTiles, "a");
        Assert.Equal(["face", "torso"], g3.Parts[1].Tiles.Select(t => t.Name));
        Assert.Equal([2, 1], g3.Parts[1].Inputs.Select(i => i.Input));
    }

    [Fact]
    public void Two_plain_images_of_one_map_and_variant_names_that_meet_are_handled()
    {
        var twice = new[] { "diffuse:face", "diffuse:face" }.Select(t => SetClass.Parse(t, V4)).ToList();
        var e = Assert.Throws<ArgumentException>(() => SetPlan.Build(V4, twice, ["a_Face", "a_Face_2"], ConversionOptions.FigureTiles, "x"));
        Assert.Contains("class one of them as makeup", e.Message);

        var same = new[] { "diffuse:face", "makeup:face", "makeup:face" }.Select(t => SetClass.Parse(t, V4)).ToList();
        var plan = SetPlan.Build(V4, same, ["skin_FACE", "skin_FACE_MU", "skin FACE MU"], ConversionOptions.FigureTiles, "skin_FACE_MU");
        Assert.Equal(["skin_FACE_MU", "skin_FACE_MU_2", "skin-FACE-MU"], plan.Parts.Select(p => p.Name));
    }

    // ---- the job ----

    private SyntheticSkinLibrary Library() => new(_temp.File("daz"));

    /// <summary>The synthetic skin plus two make-up faces, a lip map, an eye map, teeth and a torso bump map.</summary>
    private List<string> Set()
    {
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("set")).ToList();
        var face = ImageIO.Load(skin[0]).Image;
        void Save(string name, PlanarImage image)
        {
            var path = _temp.File(Path.Combine("set", name));
            ImageIO.SavePng(image, path, 16);
            skin.Add(path);
        }
        Save("skin_FACE_MU1.png", SetSyntheticExtras.Makeup(face, 0));
        Save("skin_FACE_MU2.png", SetSyntheticExtras.Makeup(face, 1));
        Save("skin_LIPS_Red.png", SetSyntheticExtras.Lips(face, 0));
        Save("skin_EYES_Blue.png", SetSyntheticExtras.Eyes(64, 1));
        Save("skin_TEETH.png", SyntheticSkinLibrary.Ramp(64, 0.95f));
        Save("skin_TORSO_Bump.png", SyntheticSkinLibrary.Ramp(64, 0.5f));
        return skin;
    }

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> inputs, string output, Action<JsonObject> edit)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = output,
            Parameters = new JsonObject { ["route"] = "v4", ["daz"] = library.Root, ["resolution"] = 64, ["cache"] = "cache" },
        };
        edit(job.Parameters);
        return job;
    }

    private static Dictionary<string, byte[]> ByStem(JobResult result) =>
        result.Files.Where(f => f.Path.EndsWith(".png", StringComparison.Ordinal) || f.Path.EndsWith(".txt", StringComparison.Ordinal))
            .ToDictionary(f => Stem(f.Path), f => File.ReadAllBytes(f.Path));

    private static string Stem(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name[..name.LastIndexOf('_')];
    }

    [Fact]
    public void A_set_job_converts_the_whole_set_in_one_run_and_reports_every_file()
    {
        var library = Library();
        var set = Set();
        // Every class left to the classifier: empty entries.
        var job = Job(library, set, _temp.File("out"), p => p["classes"] = new string(',', set.Count - 1));

        var files = ByStem(JobRunner.Run(job, _temp.Path));

        // The base set (named after the plain images), and one set per make-up face and lip map, named after its file.
        foreach (var stem in new[] { "skin_face_D", "skin_face_N", "skin_torso_D", "skin_torso_N", "skin_limbs_D", "skin_limbs_N", "skin_review", "skin_report",
                     "skin_FACE_MU1_face_D", "skin_FACE_MU2_face_D", "skin_LIPS_Red_face_D", "skin_set", "skin_set_review" })
            Assert.True(files.ContainsKey(stem), $"{stem} is missing; wrote {string.Join(", ", files.Keys.Order())}");
        // A variant writes only the tiles that read its map, diffuse only.
        Assert.DoesNotContain(files.Keys, k => k.StartsWith("skin_FACE_MU1_torso", StringComparison.Ordinal) || k.StartsWith("skin_FACE_MU1_face_N", StringComparison.Ordinal));
        Assert.DoesNotContain(files.Keys, k => k.Contains("TEETH", StringComparison.Ordinal));
        // The eye map converts on its own into VaM's eye layout, named after its file (T11-11).
        foreach (var stem in new[] { "skin_EYES_Blue_eyes_D", "skin_EYES_Blue_eyes_review", "skin_EYES_Blue_eyes_report" })
            Assert.True(files.ContainsKey(stem), $"{stem} is missing; wrote {string.Join(", ", files.Keys.Order())}");
        Assert.NotEqual(files["skin_face_D"], files["skin_FACE_MU1_face_D"]);
        Assert.NotEqual(files["skin_FACE_MU1_face_D"], files["skin_FACE_MU2_face_D"]);

        // The log: every file, its class and its result.
        var log = Encoding.UTF8.GetString(files["skin_set"]);
        foreach (var file in set)
            Assert.Contains(Path.GetFileName(file), log);
        Assert.Contains("class:  makeup:face", log);
        Assert.Contains("class:  lips:face", log);
        Assert.Contains("class:  bump:torso", log);
        Assert.Contains("result: converted: skin_FACE_MU2, tiles face (diffuse)", log);
        Assert.Contains("result: converted: skin, tiles torso (bump, written as the normal map)", log);
        Assert.Contains("result: converted: skin_EYES_Blue, the eye map", log);
        Assert.Contains("result: skipped: name (TEETH)", log);
        Assert.Contains("8 of 9 file(s) converted", log);

        // A make-up set's face is the plain conversion of that image: the same bytes as a convert job of it.
        var plain = ByStem(JobRunner.Run(Job(library, [set[3], set[1], set[2]], _temp.File("plain"), p => p["maps"] = "face,torso,limbs"), _temp.Path));
        Assert.Equal(plain["converted_face_D"], files["skin_FACE_MU1_face_D"]);
        // The sets shared the cached correspondence: one file per tile, and one for the eye map.
        Assert.Equal(4, Directory.GetFiles(_temp.File("cache"), "corr-*.bin").Length);

        // Same job, same bytes.
        var again = ByStem(JobRunner.Run(Job(library, set, _temp.File("again"), p => p["classes"] = new string(',', set.Count - 1)), _temp.Path));
        Assert.Equal(files.Keys.Order(), again.Keys.Order());
        foreach (var (stem, bytes) in files)
            Assert.Equal(bytes, again[stem]);
    }

    [Fact]
    public void A_set_jobs_folder_arrives_in_the_Skin_Builder_tray_as_one_set_with_each_maps_kind()
    {
        // T13-2: the tray reads the set report this job writes; the job copy marks it a set.
        var library = Library();
        var set = Set();
        var output = _temp.File("tray");
        JobRunner.Run(Job(library, set, output, p => p["classes"] = new string(',', set.Count - 1)), _temp.Path);

        var gathered = VarManager.Core.SkinBuilder.SkinTrayGather.FromFolder(output)!;

        Assert.True(gathered.IsSet);
        Assert.Equal(VarManager.Core.SkinBuilder.SkinTrayTools.SetJob, gathered.Tool);
        Assert.Equal("skin", gathered.Source);
        var kinds = gathered.Items.ToDictionary(i => Stem(i.Path), i => i.Kind);
        Assert.Equal("face-diffuse", kinds["skin_face_D"]);
        Assert.Equal("torso-normal", kinds["skin_torso_N"]);
        Assert.Equal("limbs-diffuse", kinds["skin_limbs_D"]);
        Assert.Equal("makeup-face", kinds["skin_FACE_MU1_face_D"]);
        Assert.Equal("makeup-face", kinds["skin_FACE_MU2_face_D"]);
        Assert.Equal("lip-map", kinds["skin_LIPS_Red_face_D"]);
        Assert.Equal("eye", kinds["skin_EYES_Blue_eyes_D"]);
        foreach (var (stem, kind) in kinds.Where(k => k.Key.EndsWith("_face_detail", StringComparison.Ordinal)))
            Assert.Equal(stem.Contains("LIPS", StringComparison.Ordinal) ? "lip-detail" : "makeup-detail", kind);
        // No review sheet, alpha preview or report reaches the tray.
        Assert.DoesNotContain(kinds.Keys, k => k.Contains("review", StringComparison.Ordinal));
    }

    [Fact]
    public void Classes_given_in_the_job_win_over_the_classifier()
    {
        var library = Library();
        var set = Set();
        // MU2 as skipped, the lip map as a make-up face, the rest automatic.
        var classes = set.Select(f => Path.GetFileNameWithoutExtension(f) switch
        {
            "skin_FACE_MU2" => "skip",
            "skin_LIPS_Red" => "makeup:face",
            _ => "",
        });
        var files = ByStem(JobRunner.Run(Job(library, set, _temp.File("out"), p => { p["classes"] = string.Join(",", classes); p["name"] = "Look"; }), _temp.Path));

        Assert.DoesNotContain(files.Keys, k => k.StartsWith("skin_FACE_MU2", StringComparison.Ordinal));
        var log = Encoding.UTF8.GetString(files["Look_set"]);
        Assert.Contains("class:  makeup:face (given in the job)", log);
        Assert.Contains("result: skipped: given in the job", log);
        Assert.True(files.ContainsKey("Look_face_D"));
    }

    [Theory]
    [InlineData("maps", "replaces")]
    [InlineData("classes-count", "entries")]
    [InlineData("bad-class", "unknown class")]
    [InlineData("two-plain", "class one of them as makeup")]
    public void A_bad_set_job_is_refused_before_anything_is_written(string what, string message)
    {
        var library = Library();
        var set = Set().Take(3).ToList();
        var job = Job(library, set, _temp.File("out"), p =>
        {
            p["classes"] = what switch
            {
                "classes-count" => ",",
                "bad-class" => "diffuse:face,face,",
                "two-plain" => "diffuse:face,diffuse:face,",
                _ => ",,",
            };
            if (what == "maps")
                p["maps"] = "face,torso,limbs";
        });

        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(message, e.Message);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out")).Any());
    }

    [Fact]
    public void A_convert_job_without_classes_writes_what_it_wrote_before()
    {
        // The base set of a set job and a plain convert job of the same three images: the same tiles.
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var plain = ByStem(JobRunner.Run(Job(library, skin, _temp.File("plain"), p => p["maps"] = "face,torso,limbs"), _temp.Path));
        var asSet = ByStem(JobRunner.Run(Job(library, skin, _temp.File("set"), p => { p["classes"] = ",,"; p["name"] = "converted"; }), _temp.Path));

        Assert.Equal(["converted_face_D", "converted_limbs_D", "converted_report", "converted_review", "converted_torso_D"], plain.Keys.Order(StringComparer.Ordinal));
        foreach (var tile in new[] { "face_D", "torso_D", "limbs_D" })
            Assert.Equal(plain[$"converted_{tile}"], asSet[$"converted_{tile}"]);
        Assert.DoesNotContain("set job", Encoding.UTF8.GetString(plain["converted_report"]));
    }
}

/// <summary>vmtex convert-set (T11-13): folders, a package, --class, --save and the saved job.</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class ConvertSetCliTests : IDisposable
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
    public void Convert_set_prints_the_classes_takes_corrections_and_saves_a_job_that_runs_again()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File(Path.Combine("set", "maps"))); // in a subfolder: folders are read whole
        var face = ImageIO.Load(skin[0]).Image;
        ImageIO.SavePng(SetSyntheticExtras.Makeup(face, 0), _temp.File(Path.Combine("set", "skin_FACE_MU1.png")), 16);
        ImageIO.SavePng(SetSyntheticExtras.Eyes(64, 0), _temp.File(Path.Combine("set", "skin_EYES.png")), 16);
        string[] common = ["convert-set", _temp.File("set"), "--route", "v4", "--daz", library.Root, "--res", "64"];

        var dry = Main(common);
        Assert.True(dry.Code == 0, dry.Out + dry.Error);
        Assert.Contains("makeup:face", dry.Out);
        Assert.Contains("eyes", dry.Out);
        Assert.Contains("skin_FACE_MU1: tiles face", dry.Out);
        Assert.Contains("skin_EYES: the eye map skin_EYES, into VaM's eye layout", dry.Out);
        Assert.False(Directory.Exists(_temp.File("out")));

        var run = Main([.. common, "--class", "skin_FACE_MU1.png=skip", "--out", _temp.File("out"), "--confirm", "--save", _temp.File("job.json")]);
        Assert.True(run.Code == 0, run.Out + run.Error);
        Assert.Contains("skip             (--class; found makeup:face", run.Out);
        Assert.Contains("skin_set_", run.Out);
        Assert.Empty(Directory.GetFiles(_temp.File("out"), "skin_FACE_MU1_*"));
        var job = JobFile.Load(_temp.File("job.json"));
        var parameters = new JobParameters(job.Parameters);
        Assert.Equal("skin", parameters.GetString("name", null));
        Assert.Equal(job.Inputs.Count, parameters.GetString("classes", null)!.Split(',').Length);
        Assert.DoesNotContain(parameters.GetString("classes", null)!.Split(','), c => c.Length == 0); // every class written out
        Assert.Equal(0, Main("run", _temp.File("job.json")).Code);

        // T11-11: the eye options go into the saved job; the per-file switch names the eye map.
        var eyes = Main([.. common, "--class", "skin_FACE_MU1.png=skip", "--eye-res", "64", "--sclera", "skin_EYES=off", "--sclera-fill", "transparent",
            "--sclera-color", "#c0c0c0", "--out", _temp.File("out-eyes"), "--save", _temp.File("eyes.json")]);
        Assert.True(eyes.Code == 0, eyes.Out + eyes.Error);
        var eyeFile = JobFile.Load(_temp.File("eyes.json"));
        var eyeJob = new JobParameters(eyeFile.Parameters);
        Assert.Equal(64, eyeJob.GetInt("eyeResolution", 0));
        Assert.Equal("transparent", eyeJob.GetString("scleraFill", null));
        Assert.Equal("#c0c0c0", eyeJob.GetString("scleraColor", null));
        var eyeIndex = eyeFile.Inputs.FindIndex(i => i.EndsWith("skin_EYES.png", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("off", eyeJob.GetString("sclera", null)!.Split(',')[eyeIndex]);
        Assert.Equal(Program.ExitError, Main([.. common, "--sclera", "skin_EYES=maybe", "--save", _temp.File("bad.json")]).Code);
        Assert.Equal(Program.ExitError, Main([.. common, "--sclera", "nothing=off", "--save", _temp.File("bad.json")]).Code);

        // T11-14: the make-up detail options go into the saved job.
        var mu = Main([.. common, "--makeup-threshold", "7", "--makeup-close", "3", "--makeup-feather", "20", "--out", _temp.File("out-mu"), "--save", _temp.File("mu.json")]);
        Assert.True(mu.Code == 0, mu.Out + mu.Error);
        var muJob = new JobParameters(JobFile.Load(_temp.File("mu.json")).Parameters);
        Assert.Equal(7, muJob.GetDouble("makeupThreshold", 0));
        Assert.Equal(3, muJob.GetDouble("makeupClose", 0));
        Assert.Equal(20, muJob.GetDouble("makeupFeather", 0));
        Assert.True(muJob.GetBool("makeupDetail", true));
        Assert.Equal(0, Main([.. common, "--no-makeup-detail", "--out", _temp.File("out-mu"), "--save", _temp.File("nomu.json")]).Code);
        Assert.False(new JobParameters(JobFile.Load(_temp.File("nomu.json")).Parameters).GetBool("makeupDetail", true));

        Assert.Equal(Program.ExitError, Main([.. common, "--class", "nothing.png=skip"]).Code);
        Assert.Equal(Program.ExitError, Main([.. common, "--class", "skin_EYES=diffuse:head"]).Code);
    }

    [Fact]
    public void Convert_set_reads_a_package_without_changing_it()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("loose"));
        var builder = new VarBuilder("Someone", "SkinSet", 1);
        foreach (var file in skin)
            builder.AddFile("Custom/Atom/Person/Textures/SkinSet/" + Path.GetFileName(file), File.ReadAllBytes(file));
        builder.AddFile("Custom/Atom/Person/Appearance/SkinSet/look.vap", "{}");
        builder.AddFile("Custom/Atom/Person/Appearance/SkinSet/look.jpg", VarBuilder.TinyJpeg); // a preset's thumbnail: not part of the set
        var var = builder.Build(_temp.File("packages"));
        var before = File.ReadAllBytes(var);

        Assert.Equal(3, SetSources.Collect([var]).Count);
        var run = Main("convert-set", var, "--route", "v4", "--daz", library.Root, "--res", "64", "--out", _temp.File("out"), "--confirm");

        Assert.True(run.Code == 0, run.Out + run.Error);
        Assert.Matches(@"skin_FACE_[0-9a-f]{6}\.png", run.Out);
        Assert.Contains("3 of 3 file(s) converted", run.Out);
        Assert.Equal(before, File.ReadAllBytes(var));
    }
}
