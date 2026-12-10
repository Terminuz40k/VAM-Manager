using System.Text;
using System.Text.Json.Nodes;
using VarManager.App.Sections;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>D18-3: Turn off / Turn on preload on the Duplicate morphs packages list, per row and for the selected rows.</summary>
public sealed class DuplicateMorphsPreloadTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _data;
    private readonly List<(IReadOnlyList<string> Packages, bool TurnOn)> _staged = [];
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);

    public DuplicateMorphsPreloadTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private static VarBuilder Morph(VarBuilder builder, string name) => builder
        .AddFile($"Custom/Atom/Person/Morphs/female/Lark/{name}.vmi", new JsonObject { ["id"] = name, ["displayName"] = name }.ToJsonString())
        .AddFile($"Custom/Atom/Person/Morphs/female/Lark/{name}.vmb", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(name, 100))));

    /// <summary>Lark.Faces.1 preloads two morphs; Lark.Bodies.1 has preload off; Moss.Necks.1 doesn't set it.</summary>
    private async Task<DuplicateMorphsSectionViewModel> Screen(bool withPreload = true)
    {
        Morph(Morph(new VarBuilder("Lark", "Faces", 1).WithPreloadMorphs(true), "Brow"), "Chin").Build(_addon);
        Morph(new VarBuilder("Lark", "Bodies", 1).WithPreloadMorphs(false), "Hip").Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Neck").Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var index = service.Current;
        var finder = new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(_data));
        var vm = new DuplicateMorphsSectionViewModel(
            (progress, cancel) => Task.Run(() => finder.Find(index, _ => false, progress, cancel), cancel),
            _ => { },
            stagePreload: withPreload
                ? (records, turnOn) =>
                {
                    _staged.Add((records.Select(r => r.FullName!).ToList(), turnOn));
                    foreach (var r in records)
                        _queued.Add(Path.GetFullPath(r.Path));
                    return Task.FromResult($"Staged {records.Count} to turn preload morphs {(turnOn ? "on" : "off")}");
                }
                : null,
            queuedPaths: () => _queued);
        await vm.LoadAsync();
        vm.Show = DuplicateMorphsSectionViewModel.ShowStartup;
        return vm;
    }

    private static MorphPackageRowViewModel Row(DuplicateMorphsSectionViewModel vm, string name) => vm.PackageRows.Single(r => r.Name == name);

    [Fact]
    public async Task Each_row_offers_off_when_preload_is_on_and_on_otherwise()
    {
        var vm = await Screen();

        Assert.True(vm.HasPreload);
        Assert.Equal("Turn off preload", Row(vm, "Lark.Faces.1").ToggleText);
        Assert.Equal("Turn on preload", Row(vm, "Lark.Bodies.1").ToggleText);
        Assert.Equal("Turn on preload", Row(vm, "Moss.Necks.1").ToggleText);
        Assert.All(vm.PackageRows, r => Assert.True(r.HasToggle));
        Assert.All(vm.PackageRows, r => Assert.True(r.ToggleCommand.CanExecute(null)));
    }

    [Fact]
    public async Task The_row_button_stages_its_package_shows_the_notice_and_is_then_disabled_while_queued()
    {
        var vm = await Screen();
        var faces = Row(vm, "Lark.Faces.1");

        faces.ToggleCommand.Execute(null);
        for (var i = 0; i < 100 && vm.Notice is null; i++)
            await Task.Delay(10);

        var (packages, turnOn) = Assert.Single(_staged);
        Assert.Equal(["Lark.Faces.1"], packages);
        Assert.False(turnOn);
        Assert.Equal("Staged 1 to turn preload morphs off", vm.Notice);
        Assert.True(faces.IsQueued);
        Assert.False(faces.ToggleCommand.CanExecute(null));
        Assert.Contains("Pending queue", faces.ToggleToolTip);
        Assert.True(Row(vm, "Moss.Necks.1").ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_package_with_a_queued_change_is_disabled_and_follows_the_queue()
    {
        _queued.Add(Path.GetFullPath(Path.Combine(_addon, "Moss.Necks.1.var")));
        var vm = await Screen();
        var necks = Row(vm, "Moss.Necks.1");

        Assert.True(necks.IsQueued);
        Assert.False(necks.ToggleCommand.CanExecute(null));
        Assert.False(necks.CanTurnOn);

        // The entry left the queue (applied or removed): the row waits for the next check to show its state.
        _queued.Clear();
        vm.RefreshQueued();

        Assert.False(necks.IsQueued);
        Assert.True(necks.ChangedSinceCheck);
        Assert.False(necks.ToggleCommand.CanExecute(null));
        await vm.LoadAsync();
        Assert.True(Row(vm, "Moss.Necks.1").ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_bulk_buttons_stage_only_the_selected_rows_they_apply_to()
    {
        var vm = await Screen();
        Assert.False(vm.TurnOffSelectedCommand.CanExecute(null));
        Assert.False(vm.TurnOnSelectedCommand.CanExecute(null));

        vm.SetSelectedPackages([Row(vm, "Lark.Faces.1"), Row(vm, "Lark.Bodies.1"), Row(vm, "Moss.Necks.1")]);

        Assert.Equal("Turn off preload for 1 selected", vm.TurnOffSelectedText);
        Assert.Equal("Turn on preload for 2 selected", vm.TurnOnSelectedText);
        vm.TurnOnSelectedCommand.Execute(null);
        for (var i = 0; i < 100 && _staged.Count == 0; i++)
            await Task.Delay(10);
        var (packages, turnOn) = Assert.Single(_staged);
        Assert.Equal(["Lark.Bodies.1", "Moss.Necks.1"], packages);
        Assert.True(turnOn);
        // Now queued: only the row left can still be changed.
        Assert.Equal("Turn on preload for 0 selected", vm.TurnOnSelectedText);
        Assert.False(vm.TurnOnSelectedCommand.CanExecute(null));
        Assert.True(vm.TurnOffSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_row_whose_change_left_the_queue_waits_for_the_next_check()
    {
        var vm = await Screen();
        var faces = Row(vm, "Lark.Faces.1");
        faces.ToggleCommand.Execute(null);
        for (var i = 0; i < 100 && !faces.IsQueued; i++)
            await Task.Delay(10);

        // Applied: the entry leaves the queue before the Refresh has re-read the package.
        _queued.Clear();
        vm.RefreshQueued();

        Assert.True(faces.ChangedSinceCheck);
        Assert.Equal("Checking…", faces.PreloadText);
        Assert.False(faces.ToggleCommand.CanExecute(null));
        Assert.False(faces.CanTurnOff);
        Assert.Contains("out of date", faces.ToggleToolTip);

        // The next check reads it again.
        await vm.LoadAsync();
        Assert.False(Row(vm, "Lark.Faces.1").ChangedSinceCheck);
        Assert.True(Row(vm, "Lark.Faces.1").ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_staging_failure_is_shown_as_an_error_notice()
    {
        Morph(new VarBuilder("Lark", "Faces", 1).WithPreloadMorphs(true), "Brow").Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var index = service.Current;
        var finder = new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(_data));
        var vm = new DuplicateMorphsSectionViewModel(
            (progress, cancel) => Task.Run(() => finder.Find(index, _ => false, progress, cancel), cancel),
            _ => { },
            stagePreload: (_, _) => Task.FromException<string>(new IOException("disk gone")));
        await vm.LoadAsync();

        vm.PackageRows[0].ToggleCommand.Execute(null);
        for (var i = 0; i < 100 && vm.Notice is null; i++)
            await Task.Delay(10);

        Assert.Equal("Preload morphs couldn't be staged: disk gone", vm.Notice);
        Assert.True(vm.NoticeIsError);
        Assert.True(vm.PackageRows[0].ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task Without_a_stager_nothing_is_offered()
    {
        var vm = await Screen(withPreload: false);

        Assert.False(vm.HasPreload);
        Assert.All(vm.PackageRows, r => Assert.False(r.HasToggle));
        Assert.All(vm.PackageRows, r => Assert.False(r.ToggleCommand.CanExecute(null)));
    }
}
