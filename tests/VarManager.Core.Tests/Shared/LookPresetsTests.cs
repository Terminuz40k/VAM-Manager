using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P3-1 and P3-2: the presets a look can apply and the scenes it can open.</summary>
public class LookPresetsTests
{
    private static readonly PluginLook Look = new()
    {
        FullName = "Kestrel.Hana.1",
        Scenes = [new PluginScene { Path = "Saves/scene/Hana Beach.json" }, new PluginScene { Path = "Saves/scene/sub/Studio.json" }],
    };

    [Fact]
    public void Shipped_presets_come_first_then_generated_ones_each_by_name()
    {
        var choices = LookPresets.Presets(Look,
            ["Custom/Atom/Person/Appearance/Kestrel/Preset_Zoe.vap", "Custom/Atom/Person/Appearance/Kestrel/Preset_Zoe.jpg", "Custom/Atom/Person/Appearance/Kestrel/Ann.vap",
             "Saves/Person/appearance/Old.json", "Custom/Clothing/Female/Kestrel/Dress.vap"],
            ["Custom/Atom/Person/Appearance/Kestrel/Hana/Preset_Hana Beach_Person.vap"]);

        Assert.Equal(["Ann", "Zoe", "Hana Beach_Person (generated)"], choices.Select(c => c.Label));
        Assert.Equal("Kestrel.Hana.1:/Custom/Atom/Person/Appearance/Kestrel/Ann.vap", choices[0].Path);
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Hana/Preset_Hana Beach_Person.vap", choices[2].Path);
        Assert.True(choices[2].Generated);
    }

    [Fact]
    public void A_look_without_presets_has_nothing_to_apply()
    {
        Assert.Empty(LookPresets.Presets(Look, null!, null!));
    }

    [Fact]
    public void Scenes_open_from_inside_the_package()
    {
        var scenes = LookPresets.Scenes(Look);

        Assert.Equal(["Hana Beach", "Studio"], scenes.Select(s => s.Label));
        Assert.Equal("Kestrel.Hana.1:/Saves/scene/sub/Studio.json", scenes[1].Path);
    }

    [Fact]
    public void Labels_with_the_same_name_are_numbered()
    {
        var labels = LookPresets.Labels([new LookChoice { Label = "Look" }, new LookChoice { Label = "look" }, new LookChoice { Label = "Other" }]);

        Assert.Equal(["Look", "look (2)", "Other"], labels);
    }
}
