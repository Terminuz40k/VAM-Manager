using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Strip;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D11-3: the strip record in the detail pane, the redo offer, and the Stripped archive status.</summary>
public sealed class StripHistoryTests
{
    private static IndexRecord Rec(int version) => new()
    {
        Path = $@"C:\VaM\AddonPackages\Kestrel.Hana.{version}.var",
        Location = PackageLocation.AddonPackages,
        FullName = $"Kestrel.Hana.{version}",
        Creator = "Kestrel",
        Package = "Hana",
        Version = version,
        Dependencies = ["Missing.Skin.1"],
    };

    private static readonly StripRecord Stripped = new()
    {
        FullName = "Kestrel.Hana.1",
        StrippedAt = new DateTimeOffset(2026, 11, 4, 22, 10, 0, TimeSpan.Zero),
        Dependencies = [new StrippedDependency { Name = "Missing.Skin.1", Json = "{ \"licenseType\" : \"CC BY\" }" }, new StrippedDependency { Name = "Plug.In.2" }],
        OriginalSha256 = "aa",
        StrippedSha256 = "bb",
        ArchiveCopy = @"D:\Archive\Kestrel\Kestrel.Hana.1.var",
    };

    [Fact]
    public void A_stripped_version_shows_what_was_removed_and_where_the_original_is()
    {
        var history = new StripHistoryViewModel(Stripped, null, null);

        Assert.True(history.IsStripped);
        Assert.False(history.HasRedo);
        Assert.StartsWith("Stripped ", history.StrippedText);
        Assert.EndsWith(" · 2 dependencies removed from meta.json", history.StrippedText);
        Assert.Equal(["Missing.Skin.1", "Plug.In.2"], history.Removed.Select(d => d.Name));
        Assert.Equal(@"The archive keeps the original: D:\Archive\Kestrel\Kestrel.Hana.1.var", history.OriginalText);
    }

    [Fact]
    public void A_preload_change_shows_as_a_change_not_a_strip()
    {
        var history = new StripHistoryViewModel(new StripRecord { FullName = "Kestrel.Hana.1", PreloadMorphs = "false", ArchiveCopy = @"D:\Archive\Kestrel\Kestrel.Hana.1.var" }, null, null);

        Assert.StartsWith("Changed ", history.StrippedText);
        Assert.EndsWith(" · preload morphs turned off in meta.json", history.StrippedText);
        Assert.DoesNotContain("dependencies", history.StrippedText);
    }

    [Fact]
    public async Task A_new_version_offers_the_same_strip_and_one_click_stages_it()
    {
        var offer = new RedoOffer(Rec(2), Stripped, ["Missing.Skin.1"]);
        var staged = new List<IReadOnlyList<RedoOffer>>();
        var history = new StripHistoryViewModel(null, offer, offers =>
        {
            staged.Add(offers);
            return Task.FromResult("Staged 1 strip to redo");
        });

        Assert.False(history.IsStripped);
        Assert.StartsWith("Version 1 was stripped of Missing.Skin.1 on ", history.RedoText);
        Assert.EndsWith(". This version has it too.", history.RedoText);

        history.RedoCommand.Execute(null);
        await Task.Yield();

        Assert.Same(offer, Assert.Single(Assert.Single(staged)));
        Assert.Equal("Staged 1 strip to redo", history.Status);
    }

    [Fact]
    public void Stripped_is_an_archive_state_of_its_own()
    {
        var row = new PackageRowViewModel(Rec(1), "", 0, null, null, new ArchiveStatus(ArchiveState.Stripped));

        Assert.Equal("Stripped", row.ArchiveText);
        Assert.False(row.ArchiveDiffers);
        Assert.Contains(LibrarySectionViewModel.ArchiveFilters, f => f.State == ArchiveState.Stripped);
    }

    [Fact]
    public void A_preload_change_only_is_labelled_changed_but_filters_and_sorts_with_stripped()
    {
        var changed = new PackageRowViewModel(Rec(1), "", 0, null, null, new ArchiveStatus(ArchiveState.Stripped, ChangedOnly: true));
        var stripped = new PackageRowViewModel(Rec(1), "", 0, null, null, new ArchiveStatus(ArchiveState.Stripped));

        Assert.Equal("Changed", changed.ArchiveText);
        Assert.Equal(ArchiveState.Stripped, changed.ArchiveState);
        Assert.Equal(stripped.ArchiveRank, changed.ArchiveRank);
        Assert.Equal("Stripped or changed", LibrarySectionViewModel.ArchiveFilters.Single(f => f.State == ArchiveState.Stripped).Name);

        var index = new PackageIndex([Rec(1)]);
        var detail = new PackageDetailViewModel(changed, new DependencyGraph(index), _ => { }, new VarManager.App.Mvvm.RelayCommand(() => { }), new VarManager.App.Mvvm.RelayCommand(() => { }));
        Assert.Equal("Archive: changed by Var Manager (preload morphs); the archive keeps the original", detail.ArchiveText);
        var strippedDetail = new PackageDetailViewModel(stripped, new DependencyGraph(index), _ => { }, new VarManager.App.Mvvm.RelayCommand(() => { }), new VarManager.App.Mvvm.RelayCommand(() => { }));
        Assert.Equal("Archive: stripped by Var Manager; the archive keeps the original", strippedDetail.ArchiveText);
    }

    [Fact]
    public void The_pane_header_says_changed_for_a_preload_change_only()
    {
        Assert.Equal("Changed", new StripHistoryViewModel(new StripRecord { FullName = "Kestrel.Hana.1", PreloadMorphs = "false" }, null, null).HeaderText);
        Assert.Equal("Stripped", new StripHistoryViewModel(Stripped, null, null).HeaderText);
    }
}
