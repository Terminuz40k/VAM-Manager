using System.IO.Compression;
using VarManager.Core.Debloat;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>D12-1: a look's files grouped into hair, clothing, morph and texture items.</summary>
public class AssetGrouperTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private IReadOnlyList<AssetItem> Group(VarBuilder builder)
    {
        using var zip = ZipFile.OpenRead(builder.Build(_temp.Path));
        return AssetGrouper.Group(zip.Entries.Select(e => e.FullName));
    }

    [Fact]
    public void A_hair_item_is_its_vam_vab_vaj_and_texture()
    {
        var hair = Assert.Single(Group(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana").AddHair("Bob")));

        Assert.Equal(AssetKind.Hair, hair.Kind);
        Assert.Equal("Bob", hair.Name);
        Assert.Equal(
            ["Custom/Hair/Female/Kestrel/Bob/Bob.vam", "Custom/Hair/Female/Kestrel/Bob/Bob.vab", "Custom/Hair/Female/Kestrel/Bob/Bob.vaj", "Custom/Hair/Female/Kestrel/Bob/Bob_D.jpg"],
            hair.Files);
    }

    [Fact]
    public void A_clothing_item_takes_its_folder_with_presets_and_texture_subfolders()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1)
            .AddClothing("Dress")
            .AddFile("Custom/Clothing/Female/Kestrel/Dress/Red.vap", "{}")
            .AddFile("Custom/Clothing/Female/Kestrel/Dress/Textures/Dress_N.png", [1, 2, 3]);

        var dress = Assert.Single(Group(builder));

        Assert.Equal(AssetKind.Clothing, dress.Kind);
        Assert.Equal("Custom/Clothing/Female/Kestrel/Dress/Dress.vam", dress.Files[0]);
        Assert.Contains("Custom/Clothing/Female/Kestrel/Dress/Red.vap", dress.Files);
        Assert.Contains("Custom/Clothing/Female/Kestrel/Dress/Textures/Dress_N.png", dress.Files);
        Assert.Equal(6, dress.Files.Count);
    }

    [Fact]
    public void Items_sharing_a_folder_only_take_files_of_their_own_name()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1)
            .AddFile("Custom/Clothing/Female/Kestrel/Set/Top.vam", "{}")
            .AddFile("Custom/Clothing/Female/Kestrel/Set/Top.vab", [1])
            .AddFile("Custom/Clothing/Female/Kestrel/Set/Skirt.vam", "{}")
            .AddFile("Custom/Clothing/Female/Kestrel/Set/Skirt.vab", [2])
            .AddFile("Custom/Clothing/Female/Kestrel/Set/shared.jpg", [3]);

        var items = Group(builder);

        Assert.Equal(["Skirt", "Top"], items.Select(i => i.Name));
        Assert.Equal(["Custom/Clothing/Female/Kestrel/Set/Top.vam", "Custom/Clothing/Female/Kestrel/Set/Top.vab"], items[1].Files);
    }

    [Fact]
    public void A_morph_is_its_vmi_and_vmb()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1)
            .AddMorph("Nose")
            .AddFile("Custom/Atom/Person/Morphs/female/Kestrel/Old.dsf", "{}")
            .AddFile("Custom/Atom/Person/Morphs/female/Kestrel/Orphan.vmb", [1]);

        var morphs = Group(builder);

        Assert.All(morphs, m => Assert.Equal(AssetKind.Morph, m.Kind));
        Assert.Equal(["Nose", "Old"], morphs.Select(m => m.Name));
        Assert.Equal(["Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmi", "Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmb"], morphs[0].Files);
        Assert.Equal(["Custom/Atom/Person/Morphs/female/Kestrel/Old.dsf"], morphs[1].Files);
    }

    [Fact]
    public void Each_skin_texture_is_its_own_item()
    {
        var textures = Group(new VarBuilder("Kestrel", "Hana", 1).AddTexture("Torso_D").AddTexture("Face_D").AddAppearancePreset("Hana"));

        Assert.All(textures, t => Assert.Equal(AssetKind.Texture, t.Kind));
        Assert.Equal(["Face_D", "Torso_D"], textures.Select(t => t.Name));
        Assert.Equal(["Custom/Atom/Person/Textures/Kestrel/Face_D.jpg"], textures[0].Files);
    }

    [Fact]
    public void Scenes_presets_and_meta_are_not_items() =>
        Assert.Empty(Group(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana").AddAppearancePreset("Hana")));
}
