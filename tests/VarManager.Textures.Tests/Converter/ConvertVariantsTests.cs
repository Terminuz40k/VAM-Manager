using System.Text.Json.Nodes;
using VarManager.Textures.Cli;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-10 "convert all": the suffixes taken from file names, how several slots combine, and the convert
/// job's <c>variants</c> on the synthetic V4 library (no DAZ content, no skins): one output set per
/// image, the shared maps byte-identical, the same bytes as a plain run of that image, and old jobs
/// unchanged.
/// </summary>
public class ConvertVariantsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // ---- suffixes and plans ----

    [Theory]
    [InlineData("Skin_Face_MakeupA.jpg|Skin_Face_MakeupB.jpg", "MakeupA|MakeupB")]
    [InlineData("Face_01.png|Face_02.png", "01|02")]
    [InlineData("Light_Face.png|Dark_Face.png", "Light|Dark")]
    [InlineData("V4 Face Red Lips.png|V4 Face Nude Lips.png", "Red|Nude")]
    [InlineData("Face.png|Face_Light.png", "1|2")] // one name has nothing of its own: numbered
    [InlineData("a/Face.png|b/Face.png", "1|2")] // same name in two folders: numbered
    [InlineData("Face_x!.png|Face_x?.png", "1|2")] // the same once cleaned: numbered
    public void Suffixes_come_from_where_the_file_names_differ(string files, string expected)
    {
        Assert.Equal(expected.Split('|'), ConvertVariants.Suffixes(files.Split('|')));
    }

    [Fact]
    public void A_long_difference_is_shortened_and_cleaned_to_a_file_name_fragment()
    {
        var suffixes = ConvertVariants.Suffixes(["Face_with a very long make-up description one.png", "Face_with a very long make-up description two.png"]);

        Assert.Equal(["one", "two"], suffixes);
        var long1 = ConvertVariants.Suffixes(["F_" + new string('a', 40) + ".png", "F_" + new string('b', 40) + ".png"]);
        Assert.All(long1, s => Assert.True(s.Length <= ConvertVariants.MaxSuffixLength && ConvertVariants.IsValidSuffix(s), s));
    }

    [Fact]
    public void One_slot_makes_a_set_per_file_and_matching_slots_pair_by_suffix()
    {
        var face = new VariantSlot("face", MapType.Diffuse, ["Face_A.png", "Face_B.png"]);
        var one = ConvertVariants.Plan([face]);
        Assert.Null(one.Problem);
        Assert.Equal(["A", "B"], one.Variants.Select(v => v.Suffix));
        Assert.Equal("Face_B.png", one.Variants[1].Picks.Single().File);

        // The torso's files list B first: pairing goes by suffix, not by order.
        var torso = new VariantSlot("torso", MapType.Diffuse, ["Torso_B.png", "Torso_A.png"]);
        var paired = ConvertVariants.Plan([face, torso]);
        Assert.True(paired.Paired);
        Assert.Equal(["A", "B"], paired.Variants.Select(v => v.Suffix));
        Assert.Equal(["Face_A.png", "Torso_A.png"], paired.Variants[0].Picks.Select(p => p.File));
        Assert.Contains("paired", paired.Describe("look"));
        Assert.Contains("look_A, look_B", paired.Describe("look"));
    }

    [Fact]
    public void Numbered_slots_never_pair_by_position_but_combine()
    {
        // Neither slot's names differ in a word of their own: both are numbered 1, 2, which says nothing
        // about which face goes with which torso.
        var face = new VariantSlot("face", MapType.Diffuse, ["Face.png", "Face_v2.png"]);
        var torso = new VariantSlot("torso", MapType.Diffuse, ["Torso.png", "Torso_v2.png"]);
        Assert.Equal(["1", "2"], ConvertVariants.Suffixes(face.Files, out var numbered));
        Assert.True(numbered);
        ConvertVariants.Suffixes(["Face_A.png", "Face_B.png"], out var named);
        Assert.False(named);

        var plan = ConvertVariants.Plan([face, torso]);

        Assert.False(plan.Paired);
        Assert.Equal(["1_1", "1_2", "2_1", "2_2"], plan.Variants.Select(v => v.Suffix));
        Assert.DoesNotContain("paired", plan.Describe("look"));
    }

    [Fact]
    public void Slots_that_dont_pair_make_every_combination_up_to_the_cap()
    {
        var face = new VariantSlot("face", MapType.Diffuse, ["Face_A.png", "Face_B.png"]);
        var normal = new VariantSlot("torso", MapType.Normal, ["Torso_N_soft.png", "Torso_N_sharp.png"]);
        var plan = ConvertVariants.Plan([face, normal]);
        Assert.False(plan.Paired);
        Assert.Equal(["A_soft", "A_sharp", "B_soft", "B_sharp"], plan.Variants.Select(v => v.Suffix));
        Assert.All(plan.Variants, v => Assert.Equal(2, v.Picks.Count));

        var three = new VariantSlot("limbs", MapType.Diffuse, ["L_x.png", "L_y.png", "L_z.png"]);
        var tooMany = ConvertVariants.Plan([face, normal, three]);
        Assert.Empty(tooMany.Variants);
        Assert.Contains("12 sets", tooMany.Problem);
        Assert.Contains($"at most {ConvertVariants.MaxVariants}", tooMany.Problem);
    }

    [Fact]
    public void The_variants_parameter_names_the_sets_that_read_each_input()
    {
        List<(string, MapType, string)> inputs = [("torso", MapType.Diffuse, "t.png"), ("limbs", MapType.Diffuse, "l.png")];
        var plan = ConvertVariants.Plan([new VariantSlot("face", MapType.Diffuse, ["Face_A.png", "Face_B.png"])]);

        Assert.Equal(",,A,B", ConvertVariants.AddTo(inputs, plan));
        Assert.Equal(4, inputs.Count);
        Assert.Null(ConvertVariants.AddTo([], VariantPlan.None));
    }

    // ---- the convert job ----

    private SyntheticSkinLibrary Library() => new(_temp.File("daz"));

    /// <summary>The synthetic skin plus a second face image (another ramp), as two make-up variants.</summary>
    private (string FaceA, string FaceB, string Torso, string Limbs) TwoFaces()
    {
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        var faceA = _temp.File(Path.Combine("skin", "skin_FACE_MakeupA.png"));
        var faceB = _temp.File(Path.Combine("skin", "skin_FACE_MakeupB.png"));
        File.Move(skin[0], faceA);
        ImageIO.SavePng(SyntheticSkinLibrary.Ramp(64, 0.9f), faceB, 16);
        return (faceA, faceB, skin[1], skin[2]);
    }

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> inputs, string maps, string output, Action<JsonObject>? edit = null)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = output,
            Parameters = new JsonObject
            {
                ["route"] = "v4",
                ["maps"] = maps,
                ["daz"] = library.Root,
                ["resolution"] = 64,
                ["cache"] = "cache",
            },
        };
        edit?.Invoke(job.Parameters);
        return job;
    }

    private static Dictionary<string, byte[]> ByStem(JobResult result) =>
        result.Files.Where(f => f.Path.EndsWith(".png", StringComparison.Ordinal) || f.Path.EndsWith(".txt", StringComparison.Ordinal))
            .ToDictionary(f => Stem(f.Path), f => File.ReadAllBytes(f.Path));

    /// <summary>"converted_A_face_D_1a2b3c.png" → "converted_A_face_D".</summary>
    private static string Stem(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name[..name.LastIndexOf('_')];
    }

    [Fact]
    public void Convert_all_writes_a_complete_set_per_image_with_the_shared_maps_byte_identical()
    {
        var library = Library();
        var (faceA, faceB, torso, limbs) = TwoFaces();
        var job = Job(library, [torso, limbs, faceA, faceB], "torso,limbs,face,face", _temp.File("out"), p => p["variants"] = ",,MakeupA,MakeupB");

        var files = ByStem(JobRunner.Run(job, _temp.Path));

        foreach (var set in new[] { "converted_MakeupA", "converted_MakeupB" })
        {
            foreach (var part in new[] { "face_D", "torso_D", "limbs_D", "review", "report" })
                Assert.True(files.ContainsKey($"{set}_{part}"), $"{set}_{part} is missing; wrote {string.Join(", ", files.Keys)}");
        }
        Assert.DoesNotContain(files.Keys, k => k.StartsWith("converted_face", StringComparison.Ordinal)); // no unsuffixed set
        // The maps the sets share come out byte-identical; the face differs.
        Assert.Equal(files["converted_MakeupA_torso_D"], files["converted_MakeupB_torso_D"]);
        Assert.Equal(files["converted_MakeupA_limbs_D"], files["converted_MakeupB_limbs_D"]);
        Assert.NotEqual(files["converted_MakeupA_face_D"], files["converted_MakeupB_face_D"]);
        var reportB = System.Text.Encoding.UTF8.GetString(files["converted_MakeupB_report"]);
        Assert.Contains("variant MakeupB (2 of 2)", reportB);
        Assert.Contains("skin_FACE_MakeupB.png", reportB);
        Assert.DoesNotContain("skin_FACE_MakeupA.png", reportB);

        // Each set is the plain conversion of its image: the same bytes as a job without variants.
        var plainB = ByStem(JobRunner.Run(Job(library, [faceB, torso, limbs], "face,torso,limbs", _temp.File("plain")), _temp.Path));
        foreach (var tile in new[] { "face_D", "torso_D", "limbs_D" })
            Assert.Equal(plainB[$"converted_{tile}"], files[$"converted_MakeupB_{tile}"]);

        // The sets shared the cached correspondence: one file per tile, as for a single set.
        Assert.Equal(3, Directory.GetFiles(_temp.File("cache"), "corr-*.bin").Length);

        // Same job, same bytes.
        var again = ByStem(JobRunner.Run(Job(library, [torso, limbs, faceA, faceB], "torso,limbs,face,face", _temp.File("again"),
            p => p["variants"] = ",,MakeupA,MakeupB"), _temp.Path));
        Assert.Equal(files.Keys.Order(), again.Keys.Order());
        foreach (var (stem, bytes) in files)
            Assert.Equal(bytes, again[stem]);
    }

    [Theory]
    [InlineData(",,A", "entries")]
    [InlineData(",,A,A", "one set")]
    [InlineData(",,A,B/C", "can't name")]
    [InlineData(",,A+B,", "face twice (set A)")] // the last face is read by every set, so each has two
    public void The_variants_parameter_is_checked_before_anything_runs(string variants, string message)
    {
        var library = Library();
        var (faceA, faceB, torso, limbs) = TwoFaces();
        var job = Job(library, [torso, limbs, faceA, faceB], "torso,limbs,face,face", _temp.File("out"), p => p["variants"] = variants);

        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(message, e.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out")).Any());
    }

    [Fact]
    public void A_skin_with_only_a_face_image_converts_the_face_and_nothing_else_the_same_every_time()
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));

        var faceOnly = ByStem(JobRunner.Run(Job(library, [skin[0]], "face", _temp.File("face")), _temp.Path));
        var again = ByStem(JobRunner.Run(Job(library, [skin[0]], "face", _temp.File("again")), _temp.Path));
        var full = ByStem(JobRunner.Run(Job(library, skin, "face,torso,limbs", _temp.File("full")), _temp.Path));

        Assert.Equal(["converted_face_D", "converted_report", "converted_review"], faceOnly.Keys.Order(StringComparer.Ordinal));
        foreach (var (stem, bytes) in faceOnly)
            Assert.Equal(bytes, again[stem]); // same job, same bytes
        Assert.Equal(full["converted_face_D"], faceOnly["converted_face_D"]); // the face tile as a full conversion makes it
        var report = System.Text.Encoding.UTF8.GetString(faceOnly["converted_report"]);
        Assert.Contains("torso: not converted, no diffuse image for torso", report);
        Assert.Contains("limbs: not converted, no diffuse image for limbs", report);

        // No diffuse image at all is still an error.
        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(library, [skin[0]], "face", _temp.File("none"), p => p["types"] = "normal"), _temp.Path));
        Assert.Contains("at least one", e.Message);
    }

    [Fact]
    public void A_convert_job_from_before_variants_still_loads_and_writes_one_set_without_a_suffix()
    {
        var library = Library();
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        // A job file as 0.9.11 wrote it: no "variants".
        var text = $$"""
            {
              "schemaVersion": 1,
              "type": "convert",
              "inputs": [ {{string.Join(", ", skin.Select(s => JsonValue.Create(s)!.ToJsonString()))}} ],
              "output": {{JsonValue.Create(_temp.File("out"))!.ToJsonString()}},
              "seed": 0,
              "parameters": { "route": "v4", "maps": "face,torso,limbs", "types": "diffuse,diffuse,diffuse",
                "daz": [ {{JsonValue.Create(library.Root)!.ToJsonString()}} ], "resolution": 64, "name": "Old Skin" }
            }
            """;
        var job = JobFile.Parse(text);

        var files = ByStem(JobRunner.Run(job, _temp.Path));

        Assert.Equal(["Old Skin_face_D", "Old Skin_limbs_D", "Old Skin_report", "Old Skin_review", "Old Skin_torso_D"], files.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("variant", System.Text.Encoding.UTF8.GetString(files["Old Skin_report"]));
    }
}

/// <summary>vmtex convert with <c>--map face=*</c> (T11-10).</summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class ConvertAllCliTests : IDisposable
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
    public void Map_star_converts_every_file_that_fits_into_its_own_set_and_saves_the_variants()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        var files = SyntheticSkinLibrary.WriteSkin(_temp.File("skin"));
        File.Move(files[0], _temp.File(Path.Combine("skin", "skin_FACE_Light.png")));
        ImageIO.SavePng(SyntheticSkinLibrary.Ramp(64, 0.9f), _temp.File(Path.Combine("skin", "skin_FACE_Dark.png")), 16);
        string[] common = ["convert", _temp.File("skin"), "--route", "v4", "--daz", library.Root, "--out", _temp.File("out"), "--res", "64"];

        Assert.Equal(Program.ExitError, Main([.. common, "--confirm"]).Code); // two face images: blocked

        var run = Main([.. common, "--map", "face=*", "--confirm", "--save", _temp.File("job.json")]);
        Assert.Equal(0, run.Code);
        Assert.Contains("converted_Dark, converted_Light", run.Out);
        Assert.Matches(@"skin_FACE_Dark_[0-9a-f]{6}\.png", run.Out);
        Assert.Matches(@"skin_FACE_Light_[0-9a-f]{6}\.png", run.Out);
        Assert.Single(Directory.GetFiles(_temp.File("out"), "skin_TORSO_*.png")); // shared by both sets: once
        var job = JobFile.Load(_temp.File("job.json"));
        var parameters = new JobParameters(job.Parameters);
        Assert.Equal("torso,limbs,face,face", parameters.GetString("maps", null));
        Assert.Equal(",,Dark,Light", parameters.GetString("variants", null));
        Assert.Equal(0, Main("run", _temp.File("job.json")).Code); // the saved job runs again

        // Convert all on a specular map that only the face has: left out with a note, never a failed run.
        var spec = _temp.File("spec");
        Directory.CreateDirectory(spec);
        foreach (var file in Directory.GetFiles(_temp.File("skin")).Where(f => !f.Contains("Light", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(spec, Path.GetFileName(file)));
        ImageIO.SavePng(SyntheticSkinLibrary.Ramp(64, 0.3f), Path.Combine(spec, "skin_FACE_Pale_S.png"), 16);
        ImageIO.SavePng(SyntheticSkinLibrary.Ramp(64, 0.6f), Path.Combine(spec, "skin_FACE_Tan_S.png"), 16);
        var specular = Main("convert", spec, "--route", "v4", "--daz", library.Root, "--out", _temp.File("out-spec"), "--res", "64",
            "--map", "face:specular=*", "--confirm");
        Assert.True(specular.Code == 0, specular.Out + specular.Error);
        Assert.Contains("the specular maps are not converted", specular.Out);
        Assert.DoesNotContain(Directory.GetFiles(_temp.File("out-spec")), f => Path.GetFileName(f).Contains("_S_", StringComparison.Ordinal));
        Assert.Contains(Directory.GetFiles(_temp.File("out-spec")), f => Path.GetFileName(f).StartsWith("skin_FACE_Dark_", StringComparison.Ordinal));

        // A folder with only a face image converts the face alone (T11-10).
        var faceOnly = _temp.File("faceonly");
        Directory.CreateDirectory(faceOnly);
        File.Copy(_temp.File(Path.Combine("skin", "skin_FACE_Dark.png")), Path.Combine(faceOnly, "skin_FACE.png"));
        var face = Main("convert", faceOnly, "--route", "v4", "--daz", library.Root, "--out", _temp.File("out-face"), "--res", "64", "--confirm");
        Assert.Equal(0, face.Code);
        Assert.Contains("No torso image", face.Out);
        Assert.Matches(@"skin_FACE_[0-9a-f]{6}\.png", face.Out);
        Assert.DoesNotContain("skin_TORSO_", face.Out);
        Assert.Contains("torso: not converted", face.Out);

        // A slot only one file fits: nothing to convert all of, a plain run.
        var single = Main([.. common, "--map", "face=" + _temp.File(Path.Combine("skin", "skin_FACE_Dark.png")), "--map", "torso=*"]);
        Assert.Equal(0, single.Code);
        Assert.Contains("only one file fits", single.Out);
    }
}
