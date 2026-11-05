using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P4-1: presets from a scene's Person atom.</summary>
public class PresetTransformTests
{
    private static JsonObject Storable(string id, params (string Key, JsonNode? Value)[] fields)
    {
        var o = new JsonObject { ["id"] = id };
        foreach (var (key, value) in fields)
            o[key] = value;
        return o;
    }

    /// <summary>A scene like VaM saves: a Person atom with everything a real one has, a second plain one, and a non-person atom.</summary>
    private static string Scene() => new JsonObject
    {
        ["version"] = "1.22.0.3",
        ["atoms"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "Person",
                ["type"] = "Person",
                ["storables"] = new JsonArray(
                    Storable("geometry", ("character", "Female 1"), ("hair", new JsonArray(new JsonObject { ["id"] = "SELF:/Custom/Hair/Female/Kestrel/Bob/Bob.vam", ["enabled"] = "true" })),
                        ("clothing", new JsonArray(new JsonObject { ["id"] = "WornBoots", ["internalId"] = "WornBoots", ["enabled"] = "true" })),
                        ("morphs", new JsonArray(new JsonObject { ["uid"] = "SELF:/Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmi", ["value"] = "0.65" }))),
                    Storable("skin", ("Diffuse Color", "1,1,1")),
                    Storable("textures", ("faceDiffuseUrl", "SELF:/Custom/Atom/Person/Textures/face_D.jpg")),
                    Storable("SELF:/Custom/Hair/Female/Kestrel/Bob/Bob.vam:Bob", ("cling", "0.4")),
                    Storable("Kestrel:BobSim", ("stiffness", "0.2")),
                    Storable("EyelidControl", ("blinkEnabled", "true")),
                    Storable("control", ("position", new JsonObject { ["x"] = "0" })),
                    Storable("hipControl", ("localPosition", new JsonObject { ["x"] = "0" })),
                    Storable("hip", ("rootPosition", new JsonObject { ["x"] = "0" })),
                    Storable("rThigh", ("position", new JsonObject { ["x"] = "0" }), ("rotation", new JsonObject { ["x"] = "0" })),
                    Storable("LipTrigger", ("trigger", new JsonObject())),
                    Storable("PluginManager", ("plugins", new JsonObject { ["plugin#0"] = "Some.Plugin.1:/Custom/Scripts/X.cs" })),
                    Storable("plugin#0_X", ("enabled", "true")),
                    Storable("AppearancePresets", ("presetName", "")),
                    Storable("hipAnimation", ("steps", new JsonArray())),
                    Storable("BreastControl", ("mass", "0.5"), ("spring", "45")),
                    Storable("BreastPhysicsMesh", ("softVerticesColliderRadius", "0.03")),
                    Storable("GluteControl", ("mass", "0.3")),
                    Storable("LowerPhysicsMesh", ("on", "true")),
                    Storable("BuiltInShirtMaterial", ("Diffuse Color", "1,0,0")),
                    Storable("WornBootsSimWrapControl", ("wrap", "1")),
                    Storable("HeadAudioSource", ("volume", "1")),
                    Storable("Mystery", ("whatever", "1"))),
            },
            new JsonObject { ["id"] = "Person#2", ["type"] = "Person", ["storables"] = new JsonArray(Storable("skin", ("Gloss", "2"))) },
            new JsonObject { ["id"] = "Room", ["type"] = "CustomUnityAsset", ["storables"] = new JsonArray(Storable("skin")) }),
    }.ToJsonString();

    private static List<string> Ids(string preset) =>
        JsonNode.Parse(preset)!["storables"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).ToList();

    [Fact]
    public void Lists_the_Person_atoms_in_scene_order()
    {
        Assert.Equal(["Person", "Person#2"], PresetTransform.PersonAtoms(Scene()));
    }

    [Fact]
    public void The_appearance_preset_keeps_appearance_and_items_and_names_the_package_instead_of_SELF()
    {
        var presets = PresetTransform.Extract(Scene(), "Person", "Kestrel.Hana.3")!;

        Assert.Equal(
            ["geometry", "skin", "textures", "Kestrel.Hana.3:/Custom/Hair/Female/Kestrel/Bob/Bob.vam:Bob", "Kestrel:BobSim", "EyelidControl", "WornBootsSimWrapControl"],
            Ids(presets.Appearance));
        Assert.DoesNotContain("SELF:/", presets.Appearance);
        Assert.Contains("\"Kestrel.Hana.3:/Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmi\"", presets.Appearance);
        Assert.Equal(4, presets.ReferencesRewritten);
        Assert.Equal("true", JsonNode.Parse(presets.Appearance)!["setUnlistedParamsToDefault"]!.GetValue<string>());
        Assert.Equal(["Mystery"], presets.LeftOut);
    }

    [Fact]
    public void Physics_goes_to_breast_and_glute_presets_and_not_the_appearance()
    {
        var presets = PresetTransform.Extract(Scene(), "Person", "Kestrel.Hana.3")!;

        Assert.Equal(["BreastControl", "BreastPhysicsMesh"], Ids(presets.BreastPhysics!));
        Assert.Equal(["GluteControl", "LowerPhysicsMesh"], Ids(presets.GlutePhysics!));
        Assert.Equal("45", JsonNode.Parse(presets.BreastPhysics!)!["storables"]![0]!["spring"]!.GetValue<string>());
        Assert.DoesNotContain("BreastControl", presets.Appearance);

        var plain = PresetTransform.Extract(Scene(), "Person#2", "Kestrel.Hana.3")!;
        Assert.Null(plain.BreastPhysics);
        Assert.Null(plain.GlutePhysics);
        Assert.Equal(["skin"], Ids(plain.Appearance));
    }

    [Fact]
    public void Changed_physics_join_the_appearance_preset_and_default_physics_stay_out()
    {
        // The scene's breast mass (0.5) differs from the default; its glute values are the defaults.
        var defaults = new Dictionary<string, IDictionary<string, object>>
        {
            ["BreastControl"] = new Dictionary<string, object> { ["mass"] = "0.35", ["spring"] = "45" },
            ["BreastPhysicsMesh"] = new Dictionary<string, object> { ["softVerticesColliderRadius"] = "0.03" },
            ["GluteControl"] = new Dictionary<string, object> { ["mass"] = "0.30" },
            ["LowerPhysicsMesh"] = new Dictionary<string, object> { ["on"] = "true" },
        };

        var presets = PresetTransform.Extract(Scene(), "Person", "Kestrel.Hana.3", defaults)!;

        Assert.Contains("BreastControl", Ids(presets.Appearance));
        Assert.Contains("BreastPhysicsMesh", Ids(presets.Appearance));
        Assert.DoesNotContain("GluteControl", Ids(presets.Appearance));
        Assert.DoesNotContain("LowerPhysicsMesh", Ids(presets.Appearance));
        Assert.NotNull(presets.BreastPhysics);
        Assert.NotNull(presets.GlutePhysics);
    }

    [Fact]
    public void Physics_all_at_their_defaults_stay_out_of_the_appearance_preset()
    {
        var defaults = new Dictionary<string, IDictionary<string, object>>
        {
            ["BreastControl"] = new Dictionary<string, object> { ["mass"] = "0.5", ["spring"] = "45" },
            ["BreastPhysicsMesh"] = new Dictionary<string, object> { ["softVerticesColliderRadius"] = "0.03" },
            ["GluteControl"] = new Dictionary<string, object> { ["mass"] = "0.3" },
            ["LowerPhysicsMesh"] = new Dictionary<string, object> { ["on"] = "true" },
        };

        var presets = PresetTransform.Extract(Scene(), "Person", "Kestrel.Hana.3", defaults)!;

        Assert.DoesNotContain("BreastControl", presets.Appearance);
        Assert.DoesNotContain("GluteControl", presets.Appearance);
    }

    [Fact]
    public void Output_reads_back_with_both_JSON_readers_and_keeps_values_as_written()
    {
        var presets = PresetTransform.Extract(Scene(), "Person", "Kestrel.Hana.3")!;

        var strict = JsonDocument.Parse(presets.Appearance);
        var lite = (Dictionary<string, object>)JsonLite.Parse(presets.Appearance);
        Assert.Equal(7, strict.RootElement.GetProperty("storables").GetArrayLength());
        Assert.Equal(7, ((List<object>)lite["storables"]).Count);
        Assert.Contains("\"Diffuse Color\" : \"1,1,1\"", presets.Appearance);
        Assert.Contains("\"value\" : \"0.65\"", presets.Appearance);
    }

    [Fact]
    public void JsonLite_writes_what_it_reads()
    {
        const string json = "{ \"a\" : [ 1, 2.5, -300 ], \"b\" : { }, \"c\" : [ ], \"d\" : \"q\\\"\\\\\\n\", \"e\" : null, \"f\" : true }";

        var written = JsonLite.Write(JsonLite.Parse(json));

        Assert.Equal(JsonNode.Parse(json)!.ToJsonString(), JsonNode.Parse(written)!.ToJsonString());
        Assert.Contains("\n   \"a\" : [ \n      1, \n", written);
    }

    [Fact]
    public void File_names_follow_the_scene_and_atom_and_stay_legal()
    {
        Assert.Equal("Preset_Hana_Person.vap", PresetTransform.FileName("Saves/scene/Hana.json", "Person"));
        Assert.Equal("Preset_Hana_Person#2.vap", PresetTransform.FileName("Hana.json", "Person#2"));
        Assert.Equal("Preset_a_b_Odd_ name.vap", PresetTransform.FileName("Saves\\scene\\a:b.json", "Odd/ name"));
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Hana", PresetTransform.Folder(PresetTransform.AppearanceRoot, "Kestrel", "Hana"));
        Assert.Equal("Custom/Atom/Person/BreastPhysics/Kestrel/Hana", PresetTransform.Folder(PresetTransform.BreastPhysicsRoot, "Kestrel", "Hana"));
    }

    [Fact]
    public void An_unknown_atom_gives_null_and_bad_JSON_a_format_error()
    {
        Assert.Null(PresetTransform.Extract(Scene(), "Room", "Kestrel.Hana.3"));
        Assert.Null(PresetTransform.Extract(Scene(), "Nobody", "Kestrel.Hana.3"));
        Assert.Throws<FormatException>(() => PresetTransform.Extract("{ not json", "Person", "Kestrel.Hana.3"));
        Assert.Empty(PresetTransform.PersonAtoms("[ ]"));
    }
}
