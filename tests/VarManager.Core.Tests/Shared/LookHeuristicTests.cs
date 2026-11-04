using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

public class LookHeuristicTests
{
    private static LookFacts Facts(int presets, params (int? Persons, int? Props)[] scenes) =>
        new(presets, scenes.Select(s => new LookScene(s.Persons, s.Props)).ToList());

    [Fact]
    public void An_appearance_preset_makes_a_look_whatever_the_scenes_hold()
    {
        var verdict = LookHeuristic.Detect(Facts(2, (0, 40)));

        Assert.True(verdict.IsLook);
        Assert.Equal("Ships 2 appearance presets", verdict.Reason);
        Assert.False(verdict.Overridden);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 6)]
    public void A_scene_with_one_or_two_people_and_few_props_is_a_look(int persons, int props) =>
        Assert.True(LookHeuristic.Detect(Facts(0, (persons, props))).IsLook);

    [Theory]
    [InlineData(0, 0, "Has a scene without a person")]
    [InlineData(3, 0, "Has a scene with 3 people")]
    [InlineData(1, 7, "Has a scene with 7 props")]
    public void Environments_crowds_and_full_sets_are_not_looks(int persons, int props, string reason)
    {
        var verdict = LookHeuristic.Detect(Facts(0, (1, 0), (persons, props)));

        Assert.False(verdict.IsLook);
        Assert.Equal(reason, verdict.Reason);
    }

    [Fact]
    public void No_preset_and_no_scene_is_not_a_look() =>
        Assert.Equal("No appearance preset or scene", LookHeuristic.Detect(Facts(0)).Reason);

    [Fact]
    public void Unreadable_scenes_are_left_out()
    {
        Assert.True(LookHeuristic.Detect(Facts(0, (null, null), (1, 2))).IsLook);
        Assert.Equal("Its scenes couldn't be read", LookHeuristic.Detect(Facts(0, (null, null))).Reason);
    }

    [Fact]
    public void An_unknown_prop_count_does_not_count_against_a_package() =>
        Assert.True(LookHeuristic.Detect(Facts(0, (1, null))).IsLook);

    [Fact]
    public void An_override_wins_both_ways()
    {
        var look = LookHeuristic.Resolve(Facts(0), LookOverride.Look);
        var notLook = LookHeuristic.Resolve(Facts(1), LookOverride.NotLook);

        Assert.True(look.IsLook);
        Assert.True(look.Overridden);
        Assert.False(notLook.IsLook);
        Assert.True(notLook.Overridden);
        Assert.True(LookHeuristic.Resolve(Facts(1), LookOverride.None).IsLook);
    }
}
