using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P5-2: physics defaults kept between sessions, and the diff view.</summary>
public class PhysicsDefaultsTests
{
    private static readonly IDictionary<string, IDictionary<string, object>> Defaults = new Dictionary<string, IDictionary<string, object>>
    {
        ["BreastControl"] = new Dictionary<string, object> { ["mass"] = 0.35, ["useAuxBreastColliders"] = true },
        ["GluteControl"] = new Dictionary<string, object> { ["spring"] = 30.0 },
    };

    [Fact]
    public void Defaults_read_back_as_written_and_still_compare_by_value()
    {
        var json = PhysicsDefaults.ToJson(Defaults, "Person", new DateTimeOffset(2026, 11, 6, 1, 0, 0, TimeSpan.FromHours(1)));

        var read = PhysicsDefaults.FromJson(json)!;

        Assert.Contains("\"readFrom\" : \"Person\"", json);
        Assert.Equal(["BreastControl", "GluteControl"], read.Keys.OrderBy(k => k));
        Assert.True(PhysicsDiff.Same(read["breastcontrol"]["mass"], "0.350"));
        Assert.True(PhysicsDiff.Same(read["BreastControl"]["useAuxBreastColliders"], "true"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("{ \"schemaVersion\": 2, \"storables\": { \"BreastControl\": { \"mass\": \"1\" } } }")]
    [InlineData("{ \"schemaVersion\": 1, \"storables\": { } }")]
    public void Missing_broken_newer_or_empty_defaults_mean_read_them_again(string? json)
    {
        Assert.Null(PhysicsDefaults.FromJson(json!));
    }

    [Fact]
    public void Breast_storables_come_before_glute_ones()
    {
        Assert.Equal(["BreastControl", "BreastPhysicsMesh", "GluteControl", "LowerPhysicsMesh"], PhysicsDefaults.Storables);
    }

    [Fact]
    public void The_diff_view_has_a_badge_per_area_and_a_line_per_change()
    {
        List<PhysicsChange> changes =
        [
            new() { Area = PhysicsArea.Breast, Storable = "BreastControl", Parameter = "mass", Default = "0.35", Value = "0.6" },
            new() { Area = PhysicsArea.Breast, Storable = "BreastControl", Parameter = "extra", Value = "1" },
        ];

        Assert.Equal(
            "Person: breast 2 changed, glute default\n  BreastControl mass: 0.35 → 0.6\n  BreastControl extra: (no default) → 1",
            PhysicsDefaults.Text("Person", changes));
        Assert.Equal("Physics: 2 changed", PhysicsDefaults.Badge([changes, []]));
        Assert.Equal("Physics: default", PhysicsDefaults.Badge([[]]));
    }
}
