using System.Text.Json.Nodes;
using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P5-1: a look's breast and glute physics against the defaults.</summary>
public class PhysicsDiffTests
{
    /// <summary>Defaults as a fresh Person atom has them (numbers as VaM writes them).</summary>
    private static readonly IDictionary<string, IDictionary<string, object>> Defaults = new Dictionary<string, IDictionary<string, object>>
    {
        ["BreastControl"] = new Dictionary<string, object> { ["mass"] = "0.35", ["spring"] = "45", ["damper"] = "0.1", ["useAuxBreastColliders"] = "true" },
        ["BreastPhysicsMesh"] = new Dictionary<string, object> { ["softVerticesColliderRadius"] = "0.025" },
        ["GluteControl"] = new Dictionary<string, object> { ["mass"] = "0.3", ["spring"] = "30" },
        ["LowerPhysicsMesh"] = new Dictionary<string, object> { ["on"] = "true" },
    };

    private static string Scene(params JsonObject[] storables) => new JsonObject
    {
        ["atoms"] = new JsonArray(
            new JsonObject { ["id"] = "Person", ["type"] = "Person", ["storables"] = new JsonArray(storables) },
            new JsonObject { ["id"] = "Lamp", ["type"] = "InvisibleLight", ["storables"] = new JsonArray(new JsonObject { ["id"] = "BreastControl", ["mass"] = "9" }) }),
    }.ToJsonString();

    [Fact]
    public void A_sparse_scene_lists_only_what_it_sets_away_from_the_default()
    {
        var scene = Scene(
            new JsonObject { ["id"] = "GluteControl", ["spring"] = "55" },
            new JsonObject { ["id"] = "BreastControl", ["mass"] = "0.50", ["spring"] = "45.0" },
            new JsonObject { ["id"] = "skin", ["Gloss"] = "2" });

        var changes = PhysicsDiff.ForAtom(scene, "Person", Defaults);

        Assert.Equal(
            [(PhysicsArea.Breast, "BreastControl", "mass", "0.35", "0.50"), (PhysicsArea.Glute, "GluteControl", "spring", "30", "55")],
            changes.Select(c => (c.Area, c.Storable, c.Parameter, c.Default, c.Value)));
        Assert.Equal("1 changed", PhysicsDiff.Badge(changes, PhysicsArea.Breast));
        Assert.Equal("1 changed", PhysicsDiff.Badge(changes, PhysicsArea.Glute));
    }

    [Fact]
    public void A_full_preset_with_every_value_at_its_default_shows_no_change()
    {
        var preset = new JsonObject
        {
            ["setUnlistedParamsToDefault"] = "true",
            ["storables"] = new JsonArray(
                new JsonObject { ["id"] = "BreastControl", ["mass"] = "0.3500", ["spring"] = "45", ["damper"] = "0.1", ["useAuxBreastColliders"] = "True" },
                new JsonObject { ["id"] = "BreastPhysicsMesh", ["softVerticesColliderRadius"] = "0.025" },
                new JsonObject { ["id"] = "LowerPhysicsMesh", ["on"] = "true" }),
        }.ToJsonString();

        var changes = PhysicsDiff.ForPreset(preset, Defaults);

        Assert.Empty(changes);
        Assert.Equal("default", PhysicsDiff.Badge(changes, PhysicsArea.Breast));
    }

    [Fact]
    public void A_parameter_the_defaults_dont_know_is_shown_with_no_default()
    {
        var changes = PhysicsDiff.ForAtom(Scene(new JsonObject { ["id"] = "LowerPhysicsMesh", ["newThing"] = "1", ["on"] = "false" }), "Person", Defaults);

        Assert.Equal([("newThing", null, "1"), ("on", "true", "false")], changes.Select(c => (c.Parameter, (string?)c.Default, c.Value)));
    }

    [Theory]
    [InlineData("0.50", "0.5", true)]
    [InlineData("45", "45.000001", true)]
    [InlineData("0.35", "0.36", false)]
    [InlineData("True", "true", true)]
    [InlineData("true", "1", false)]
    [InlineData("abc", "abc", true)]
    public void Values_compare_like_VaM_means_them(string a, string b, bool same)
    {
        Assert.Equal(same, PhysicsDiff.Same(a, b));
    }

    [Fact]
    public void No_atom_or_no_physics_gives_no_changes()
    {
        Assert.Empty(PhysicsDiff.ForAtom(Scene(new JsonObject { ["id"] = "skin" }), "Person", Defaults));
        Assert.Empty(PhysicsDiff.ForAtom(Scene(), "Nobody", Defaults));
        Assert.Empty(PhysicsDiff.ForAtom("[ ]", "Person", Defaults));
    }
}
