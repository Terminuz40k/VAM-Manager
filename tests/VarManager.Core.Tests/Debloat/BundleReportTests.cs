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

    [Fact]
    public void An_item_not_installed_names_the_archived_package_that_has_it_and_skips_the_Hub()
    {
        var look = new IndexRecord { Path = "Kestrel.Hana.1.var", Location = PackageLocation.AddonPackages, FullName = "Kestrel.Hana.1", Creator = "Kestrel", Package = "Hana", Version = 1 };
        var archived = new IndexRecord { Path = @"D:\Archive\Moss\Moss.Dresses.1.var", Location = PackageLocation.Archive, FullName = "Moss.Dresses.1", Creator = "Moss", Package = "Dresses", Version = 1 };
        var none = new Dictionary<string, string>();
        const string dress = "Custom/Clothing/Female/Moss/Dress/Dress.vam";
        const string choker = "Custom/Clothing/Female/Moss/Choker/Choker.vam";
        const string own = "Custom/Clothing/Female/Kestrel/Top/Top.vam";
        ItemMatch Match(string key, MatchStatus status, IndexRecord? target = null) => new(Item(AssetKind.Clothing, key), status, target, none, 10);

        var report = BundleReport.Build(look,
            [Match(dress, MatchStatus.Unmatched), Match(choker, MatchStatus.Unmatched), Match(own, MatchStatus.Unmatched)],
            [Match(dress, MatchStatus.Matched, archived), Match(choker, MatchStatus.Unmatched), Match(own, MatchStatus.Matched, archived)]);

        Assert.Equal(["Dress", "Choker"], report.NotInstalled.Select(i => i.Name));
        Assert.Same(archived, report.NotInstalled[0].Archived);
        Assert.Null(report.NotInstalled[1].Archived);
        Assert.Null(Assert.Single(report.Own).Archived);
        Assert.Null(HubSearch.Url(report.NotInstalled[0]));
        Assert.NotNull(HubSearch.Url(report.NotInstalled[1]));
    }

    [Fact]
    public void Hair_and_clothing_take_their_name_and_creator_from_their_vam()
    {
        const string dress = "Custom/Clothing/Female/Packs/Dress/Dress.vam";
        const string top = "Custom/Clothing/Female/Kestrel Stuff/Top/Top.vam";
        const string bare = "Custom/Hair/Female/Gale/Bob/Bob.vam";
        var look = new IndexRecord
        {
            Path = "Kestrel.Hana.1.var", Location = PackageLocation.AddonPackages, FullName = "Kestrel.Hana.1", Creator = "Kestrel", Package = "Hana", Version = 1,
            Content = new IndexContent
            {
                Wearables =
                [
                    new(dress.ToUpperInvariant(), "Silk Dress", "Moss"),
                    new(top, "Hana Top", "kestrel"),
                    new(bare),
                ],
            },
        };
        var none = new Dictionary<string, string>();
        ItemMatch Unmatched(AssetKind kind, string key) => new(Item(kind, key), MatchStatus.Unmatched, null, none, 10);

        var report = BundleReport.Build(look,
        [
            Unmatched(AssetKind.Clothing, dress),
            Unmatched(AssetKind.Clothing, top),
            Unmatched(AssetKind.Hair, bare),
            Unmatched(AssetKind.Morph, "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi"),
        ]);

        var silk = report.NotInstalled.Single(i => i.Item.Key == dress);
        Assert.Equal("Silk Dress", silk.Name);
        Assert.Equal("Moss", silk.Creator);
        Assert.True(silk.CreatorKnown);
        Assert.Equal("https://hub.virtamate.com/search/search?t=resource&keywords=Moss%20Silk%20Dress", HubSearch.Url(silk));
        // The .vam names the look's creator: it's the look's own, whatever its folder says.
        Assert.Equal(["Hana Top"], report.Own.Select(i => i.Name));
        // No creator in the .vam, and a morph: the folder guess.
        var bob = report.NotInstalled.Single(i => i.Item.Key == bare);
        Assert.Equal(("Bob", "Gale", false), (bob.Name, bob.Creator, bob.CreatorKnown));
        Assert.Equal("Wren", report.NotInstalled.Single(i => i.Item.Kind == AssetKind.Morph).Creator);
    }
}
