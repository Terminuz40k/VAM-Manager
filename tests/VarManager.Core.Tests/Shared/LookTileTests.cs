using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P2-2: which image a tile uses, its badges and paging.</summary>
public class LookTileTests
{
    private static PluginLook Look(int presets = 1, int missing = 0, bool installed = true, bool disabled = false, params string[] scenes) => new()
    {
        FullName = "Kestrel.Hana.3",
        Creator = "Kestrel",
        Package = "Hana",
        Version = 3,
        AppearancePresets = presets,
        Installed = installed,
        Disabled = disabled,
        MissingDependencies = Enumerable.Range(0, missing).Select(i => $"Gone.Dep{i}.1").ToList(),
        Scenes = scenes.Select(s => new PluginScene { Path = s, Persons = 1 }).ToList(),
    };

    [Fact]
    public void A_preset_image_beats_the_scene_image()
    {
        var look = Look(scenes: "Saves/scene/Hana.json");
        string[] listed =
        [
            "Kestrel.Hana.3:/Saves/scene/Hana.json", "Kestrel.Hana.3:/Saves/scene/Hana.jpg",
            "Kestrel.Hana.3:/Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.vap", "Kestrel.Hana.3:/Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.jpg",
        ];

        var images = LookTile.Images(look, listed.Select(LookTile.Entry));

        Assert.Equal(["Kestrel.Hana.3:/Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.jpg", "Kestrel.Hana.3:/Saves/scene/Hana.jpg"], images);
    }

    [Fact]
    public void Without_a_preset_the_scene_image_is_used()
    {
        var images = LookTile.Images(Look(presets: 0, scenes: "Saves/scene/Hana.json"), ["Saves/scene/Hana.json", "Saves/scene/Hana.jpg"]);

        Assert.Equal(["Kestrel.Hana.3:/Saves/scene/Hana.jpg"], images);
    }

    [Fact]
    public void When_the_files_cannot_be_listed_each_scene_image_is_a_guess()
    {
        var images = LookTile.Images(Look(scenes: ["Saves/scene/A.json", "Saves/scene/sub/B.json"]), null!);

        Assert.Equal(["Kestrel.Hana.3:/Saves/scene/A.jpg", "Kestrel.Hana.3:/Saves/scene/sub/B.jpg"], images);
    }

    [Fact]
    public void A_texture_jpg_is_never_the_image()
    {
        var images = LookTile.Images(Look(scenes: []), ["Custom/Atom/Person/Textures/Kestrel/face.jpg"]);

        Assert.Empty(images);
    }

    [Theory]
    [InlineData("Kestrel.Hana.3:/Saves/scene/A.jpg", "Saves/scene/A.jpg")]
    [InlineData("Kestrel.Hana.3:\\Saves\\scene\\A.jpg", "Saves/scene/A.jpg")]
    [InlineData("Saves/scene/A.jpg", "Saves/scene/A.jpg")]
    public void Listed_paths_become_package_entries(string path, string entry)
    {
        Assert.Equal(entry, LookTile.Entry(path));
    }

    [Theory]
    [InlineData(2, false, PresetKind.Shipped, "Preset")]
    [InlineData(1, true, PresetKind.Shipped, "Preset")]
    [InlineData(0, true, PresetKind.Generated, "Generated preset")]
    [InlineData(0, false, PresetKind.None, "No preset")]
    public void The_preset_badge_says_shipped_generated_or_none(int presets, bool generated, int kind, string badge)
    {
        Assert.Equal(kind, LookTile.Preset(Look(presets: presets), generated));
        Assert.Equal(badge, LookTile.PresetBadge(kind));
    }

    [Theory]
    [InlineData(0, "Dependencies OK")]
    [InlineData(1, "1 missing")]
    [InlineData(12, "12 missing")]
    public void The_dependency_badge_counts_what_is_missing(int missing, string badge)
    {
        Assert.Equal(badge, LookTile.DependencyBadge(Look(missing: missing)));
    }

    [Fact]
    public void The_tile_text_has_the_label_marks_and_badges()
    {
        var look = Look(missing: 2);
        look.Favorite = true;
        look.Rating = 3;

        Assert.Equal("Kestrel · Hana · v3\n♥ ★★★ Preset · 2 missing", LookTile.Text(look, PresetKind.Shipped));
        Assert.EndsWith("· Archive only", LookTile.Text(Look(installed: false), PresetKind.Shipped));
        Assert.EndsWith("· Disabled", LookTile.Text(Look(installed: false, disabled: true), PresetKind.Shipped));
    }

    [Fact]
    public void Paging_counts_from_one_for_people()
    {
        var looks = Enumerable.Range(0, 17).Select(_ => Look()).ToList();

        var last = LookFilter.Page(looks, 5, LookTile.PageSize, out var pages);

        Assert.Equal(3, pages);
        Assert.Single(last);
        Assert.Equal("Page 3 of 3", LookTile.PageText(2, pages));
        Assert.Equal("Page 1 of 1", LookTile.PageText(0, 0));
    }
}
