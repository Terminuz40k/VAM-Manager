using VarManager.Core.Index;
using VarManager.Core.Sorting;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Sorting;

/// <summary>D16-1: the type list and the priority rule live in PackageTypes.json; checked on fixture packages.</summary>
public class PackageTypesTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _data;

    public PackageTypesTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private async Task<string> DetectAsync(VarBuilder builder)
    {
        var path = builder.Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var record = service.Current.ByPath(path)!;
        return PackageTypeInfo.Of(record, LookDetection.For(record).IsLook, null).Type.Id;
    }

    [Fact]
    public void The_built_in_file_lists_the_backlog_types_in_priority_order()
    {
        var types = PackageTypes.Current;

        Assert.Equal(["Looks", "Scenes", "Plugins", "Hair", "Clothing", "Morphs", "Textures", "Other"], types.Types.Select(t => t.Id));
        Assert.Equal("Other", types.Fallback.Id);
        Assert.All(types.Types, t => Assert.Equal(t.Id, t.Folder));
        Assert.Same(types.Find("Hair"), types.Find("hair"));
        Assert.Null(types.Find("Vehicles"));
        Assert.Null(types.Find(null));
    }

    [Fact]
    public async Task Each_kind_of_package_gets_its_type()
    {
        Assert.Equal("Looks", await DetectAsync(new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana")));
        Assert.Equal("Scenes", await DetectAsync(new VarBuilder("Kestrel", "Dance", 1).AddScene("Dance", persons: 3)));
        Assert.Equal("Plugins", await DetectAsync(new VarBuilder("Kestrel", "Tool", 1).AddPlugin("Tool", VarBuilder.HarmlessPlugin)));
        Assert.Equal("Hair", await DetectAsync(new VarBuilder("Velvet", "Bob", 1).AddHair("Bob")));
        Assert.Equal("Clothing", await DetectAsync(new VarBuilder("Velvet", "Dress", 1).AddClothing("Dress")));
        Assert.Equal("Morphs", await DetectAsync(new VarBuilder("Velvet", "Shapes", 1).AddMorph("Nose")));
        Assert.Equal("Textures", await DetectAsync(new VarBuilder("Velvet", "Skin", 1).AddTexture("Skin_D")));
        Assert.Equal("Other", await DetectAsync(new VarBuilder("Velvet", "Empty", 1)));
    }

    [Fact]
    public async Task A_package_with_several_kinds_gets_the_one_listed_highest()
    {
        // Hair with its own morphs and textures is hair; clothing with hair is hair (Hair is listed first).
        Assert.Equal("Hair", await DetectAsync(new VarBuilder("Velvet", "Bun", 1).AddHair("Bun").AddMorph("Bun").AddTexture("Bun_D")));
        Assert.Equal("Hair", await DetectAsync(new VarBuilder("Velvet", "Set", 1).AddClothing("Top").AddHair("Tail")));
        // A scene that bundles a plugin and clothing is a scene.
        Assert.Equal("Scenes", await DetectAsync(new VarBuilder("Velvet", "Club", 1).AddScene("Club", persons: 3).AddPlugin("Lights", VarBuilder.HarmlessPlugin).AddClothing("Top")));
    }

    [Fact]
    public void The_look_fact_comes_from_the_look_verdict_and_wins()
    {
        var facts = new PackageFacts(Look: true, Scenes: 1, Plugins: 1, Hair: 1, Clothing: 1, Morphs: 1, Textures: 1, Presets: 1);

        Assert.Equal("Looks", PackageTypes.Current.Detect(facts).Id);
        Assert.Equal("Scenes", PackageTypes.Current.Detect(facts with { Look = false }).Id);
    }

    [Fact]
    public void A_user_choice_wins_and_an_unknown_one_is_ignored()
    {
        var record = new IndexRecord { Path = _temp.Combine("Velvet.Bob.1.var"), Location = PackageLocation.AddonPackages, Content = new IndexContent { Hair = 1 } };

        var chosen = PackageTypeInfo.Of(record, isLook: false, chosenId: "clothing");
        var unknown = PackageTypeInfo.Of(record, isLook: false, chosenId: "Vehicles");

        Assert.Equal("Clothing", chosen.Type.Id);
        Assert.Equal("Hair", chosen.Detected.Id);
        Assert.True(chosen.IsChosen);
        Assert.Equal("Hair", unknown.Type.Id);
        Assert.False(unknown.IsChosen);
    }

    [Fact]
    public void Parse_reads_comments_and_defaults_folder_and_label_to_the_id()
    {
        var types = PackageTypes.Parse("""
            // comment
            { "version": 3, "types": [
              { "id": "Hair", "folder": "Hairstyles", "when": ["hair"] },
              { "id": "Rest", "when": ["always"] },
            ] }
            """);

        Assert.Equal(3, types.Version);
        Assert.Equal("Hairstyles", types.Find("Hair")!.Folder);
        Assert.Equal("Rest", types.Find("Rest")!.Label);
        Assert.Equal("Rest", types.Find("Rest")!.Folder);
    }

    [Theory]
    [InlineData("""{ "types": [] }""")]
    [InlineData("""{ "types": [ { "id": "Hair", "when": ["hair"] } ] }""")]
    [InlineData("""{ "types": [ { "id": "Hair", "when": ["wigs"] }, { "id": "Other", "when": ["always"] } ] }""")]
    [InlineData("""{ "types": [ { "id": "Hair", "when": [] }, { "id": "Other", "when": ["always"] } ] }""")]
    [InlineData("""{ "types": [ { "id": "Hair", "when": ["hair"] }, { "id": "hair", "when": ["always"] } ] }""")]
    [InlineData("""{ "types": [ { "id": "Hair", "folder": "A", "when": ["hair"] }, { "id": "Other", "folder": "a", "when": ["always"] } ] }""")]
    [InlineData("""{ "types": [ { "id": "Hair", "folder": "a/b", "when": ["hair"] }, { "id": "Other", "when": ["always"] } ] }""")]
    [InlineData("""{ "types": [ { "id": "", "when": ["always"] } ] }""")]
    [InlineData("not json")]
    public void Parse_refuses_a_file_that_cant_be_used(string json)
    {
        Assert.Throws<InvalidDataException>(() => PackageTypes.Parse(json));
    }
}
