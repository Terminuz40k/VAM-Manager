using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VarManager.Core.TextureSets;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-10: outputs named after their source files, maps several sets share written once with every set
/// still complete in the run's record, and a set of two characters. Synthetic DAZ library, made-up names.
/// </summary>
public class ConvertOutputNamesTests : IDisposable
{
    private static readonly TileTable V4 = RouteRegistry.TilesFor("v4")!;

    private readonly TempDir _temp = new();
    private SyntheticSkinLibrary? _library;

    public void Dispose() => _temp.Dispose();

    private SyntheticSkinLibrary Library => _library ??= new(_temp.File("daz"));

    private string Image(string name, PlanarImage image)
    {
        var path = _temp.File(Path.Combine("set", name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ImageIO.SavePng(image, path, 16);
        return path;
    }

    private JobResult Run(IReadOnlyList<string> inputs, string output, Action<JsonObject> edit)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = _temp.File(output),
            Parameters = new JsonObject { ["route"] = "v4", ["daz"] = Library.Root, ["resolution"] = 64, ["cache"] = "cache" },
        };
        edit(job.Parameters);
        return JobRunner.Run(job, _temp.Path);
    }

    /// <summary>The parameters the app and vmtex give a new conversion.</summary>
    private static void New(JsonObject p)
    {
        p["names"] = ConvertJob.NamesSource;
        p["shareMaps"] = true;
        if (p.ContainsKey("classes"))
            p["classRules"] = SetClassifier.LatestRules;
    }

    private static string Stem(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name[..name.LastIndexOf('_')];
    }

    /// <summary>The map images of a run: its PNGs without the review sheets, by name without the hash.</summary>
    private static Dictionary<string, byte[]> Maps(JobResult result) =>
        result.Files.Select(f => f.Path).Where(f => f.EndsWith(".png", StringComparison.Ordinal) && !Path.GetFileName(f).Contains("review", StringComparison.Ordinal))
            .ToDictionary(Stem, File.ReadAllBytes);

    private static ConvertRecord Record(JobResult result) => ConvertRecord.ReadAll(result.Files.Select(f => f.Path)).Single().Record;

    private static string Text(JobResult result, string pattern) => File.ReadAllText(result.Files.Single(f => Regex.IsMatch(Path.GetFileName(f.Path), pattern)).Path);

    // ---- map by map ----

    [Fact]
    public void A_map_two_sets_share_is_written_once_under_its_files_name_and_both_sets_stay_complete()
    {
        string[] inputs =
        [
            Image("PairTorsoA.png", SyntheticSkinLibrary.Ramp(64, 0.5f)), Image("PairLimbsA.png", SyntheticSkinLibrary.Ramp(64, 0.1f)),
            Image("AnnHeadA.png", SyntheticSkinLibrary.Ramp(64, 0.9f)), Image("BeaHeadA.png", SyntheticSkinLibrary.Ramp(64, 0.3f)),
            Image("PairHeadB.png", SyntheticSkinLibrary.Ramp(64, 0.2f)), Image("PairTorsoB.png", SyntheticSkinLibrary.Ramp(64, 0.6f)), Image("PairLimbsB.png", SyntheticSkinLibrary.Ramp(64, 0.7f)),
        ];
        static void Sets(JsonObject p)
        {
            p["maps"] = "torso,limbs,face,face,face,torso,limbs";
            p["types"] = "diffuse,diffuse,diffuse,diffuse,bump,bump,bump";
            p["variants"] = ",,Ann,Bea,,,";
            p["name"] = "Pair";
        }

        var before = Run(inputs, "before", Sets);
        var after = Run(inputs, "after", p => { Sets(p); New(p); });

        // A job without the new parameters: both sets' own copies, named after the set, and no record.
        var old = Maps(before);
        Assert.Equal(12, old.Count);
        Assert.Contains("Pair_Ann_torso_D", old.Keys);
        Assert.DoesNotContain(before.Files, f => ConvertRecord.IsRecord(f.Path));

        var maps = Maps(after);
        Assert.Equal(["AnnHeadA", "BeaHeadA", "PairHeadB_N", "PairLimbsA", "PairLimbsB_N", "PairTorsoA", "PairTorsoB_N"], maps.Keys.Order(StringComparer.Ordinal));
        // The same images as the sets' own copies had.
        Assert.Equal(old["Pair_Bea_face_D"], maps["BeaHeadA"]);
        Assert.Equal(old["Pair_Bea_torso_N"], maps["PairTorsoB_N"]);
        Assert.Equal(old["Pair_Ann_limbs_D"], maps["PairLimbsA"]);

        var sets = Record(after).Sets;
        Assert.Equal(["Pair_Ann", "Pair_Bea"], sets.Select(s => s.Name));
        Assert.All(sets, s => Assert.Equal(6, s.Maps.Select(m => (m.Tile, m.Map)).Distinct().Count()));
        Assert.All(sets.SelectMany(s => s.Maps), m => Assert.True(File.Exists(Path.Combine(_temp.File("after"), m.File)), m.File));
        static IEnumerable<string> Body(ConvertRecordSet s) => s.Maps.Where(m => m.Tile != "face").Select(m => $"{m.Tile} {m.Map} {m.File}").Order();
        Assert.Equal(Body(sets[0]), Body(sets[1]));
        // The second set's report names the maps it shares.
        var report = Text(after, "^Pair_Bea_report_");
        Assert.Contains("PairTorsoA_", report);
        Assert.Contains("BeaHeadA_", report);

        // Same job, same names and bytes.
        static IEnumerable<string> Names(JobResult r) => r.Files.Select(f => Path.GetFileName(f.Path)).Where(n => !n.StartsWith("job", StringComparison.Ordinal)).Order();
        Assert.Equal(Names(after), Names(Run(inputs, "again", p => { Sets(p); New(p); })));
    }

    [Fact]
    public void Source_files_of_the_same_name_keep_apart_by_their_folder()
    {
        string[] inputs =
        [
            Image(Path.Combine("Tan", "Face.png"), SyntheticSkinLibrary.Ramp(64, 0.9f)), Image(Path.Combine("Pale", "Face.png"), SyntheticSkinLibrary.Ramp(64, 0.3f)),
            Image("Body.png", SyntheticSkinLibrary.Ramp(64, 0.5f)), Image("Limbs.png", SyntheticSkinLibrary.Ramp(64, 0.1f)),
        ];
        var maps = Maps(Run(inputs, "out", p => { p["maps"] = "face,face,torso,limbs"; p["variants"] = "Tan,Pale,,"; New(p); }));

        Assert.Equal(["Body", "Limbs", "Pale_Face", "Tan_Face"], maps.Keys.Order(StringComparer.Ordinal));
        Assert.NotEqual(maps["Pale_Face"], maps["Tan_Face"]);
    }

    [Fact]
    public void Names_from_source_files_are_clean_unique_and_short()
    {
        Assert.Equal(["skin FACE", "Tan_Face", "Pale_Face", "Face 2"],
            SourceFileNames.Of([@"C:\s\skin FACE.jpg", @"C:\s\Tan\Face.jpg", @"C:\s\Pale\Face.png", @"C:\x\A.B.1.var:/Custom/Face 2.png"]));
        // The folder doesn't tell them apart: a number does.
        Assert.Equal(["Face", "Face_2"], SourceFileNames.Of([@"C:\s\Face.jpg", @"C:\s\Face.png"]));
        Assert.Equal(["Face", "Face_2"], SourceFileNames.Of([@"C:\1\x\Face.jpg", @"C:\2\x\Face.jpg"]));
        Assert.Equal("a-b-c", SourceFileNames.Clean(" a:b?c. "));
        Assert.Equal(SourceFileNames.MaxLength, SourceFileNames.Clean(new string('x', 300)).Length);
    }

    [Fact]
    public void A_tile_without_a_single_source_file_is_named_after_the_set()
    {
        var set = new ConvertSetInputs("skin", null, [0, 1, 2], ["arms", "legs", "legs"], [MapType.Diffuse, MapType.Diffuse, MapType.Normal]);
        string Name(int arms, MapType layer)
        {
            var tile = ConversionOptions.FigureTiles.Single(t => t.Name == "limbs");
            var map = Enumerable.Range(0, 100).Select(i => (sbyte)(i < arms ? 0 : 1)).ToArray();
            var ledger = new ConvertLedger([set], ["My Arms", "My Legs", "My Legs_N"]);
            ledger.Learn(new ConvertedTile(tile, null!, map, [], [], ["arms", "legs"], null!));
            return ledger.NameOf(set, tile.Name, layer);
        }
        Assert.Equal("skin_limbs_D", Name(50, MapType.Diffuse)); // half arms, half legs
        Assert.Equal("My Legs", Name(10, MapType.Diffuse));
        Assert.Equal("My Legs_N", Name(10, MapType.Normal)); // the source already says _N
        Assert.Equal("My Arms", Name(90, MapType.Diffuse));
    }

    [Fact]
    public void A_bad_names_value_is_refused()
    {
        var face = Image("Face.png", SyntheticSkinLibrary.Ramp(64, 0.9f));
        var e = Assert.Throws<JobException>(() => Run([face], "out", p => { p["maps"] = "face"; p["names"] = "pretty"; }));
        Assert.Contains("names", e.Message);
    }

    // ---- characters ----

    [Theory]
    [InlineData("AnnHeadA,BeaHeadA", "Ann,Bea")]
    [InlineData("Pair_Ann_Face,Pair_Bea_Face", "Pair_Ann,Pair_Bea")]
    [InlineData("skin_FACE,skin_FACE_Tan", null)] // one character's variants
    [InlineData("skin_FACE,skin_Tan_FACE", null)] // one name extends the other
    [InlineData("Face,Ann_Face", null)]           // a head without a name of its own
    [InlineData("01_Face,02_Face", null)]         // numbers are no names
    [InlineData("AnnHeadA", null)]
    public void Heads_named_differently_before_the_map_word_are_characters(string heads, string? expected) =>
        Assert.Equal(expected, SetCharacters.Find(V4, heads.Split(','), [])?.All is { } all ? string.Join(",", all.Select(c => c.Label)) : null);

    [Fact]
    public void A_file_belongs_to_the_character_it_names_and_else_to_both()
    {
        var pair = SetCharacters.Find(V4, ["Pair_Ann_Face", "Pair_Bea_Face"], [])!;
        Assert.Equal(0, pair.OwnerOf("Pair_Ann_MU01"));
        Assert.Equal(1, pair.OwnerOf("MU Bea"));
        Assert.Null(pair.OwnerOf("Pair_MU03"));
        Assert.Null(pair.OwnerOf("Both_Ann_Bea_Torso"));
    }

    /// <summary>Plain heads after classing, then the make-up faces, for sets whose second head may have no body.</summary>
    [Theory]
    [InlineData("AnnHead,AnnTorso,AnnLimbs,GlamHead", "AnnHead", "GlamHead")]
    [InlineData("AnnHead,AnnTorso,AnnLimbs,NoBrowsAnnHead", "AnnHead", "NoBrowsAnnHead")]
    [InlineData("AnneliseHead,AnneliseTorso,AnneliseLimbs,GlamHead", "AnneliseHead", "GlamHead")] // the shorter name isn't the plain one
    [InlineData("AnnHead,GlamHead,AnnTorso,Limbs", "AnnHead", "GlamHead")]                       // half a body
    [InlineData("AnnHead,NoBrowsAnnHead,Torso,Limbs", "AnnHead", "NoBrowsAnnHead")]              // a shared body, one name in the other
    [InlineData("AnnHead,GlamHead,Torso,Limbs,AnnTorso_Bump", "AnnHead", "GlamHead")]            // the bump says whose body it is
    [InlineData("AnnHead,AnnTorso,AnnLimbs,BeaHead,BeaTorso,BeaLimbs,GlamHead", "AnnHead,BeaHead", "GlamHead")]
    [InlineData("AnnHead,AnnTorso,AnnLimbs,BeaHead,BeaTorso,BeaLimbs,AnnTorso_Bump", "AnnHead,BeaHead", "")]
    [InlineData("AnnHead,BeaHead,PairTorso,PairLimbs", "AnnHead,BeaHead", "")]
    [InlineData("NaturalHead,EveningHead,Torso,Limbs", "NaturalHead,EveningHead", "")]
    public void A_head_is_a_character_only_with_the_body_the_others_have(string files, string plain, string makeup)
    {
        var names = files.Split(',');
        var classes = SetClassifier.Classify(V4, names.Select(n => new SetImage(n, n, null)).ToList()).Select(c => c.Class).ToList();
        string Of(string kind) => string.Join(",", names.Where((_, i) => classes[i].ToString() == kind));
        Assert.Equal((plain, makeup), (Of("diffuse:face"), Of("makeup:face")));

        // The plan agrees: every character has the whole body, and a set with one is one skin.
        var plan = SetPlan.Build(V4, classes, names, ConversionOptions.FigureTiles, "set");
        var bases = plan.Parts.Where(p => p.Variant is null).ToList();
        Assert.Equal(plain.Split(',').Length, bases.Count);
        Assert.Equal(bases.Count > 1 ? bases.Count : 0, plan.Characters.Count);
        Assert.All(bases, b => Assert.Equal(["face", "limbs", "torso"], b.Inputs.Where(i => i.Type == MapType.Diffuse).Select(i => i.Map).Order()));
        // Only a wholly shared body leaves it open whether the second head is a make-up face.
        Assert.Equal(files is "AnnHead,BeaHead,PairTorso,PairLimbs" or "NaturalHead,EveningHead,Torso,Limbs", plan.CharactersNote is not null);
    }

    [Fact]
    public void A_second_head_without_a_body_converts_as_make_up_with_its_detail_map_as_before()
    {
        var ann = SyntheticSkinLibrary.Ramp(64, 0.9f);
        string[] inputs =
        [
            Image("AnnHead.png", ann), Image("AnnTorso.png", SyntheticSkinLibrary.Ramp(64, 0.5f)), Image("AnnLimbs.png", SyntheticSkinLibrary.Ramp(64, 0.1f)),
            Image("GlamHead.png", SetSyntheticExtras.Makeup(ann, 0)),
        ];
        var old = Maps(RunSet(inputs, "old", isNew: false));
        var now = RunSet(inputs, "now");

        Assert.Equal(old["GlamHead_face_detail"], Maps(now)["GlamHead_face_detail"]);
        Assert.Equal(old.Values.Select(System.Convert.ToHexString).Order(), Maps(now).Values.Select(System.Convert.ToHexString).Order());
        Assert.Single(Record(now).SkinSets);
    }

    [Fact]
    public void The_set_report_tells_files_of_the_same_name_apart()
    {
        var ann = SyntheticSkinLibrary.Ramp(64, 0.9f);
        string[] inputs =
        [
            Image("Head.png", ann), Image("Torso.png", SyntheticSkinLibrary.Ramp(64, 0.5f)), Image("Limbs.png", SyntheticSkinLibrary.Ramp(64, 0.1f)),
            Image(Path.Combine("One", "MU.png"), SetSyntheticExtras.Makeup(ann, 0)), Image(Path.Combine("Two", "MU.png"), SetSyntheticExtras.Makeup(ann, 1)),
        ];
        var lines = Text(RunSet(inputs, "out"), @"_set_[0-9a-f]{6}\.txt$").Split('\n').Where(l => l.TrimStart().StartsWith("files:", StringComparison.Ordinal)).ToList();

        Assert.Equal(5, lines.Count);
        Assert.Contains("One_MU_", lines[3]);
        Assert.DoesNotContain("Two_MU_", lines[3]);
        Assert.Contains("Two_MU_", lines[4]);
        Assert.DoesNotContain("One_MU_", lines[4]);
    }

    private List<string> Pair()
    {
        var ann = SyntheticSkinLibrary.Ramp(64, 0.9f);
        var bea = SyntheticSkinLibrary.Ramp(64, 0.3f);
        return
        [
            Image("AnnHeadA.png", ann), Image("AnnMU01.png", SetSyntheticExtras.Makeup(ann, 0)), Image("AnnLips01.png", SetSyntheticExtras.Lips(ann, 0)), Image("AnnEyes01.png", SetSyntheticExtras.Eyes(64, 0)),
            Image("BeaHeadA.png", bea), Image("BeaMU01.png", SetSyntheticExtras.Makeup(bea, 1)), Image("BeaLips01.png", SetSyntheticExtras.Lips(bea, 1)), Image("BeaEyes01.png", SetSyntheticExtras.Eyes(64, 1)),
            Image("PairMU02.png", SetSyntheticExtras.Makeup(bea, 0)), Image("PairReflect.png", SyntheticSkinLibrary.Ramp(64, 0f)),
            Image("PairHeadB.png", SyntheticSkinLibrary.Ramp(64, 0.2f)), Image("PairTorsoA.png", SyntheticSkinLibrary.Ramp(64, 0.5f)), Image("PairTorsoB.png", SyntheticSkinLibrary.Ramp(64, 0.6f)),
            Image("PairLimbsA.png", SyntheticSkinLibrary.Ramp(64, 0.1f)), Image("PairLimbsB.png", SyntheticSkinLibrary.Ramp(64, 0.7f)),
        ];
    }

    private JobResult RunSet(IReadOnlyList<string> inputs, string output, bool isNew = true) => Run(inputs, output, p =>
    {
        p["classes"] = new string(',', inputs.Count - 1);
        if (isNew)
            New(p);
    });

    [Fact]
    public void Two_characters_convert_each_on_their_own_head_and_share_the_body()
    {
        var inputs = Pair();
        var result = RunSet(inputs, "out");

        var maps = Maps(result);
        foreach (var name in new[] { "AnnHeadA", "BeaHeadA", "PairHeadB_N", "PairTorsoA", "PairTorsoB_N", "PairLimbsA", "PairLimbsB_N", "AnnMU01", "BeaMU01", "PairMU02", "AnnLips01", "BeaLips01", "AnnEyes01", "BeaEyes01" })
            Assert.True(maps.ContainsKey(name), $"{name} is missing; wrote {string.Join(", ", maps.Keys.Order())}");
        Assert.DoesNotContain(maps.Keys, k => k.Contains("Reflect", StringComparison.Ordinal));

        var record = Record(result);
        var skins = record.SkinSets.ToList();
        Assert.Equal(2, skins.Count);
        Assert.Equal(["AnnHeadA", "BeaHeadA"], skins.Select(s => Stem(s.Maps.Single(m => m is { Tile: "face", Map: "diffuse" }).File)));
        Assert.All(skins, s => Assert.Equal(6, s.Maps.Count));
        Assert.Single(skins.Select(s => s.Maps.Single(m => m is { Tile: "torso", Map: "diffuse" }).File).Distinct());
        Assert.Equal((3, 2, 2), (record.Sets.Count(s => s.Kind == ConvertRecord.Makeup), record.Sets.Count(s => s.Kind == ConvertRecord.Lips), record.Sets.Count(s => s.Kind == ConvertRecord.Eyes)));

        // Each make-up is compared with its own head: the same detail map as a set of that character alone makes.
        var alone = Maps(RunSet(inputs.Where(f => !Path.GetFileName(f).StartsWith("Ann", StringComparison.Ordinal)).ToList(), "bea"));
        Assert.Equal(alone["BeaMU01_face_detail"], maps["BeaMU01_face_detail"]);
        Assert.Equal(alone["PairMU02_face_detail"], maps["PairMU02_face_detail"]); // the shared one: on the head it is most alike

        var log = Text(result, @"_set_[0-9a-f]{6}\.txt$");
        Assert.Contains("2 characters", log, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("a reflection image isn't a skin or eye map", log);
        Assert.Contains("14 of 15 file(s) converted", log);
    }

    [Fact]
    public void A_reflection_image_is_skipped_and_jobs_from_before_the_rule_class_it_as_they_did()
    {
        static SetImage Named(string name) => new(name, name, null);
        var classes = SetClassifier.Classify(V4, [Named("AnyReflect"), Named("Room_Reflection"), Named("Plain_Torso")]);
        Assert.Equal(["skip", "skip", "diffuse:torso"], classes.Select(c => c.Class.ToString()));
        Assert.Contains("reflection image", classes[0].Reason);
        Assert.DoesNotContain("reflection image", SetClassifier.Classify(V4, [Named("AnyReflect")], rules: 1)[0].Reason);
    }

    [Fact]
    public void A_set_with_one_head_converts_to_the_same_images_as_before()
    {
        var inputs = Pair().Where(f => !Path.GetFileName(f).StartsWith("Bea", StringComparison.Ordinal) && !f.Contains("Reflect", StringComparison.Ordinal)).ToList();
        var old = RunSet(inputs, "old", isNew: false);
        var now = RunSet(inputs, "now");

        Assert.DoesNotContain(old.Files, f => ConvertRecord.IsRecord(f.Path));
        Assert.Equal(Maps(old).Values.Select(System.Convert.ToHexString).Order(), Maps(now).Values.Select(System.Convert.ToHexString).Order());
        var name = Record(now).SkinSets.Single().Name;
        Assert.Equal(Maps(old)[$"{name}_face_D"], Maps(now)["AnnHeadA"]);
        Assert.Equal(Maps(old)[$"{name}_torso_N"], Maps(now)["PairTorsoB_N"]);
        Assert.DoesNotContain("characters", Text(old, @"_set_[0-9a-f]{6}\.txt$"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("characters", Text(now, @"_set_[0-9a-f]{6}\.txt$"), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The T11-10 sample on the user's machine (two characters sharing one body): classes and set plan only,
/// found by folder pattern; skips when it isn't there.
/// </summary>
[Collection(LargeImages.Name)]
public class ConvertTwoCharactersRealFileTests : IClassFixture<ReleaseAfterClass<ConvertTwoCharactersRealFileTests>>
{
    /// <summary>The sample's source set: the folder under samples/T11-10 whose images aren't outputs (those end in a hash); null when absent.</summary>
    private static string? Folder => Samples.Root is { } root && Directory.Exists(Path.Combine(root, "T11-10"))
        ? Directory.GetDirectories(Path.Combine(root, "T11-10")).FirstOrDefault(d => Directory.GetFiles(d, "*.jpg") is { Length: > 10 } files
            && !files.Any(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), "_[0-9a-f]{6}$")))
        : null;

    private sealed class PairSampleFactAttribute : FactAttribute
    {
        public PairSampleFactAttribute()
        {
            if (Folder is null)
                Skip = "The T11-10 sample isn't in samples/ (set VM_SAMPLES to point at it).";
        }
    }

    [PairSampleFact]
    public void The_sample_is_two_characters_with_every_face_on_its_own_head()
    {
        var sources = SetSources.Collect([Folder!]);
        var images = sources.Select(s => new SetImage(s, SetSources.NameOf(s), SetImageStats.Measure(ImageIO.Load(s).Image))).ToList();
        var route = RouteRegistry.TilesFor("v4")!;
        var classes = SetClassifier.Classify(route, images);
        var plan = SetPlan.Build(route, classes.Select(c => c.Class).ToList(), images.Select(i => i.Name).ToList(), ConversionOptions.FigureTiles, "set",
            SourceFileNames.Of(sources), images.Select(i => i.Stats).ToList());

        Assert.Equal(2, plan.Characters.Count);
        Assert.Equal(2, classes.Count(c => c.Class.ToString() == "diffuse:face"));
        Assert.Equal((13, 12, 12), (classes.Count(c => c.Class.Kind == SetKind.Makeup), classes.Count(c => c.Class.Kind == SetKind.Lips), classes.Count(c => c.Class.Kind == SetKind.Eyes)));
        Assert.All(Enumerable.Range(0, images.Count).Where(i => images[i].Name.Contains("Reflect", StringComparison.OrdinalIgnoreCase)), i => Assert.Equal(SetKind.Skip, classes[i].Class.Kind));
        // Every make-up and lip file with a character's name is on that character's head.
        var own = plan.Parts.Where(p => p.Variant is not null).Select(p => (Part: p, Character: plan.Characters.FirstOrDefault(c => images[p.Variant!.Value].Name.StartsWith(c.Label, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Character is not null).ToList();
        Assert.Equal(24, own.Count);
        Assert.All(own, x => Assert.Contains(images[x.Character!.Head].Name, x.Part.HeadNote));
    }
}
