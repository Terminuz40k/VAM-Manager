using VarManager.App.Sections;
using VarManager.Core.Assets;
using VarManager.Core.Index;
using VarManager.Core.Packages;

namespace VarManager.App.Tests.Sections;

/// <summary>D15-3: the Assets section's filters, search, sort and detail pane.</summary>
public sealed class AssetsSectionTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static IndexRecord Rec(string fullName, IReadOnlyList<WearableItem> items, params string[] uses)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, fullName + ".var"),
            Location = PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Content = new IndexContent { Wearables = items, WearableUses = uses },
        };
    }

    private static PackageIndex Index() => new(
    [
        Rec("Gale.Hairpack.2",
        [
            new("Custom/Hair/Female/Gale/Bob/Bob.vam", "Bob", "Gale", "Head,Short"),
            new("Custom/Hair/Male/Gale/Crew/Crew.vam", "Crew Cut", "Gale"),
        ]),
        Rec("Moss.Dresses.1", [new("Custom/Clothing/Female/Moss/Dress/Dress.vam", "Silk Dress", "Moss", "Torso")]),
        Rec("Kestrel.Hana.1", [new("Custom/Clothing/Female/Kestrel/Top/Top.vam", "Top", "Kestrel")],
            "Gale.Hairpack.latest:/Custom/Hair/Female/Gale/Bob/Bob.vam", "Moss.Dresses.1:/Custom/Clothing/Female/Moss/Dress/Dress.vam"),
        Rec("Velvet.Noor.1", [], "Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.vam"),
    ]);

    private static async Task<AssetsSectionViewModel> Loaded(Action<IndexRecord>? open = null)
    {
        var section = new AssetsSectionViewModel(index => AssetCatalog.Build(index, r => r.PackageId is "Kestrel.Hana" or "Velvet.Noor"), openInLibrary: open);
        await section.LoadAsync(Index());
        return section;
    }

    private static string[] Names(AssetsSectionViewModel section) => section.Tiles.Select(t => t.Name).ToArray();

    [Fact]
    public async Task Items_bundled_in_looks_are_hidden_until_asked_for()
    {
        var section = await Loaded();

        Assert.Equal(["Bob", "Crew Cut", "Silk Dress"], Names(section));
        Assert.Equal("3 items of 4 · 1 unused", section.Summary);

        section.IncludeLooks = true;

        Assert.Equal(["Bob", "Crew Cut", "Silk Dress", "Top"], Names(section));
    }

    [Fact]
    public async Task Kind_gender_unused_and_search_filter_the_tiles()
    {
        var section = await Loaded();

        section.Kind = AssetsSectionViewModel.Kinds.Single(k => k.Key == "hair");
        Assert.Equal(["Bob", "Crew Cut"], Names(section));
        section.Gender = AssetsSectionViewModel.Genders.Single(g => g.Key == "male");
        Assert.Equal(["Crew Cut"], Names(section));
        section.Kind = AssetsSectionViewModel.Kinds[0];
        section.Gender = AssetsSectionViewModel.Genders[0];
        section.UnusedOnly = true;
        Assert.Equal(["Crew Cut"], Names(section));
        section.UnusedOnly = false;

        section.SearchText = "torso";
        Assert.Equal(["Silk Dress"], Names(section));
        section.SearchText = "gale short";
        Assert.Equal(["Bob"], Names(section));
        section.SearchText = "dresses";
        Assert.Equal(["Silk Dress"], Names(section));
    }

    [Fact]
    public async Task Sorting_by_uses_puts_the_most_used_first()
    {
        var section = await Loaded();

        section.Sort = AssetsSectionViewModel.Sorts.Single(s => s.Key == "uses");

        Assert.Equal(["Bob", "Silk Dress", "Crew Cut"], Names(section));
        Assert.Equal(["Used by 2", "Used by 1", "Unused"], section.Tiles.Select(t => t.UsesText));
    }

    [Fact]
    public async Task The_detail_pane_shows_the_package_tags_and_users_and_opens_them()
    {
        var opened = new List<string>();
        var section = await Loaded(r => opened.Add(r.FullName!));
        var navigated = new List<string>();
        section.NavigateRequested += (_, key) => navigated.Add(key);

        section.Selected = section.Tiles.Single(t => t.Name == "Bob");
        var detail = Assert.IsType<AssetDetailViewModel>(section.Detail);

        Assert.Equal("Hair · Female · by Gale", detail.Subtitle);
        Assert.Equal(["Head", "Short"], detail.Tags);
        Assert.Equal("Used by 2 packages", detail.UsedByHeader);
        Assert.Equal(["Kestrel.Hana.1", "Velvet.Noor.1"], detail.UsedBy.Select(u => u.Name));
        Assert.True(section.Tiles.Single(t => t.Name == "Bob").IsSelected);

        detail.UsedBy[1].OpenCommand!.Execute(null);
        detail.Package.OpenCommand!.Execute(null);

        Assert.Equal(["Velvet.Noor.1", "Gale.Hairpack.2"], opened);
        Assert.Equal(["library", "library"], navigated);
    }

    [Fact]
    public async Task A_filtered_out_selection_is_cleared_and_a_reload_keeps_it()
    {
        var section = await Loaded();
        section.Selected = section.Tiles.Single(t => t.Name == "Bob");

        await section.LoadAsync(Index());
        Assert.Equal("Bob", section.Selected?.Name);

        section.SearchText = "dress";
        Assert.Null(section.Selected);
        Assert.Null(section.Detail);
    }

    [Fact]
    public async Task Your_own_files_show_in_the_detail_pane_and_open_in_Explorer()
    {
        var shown = new List<string>();
        var own = new List<(string, IReadOnlyList<string>)> { (@"C:\VaM\Saves\scene\Me\Mine.json", ["Gale.Hairpack.2:/Custom/Hair/Male/Gale/Crew/Crew.vam"]) };
        var section = new AssetsSectionViewModel(index => AssetCatalog.Build(index, r => r.PackageId is "Kestrel.Hana" or "Velvet.Noor", own), showInExplorer: shown.Add);
        await section.LoadAsync(Index());

        var crew = section.Tiles.Single(t => t.Name == "Crew Cut");
        Assert.Equal("Used by 1", crew.UsesText);
        section.Selected = crew;
        var detail = Assert.IsType<AssetDetailViewModel>(section.Detail);

        Assert.Equal("Used by packages", detail.UsedByHeader);
        Assert.True(detail.HasOwnUses);
        Assert.Equal("Used by 1 of your own file", detail.OwnUsesHeader);
        Assert.Equal([@"Saves\scene\Me\Mine.json"], detail.OwnUses.Select(u => u.Name));
        detail.OwnUses[0].OpenCommand!.Execute(null);
        Assert.Equal([@"C:\VaM\Saves\scene\Me\Mine.json"], shown);
    }

    [Fact]
    public async Task Disable_stages_the_package_and_the_unused_packages_as_one_group()
    {
        var single = new List<string>();
        var groups = new List<(string Group, string[] Packages)>();
        var section = new AssetsSectionViewModel(index => AssetCatalog.Build(index, r => r.PackageId is "Kestrel.Hana" or "Velvet.Noor"))
        {
            DisableStager = records =>
            {
                single.AddRange(records.Select(r => r.FullName!));
                return Task.FromResult("Staged 1 to disable");
            },
            DisableGroupStager = (records, group) =>
            {
                groups.Add((group, records.Select(r => r.FullName!).ToArray()));
                return Task.FromResult("Staged 1 to disable");
            },
        };
        var index = new PackageIndex(Index().Records.Append(Rec("Wren.Shoes.1", [new("Custom/Clothing/Female/Wren/Shoe/Shoe.vam", "Shoe")])));
        await section.LoadAsync(index);

        // Gale.Hairpack has a used item, so only Wren.Shoes has nothing used.
        Assert.Equal(["Wren.Shoes.1"], section.UnusedPackages.Select(p => p.FullName));
        Assert.False(section.CanDisableUnused);
        section.UnusedOnly = true;
        Assert.True(section.CanDisableUnused);
        Assert.Equal("Disable 1 package with nothing used", section.DisableUnusedText);

        section.DisableUnusedCommand.Execute(null);
        await Task.Yield();
        Assert.Equal("Disable asset packages with nothing used (1)", groups[0].Group);
        Assert.Equal(["Wren.Shoes.1"], groups[0].Packages);
        Assert.Equal("Staged 1 to disable", section.Notice);

        section.UnusedOnly = false;
        section.Selected = section.Tiles.Single(t => t.Name == "Crew Cut");
        var detail = Assert.IsType<AssetDetailViewModel>(section.Detail);
        Assert.True(detail.CanDisable);
        detail.DisableCommand!.Execute(null);
        await Task.Yield();
        Assert.Equal(["Gale.Hairpack.2"], single);

        // An item bundled in a look: the look isn't disabled from here.
        section.IncludeLooks = true;
        section.Selected = section.Tiles.Single(t => t.Name == "Top");
        Assert.False(Assert.IsType<AssetDetailViewModel>(section.Detail).CanDisable);
    }

    [Fact]
    public async Task Nothing_installed_says_so()
    {
        var section = new AssetsSectionViewModel(_ => []);
        await section.LoadAsync(new PackageIndex());

        Assert.True(section.IsEmpty);
        Assert.Contains("after a Refresh", section.EmptyText);
    }
}
