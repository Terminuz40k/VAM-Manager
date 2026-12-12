using VarManager.App.TextureStudio;
using VarManager.Core.User;
using VarManager.Textures.Looks;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>T6-3: the Body swap tab's skin material choice, remembered per body set in user.json.</summary>
public class BodySwapMaterialTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private BodySwapTabViewModel Tab => _fixture.Studio.BodySwap;

    private void PickBody(string label) =>
        _fixture.Studio.BodySets.Selected = _fixture.Studio.BodySets.Items.Single(i => i.Label == label);

    [Fact]
    public void The_default_is_the_looks_own_and_nothing_is_stored()
    {
        _fixture.PickBoth();

        Assert.Equal(LookMaterial.FromCharacter, Tab.Material);
        Assert.Null(Tab.ReadSetMaterial());
        Assert.Null(_fixture.User.TextureSetMaterial(_fixture.Studio.BodySet!.Key));
    }

    [Fact]
    public void The_choice_is_remembered_per_body_set_and_survives_a_restart()
    {
        _fixture.PickBoth();
        var tan = _fixture.Studio.BodySet!.Key;

        Tab.SelectMaterial(LookMaterial.FromSet);
        Assert.Equal("set", _fixture.User.TextureSetMaterial(tan));

        PickBody("Hana");
        Assert.Equal(LookMaterial.FromCharacter, Tab.Material); // another set keeps its own (the default)
        Assert.Null(_fixture.User.TextureSetMaterial(_fixture.Studio.BodySet!.Key));

        PickBody("Tan");
        Assert.Equal(LookMaterial.FromSet, Tab.Material);

        var reloaded = new UserStore(_fixture.Data);
        reloaded.Load();
        Assert.Equal("set", reloaded.TextureSetMaterial(tan));
    }

    /// <summary>T5-6: the colour of nipples and genitals is remembered the same way; a value this version doesn't know is kept, not used.</summary>
    [Fact]
    public void The_feature_colour_is_remembered_per_body_set_and_natural_is_the_default()
    {
        _fixture.PickBoth();
        var tan = _fixture.Studio.BodySet!.Key;
        Assert.Equal("natural", Tab.FeatureColour);
        Assert.Null(_fixture.User.TextureSetFeatureColour(tan));

        Tab.SelectFeatureColour("vibrant");
        PickBody("Hana");
        Assert.Equal("natural", Tab.FeatureColour);
        Assert.Contains("\"natural\"", Tab.JobJson);
        PickBody("Tan");
        Assert.Equal("vibrant", Tab.FeatureColour);
        Assert.Contains("\"vibrant\"", Tab.JobJson);

        var reloaded = new UserStore(_fixture.Data);
        reloaded.Load();
        Assert.Equal("vibrant", reloaded.TextureSetFeatureColour(tan));

        _fixture.User.SetTextureSetFeatureColour(tan, "a newer choice");
        PickBody("Hana");
        PickBody("Tan");
        Assert.Equal("natural", Tab.FeatureColour);
        Assert.Equal("a newer choice", _fixture.User.TextureSetFeatureColour(tan));
    }

    [Fact]
    public void The_sets_settings_are_read_from_its_preset()
    {
        _fixture.PickBoth();
        Tab.SelectMaterial(LookMaterial.FromSet);

        var values = Tab.ReadSetMaterial();

        Assert.NotNull(values);
        Assert.Equal("6", values!["Gloss"]); // the fixture's preset writes skin Gloss 6
    }

    [Fact]
    public void A_folder_set_has_no_settings_of_its_own()
    {
        PickBody("Skin");
        Tab.SelectMaterial(LookMaterial.FromSet);

        Assert.Null(Tab.ReadSetMaterial());
        Assert.Contains("no skin settings of its own", Tab.MaterialText);
    }
}
