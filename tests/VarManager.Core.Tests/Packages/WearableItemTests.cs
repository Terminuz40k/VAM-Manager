using System.Text;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Packages;

/// <summary>D15-1: hair and clothing items, and the items scenes and presets use, in the index.</summary>
public class WearableItemTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Items_are_listed_with_what_their_vam_says()
    {
        var path = new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").AddClothing("Dress").AddMorph("Nose").Build(_temp.Path);

        var items = VarReader.Read(path).Content!.Wearables;

        Assert.Equal(2, items.Count);
        var bob = items.Single(i => i.IsHair);
        Assert.Equal("Custom/Hair/Female/Gale/Bob/Bob.vam", bob.Path);
        Assert.Equal("Bob", bob.DisplayName);
        Assert.Equal("Gale", bob.Creator);
        Assert.Equal("Head,Long", bob.Tags);
        Assert.Equal("HairFemale", bob.ItemType);
        Assert.Equal("Female", bob.Gender);
        var dress = items.Single(i => !i.IsHair);
        Assert.Equal("ClothingFemale", dress.ItemType);
    }

    [Fact]
    public void A_broken_or_bare_vam_still_lists_the_item_by_its_file_name()
    {
        var path = new VarBuilder("Gale", "Odd", 1)
            .AddFile("Custom/Hair/Male/Gale/Cut/Cut.vam", "{ \"displayName\" : ")
            .AddFile("Custom/Clothing/Female/Gale/Top/Top.vam", "﻿{ \"uid\" : \"Gale:Top\", /* odd */ \"displayName\" : \"\", }")
            .AddFile("Custom/Clothing/Shoes.vam", "{}")
            .Build(_temp.Path);

        var items = VarReader.Read(path).Content!.Wearables.ToDictionary(i => i.Path);

        Assert.Equal("Cut", items["Custom/Hair/Male/Gale/Cut/Cut.vam"].DisplayName);
        Assert.Equal("Male", items["Custom/Hair/Male/Gale/Cut/Cut.vam"].Gender);
        Assert.Null(items["Custom/Hair/Male/Gale/Cut/Cut.vam"].Creator);
        Assert.Equal("Top", items["Custom/Clothing/Female/Gale/Top/Top.vam"].DisplayName);
        Assert.Null(items["Custom/Clothing/Shoes.vam"].Gender);
    }

    [Fact]
    public void Scenes_and_presets_record_the_items_they_use()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1).AddHair("Own", out var own);
        builder.AddScene("Hana", 1, own, "Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.vam", "Gale.Morphs.1:/Custom/Atom/Person/Morphs/female/Gale/Nose.vmi");
        builder.AddAppearancePreset("Hana", "Moss.Dresses.latest:/Custom/Clothing/Female/Moss/Dress/Dress.VAM");
        builder.AddFile("Custom/Atom/Person/Clothing/Kestrel/Outfit.vap", "{ \"storables\" : [ { \"id\" : \"Custom/Clothing/Female/Loose/Top.vam\" } ] }");
        builder.AddFile("Saves/Person/appearance/Old.json", "{ \"atoms\" : [ { \"id\" : \"Moss.Dresses.3:/Custom/Clothing/Female/Moss/Skirt/Skirt.vam\" } ] }");
        builder.AddFile("Custom/Atom/Person/Appearance/Kestrel/Broken.vap", "{ \"hair\" : [ \"Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bun/Bun.vam\", ");

        var uses = VarReader.Read(builder.Build(_temp.Path)).Content!.WearableUses;

        Assert.Equal(
        [
            "Custom/Clothing/Female/Loose/Top.vam",
            "Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.vam",
            "Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bun/Bun.vam",
            "Moss.Dresses.3:/Custom/Clothing/Female/Moss/Skirt/Skirt.vam",
            "Moss.Dresses.latest:/Custom/Clothing/Female/Moss/Dress/Dress.VAM",
            "SELF:/Custom/Hair/Female/Kestrel/Own/Own.vam",
        ], uses);
    }

    [Fact]
    public void Escaped_strings_are_read_too()
    {
        using var scene = new MemoryStream(Encoding.UTF8.GetBytes("{ \"atoms\" : [ { \"id\" : \"A.B.1:\\/Custom\\/Hair\\/X.vam\", \"type\" : \"Person\" } ] }"));
        var uses = new HashSet<string>();

        Assert.Equal(1, SceneScanner.Count(scene, uses).Persons);
        Assert.Equal(["A.B.1:/Custom/Hair/X.vam"], uses);
    }

    [Fact]
    public void Installed_packages_from_before_items_were_listed_are_read_again_once()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        var archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").Build(addon);
        new VarBuilder("Gale", "Hairpack", 1).AddHair("Bob").Build(archive);
        var reads = new List<string>();
        var scanner = new LibraryScanner(path =>
        {
            lock (reads)
                reads.Add(Path.GetFileName(path));
            return VarReader.Read(path);
        });
        var locations = new ScanLocations(addon, archive, null);
        var first = scanner.FullScan(locations).Index!;
        // As written by an older version: no item lists, but a cached hash.
        var old = new PackageIndex(first.Records.Select(r => r with
        {
            Sha256 = "abc123",
            Content = r.Content! with { Wearables = null, WearableUses = null },
        }));
        reads.Clear();

        var second = scanner.Refresh(old, locations).Index!;
        var third = scanner.Refresh(second, locations).Index!;

        Assert.Equal(["Gale.Hairpack.2.var"], reads);
        var installed = third.In(PackageLocation.AddonPackages).Single();
        Assert.Equal("Bob", Assert.Single(installed.Content!.Wearables!).DisplayName);
        Assert.Equal("abc123", installed.Sha256);
        Assert.Null(third.In(PackageLocation.Archive).Single().Content!.Wearables);
    }

    [Fact]
    public void Item_lists_survive_index_json()
    {
        var data = _temp.Combine("data");
        var addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        var builder = new VarBuilder("Kestrel", "Hana", 1).AddHair("Own", out var own);
        builder.AddScene("Hana", 1, own);
        builder.Build(addon);
        var index = new LibraryScanner().FullScan(new ScanLocations(addon, null, null)).Index!;
        var store = new IndexStore(data);

        store.Save(index);
        var loaded = store.Load().Index.Records.Single();

        Assert.False(loaded.NeedsReread);
        Assert.Equal("Own", loaded.Content!.Wearables!.Single().DisplayName);
        Assert.Equal(["SELF:/Custom/Hair/Female/Kestrel/Own/Own.vam"], loaded.Content.WearableUses);
    }
}
