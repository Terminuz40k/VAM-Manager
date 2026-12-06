using VarManager.Core.Assets;
using VarManager.Core.Index;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Assets;

/// <summary>D15-2: every installed hair and clothing item, and the installed packages that use it.</summary>
public class AssetCatalogTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;

    public AssetCatalogTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private const string Bob = "Custom/Hair/Female/Gale/Bob/Bob.vam";
    private const string Bun = "Custom/Hair/Female/Gale/Bun/Bun.vam";
    private const string Dress = "Custom/Clothing/Female/Moss/Dress/Dress.vam";

    private PackageIndex Index() => new LibraryScanner().FullScan(new ScanLocations(_addon, _archive, null)).Index!;

    private static AssetEntry Entry(IReadOnlyList<AssetEntry> entries, string path) => entries.Single(e => e.Item.Path == path);

    private static string[] Users(AssetEntry entry) => entry.UsedBy.Select(r => r.FullName!).ToArray();

    [Fact]
    public void Exact_latest_min_and_self_uses_are_found()
    {
        new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").AddHair("Bun").Build(_addon);
        new VarBuilder("Moss", "Dresses", 1).AddClothing("Dress").Build(_addon);
        new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana", 1, $"Gale.Hairpack.2:/{Bob}").Build(_addon);
        new VarBuilder("Velvet", "Noor", 1).AddAppearancePreset("Noor", $"gale.hairpack.latest:/{Bob}", $"Moss.Dresses.min1:/{Dress}").Build(_addon);
        new VarBuilder("Wren", "Ivy", 1).AddHair("Own", out var own).AddScene("Ivy", 1, own).Build(_addon);

        var entries = AssetCatalog.Build(Index());

        Assert.Equal(["Kestrel.Hana.1", "Velvet.Noor.1"], Users(Entry(entries, Bob)));
        Assert.Equal(["Velvet.Noor.1"], Users(Entry(entries, Dress)));
        Assert.True(Entry(entries, Bun).IsUnused);
        // A package's own scene using its own item isn't a use by anyone else.
        Assert.True(Entry(entries, "Custom/Hair/Female/Wren/Own/Own.vam").IsUnused);
    }

    [Fact]
    public void A_use_of_another_version_counts_for_the_item_with_the_same_path()
    {
        new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").Build(_addon);
        new VarBuilder("Gale", "Hairpack", 3).AddHair("Bob").Build(_addon);
        new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana", 1, $"Gale.Hairpack.1:/{Bob}").Build(_addon);

        var entry = Assert.Single(AssetCatalog.Build(Index()));

        Assert.Equal("Gale.Hairpack.3", entry.Package.FullName);
        Assert.Equal(["Kestrel.Hana.1"], Users(entry));
    }

    [Fact]
    public void Only_installed_packages_count_each_user_once_by_its_newest_version()
    {
        new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").Build(_addon);
        new VarBuilder("Moss", "Dresses", 1).AddClothing("Dress").Build(_archive);
        new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana", 1, $"Gale.Hairpack.2:/{Bob}").Build(_addon);
        var newer = new VarBuilder("Kestrel", "Hana", 2);
        newer.AddScene("Hana", 1, $"Gale.Hairpack.2:/{Bob}").AddScene("Alt", 1, $"Gale.Hairpack.latest:/{Bob}").Build(_addon);
        new VarBuilder("Velvet", "Noor", 1).AddScene("Noor", 1, $"Gale.Hairpack.2:/{Bob}").Build(_archive);

        var entries = AssetCatalog.Build(Index());

        var entry = Assert.Single(entries);
        Assert.Equal(["Kestrel.Hana.2"], Users(entry));
    }

    [Fact]
    public void Items_bundled_in_looks_are_marked_and_plain_paths_are_not_uses()
    {
        new VarBuilder("Kestrel", "Hana", 1).AddHair("Bob").AddAppearancePreset("Hana").Build(_addon);
        new VarBuilder("Wren", "Ivy", 1).AddScene("Ivy", 1, "Custom/Hair/Female/Kestrel/Bob/Bob.vam", "SELF:/Custom/Hair/Female/Kestrel/Bob/Bob.vam").Build(_addon);
        var index = Index();

        var entry = Assert.Single(AssetCatalog.Build(index, r => r.PackageId == "Kestrel.Hana"));

        Assert.True(entry.InLook);
        Assert.True(entry.IsUnused);
        Assert.Equal("Kestrel", entry.Creator);
        Assert.Equal("Kestrel.Hana|Custom/Hair/Female/Kestrel/Bob/Bob.vam", entry.Key);
    }

    [Fact]
    public void Your_own_files_count_as_uses()
    {
        new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").AddHair("Bun").Build(_addon);
        var own = new List<(string, IReadOnlyList<string>)>
        {
            (@"C:\VaM\Saves\scene\Mine.json", [$"Gale.Hairpack.latest:/{Bob}", $"Gale.Hairpack.1:/{Bob}"]),
            (@"C:\VaM\Custom\Atom\Person\Appearance\Me.vap", [$"Gale.Hairpack.2:/{Bob}", "SELF:/Custom/Hair/Female/Gale/Bun/Bun.vam"]),
        };

        var entries = AssetCatalog.Build(Index(), ownUses: own);

        var bob = Entry(entries, Bob);
        Assert.Empty(bob.UsedBy);
        Assert.Equal([@"C:\VaM\Custom\Atom\Person\Appearance\Me.vap", @"C:\VaM\Saves\scene\Mine.json"], bob.OwnUses);
        Assert.Equal(2, bob.UseCount);
        Assert.False(bob.IsUnused);
        // SELF:/ means nothing outside a package.
        Assert.True(Entry(entries, Bun).IsUnused);
    }

    [Fact]
    public void Packages_with_nothing_used_leave_out_looks_used_items_and_dependencies()
    {
        new VarBuilder("Gale", "Hairpack", 2).AddHair("Bob").AddHair("Bun").Build(_addon);
        new VarBuilder("Gale", "Spare", 1).AddHair("Spare").Build(_addon);
        new VarBuilder("Gale", "Spare", 2).AddHair("Spare").Build(_addon);
        new VarBuilder("Moss", "Dresses", 1).AddClothing("Dress").Build(_addon);
        new VarBuilder("Wren", "Shoes", 1).AddClothing("Shoe").Build(_addon);
        new VarBuilder("Kestrel", "Hana", 1).AddHair("Own").AddScene("Hana", 1, $"Gale.Hairpack.2:/{Bob}").Build(_addon);
        // Depends on Moss.Dresses in meta.json without using an item: Disable would break it.
        new VarBuilder("Velvet", "Noor", 1).DependsOn("Moss.Dresses.1").AddScene("Noor", 1).Build(_addon);
        var index = Index();
        var entries = AssetCatalog.Build(index, r => r.PackageId == "Kestrel.Hana");

        var unused = AssetCatalog.UnusedPackages(entries, index);

        // Gale.Hairpack has one used item; Kestrel.Hana is a look; Moss.Dresses is a dependency.
        Assert.Equal(["Gale.Spare.2", "Wren.Shoes.1"], unused.Select(p => p.FullName));
        Assert.Equal(["Gale.Spare.1", "Gale.Spare.2"], AssetCatalog.Installed(index, unused[0]).Select(r => r.FullName).Order());
    }

    [Theory]
    [InlineData("SELF:/Custom/Hair/X.vam", "Me.Pkg", "Custom/Hair/X.vam")]
    [InlineData("A.B.12:/Custom/Hair/X.vam", "A.B", "Custom/Hair/X.vam")]
    [InlineData("A Creator.Some Pack.latest:/Custom/Clothing/Y.vam", "A Creator.Some Pack", "Custom/Clothing/Y.vam")]
    [InlineData("Custom/Hair/X.vam", null, null)]
    [InlineData("nonsense:/Custom/Hair/X.vam", null, null)]
    public void Targets(string use, string? packageId, string? path)
    {
        var user = new IndexRecord { Path = @"C:\x\Me.Pkg.1.var", Location = PackageLocation.AddonPackages, FullName = "Me.Pkg.1", Creator = "Me", Package = "Pkg", Version = 1 };

        var target = AssetCatalog.Target(use, user.PackageId);

        Assert.Equal(packageId, target?.PackageId);
        Assert.Equal(path, target?.Path);
    }
}
