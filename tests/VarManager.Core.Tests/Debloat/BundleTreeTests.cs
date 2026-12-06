using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>R1-5: bundled content in folders by what it is.</summary>
public sealed class BundleTreeTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static BundledItem Item(AssetKind kind, string key, MatchStatus status = MatchStatus.Unmatched) =>
        new(new AssetItem(kind, key, [key]), status, null, 10, null, false);

    [Theory]
    [InlineData("Custom/Atom/Person/Textures/K/faceD.jpg", SkinSlots.Diffuse)]
    [InlineData("Custom/Atom/Person/Textures/K/torsoS.jpg", SkinSlots.Specular)]
    [InlineData("Custom/Atom/Person/Textures/K/limbsG.jpg", SkinSlots.Gloss)]
    [InlineData("Custom/Atom/Person/Textures/K/genitalsN.jpg", SkinSlots.Normal)]
    [InlineData("Custom/Atom/Person/Textures/K/face_d.png", SkinSlots.Diffuse)]
    [InlineData("Custom/Atom/Person/Textures/K/Torso_Normal.png", SkinSlots.Normal)]
    [InlineData("Custom/Atom/Person/Textures/K/Lips Decal.png", SkinSlots.Decal)]
    [InlineData("Custom/Atom/Person/Textures/K/Freckles.png", SkinSlots.Other)]
    [InlineData("Custom/Atom/Person/Textures/K/Lips.png", SkinSlots.Other)]
    public void A_texture_nothing_uses_is_sorted_by_its_name(string path, string slot)
    {
        Assert.Equal(slot, SkinSlots.Guess(path));
    }

    [Fact]
    public void The_slot_a_scene_uses_wins_over_the_name()
    {
        var slots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        SkinSlots.FromJson("""
            { "id" : "textures", "faceDecalUrl" : "SELF:/Custom/Atom/Person/Textures/K/faceD.jpg",
              "torsoNormalUrl" : "Other.Pack.1:/Custom/x.jpg", "limbsGlossUrl" : "" }
            """, slots);

        Assert.Equal(SkinSlots.Decal, Assert.Single(slots).Value);
        var report = new BundleReport([Item(AssetKind.Texture, "Custom/Atom/Person/Textures/K/faceD.jpg")]);

        var skin = Assert.Single(BundleTree.Build(report, new BundleContents([], slots)));

        Assert.Equal("Skin", skin.Name);
        Assert.Equal("Decal", Assert.Single(skin.Folders).Name);
    }

    [Fact]
    public void Items_are_sorted_into_folders_like_a_file_tree()
    {
        var report = new BundleReport(
        [
            Item(AssetKind.Hair, "Custom/Hair/Female/Gale/Bob/Bob.vam"),
            Item(AssetKind.Clothing, "Custom/Clothing/Female/Moss/Dress/Dress.vam"),
            Item(AssetKind.Clothing, "Custom/Clothing/Male/Moss/Shirt/Shirt.vam"),
            Item(AssetKind.Morph, "Custom/Atom/Person/Morphs/female_genitalia/K/Labia.vmi"),
            Item(AssetKind.Morph, "Custom/Atom/Person/Morphs/female/K/Nose.vmi"),
            Item(AssetKind.Morph, "Custom/Atom/Person/Morphs/female/K/Chin.vmi", MatchStatus.Matched),
            Item(AssetKind.Texture, "Custom/Atom/Person/Textures/K/faceD.jpg"),
            Item(AssetKind.Texture, "Custom/Atom/Person/Textures/K/faceN.jpg"),
        ]);
        var contents = new BundleContents(
            ["Custom/Atom/Person/Appearance/K/Hana.vap", "Custom/Atom/Person/Pose/K/Stand.vap", "Saves/Person/appearance/Old.json"],
            new Dictionary<string, string>());

        var tree = BundleTree.Build(report, contents);

        Assert.Equal(["Hair", "Clothing", "Morphs", "Skin", "Presets"], tree.Select(f => f.Name));
        // One gender: flat. Two: a folder each.
        Assert.Empty(tree[0].Folders);
        Assert.Equal(["Female", "Male"], tree[1].Folders.Select(f => f.Name));
        Assert.Equal(["female", "female_genitalia"], tree[2].Folders.Select(f => f.Name));
        Assert.Equal(["Chin", "Nose"], tree[2].Folders[0].Items.Select(i => i.Name));
        Assert.Equal(3, tree[2].Count);
        Assert.Equal(["Diffuse", "Normal"], tree[3].Folders.Select(f => f.Name));
        Assert.Equal(["Appearance", "Pose"], tree[4].Folders.Select(f => f.Name));
        Assert.Equal(2, tree[4].Folders[0].Presets.Count);
    }

    [Fact]
    public void Presets_and_skin_slots_are_read_from_the_package()
    {
        var path = new VarBuilder("Kestrel", "Hana", 1)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Hana.vap",
                Encoding.UTF8.GetBytes("{ \"storables\" : [ { \"id\" : \"textures\", \"faceDiffuseUrl\" : \"SELF:/Custom/Atom/Person/Textures/K/Face.jpg\" } ] }"))
            .AddFile("Custom/Atom/Person/Textures/K/Face.jpg", [1, 2, 3])
            .Build(_temp.Path);

        var contents = BundleContents.Read(path);

        Assert.Equal(["Custom/Atom/Person/Appearance/Kestrel/Hana.vap"], contents.Presets);
        Assert.Equal(SkinSlots.Diffuse, contents.TextureSlots["Custom/Atom/Person/Textures/K/Face.jpg"]);
    }
}
