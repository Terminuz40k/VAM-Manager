using System.Text.Json.Nodes;
using VarManager.Core.Packages;
using VarManager.Core.Shared;
using VarManager.Fixtures;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Looks;

namespace VarManager.Textures.Tests;

/// <summary>
/// T6-3 material equalization (SPEC 7.3): the generated look's preset differs from the look's own only
/// in texture paths and the chosen material group. Synthetic presets and procedural maps only.
/// </summary>
public class LookMaterialTests : IDisposable
{
    private const string LookPreset = "Kestrel.Hana.3:/Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.vap";
    private const string BodyPreset = "Other.Body.2:/Custom/Atom/Person/Appearance/Other/Preset_Body.vap";

    private readonly TempDir _temp = new();
    private readonly string _addon;
    private readonly string _work;
    private int _runs;

    public LookMaterialTests()
    {
        _addon = _temp.File("AddonPackages");
        _work = _temp.File("work");
        Directory.CreateDirectory(_work);
        ImageIO.SavePng(JobTests.Gradient(16, 16, 3), Path.Combine(_work, "torso_D.png"));
        ImageIO.SavePng(JobTests.Gradient(16, 16, 3), Path.Combine(_work, "torso_S.png"));

        new VarBuilder("Kestrel", "Hana", 3)
            .AddTextureImage("Hana", "faceD.png", 8, 8, out var faceSelf)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.vap", LookJson(faceSelf).ToJsonString())
            .Build(_addon);
        new VarBuilder("Other", "Body", 2)
            .AddFile("Custom/Atom/Person/Appearance/Other/Preset_Body.vap", BodyJson().ToJsonString())
            .Build(_addon);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>A look's preset with every kind of storable a preset carries: what must stay as it is.</summary>
    private static JsonObject LookJson(string faceSelf) => new()
    {
        ["setUnlistedParamsToDefault"] = "true",
        ["storables"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "geometry",
                ["character"] = "Female 1",
                ["morphs"] = new JsonArray { new JsonObject { ["uid"] = "Nose Width", ["name"] = "Nose Width", ["value"] = "0.25" } },
                ["hair"] = new JsonArray { new JsonObject { ["id"] = "Kestrel.Bob.1:/Custom/Hair/Female/Kestrel/Bob/Bob.vam", ["internalId"] = "Bob" } },
                ["clothing"] = new JsonArray { new JsonObject { ["id"] = "Kestrel.Wear.2:/Custom/Clothing/Female/Kestrel/Top/Top.vam", ["enabled"] = "true" } },
            },
            new JsonObject
            {
                ["id"] = "skin",
                ["Skin Color"] = new JsonObject { ["h"] = "0.0445", ["s"] = "0.1355", ["v"] = "1" },
                ["Specular Color"] = new JsonObject { ["h"] = "0.0620", ["s"] = "0.1103", ["v"] = "1" },
                ["Subsurface Color"] = new JsonObject { ["h"] = "0.0698", ["s"] = "0.1870", ["v"] = "0.9020" },
                ["Diffuse Texture Offset"] = "0.032",
                ["Specular Intensity"] = "0.5",
                ["Gloss"] = "6",
                ["Specular Fresnel"] = "0.651",
                ["Diffuse Bumpiness"] = "0.551",
                ["Face"] = "Nude",
                ["renderQueue"] = "1999",
            },
            new JsonObject
            {
                ["id"] = "textures",
                ["faceDiffuseUrl"] = faceSelf,
                ["torsoDiffuseUrl"] = "Kestrel.Hana.latest:/Custom/Atom/Person/Textures/Kestrel/Hana/torsoD.jpg",
                ["torsoSpecularUrl"] = "",
                ["autoBlendGenitalTextures"] = "true",
            },
            new JsonObject { ["id"] = "irises", ["Gloss"] = "8", ["customTexture_MainTex"] = "" },
            new JsonObject { ["id"] = "Kestrel:BobMaterial", ["Gloss"] = "3" },
            new JsonObject { ["id"] = "BreastControl", ["mass"] = "0.6" },
        },
    };

    /// <summary>The body set's preset: its own surface settings; Specular Fresnel left at VaM's default.</summary>
    private static JsonObject BodyJson() => new()
    {
        ["setUnlistedParamsToDefault"] = "true",
        ["storables"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "skin",
                ["Skin Color"] = new JsonObject { ["h"] = "0.1", ["s"] = "0.5", ["v"] = "0.5" },
                ["Specular Intensity"] = "0.819",
                ["Gloss"] = "6.689",
                ["Specular Bumpiness"] = "2",
                ["Diffuse Bumpiness"] = "0",
                ["Gloss Texture Offset"] = "0.428",
            },
            new JsonObject { ["id"] = "textures", ["torsoDiffuseUrl"] = "SELF:/Custom/Atom/Person/Textures/Other/Body/torsoD.png" },
        },
    };

    private static readonly string[] Maps = ["torsoDiffuseUrl", "torsoSpecularUrl"];

    private JobResult Run(JobFile job, string? baseFolder = null)
    {
        job.Output = _temp.File("out" + _runs++);
        job.Packages = _addon;
        return JobRunner.Run(job, baseFolder ?? _temp.Path);
    }

    private JobFile Job(IReadOnlyDictionary<string, string>? setMaterial = null, string appearance = LookPreset) =>
        LookJob.Create(appearance, "Tester", "Swap",
            [new("torsoDiffuse", Path.Combine(_work, "torso_D.png")), new("torsoSpecular", Path.Combine(_work, "torso_S.png"))],
            setMaterial: setMaterial);

    private static Dictionary<string, object> Preset(JobResult result) =>
        (Dictionary<string, object>)JsonLite.Parse(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path));

    private Dictionary<string, object> Original(string entry, string var)
    {
        using var stream = PackageEntryReader.Open(Path.Combine(_addon, var), entry);
        return (Dictionary<string, object>)JsonLite.Parse(new StreamReader(stream).ReadToEnd());
    }

    private Dictionary<string, object> OriginalLook() => Original("Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.vap", "Kestrel.Hana.3.var");

    private Dictionary<string, string> BodySurface()
    {
        using var stream = PackageEntryReader.Open(Path.Combine(_addon, "Other.Body.2.var"), "Custom/Atom/Person/Appearance/Other/Preset_Body.vap");
        return LookMaterial.ReadSurface(new StreamReader(stream).ReadToEnd())!;
    }

    // --- the diff test --------------------------------------------------------------------------

    [Fact]
    public void From_the_character_the_preset_differs_only_in_texture_paths()
    {
        var result = Run(Job());

        var diff = Diff(OriginalLook(), Preset(result));

        // The two assigned slots, and the look's own face map named by its package (SELF:/ made absolute).
        Assert.Equal(["textures/faceDiffuseUrl", "textures/torsoDiffuseUrl", "textures/torsoSpecularUrl"], diff);
        Assert.DoesNotContain(result.Files, f => Path.GetFileName(f.Path).StartsWith("look-log"));
    }

    [Fact]
    public void From_the_set_the_preset_differs_only_in_texture_paths_and_the_surface_group()
    {
        var result = Run(Job(BodySurface()));

        var original = OriginalLook();
        var preset = Preset(result);
        var diff = Diff(original, preset);

        Assert.All(diff, path => Assert.True(
            path.StartsWith("textures/", StringComparison.Ordinal) && path.EndsWith("Url", StringComparison.Ordinal)
                || path.StartsWith("skin/", StringComparison.Ordinal) && LookMaterial.SurfaceKey(path["skin/".Length..]) is not null,
            path));
        Assert.Equal(
            ["skin/Diffuse Bumpiness", "skin/Gloss", "skin/Gloss Texture Offset", "skin/Specular Bumpiness", "skin/Specular Fresnel", "skin/Specular Intensity",
             "textures/faceDiffuseUrl", "textures/torsoDiffuseUrl", "textures/torsoSpecularUrl"],
            diff);

        var skin = Storable(preset, "skin");
        Assert.Equal("0.819", skin["Specular Intensity"]);
        Assert.Equal("6.689", skin["Gloss"]);
        Assert.Equal("0", skin["Diffuse Bumpiness"]);
        Assert.Equal("2", skin["Specular Bumpiness"]);
        Assert.Equal("0.428", skin["Gloss Texture Offset"]);
        // The set leaves Specular Fresnel at VaM's default; the preset sets unlisted settings to defaults.
        Assert.False(skin.ContainsKey("Specular Fresnel"));
        // Color and tint stay the character's.
        Assert.Equal(JsonLite.Write(Storable(original, "skin")["Skin Color"]), JsonLite.Write(skin["Skin Color"]));
        Assert.Equal("0.032", skin["Diffuse Texture Offset"]);
        // Other materials named Gloss are not the skin's.
        Assert.Equal("8", Storable(preset, "irises")["Gloss"]);
        Assert.Equal("3", Storable(preset, "Kestrel:BobMaterial")["Gloss"]);
        // Existing keys keep their place; new ones go after them.
        Assert.Equal(["id", "Skin Color", "Specular Color", "Subsurface Color", "Diffuse Texture Offset", "Specular Intensity", "Gloss", "Diffuse Bumpiness", "Face", "renderQueue",
            "Specular Bumpiness", "Gloss Texture Offset"], skin.Keys);
        var log = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("look-log")).Path);
        Assert.Contains("Specular Fresnel", log);
    }

    [Fact]
    public void Without_setUnlistedParamsToDefault_a_setting_the_set_leaves_at_default_keeps_the_characters_value()
    {
        var look = LookJson("SELF:/Custom/Atom/Person/Textures/Kestrel/Plain/faceD.png");
        look.Remove("setUnlistedParamsToDefault");
        new VarBuilder("Kestrel", "Plain", 1)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Preset_Plain.vap", look.ToJsonString())
            .Build(_addon);

        var result = Run(Job(BodySurface(), "Kestrel.Plain.1:/Custom/Atom/Person/Appearance/Kestrel/Preset_Plain.vap"));

        Assert.Equal("0.651", Storable(Preset(result), "skin")["Specular Fresnel"]);
        var log = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("look-log")).Path);
        Assert.Contains("kept from the look", log);
    }

    [Fact]
    public void A_preset_without_a_skin_storable_gets_one_with_the_sets_values_only()
    {
        var look = LookJson("SELF:/Custom/Atom/Person/Textures/Kestrel/Bare/faceD.png");
        var storables = look["storables"]!.AsArray();
        storables.Remove(storables.Single(s => (string)s!["id"]! == "skin"));
        new VarBuilder("Kestrel", "Bare", 1)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Preset_Bare.vap", look.ToJsonString())
            .Build(_addon);

        var preset = Preset(Run(Job(BodySurface(), "Kestrel.Bare.1:/Custom/Atom/Person/Appearance/Kestrel/Preset_Bare.vap")));

        var skin = Storable(preset, "skin");
        Assert.Equal(["id", "Specular Intensity", "Gloss", "Diffuse Bumpiness", "Specular Bumpiness", "Gloss Texture Offset"], skin.Keys);
    }

    [Fact]
    public void The_kept_job_carries_the_choice_and_reruns_byte_for_byte()
    {
        var first = Run(Job(BodySurface()));
        var kept = first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path;
        var job = JobFile.Load(kept);
        Assert.Equal("set", job.Parameters["material"]!.GetValue<string>());
        Assert.Equal("6.689", job.Parameters["setMaterial"]!["Gloss"]!.GetValue<string>());

        var again = Run(job, Path.GetDirectoryName(kept));

        var preset = File.ReadAllBytes(first.Files.Single(f => f.Path.EndsWith(".vap")).Path);
        Assert.Equal(preset, File.ReadAllBytes(again.Files.Single(f => f.Path.EndsWith(".vap")).Path));
    }

    // --- refusals and reading ------------------------------------------------------------------------

    [Fact]
    public void A_job_asking_for_the_sets_material_without_its_values_is_refused()
    {
        var job = Job();
        job.Parameters["material"] = "set";

        var ex = Assert.ThrowsAny<JobException>(() => Run(job));
        Assert.Contains("setMaterial", ex.Message);
    }

    [Fact]
    public void An_unknown_choice_or_setting_is_refused()
    {
        var job = Job();
        job.Parameters["material"] = "both";
        Assert.Contains("\"material\"", Assert.ThrowsAny<JobException>(() => Run(job)).Message);

        job = Job(new Dictionary<string, string> { ["Gloss"] = "6" });
        job.Parameters["setMaterial"]!["Skin Color"] = "1";
        Assert.Contains("Skin Color", Assert.ThrowsAny<JobException>(() => Run(job)).Message);
    }

    [Fact]
    public void Reading_the_surface_of_a_preset_and_a_scene_person()
    {
        var preset = LookMaterial.ReadSurface("""{ "storables" : [ { "id" : "skin", "Gloss" : "2", "Specular Intensity" : 1.5, "Skin Color" : { "h" : "0" } } ] }""")!;
        Assert.Equal(["Specular Intensity", "Gloss"], preset.Keys);
        Assert.Equal(("1.5", "2"), (preset["Specular Intensity"], preset["Gloss"]));
        Assert.Null(LookMaterial.ReadSurface("""{ "storables" : [ { "id" : "textures" } ] }""")); // says nothing about the material
        Assert.Null(LookMaterial.ReadSurface("not json"));

        const string scene = """
            { "atoms" : [
              { "id" : "Room", "type" : "CustomUnityAsset", "storables" : [ { "id" : "skin", "Gloss" : "9" } ] },
              { "id" : "Person", "type" : "Person", "storables" : [ { "id" : "skin", "Gloss" : "4" } ] },
              { "id" : "Person#2", "type" : "Person", "storables" : [ { "id" : "skin", "Gloss" : "5" } ] } ] }
            """;
        Assert.Equal("4", LookMaterial.ReadSurface(scene)!["Gloss"]);
        Assert.Equal("5", LookMaterial.ReadSurface(scene, "Person#2")!["Gloss"]);
        Assert.Null(LookMaterial.ReadSurface(scene, "Person#3"));
    }

    // --- helpers ---------------------------------------------------------------------------------

    private static Dictionary<string, object> Storable(Dictionary<string, object> preset, string id) =>
        ((List<object>)preset["storables"]).OfType<Dictionary<string, object>>().Single(s => (string)s["id"] == id);

    /// <summary>
    /// Every difference between two presets as "storable/key" (storables matched by id, values compared
    /// as VaM's JSON writes them), sorted. A storable added or removed is "storable" alone; any change
    /// outside the storables is "root/key".
    /// </summary>
    private static List<string> Diff(Dictionary<string, object> before, Dictionary<string, object> after)
    {
        var diff = new List<string>();
        foreach (var key in before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase).Where(k => k != "storables"))
        {
            if (!before.TryGetValue(key, out var a) || !after.TryGetValue(key, out var b) || JsonLite.Write(a) != JsonLite.Write(b))
                diff.Add("root/" + key);
        }
        var x = ById(before);
        var y = ById(after);
        Assert.Equal(x.Keys, y.Keys.Take(x.Count)); // storables keep their order
        foreach (var id in x.Keys.Union(y.Keys))
        {
            if (!x.TryGetValue(id, out var s) || !y.TryGetValue(id, out var t))
            {
                diff.Add(id);
                continue;
            }
            foreach (var key in s.Keys.Union(t.Keys, StringComparer.Ordinal))
            {
                if (!s.TryGetValue(key, out var a) || !t.TryGetValue(key, out var b) || JsonLite.Write(a) != JsonLite.Write(b))
                    diff.Add(id + "/" + key);
            }
        }
        diff.Sort(StringComparer.Ordinal);
        return diff;
    }

    private static Dictionary<string, Dictionary<string, object>> ById(Dictionary<string, object> preset)
    {
        var result = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        foreach (var storable in ((List<object>)preset["storables"]).OfType<Dictionary<string, object>>())
            result.Add((string)storable["id"], storable);
        return result;
    }
}
