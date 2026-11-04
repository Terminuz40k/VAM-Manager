using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

public class MissingSectionViewModelTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private static PackageIndex Index() => new(
    [
        Rec(Addon, "Scene.One.1", deps: ["Gone.Pkg.1", "Kept.Away.2"]),
        Rec(Addon, "Scene.Two.1", deps: ["Gone.Pkg.1"]),
        Rec(Addon, "Scene.Three.1", deps: ["Gone.Pkg.1", "Velvet.Noor.latest"]),
        Rec(Addon, "Velvet.Noor.2"),
        Rec(Archive, "Kept.Away.2", location: PackageLocation.Archive),
        // Archived packages' own missing dependencies don't count: VaM only loads AddonPackages.
        Rec(Archive, "Old.Thing.1", deps: ["Nobody.Has.1"], location: PackageLocation.Archive),
    ]);

    [Fact]
    public void Lists_missing_dependencies_most_needed_first_with_who_needs_them()
    {
        var vm = new MissingSectionViewModel(_ => { });

        vm.Load(Index());

        Assert.Equal([("Gone.Pkg.1", 3, ""), ("Kept.Away.2", 1, "In archive")], vm.Rows.Select(r => (r.Name, r.NeededByCount, r.Available)));
        Assert.Equal("2 missing · needed by 3 packages · 1 in the archive or inbox", vm.Summary);
        Assert.False(vm.IsEmpty);

        vm.SelectedRow = vm.Rows[0];
        var detail = Assert.IsType<MissingDetailViewModel>(vm.Detail);
        Assert.Equal(["Scene.One.1", "Scene.Three.1", "Scene.Two.1"], detail.NeededBy.Select(n => n.Name));
        Assert.Equal("Needed by · 3", detail.NeededByHeader);
        Assert.False(detail.HasCopy);

        vm.SelectedRow = vm.Rows[1];
        var kept = Assert.IsType<MissingDetailViewModel>(vm.Detail);
        Assert.Equal("Kept.Away.2", kept.Copy!.Name);
        Assert.Equal("Not in AddonPackages · in archive", kept.Subtitle);
    }

    [Fact]
    public void Search_matches_the_dependency_or_a_package_that_needs_it()
    {
        var vm = new MissingSectionViewModel(_ => { });
        vm.Load(Index());

        vm.SearchText = "kept";
        Assert.Equal(["Kept.Away.2"], vm.Rows.Select(r => r.Name));

        vm.SearchText = "three";
        Assert.Equal(["Gone.Pkg.1"], vm.Rows.Select(r => r.Name));
        Assert.StartsWith("1 of 2 missing", vm.Summary);
    }

    [Fact]
    public void Opening_a_package_switches_to_the_Library_and_selects_it()
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon);
        var missing = new MissingSectionViewModel(library.Open);
        var shell = new ShellViewModel([library, missing], new UiState { LastSection = MissingSectionViewModel.SectionKey }, "");
        library.Load(Index());
        missing.Load(Index());
        library.SearchText = "nothing matches this";

        missing.SelectedRow = missing.Rows[0];
        Assert.IsType<MissingDetailViewModel>(missing.Detail).NeededBy[1].OpenCommand!.Execute(null);

        Assert.Same(library, shell.SelectedSection);
        Assert.Equal("Scene.Three.1", Assert.Single(library.Selection.SelectedItems).Record.FullName);
        Assert.Equal("", library.SearchText);
    }

    [Fact]
    public void Reload_keeps_the_selected_dependency_while_it_is_still_missing()
    {
        var vm = new MissingSectionViewModel(_ => { });
        vm.Load(Index());
        vm.SelectedRow = vm.Rows[1];

        vm.Load(Index());
        Assert.Equal("Kept.Away.2", vm.SelectedRow?.Name);

        vm.Load(new PackageIndex([Rec(Addon, "Scene.One.1", deps: ["Kept.Away.2"]), Rec(Addon, "Kept.Away.2")]));
        Assert.Null(vm.SelectedRow);
        Assert.Null(vm.Detail);
        Assert.True(vm.IsEmpty);
        Assert.Equal("No missing dependencies", vm.Summary);
    }

    private static IndexRecord Rec(string root, string fullName, string[]? deps = null, PackageLocation location = PackageLocation.AddonPackages)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(root, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
            Dependencies = deps ?? [],
            AllDependencies = deps ?? [],
        };
    }
    [Fact]
    public async Task Strip_from_every_package_that_lists_it_reports_what_was_staged()
    {
        var stripped = new List<string>();
        var vm = new MissingSectionViewModel(_ => { }, strip: missing =>
        {
            stripped.Add(missing.Reference);
            return Task.FromResult("Staged 3 strips of Gone.Pkg.1");
        });
        vm.Load(Index());

        vm.SelectedRow = vm.Rows[0];
        var detail = Assert.IsType<MissingDetailViewModel>(vm.Detail);
        Assert.True(detail.CanStrip);
        Assert.Equal("Strip from 3 packages", detail.StripText);
        Assert.DoesNotContain("nested", detail.StripNote);
        detail.StripCommand!.Execute(null);
        await Task.Yield();

        Assert.Equal(["Gone.Pkg.1"], stripped);
        Assert.Equal("Staged 3 strips of Gone.Pkg.1", vm.Notice);
    }

    [Fact]
    public void Without_a_strip_action_there_is_no_strip_button()
    {
        var vm = new MissingSectionViewModel(_ => { });
        vm.Load(Index());

        vm.SelectedRow = vm.Rows[0];

        Assert.False(Assert.IsType<MissingDetailViewModel>(vm.Detail).CanStrip);
    }
}
