using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P2-1: the look browser's search, filters, order and paging.</summary>
public class LookFilterTests
{
    private static PluginLook Look(string fullName, bool favorite = false, int rating = 0, int presets = 1, int missing = 0, long size = 100,
        bool installed = true, string[]? tags = null, string[]? collections = null)
    {
        var parts = fullName.Split('.');
        return new PluginLook
        {
            FullName = fullName,
            Creator = parts[0],
            Package = parts[1],
            Version = int.Parse(parts[2]),
            Installed = installed,
            Favorite = favorite,
            Rating = rating,
            AppearancePresets = presets,
            MissingDependencies = Enumerable.Range(0, missing).Select(i => $"Gone.Dep{i}.1").ToList(),
            Size = size,
            Tags = [.. tags ?? []],
            Collections = [.. collections ?? []],
        };
    }

    private static readonly List<PluginLook> Looks =
    [
        Look("Kestrel.Hana.1", favorite: true, rating: 3, tags: ["blonde"], size: 300),
        Look("Kestrel.Ivy.2", rating: 5, presets: 0, missing: 2, collections: ["Keepers"], size: 900),
        Look("Gale.Hana.1", favorite: true, rating: 5, tags: ["Blonde ", "tall"], collections: ["keepers"]),
        Look("Moss.Zed.1", presets: 0),
        Look("Moss.Archived.1", installed: false, favorite: true),
    ];

    private static List<string> Names(LookQuery query) => LookFilter.Apply(Looks, query).Select(l => l.FullName).ToList();

    [Fact]
    public void Each_package_shows_once_as_its_newest_installed_version()
    {
        List<PluginLook> versions =
        [
            Look("Kestrel.Hana.1"),
            Look("kestrel.hana.3"),
            Look("Kestrel.Hana.5", installed: false),
            Look("Gale.Old.1", installed: false),
            Look("Gale.Old.2", installed: false),
        ];

        Assert.Equal(["kestrel.hana.3"], LookFilter.Apply(versions, new LookQuery()).Select(l => l.FullName));
        Assert.Equal(["Gale.Old.2", "kestrel.hana.3"], LookFilter.Apply(versions, new LookQuery { IncludeNotInstalled = true }).Select(l => l.FullName));
        Assert.Equal(2, LookFilter.OnePerPackage(versions).Count);
    }

    [Fact]
    public void Search_also_matches_the_note()
    {
        var noted = Look("Moss.Zed.1");
        noted.Note = "Skin normal map missing";
        List<PluginLook> looks = [Look("Kestrel.Hana.1"), noted];

        Assert.Equal(["Moss.Zed.1"], LookFilter.Apply(looks, new LookQuery { Search = "normal MAP" }).Select(l => l.FullName));
        Assert.Equal(["Moss.Zed.1"], LookFilter.Apply(looks, new LookQuery { Search = "zed normal" }).Select(l => l.FullName));
    }

    [Fact]
    public void A_shortened_list_says_how_many_more_there_are()
    {
        Assert.Equal("\u2026 and 1,234 more", LookFilter.More(200, 1434));
        Assert.Equal("", LookFilter.More(12, 12));
    }

    [Fact]
    public void By_default_installed_looks_with_favorites_first_then_rating_then_name()
    {
        Assert.Equal(["Gale.Hana.1", "Kestrel.Hana.1", "Kestrel.Ivy.2", "Moss.Zed.1"], Names(new LookQuery()));
        Assert.True(new LookQuery().IsEmpty);
    }

    [Theory]
    [InlineData("hana", "Gale.Hana.1,Kestrel.Hana.1")]
    [InlineData("kestrel hana", "Kestrel.Hana.1")]
    [InlineData("KESTREL", "Kestrel.Hana.1,Kestrel.Ivy.2")]
    [InlineData("ivy.2", "Kestrel.Ivy.2")]
    [InlineData("nobody", "")]
    [InlineData("   ", "Gale.Hana.1,Kestrel.Hana.1,Kestrel.Ivy.2,Moss.Zed.1")]
    public void Search_needs_every_word_in_creator_package_or_full_name(string search, string expected)
    {
        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), Names(new LookQuery { Search = search }));
    }

    [Fact]
    public void Each_filter_narrows_and_they_combine()
    {
        Assert.Equal(["Gale.Hana.1", "Kestrel.Hana.1"], Names(new LookQuery { FavoritesOnly = true }));
        Assert.Equal(["Kestrel.Ivy.2", "Moss.Zed.1"], Names(new LookQuery { NoPresetOnly = true }));
        Assert.Equal(["Kestrel.Ivy.2"], Names(new LookQuery { MissingDependenciesOnly = true }));
        Assert.Equal(["Gale.Hana.1", "Kestrel.Hana.1"], Names(new LookQuery { Tag = "BLONDE" }));
        Assert.Equal(["Gale.Hana.1", "Kestrel.Ivy.2"], Names(new LookQuery { Collection = "Keepers" }));
        Assert.Equal(["Gale.Hana.1"], Names(new LookQuery { Tag = "blonde", Collection = "keepers", Search = "gale" }));
        Assert.Empty(Names(new LookQuery { FavoritesOnly = true, NoPresetOnly = true }));
        Assert.Equal(["Gale.Hana.1", "Kestrel.Hana.1", "Moss.Archived.1"], Names(new LookQuery { FavoritesOnly = true, IncludeNotInstalled = true }));
        Assert.False(new LookQuery { Tag = "x" }.IsEmpty);
    }

    [Fact]
    public void No_preset_only_leaves_out_looks_with_a_generated_preset()
    {
        var shown = LookFilter.Apply(Looks, new LookQuery { NoPresetOnly = true }, look => look.Package == "Zed");
        Assert.Equal(["Kestrel.Ivy.2"], shown.Select(l => l.FullName));
    }

    [Theory]
    [InlineData(LookSort.Name,"Gale.Hana.1,Kestrel.Hana.1,Kestrel.Ivy.2,Moss.Zed.1")]
    [InlineData(LookSort.Rating, "Gale.Hana.1,Kestrel.Ivy.2,Kestrel.Hana.1,Moss.Zed.1")]
    [InlineData(LookSort.Size, "Kestrel.Ivy.2,Kestrel.Hana.1,Gale.Hana.1,Moss.Zed.1")]
    public void Other_orders_on_request(int sort, string expected)
    {
        Assert.Equal(expected.Split(','), Names(new LookQuery { Sort = sort }));
    }

    [Fact]
    public void Pages_split_the_list_and_stay_in_range()
    {
        var all = LookFilter.Apply(Looks, new LookQuery());

        Assert.Equal(["Gale.Hana.1", "Kestrel.Hana.1", "Kestrel.Ivy.2"], LookFilter.Page(all, 0, 3, out var pages).Select(l => l.FullName));
        Assert.Equal(2, pages);
        Assert.Equal(["Moss.Zed.1"], LookFilter.Page(all, 1, 3, out _).Select(l => l.FullName));
        Assert.Equal(["Moss.Zed.1"], LookFilter.Page(all, 9, 3, out _).Select(l => l.FullName));
        Assert.Empty(LookFilter.Page([], 0, 3, out pages));
        Assert.Equal(1, pages);
    }

    [Fact]
    public void Summary_counts_shown_of_total()
    {
        Assert.Equal("12 of 340 looks", LookFilter.Summary(12, 340));
        Assert.Equal("340 looks", LookFilter.Summary(340, 340));
        Assert.Equal("1 look", LookFilter.Summary(1, 1));
    }
}
