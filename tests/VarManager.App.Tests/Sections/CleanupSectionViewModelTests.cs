using VarManager.App.Sections;
using VarManager.Core.Cleanup;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Shared;

namespace VarManager.App.Tests.Sections;

/// <summary>D9-5: the Cleanup section's three lists and what it stages.</summary>
public sealed class CleanupSectionViewModelTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly List<(IReadOnlyList<IndexRecord> Records, string Group)> _disabled = [];
    private readonly List<IReadOnlyList<DuplicateGroup>> _removed = [];
    private PackageIndex _index;

    public CleanupSectionViewModelTests()
    {
        _index = new PackageIndex(
        [
            Rec("Kestrel.Hana.1", 9000, new IndexContent { AppearancePresets = 1 }, "Gale.Bob.latest"),
            Rec("Gale.Bob.2", 200),
            Rec("Gale.Bob.3", 300),
            Rec("Moss.Clothes.1", 3000, new IndexContent { Clothing = 2 }),
            Rec("Moss.Empty.1", 100),
            Rec(@"Dup\Moss.Empty.1", 100),
        ]);
    }

    private static IndexRecord Rec(string relative, long size, IndexContent? content = null, params string[] dependencies)
    {
        var fullName = Path.GetFileName(relative);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, relative + ".var"),
            Location = PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = size,
            Content = content,
            Dependencies = dependencies,
            AllDependencies = dependencies,
        };
    }

    private CleanupSectionViewModel Create() => new(
        () => (_index, new OwnContentIndex(), r => LookDetection.For(r)),
        (records, group) =>
        {
            _disabled.Add((records, group));
            return Task.FromResult($"Staged {records.Count} to disable");
        },
        groups =>
        {
            _removed.Add(groups);
            return Task.FromResult($"Staged {groups.Count} duplicates to remove");
        });

    [Fact]
    public async Task The_three_lists_show_count_and_size()
    {
        var vm = Create();
        await vm.LoadAsync();

        // Version 2 is old, and "latest" picks version 3, so version 2 is also unused.
        Assert.Equal(["Moss.Clothes.1", "Gale.Bob.2", "Moss.Empty.1", "Moss.Empty.1"], vm.Unused.Select(r => r.Name));
        Assert.Equal(["Gale.Bob.2"], vm.OldVersions.Select(r => r.Name));
        Assert.Equal(["Moss.Empty.1"], vm.Duplicates.Select(d => d.FullName));
        Assert.StartsWith("Unused · 4 · ", vm.UnusedText);
        Assert.Equal("Duplicates · 1 · 100 B to free", vm.DuplicatesText);
        Assert.Equal(["Keep · " + Path.Combine(Addon, @"Dup\Moss.Empty.1.var"), "Remove · " + Path.Combine(Addon, "Moss.Empty.1.var")],
            vm.Duplicates.Single().Copies.Select(c => c.Text));
    }

    [Fact]
    public async Task Ticked_unused_packages_are_staged_as_a_Disable_group()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.Unused[0].IsChecked = true;

        Assert.Equal("Archive 1 selected", vm.StageSelectedText);
        vm.StageSelectedCommand.Execute(null);
        await Task.Yield();

        var (records, group) = Assert.Single(_disabled);
        Assert.Equal(["Moss.Clothes.1"], records.Select(r => r.FullName));
        Assert.Equal(CleanupSectionViewModel.UnusedGroup, group);
        Assert.Equal("Staged 1 to disable", vm.Notice);
    }

    [Fact]
    public async Task Old_versions_stage_all_under_their_own_group()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.List = CleanupList.OldVersions;

        Assert.Equal("Archive all 1", vm.StageAllText);
        vm.StageAllCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(CleanupSectionViewModel.OldVersionsGroup, Assert.Single(_disabled).Group);
    }

    [Fact]
    public async Task Duplicates_stage_removal_of_the_extras()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.IsDuplicates = true;
        vm.ToggleAllCommand.Execute(null);

        Assert.Equal("Remove extras of 1 selected", vm.StageSelectedText);
        vm.StageSelectedCommand.Execute(null);
        await Task.Yield();

        Assert.Equal("Moss.Empty.1", Assert.Single(Assert.Single(_removed)).FullName);
    }

    [Fact]
    public async Task A_tie_is_skipped_until_you_pick_a_copy_and_the_pick_survives_a_reload()
    {
        _index = new PackageIndex([Rec(@"Kestrel\Kestrel.Hana.1", 100), Rec(@"Looks\Kestrel.Hana.1", 100), Rec("Kestrel.Hana.1", 100)]);
        var vm = Create();
        await vm.LoadAsync();
        vm.IsDuplicates = true;
        var row = vm.Duplicates.Single();

        Assert.True(row.NeedsChoice);
        Assert.Equal("3 copies in equally deep folders · pick the one to keep", row.Summary);
        Assert.All(row.Copies, c => Assert.True(c.CanKeep));
        vm.StageAllCommand.Execute(null);
        await Task.Yield();
        Assert.Empty(_removed);
        Assert.Equal("1 skipped: pick the copy to keep first", vm.Notice);

        row.Copies.Single(c => c.Path.Contains("Looks")).KeepCommand.Execute(null);
        Assert.False(row.NeedsChoice);
        Assert.Equal(["Remove", "Keep", "Remove"], row.Copies.Select(c => c.Text.Split(' ')[0]));
        Assert.Equal("Duplicates · 1 · 200 B to free", vm.DuplicatesText);

        await vm.LoadAsync();
        Assert.EndsWith(@"Looks\Kestrel.Hana.1.var", vm.Duplicates.Single().Group.Keep!.Path);
        vm.StageAllCommand.Execute(null);
        await Task.Yield();
        Assert.Equal(2, Assert.Single(Assert.Single(_removed)).Extras.Count);
    }

    [Fact]
    public async Task Ticks_survive_a_reload()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.Unused.Single(r => r.Name == "Moss.Clothes.1").IsChecked = true;

        await vm.LoadAsync();

        Assert.True(vm.Unused.Single(r => r.Name == "Moss.Clothes.1").IsChecked);
        Assert.Equal(1, vm.CheckedCount);
    }

    [Fact]
    public async Task A_change_while_hidden_waits_until_the_section_is_opened()
    {
        var vm = Create();
        await vm.LoadAsync();
        _index = new PackageIndex([Rec("Moss.Clothes.1", 3000)]);

        vm.Invalidate();
        Assert.Equal(4, vm.Unused.Count);

        vm.OnActivated();
        for (var i = 0; i < 100 && vm.Unused.Count != 1; i++)
            await Task.Delay(10);
        Assert.Single(vm.Unused);
        Assert.Empty(vm.Duplicates);
    }
}
