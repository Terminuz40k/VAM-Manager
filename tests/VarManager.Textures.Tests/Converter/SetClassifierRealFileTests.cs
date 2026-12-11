using System.Globalization;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-13 on the user's sample skins (git-ignored): the layout statistics tell the real lip map and
/// eye maps from the skin maps, and each sample folder classes as expected on its route. Asserts on
/// classes and statistics only, never on file names.
/// </summary>
[Collection(LargeImages.Name)]
public class SetClassifierRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<SetClassifierRealFileTests>>
{
    private static readonly CacheDictionary<string, SetImageStats> Stats = new();

    private static SetImageStats Measure(string file)
    {
        lock (Stats)
        {
            if (!Stats.TryGetValue(file, out var stats))
                Stats[file] = stats = SetImageStats.Measure(ImageIO.Load(file).Image);
            return stats;
        }
    }

    private static IReadOnlyList<string> Images(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Samples.Root!, folder), "*", SearchOption.AllDirectories)
            .Where(f => SourceMapAssigner.ImageExtensions.Contains(Path.GetExtension(f))).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private void Log(string file, SetImageStats s) => output.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{Path.GetFileName(file),-34} black {s.BlackFraction:0.000} box {s.NonBlackBoxArea:0.000} fill {s.NonBlackBoxFill:0.00} disc {s.EyePair:0.000} lip {s.LooksLikeLipMap} eye {s.LooksLikeEyeMap}"));

    [SamplesTheory]
    [InlineData("Victoria4", "v4")]
    [InlineData("Genesis3female", "g3")]
    [InlineData("Genesis8female", "g3")]
    [InlineData("Genesis9", "g9")]
    public void Each_sample_skin_classes_by_name_and_layout(string folder, string route)
    {
        var table = RouteRegistry.TilesFor(route)!;
        var files = Images(folder);
        var images = files.Select(f => new SetImage(f, Path.GetFileNameWithoutExtension(f), Measure(f))).ToList();
        foreach (var image in images)
            Log(image.Source, image.Stats!);

        var classes = SetClassifier.Classify(table, images);
        foreach (var c in classes)
            output.WriteLine($"{c.Image.Name,-34} {c.Class,-16} {c.Reason}");

        // One plain diffuse per map the skin has, every map of the route covered (the samples are full skins).
        var plain = classes.Where(c => c.Class.Kind == SetKind.Diffuse).Select(c => c.Class.Map!).ToList();
        Assert.Equal(table.MapNames.Order(StringComparer.OrdinalIgnoreCase), plain.Order(StringComparer.OrdinalIgnoreCase));
        // No skin map looks like a lip or eye map.
        foreach (var c in classes.Where(c => c.Class.Kind == SetKind.Diffuse))
        {
            Assert.False(c.Image.Stats!.LooksLikeLipMap, c.Image.Name);
            Assert.False(c.Image.Stats.LooksLikeEyeMap, c.Image.Name);
        }
        // Every sample has an eye map, classed eyes by its name; the V4 sample's is an eye bump map,
        // which is left out (eye maps convert diffuse only, T11-11).
        if (folder == "Victoria4")
            Assert.Contains(classes, c => c.Class.Kind == SetKind.Skip && c.Reason.Contains("an eye bump map isn't converted", StringComparison.Ordinal));
        else
            Assert.Contains(classes, c => c.Class.Kind == SetKind.Eyes);
    }

    [SamplesFact]
    public void The_G8_lip_map_looks_like_a_lip_map_and_classes_as_lips_even_without_its_name()
    {
        var lips = Images("Genesis8female").Single(f => Path.GetFileName(f).Contains("Lips", StringComparison.OrdinalIgnoreCase));
        var stats = Measure(lips);
        Log(lips, stats);
        Assert.True(stats.LooksLikeLipMap);

        var table = RouteRegistry.TilesFor("g3")!;
        var unnamed = SetClassifier.Classify(table, [new SetImage(lips, "texture_07", stats)]).Single();
        Assert.Equal(new SetClass(SetKind.Lips, "head"), unnamed.Class);
        Assert.StartsWith("layout", unnamed.Reason);
    }

    [SamplesFact]
    public void Real_eye_maps_mostly_class_as_eyes_without_their_names()
    {
        var table = RouteRegistry.TilesFor("g3")!;
        var eyes = new[] { "Genesis3female", "Genesis8female", "Genesis9" }.SelectMany(Images)
            .Where(f => Path.GetFileName(f).Contains("Eyes", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(3, eyes.Count);
        var classes = SetClassifier.Classify(table, eyes.Select((f, i) => new SetImage(f, $"texture_{i}", Measure(f))).ToList());
        foreach (var c in classes)
            output.WriteLine($"{Path.GetFileName(c.Image.Source)}: {c.Class} ({c.Reason})");
        // Two of the three by layout alone; the G8 map's sclera discs are half black, so it pairs too
        // weakly and is found by its name only (it is never mistaken for a skin map either).
        Assert.True(classes.Count(c => c.Class == SetClass.Eyes) >= 2);
        Assert.DoesNotContain(classes, c => c.Class.Kind is SetKind.Diffuse or SetKind.Makeup or SetKind.Lips);
    }

    [SamplesFact]
    public void A_make_up_face_painted_on_the_V4_face_classes_as_its_variant_without_a_name()
    {
        var files = Images("Victoria4");
        var face = files.Single(f => Path.GetFileNameWithoutExtension(f).EndsWith("FACE", StringComparison.OrdinalIgnoreCase));
        var torso = files.Single(f => Path.GetFileNameWithoutExtension(f).EndsWith("TORSO", StringComparison.OrdinalIgnoreCase));
        var makeup = SetSyntheticExtras.Makeup(ImageIO.Load(face).Image, 0);
        var makeupStats = SetImageStats.Measure(makeup);
        var table = RouteRegistry.TilesFor("v4")!;
        var faceStats = Measure(face);
        var torsoStats = Measure(torso);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"make-up vs face {makeupStats.Similarity(faceStats):0.000}, vs torso {makeupStats.Similarity(torsoStats):0.000}, face vs torso {faceStats.Similarity(torsoStats):0.000}"));

        var classes = SetClassifier.Classify(table,
            [new SetImage(face, "skin_FACE", faceStats), new SetImage(torso, "skin_TORSO", torsoStats), new SetImage("x", "texture_3", makeupStats)]);
        Assert.Equal(new SetClass(SetKind.Makeup, "face"), classes[2].Class);
        Assert.Contains("like the face map", classes[2].Reason);
    }
}
