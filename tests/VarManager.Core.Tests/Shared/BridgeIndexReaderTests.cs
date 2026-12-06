using VarManager.Core.Bridge;
using VarManager.Core.Index;
using VarManager.Core.Shared;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Shared;

/// <summary>P1: the plugin reads exactly what the desktop app writes (a contract test), and copes with VaM-style JSON.</summary>
public class BridgeIndexReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_plugin_reads_what_the_desktop_app_writes()
    {
        var user = new UserStore(_temp.Combine("VarManagerData"));
        user.Load();
        user.SetFavorite(["Kestrel.Hana"], true);
        user.SetRating(["Kestrel.Hana"], 5);
        user.AddTag(["Kestrel.Hana"], "Bobs & \"quotes\"");
        var index = new PackageIndex(
        [
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var", Location = PackageLocation.AddonPackages,
                FullName = "Kestrel.Hana.1", Creator = "Kestrel", Package = "Hana", Version = 1, Size = 123_456_789,
                Content = new IndexContent { Scenes = [new IndexScene("Saves/scene/Hana.json", 1, 0), new IndexScene("Saves/scene/Bad.json", null)] },
                Dependencies = ["Gale.Bob.3"], AllDependencies = ["Gale.Bob.3"],
            },
        ]);
        var written = BridgeExporter.Write(_temp.Combine("shared"), BridgeExporter.Build(index, user, r => LookDetection.For(r, user)));

        var read = BridgeIndexReader.Parse(File.ReadAllText(written));

        Assert.Null(read.Error);
        Assert.Equal(1, read.SchemaVersion);
        var look = Assert.Single(read.Looks);
        Assert.Equal("Kestrel.Hana.1", look.FullName);
        Assert.Equal("Kestrel.Hana", look.PackageId);
        Assert.Equal(1, look.Version);
        Assert.True(look.Installed);
        Assert.Equal(123_456_789, look.Size);
        Assert.Equal("Scenes with people and little else", look.LookReason);
        Assert.True(look.NeedsPreset);
        Assert.Equal(["Saves/scene/Hana.json", "Saves/scene/Bad.json"], look.Scenes.Select(s => s.Path));
        Assert.Equal([1, -1], look.Scenes.Select(s => s.Persons));
        Assert.Equal(["Gale.Bob.3"], look.MissingDependencies);
        Assert.True(look.Favorite);
        Assert.Equal(5, look.Rating);
        Assert.Equal(["Bobs & \"quotes\""], look.Tags);
        Assert.Equal(["Bobs & \"quotes\""], read.Tags);
        Assert.True(read.ListsInstalledPackages);
        Assert.Equal(["Kestrel.Hana.1"], read.InstalledPackages);
    }

    [Fact]
    public void The_plugin_reads_the_assets_the_desktop_app_writes()
    {
        var user = new UserStore(_temp.Combine("VarManagerData"));
        user.Load();
        var index = new PackageIndex(
        [
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Gale.Hairpack.2.var", Location = PackageLocation.AddonPackages,
                FullName = "Gale.Hairpack.2", Creator = "Gale", Package = "Hairpack", Version = 2,
                Content = new IndexContent { Wearables = [new("Custom/Hair/Female/Gale/Bob/Bob.vam", "Bob \u00e9", "Gale", "Head, Short")], WearableUses = [] },
            },
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Velvet.Noor.1.var", Location = PackageLocation.AddonPackages,
                FullName = "Velvet.Noor.1", Creator = "Velvet", Package = "Noor", Version = 1,
                Content = new IndexContent { Wearables = [], WearableUses = ["Gale.Hairpack.latest:/Custom/Hair/Female/Gale/Bob/Bob.vam"] },
            },
        ]);
        var file = BridgeExporter.Build(index, user, r => LookDetection.For(r, user), assets: VarManager.Core.Assets.AssetCatalog.Build(index));
        var written = BridgeExporter.Write(_temp.Combine("shared"), file);

        var read = BridgeIndexReader.Parse(File.ReadAllText(written));

        Assert.Null(read.Error);
        Assert.True(read.ListsAssets);
        var bob = Assert.Single(read.Assets);
        Assert.Equal("Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.vam", bob.Id);
        Assert.Equal("Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.jpg", bob.Thumbnail);
        Assert.Equal("Gale.Hairpack.2", bob.Package);
        Assert.Equal("Custom/Hair/Female/Gale/Bob/Bob.vam", bob.Path);
        Assert.Equal("Bob \u00e9", bob.Name);
        Assert.Equal("Gale", bob.Creator);
        Assert.True(bob.IsHair);
        Assert.Equal("female", bob.Gender);
        Assert.Equal(["Head", "Short"], bob.Tags);
        Assert.Equal(1, bob.Uses);
        Assert.False(bob.InLook);
    }

    [Fact]
    public void An_older_index_without_assets_says_so()
    {
        var read = BridgeIndexReader.Parse("{ \"schemaVersion\": 1, \"looks\": [] }");

        Assert.Null(read.Error);
        Assert.False(read.ListsAssets);
        Assert.Empty(read.Assets);
    }

    [Fact]
    public void VaM_style_strings_for_numbers_and_booleans_comments_and_trailing_commas_are_fine()
    {
        const string json = """
            {
              // written by hand
              "schemaVersion" : "1",
              "looks" : [ { "fullName" : "A.B.2", "version" : "2", "installed" : "true", "rating" : "3", "appearancePresets" : "1", }, ],
            }
            """;

        var read = BridgeIndexReader.Parse(json);

        Assert.Null(read.Error);
        var look = Assert.Single(read.Looks);
        Assert.Equal(2, look.Version);
        Assert.True(look.Installed);
        Assert.Equal(3, look.Rating);
        Assert.False(look.NeedsPreset);
    }

    [Theory]
    [InlineData("{ not json", "couldn't be read")]
    [InlineData("[ 1, 2 ]", "isn't a JSON object")]
    [InlineData("""{ "schemaVersion" : 2, "looks" : [] }""", "newer than this plugin")]
    public void A_bad_or_newer_index_gives_a_reason_not_a_crash(string json, string reason)
    {
        var read = BridgeIndexReader.Parse(json);

        Assert.Contains(reason, read.Error);
        Assert.Empty(read.Looks);
    }

    [Fact]
    public void JsonLite_handles_escapes_unicode_and_a_byte_order_mark()
    {
        var value = (Dictionary<string, object>)JsonLite.Parse("\uFEFF{ \"a\" : \"line\\nnext \\u00e9 \\\"q\\\" \\/\", \"n\" : -1.5e2, \"z\" : null, \"t\" : true }");

        Assert.Equal("line\nnext é \"q\" /", value["a"]);
        Assert.Equal(-150.0, value["N"]);
        Assert.Null(value["z"]);
        Assert.Equal(true, value["t"]);
    }
}
