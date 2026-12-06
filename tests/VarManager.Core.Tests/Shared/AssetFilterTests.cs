using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P7-2: the plugin's asset panel, with the same rules as the desktop app's Assets section.</summary>
public class AssetFilterTests
{
    private static PluginAsset Asset(string package, string path, string? name, string creator, int uses = 0, bool inLook = false, params string[] tags)
    {
        var kind = path.StartsWith("Custom/Hair/", StringComparison.Ordinal) ? "hair" : "clothing";
        var folder = path.Split('/')[2].ToLowerInvariant();
        return new PluginAsset
        {
            Id = package + ":/" + path, Package = package, Path = path, Name = name!, Creator = creator, Kind = kind,
            Gender = folder is "female" or "male" ? folder : null!, Uses = uses, InLook = inLook, Tags = [.. tags],
        };
    }

    private static readonly List<PluginAsset> Assets =
    [
        Asset("Gale.Hairpack.2", "Custom/Hair/Female/Gale/Bob/Bob.vam", "Bob", "Gale", 2, false, "Head", "Short"),
        Asset("Gale.Hairpack.2", "Custom/Hair/Male/Gale/Crew/Crew.vam", "Crew Cut", "Gale"),
        Asset("Moss.Dresses.1", "Custom/Clothing/Female/Moss/Dress/Dress.vam", "Silk Dress", "Moss", 1, false, "Torso"),
        Asset("Kestrel.Hana.1", "Custom/Clothing/Female/Kestrel/Top/Top.vam", null, "Kestrel", 0, true),
        Asset("Wren.Odd.1", "Custom/Clothing/Unisex/Wren/Cape/Cape.vam", "Cape", "Wren"),
    ];

    private static string[] Names(AssetQuery query) => AssetFilter.Apply(Assets, query).Select(AssetFilter.Name).ToArray();

    [Fact]
    public void Items_bundled_in_looks_show_only_when_asked()
    {
        Assert.Equal(["Bob", "Cape", "Crew Cut", "Silk Dress"], Names(new AssetQuery()));
        Assert.Equal(["Bob", "Cape", "Crew Cut", "Silk Dress", "Top"], Names(new AssetQuery { IncludeLooks = true }));
    }

    [Fact]
    public void Kind_gender_and_unused_filter()
    {
        Assert.Equal(["Bob", "Crew Cut"], Names(new AssetQuery { Kind = "hair" }));
        Assert.Equal(["Cape", "Silk Dress"], Names(new AssetQuery { Kind = "Clothing" }));
        Assert.Equal(["Bob", "Silk Dress"], Names(new AssetQuery { Gender = "female" }));
        Assert.Equal(["Crew Cut"], Names(new AssetQuery { Kind = "hair", Gender = "MALE" }));
        Assert.Equal(["Cape", "Crew Cut"], Names(new AssetQuery { UnusedOnly = true }));
        Assert.Equal(["Cape", "Crew Cut", "Top"], Names(new AssetQuery { UnusedOnly = true, IncludeLooks = true }));
    }

    [Theory]
    [InlineData("torso", new[] { "Silk Dress" })]
    [InlineData("gale short", new[] { "Bob" })]
    [InlineData("dresses", new[] { "Silk Dress" })]
    [InlineData("MOSS", new[] { "Silk Dress" })]
    [InlineData("  ", new[] { "Bob", "Cape", "Crew Cut", "Silk Dress" })]
    [InlineData("nothing", new string[0])]
    public void Search_matches_every_word_in_name_creator_package_or_tag(string search, string[] expected)
    {
        Assert.Equal(expected, Names(new AssetQuery { Search = search }));
    }

    [Fact]
    public void Sorts_by_name_creator_or_uses()
    {
        Assert.Equal(["Bob", "Crew Cut", "Silk Dress", "Cape"], Names(new AssetQuery { Sort = AssetSort.Creator }));
        Assert.Equal(["Bob", "Silk Dress", "Cape", "Crew Cut"], Names(new AssetQuery { Sort = AssetSort.Uses }));
    }

    [Fact]
    public void Tile_texts()
    {
        var bob = Assets[0];
        var top = Assets[3];
        var cape = Assets[4];

        Assert.Equal("Hair · Female · Gale", AssetFilter.Subtitle(bob));
        Assert.Equal("Clothing · Wren", AssetFilter.Subtitle(cape));
        Assert.Equal("Used by 2", AssetFilter.UsesText(bob));
        Assert.Equal("Unused", AssetFilter.UsesText(cape));
        // No name in its .vam: the file name.
        Assert.Equal("Top", AssetFilter.Name(top));
        Assert.Equal("Kestrel.Hana.1:/Custom/Clothing/Female/Kestrel/Top/Top.jpg", top.Thumbnail);
        Assert.Equal("4 items", AssetFilter.Summary(4, 4));
        Assert.Equal("1 of 4 items", AssetFilter.Summary(1, 4));
        Assert.Equal("1 item", AssetFilter.Summary(1, 1));
    }

    [Fact]
    public void A_tile_names_the_item_then_what_it_is_and_its_uses()
    {
        Assert.Equal("Bob\nHair · Female · Gale · Used by 2", AssetFilter.TileText(Assets[0]));
    }

    [Fact]
    public void Female_items_dont_go_on_a_male_Person_or_the_reverse()
    {
        Assert.Null(AssetFilter.WearProblem(Assets[0], personIsMale: false));
        Assert.Equal("Bob is female hair; the Person is male.", AssetFilter.WearProblem(Assets[0], personIsMale: true));
        Assert.Equal("Crew Cut is male hair; the Person is female.", AssetFilter.WearProblem(Assets[1], personIsMale: false));
        Assert.Null(AssetFilter.WearProblem(Assets[1], personIsMale: true));
        // A folder that names neither: let VaM decide.
        Assert.Null(AssetFilter.WearProblem(Assets[4], personIsMale: true));
    }

    [Fact]
    public void Pages_stay_in_range()
    {
        var all = AssetFilter.Apply(Assets, new AssetQuery { IncludeLooks = true });

        var page = AssetFilter.Page(all, 5, 2, out var pages);

        Assert.Equal(3, pages);
        Assert.Equal(["Top"], page.Select(AssetFilter.Name));
        Assert.Empty(AssetFilter.Page([], 0, 8, out var none));
        Assert.Equal(1, none);
    }
}
