using VarManager.Core.Debloat;
using VarManager.Core.Index;

namespace VarManager.Core.Tests.Debloat;

public sealed class BundleReportTests
{
    private static AssetItem Item(AssetKind kind, string key) => new(kind, key, [key]);

    [Theory]
    [InlineData(AssetKind.Hair, "Custom/Hair/Female/Gale/Bob/Bob.vam", "Gale")]
    [InlineData(AssetKind.Clothing, "Custom/Clothing/Female/Moss-Works/Choker/Choker.vam", "Moss-Works")]
    [InlineData(AssetKind.Morph, "Custom/Atom/Person/Morphs/female/Wren - Expressions/Smile.vmi", "Wren")]
    [InlineData(AssetKind.Morph, "Custom/Atom/Person/Morphs/female/Kestrel_Hana - Body.vmi", "Kestrel")]
    [InlineData(AssetKind.Texture, "Custom/Atom/Person/Textures/Kestrel/Skin/Face.jpg", "Kestrel")]
    [InlineData(AssetKind.Hair, "Custom/Hair/Female/Bob.vam", null)]
    [InlineData(AssetKind.Texture, "Custom/Atom/Person/Textures/Face.jpg", null)]
    public void The_creator_is_guessed_from_the_folder(AssetKind kind, string key, string? creator)
    {
        Assert.Equal(creator, BundleOrigin.Creator(Item(kind, key)));
    }

    [Fact]
    public void Items_are_grouped_into_de_bloatable_differing_not_installed_and_own()
    {
        var look = new IndexRecord { Path = "Kestrel.Hana.1.var", Location = PackageLocation.AddonPackages, FullName = "Kestrel.Hana.1", Creator = "Kestrel", Package = "Hana", Version = 1 };
        var bob = new IndexRecord { Path = "Gale.Bob.3.var", Location = PackageLocation.AddonPackages, FullName = "Gale.Bob.3", Creator = "Gale", Package = "Bob", Version = 3 };
        var none = new Dictionary<string, string>();
        ItemMatch Match(AssetKind kind, string key, MatchStatus status, IndexRecord? target = null, long size = 100) =>
            new(Item(kind, key), status, target, none, size);

        var report = BundleReport.Build(look,
        [
            Match(AssetKind.Hair, "Custom/Hair/Female/Gale/Bob/Bob.vam", MatchStatus.Matched, bob, 400),
            Match(AssetKind.Clothing, "Custom/Clothing/Female/Moss/Choker/Choker.vam", MatchStatus.Modified),
            Match(AssetKind.Clothing, "Custom/Clothing/Female/Moss/Dress/Dress.vam", MatchStatus.Unmatched),
            Match(AssetKind.Texture, "Custom/Atom/Person/Textures/kestrel/Face.jpg", MatchStatus.Unmatched),
            Match(AssetKind.Morph, "Custom/Atom/Person/Morphs/female/Kestrel_Hana - Body.vmi", MatchStatus.Unmatched),
        ]);

        Assert.Equal(["Bob"], report.CanDebloat.Select(i => i.Name));
        Assert.Same(bob, report.CanDebloat[0].Original);
        Assert.Equal(400, report.CanDebloatSize);
        Assert.Equal(["Choker"], report.Differs.Select(i => i.Name));
        Assert.Equal(["Dress"], report.NotInstalled.Select(i => i.Name));
        Assert.Equal("Moss", report.NotInstalled[0].Creator);
        Assert.Equal(["Face.jpg", "Kestrel_Hana - Body"], report.Own.Select(i => i.Name));

        Assert.Equal("https://hub.virtamate.com/search/search?t=resource&keywords=Moss%20Dress", HubSearch.Url(report.NotInstalled[0]));
        Assert.Null(HubSearch.Url(report.CanDebloat[0]));
        Assert.Null(HubSearch.Url(report.Differs[0]));
        Assert.Null(HubSearch.Url(report.Own[0]));
    }
}
