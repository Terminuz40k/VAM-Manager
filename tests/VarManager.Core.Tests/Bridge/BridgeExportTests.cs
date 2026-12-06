using System.Text.Json;
using VarManager.Core.Bridge;
using VarManager.Core.Index;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Bridge;

/// <summary>D13-1: the index the desktop app writes for the plugin.</summary>
public class BridgeExportTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly UserStore _user;

    public BridgeExportTests()
    {
        _user = new UserStore(_temp.Combine("VarManagerData"));
        _user.Load();
    }

    public void Dispose() => _temp.Dispose();

    private static IndexRecord Rec(string path, PackageLocation location, IndexContent? content, params string[] dependencies)
    {
        var fullName = Path.GetFileNameWithoutExtension(path);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = path, Location = location, FullName = fullName, Creator = name[0], Package = name[1],
            Version = int.Parse(name[2]), Size = 1000, Content = content, Dependencies = dependencies, AllDependencies = dependencies,
        };
    }

    private static readonly IndexContent Look = new() { AppearancePresets = 1, Scenes = [new IndexScene("Saves/scene/Look.json", 1, 0)] };

    private static PackageIndex Index() => new(
    [
        Rec(@"C:\VaM\AddonPackages\Kestrel.Hana.1.var", PackageLocation.AddonPackages, Look, "Gale.Bob.3", "Moss.Gone.1"),
        Rec(@"C:\VaM\AddonPackages\Gale.Hair.1.var", PackageLocation.AddonPackages, new IndexContent { Hair = 2 }),
        Rec(@"D:\Archive\Gale\Gale.Bob.3.var", PackageLocation.Archive, null),
        Rec(@"D:\Archive\Velvet\Velvet.Noor.2.var", PackageLocation.Archive, Look),
        Rec(@"D:\Archive\Kestrel\Kestrel.Hana.1.var", PackageLocation.Archive, Look),
    ]);

    [Fact]
    public void Looks_only_with_dependency_status_and_your_marks()
    {
        _user.SetFavorite(["Kestrel.Hana"], true);
        _user.SetRating(["Kestrel.Hana"], 4);
        _user.AddTag(["Kestrel.Hana"], "blonde");
        _user.AddToCollection(["Kestrel.Hana"], "Keepers");
        _user.RecordDisabled([("Velvet.Noor.2", new DisabledPackage { Folder = "Looks" })]);

        var file = BridgeExporter.Build(Index(), _user, r => LookDetection.For(r, _user));

        Assert.Equal(BridgeIndexFile.CurrentSchemaVersion, file.SchemaVersion);
        Assert.Equal(["Kestrel.Hana.1", "Velvet.Noor.2"], file.Looks.Select(l => l.FullName));
        var hana = file.Looks[0];
        Assert.True(hana.Installed);
        Assert.Equal(["Gale.Bob.3", "Moss.Gone.1"], hana.MissingDependencies);
        Assert.Equal(["Gale.Bob.3"], hana.RestorableFromArchive);
        Assert.True(hana.Favorite);
        Assert.Equal(4, hana.Rating);
        Assert.Equal(["blonde"], hana.Tags);
        Assert.Equal(["Keepers"], hana.Collections);
        Assert.Equal("Saves/scene/Look.json", Assert.Single(hana.Scenes).Path);
        var noor = file.Looks[1];
        Assert.False(noor.Installed);
        Assert.True(noor.Disabled);
        Assert.Equal(["blonde"], file.Tags);
        Assert.Equal(["Keepers"], file.Collections);
        Assert.Equal(["Gale.Hair.1", "Kestrel.Hana.1"], file.InstalledPackages);
    }

    [Fact]
    public void Assets_list_each_installed_item_with_its_id_kind_and_uses()
    {
        var index = new PackageIndex(Index().Records.Concat(
        [
            Rec(@"C:\VaM\AddonPackages\Moss.Dresses.1.var", PackageLocation.AddonPackages, new IndexContent
            {
                Wearables = [new("Custom/Clothing/Male/Moss/Coat/Coat.vam"), new("Custom/Clothing/Female/Moss/Dress/Dress.vam", "Silk Dress", "Moss", "Torso")],
                WearableUses = [],
            }),
            Rec(@"C:\VaM\AddonPackages\Wren.Ivy.1.var", PackageLocation.AddonPackages, new IndexContent
            {
                Wearables = [], WearableUses = ["Moss.Dresses.1:/Custom/Clothing/Female/Moss/Dress/Dress.vam"],
            }),
        ]));

        var file = BridgeExporter.Build(index, _user, r => LookDetection.For(r, _user), assets: VarManager.Core.Assets.AssetCatalog.Build(index));

        Assert.Equal(["Silk Dress", "Coat"], file.Assets.Select(a => a.Name));
        var dress = file.Assets[0];
        Assert.Equal("Moss.Dresses.1:/Custom/Clothing/Female/Moss/Dress/Dress.vam", dress.Id);
        Assert.Equal("clothing", dress.Kind);
        Assert.Equal("female", dress.Gender);
        Assert.Equal(["Torso"], dress.Tags);
        Assert.Equal(1, dress.Uses);
        Assert.Equal("male", file.Assets[1].Gender);
        Assert.Equal("Moss", file.Assets[1].Creator);
        Assert.Empty(file.Assets[1].Tags);
        // Without a catalog (older callers) there are simply none.
        Assert.Empty(BridgeExporter.Build(index, _user, r => LookDetection.For(r, _user)).Assets);
    }

    [Fact]
    public void Overrides_decide_and_are_named()
    {
        _user.SetLookOverride("Gale.Hair", VarManager.Core.User.LookOverride.Look);
        _user.SetLookOverride("Kestrel.Hana", VarManager.Core.User.LookOverride.NotLook);

        var file = BridgeExporter.Build(Index(), _user, r => LookDetection.For(r, _user));

        var hair = file.Looks.Single(l => l.PackageId == "Gale.Hair");
        Assert.Equal("look", hair.LookOverride);
        Assert.Equal("Marked as a look", hair.LookReason);
        Assert.DoesNotContain(file.Looks, l => l.PackageId == "Kestrel.Hana");
    }

    [Fact]
    public void The_file_carries_its_schema_version_and_is_replaced_atomically()
    {
        var shared = _temp.Combine("VaM", "Saves", "PluginData", "VarManager");

        var path = BridgeExporter.Write(shared, BridgeExporter.Build(Index(), _user, r => LookDetection.For(r, _user)));
        BridgeExporter.Write(shared, BridgeExporter.Build(Index(), _user, r => LookDetection.For(r, _user)));

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("looks").GetArrayLength());
        Assert.False(File.Exists(path + ".tmp"));
    }
}
