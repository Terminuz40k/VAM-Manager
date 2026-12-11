using System.Text;
using System.Text.Json.Nodes;
using VarManager.App.Sections;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>D18-2: the Duplicate morphs screen under Tools.</summary>
public sealed class DuplicateMorphsSectionTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _data;

    public DuplicateMorphsSectionTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private static byte[] Shape(string seed) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(seed, 200)));

    private static VarBuilder Morph(VarBuilder builder, string folder, string file, string name, byte[] shape) => builder
        .AddFile($"Custom/Atom/Person/Morphs/female/{folder}/{file}.vmi", new JsonObject { ["id"] = file, ["displayName"] = name }.ToJsonString())
        .AddFile($"Custom/Atom/Person/Morphs/female/{folder}/{file}.vmb", shape);

    /// <summary>Thin Neck in three packages (two identical), Slim Neck with Thin Neck's shape, and a preloading pack.</summary>
    private async Task<PackageIndex> Library()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "Thin_Neck", "Thin Neck", Shape("nape")).Build(_addon);
        Morph(new VarBuilder("Moss", "Shapes", 1), "Moss", "SlimNeck", "Slim Neck", Shape("neck")).Build(_addon);
        var big = new VarBuilder("Lark", "Faces", 1).WithPreloadMorphs(true);
        foreach (var n in new[] { "Brow", "Chin", "Lips" })
            Morph(big, "Lark", n, n, Shape(n));
        big.Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        return service.Current;
    }

    private Func<IProgress<MorphScanProgress>, CancellationToken, Task<DuplicateMorphReport>> Runner(PackageIndex index, Action? onRun = null)
    {
        var finder = new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(_data));
        return (progress, cancel) =>
        {
            onRun?.Invoke();
            return Task.Run(() => finder.Find(index, r => r.Package == "Hana", progress, cancel), cancel);
        };
    }

    [Fact]
    public async Task Lists_names_shapes_and_startup_load_with_a_summary()
    {
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), _ => { });

        await vm.LoadAsync();

        Assert.False(vm.IsRunning);
        Assert.True(vm.ShowResults);
        var row = Assert.Single(vm.NameRows);
        Assert.Equal("Thin Neck", row.Name);
        Assert.Equal(3, row.Copies);
        Assert.Equal("2 different contents", row.Content);
        Assert.Equal("Gale.NeckPack.1", row.Original);
        Assert.Equal("Thin Neck, Slim Neck", Assert.Single(vm.ContentRows).Names);
        Assert.Equal("Lark.Faces.1", vm.PackageRows[0].Name);
        Assert.Equal("On", vm.PackageRows[0].PreloadText);
        Assert.Equal(3, vm.PackageRows[0].StartupMorphs);
        Assert.Equal("Not set", vm.PackageRows[1].PreloadText);
        Assert.Equal(
            "7 morphs in 5 installed packages · 1 morph in more than one package (2 extra copies) · of those: 0 byte-identical in every copy, 1 with different contents · 1 shape under more than one name · 1 package preloads 3 morphs at every startup",
            vm.Summary);
    }

    [Fact]
    public async Task Show_switches_the_list_and_search_filters_on_morph_and_package()
    {
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), _ => { });
        await vm.LoadAsync();

        vm.Show = DuplicateMorphsSectionViewModel.ShowStartup;
        Assert.True(vm.IsStartup);
        Assert.False(vm.IsSameName);
        vm.SearchText = "lark";
        Assert.Equal(["Lark.Faces.1"], vm.PackageRows.Select(r => r.Name));
        Assert.Empty(vm.NameRows);

        vm.Show = DuplicateMorphsSectionViewModel.ShowSameName;
        Assert.True(vm.IsEmpty);
        Assert.Equal("Nothing matches the search.", vm.EmptyText);
        vm.SearchText = "kestrel";
        Assert.Single(vm.NameRows);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task A_selected_name_shows_every_copy_with_the_original_and_sends_identical_copies_to_de_bloat()
    {
        IReadOnlyList<IndexRecord>? sent = null;
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), _ => { }, records =>
        {
            sent = records;
            return Task.FromResult("Staged 1 look to de-bloat");
        });
        await vm.LoadAsync();

        vm.SelectedItem = vm.NameRows[0];

        var detail = Assert.IsType<MorphGroupDetailViewModel>(vm.Detail);
        Assert.Equal(["Gale.NeckPack.1", "Kestrel.Hana.1", "Moss.Necks.1"], detail.Copies.Select(c => c.Package));
        Assert.Equal(["Original of content 1", "Identical copy of content 1", "Original of content 2"], detail.Copies.Select(c => c.Status));
        Assert.True(detail.HasDebloat);
        Assert.Equal("Send the identical copy to de-bloat", detail.SendText);
        detail.SendCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(["Kestrel.Hana.1"], sent!.Select(r => r.FullName));
        Assert.Equal("Staged 1 look to de-bloat", vm.Notice);
    }

    [Fact]
    public async Task Send_all_stages_every_package_with_an_identical_copy_and_is_off_without_a_stager()
    {
        var index = await Library();
        IReadOnlyList<IndexRecord>? sent = null;
        var vm = new DuplicateMorphsSectionViewModel(Runner(index), _ => { }, records =>
        {
            sent = records;
            return Task.FromResult("done");
        });
        await vm.LoadAsync();

        Assert.True(vm.CanSendAll);
        Assert.Equal("Send identical copies in 1 package to de-bloat", vm.SendAllText);
        vm.SendAllCommand.Execute(null);
        await Task.Yield();
        Assert.Equal(["Kestrel.Hana.1"], sent!.Select(r => r.FullName));

        var without = new DuplicateMorphsSectionViewModel(Runner(index), _ => { });
        await without.LoadAsync();
        Assert.False(without.HasDebloat);
        Assert.False(without.CanSendAll);
        without.SelectedItem = without.NameRows[0];
        Assert.False(Assert.IsType<MorphGroupDetailViewModel>(without.Detail).HasDebloat);
    }

    [Fact]
    public async Task A_same_shape_group_labels_its_own_original_and_identical_copies()
    {
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), _ => { }, _ => Task.FromResult(""));
        await vm.LoadAsync();
        vm.Show = DuplicateMorphsSectionViewModel.ShowSameContent;

        vm.SelectedItem = vm.ContentRows[0];

        var detail = Assert.IsType<MorphGroupDetailViewModel>(vm.Detail);
        Assert.Equal(3, detail.Copies.Count);
        Assert.Equal(["Original", "Identical copy", "Identical copy"], detail.Copies.Select(c => c.Status));
        Assert.Equal([true, false, false], detail.Copies.Select(c => c.IsOriginal));
        // Moss.Shapes holds the shape under another name: not "another version of the original's package".
        Assert.DoesNotContain(detail.Copies, c => c.Status.Contains("another version"));
        Assert.Equal(vm.ContentRows[0].Original, detail.Copies[0].Package);
        Assert.False(detail.HasDebloat);
    }

    [Fact]
    public async Task Rows_show_the_file_size_and_the_figure()
    {
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), _ => { });
        await vm.LoadAsync();

        Assert.Equal("800 bytes", vm.NameRows[0].SizeText);
        Assert.Equal("Thin Neck (female, 800 bytes)", vm.NameRows[0].Title);
        Assert.Equal("female", vm.ContentRows[0].Figure);
        Assert.EndsWith("(female)", vm.ContentRows[0].Title);
    }

    [Fact]
    public async Task A_copy_next_to_the_original_says_where_it_is()
    {
        var two = new VarBuilder("Gale", "NeckPack", 1);
        Morph(two, "Gale", "ThinNeck", "Thin Neck", Shape("neck"));
        Morph(two, "Zed", "ThinNeck", "Thin Neck", Shape("neck"));
        two.Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var vm = new DuplicateMorphsSectionViewModel(Runner(service.Current), _ => { });
        await vm.LoadAsync();

        vm.SelectedItem = Assert.Single(vm.NameRows);

        var detail = Assert.IsType<MorphGroupDetailViewModel>(vm.Detail);
        Assert.Equal(["Identical copy", "Original", "Same as the original (in the same package)"], detail.Copies.Select(c => c.Status).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Older_versions_of_one_package_are_not_listed_and_the_summary_says_so()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 2), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var vm = new DuplicateMorphsSectionViewModel(Runner(service.Current), _ => { }, _ => Task.FromResult(""));

        await vm.LoadAsync();

        Assert.Empty(vm.NameRows);
        Assert.Contains("1 older package version: morphs the newest version also has are not compared", vm.Summary);
    }

    [Fact]
    public async Task A_package_other_packages_use_is_not_sent_and_the_summary_says_why()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        new VarBuilder("Ann", "Scene", 1).AddScene("S").DependsOn("Kestrel.Hana.1").DependsOn("Gale.NeckPack.1").Build(_addon);
        new VarBuilder("Bea", "Scene", 1).AddScene("S").DependsOn("Gale.NeckPack.1").Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var vm = new DuplicateMorphsSectionViewModel(Runner(service.Current), _ => { }, _ => Task.FromResult(""));

        await vm.LoadAsync();

        Assert.False(vm.CanSendAll);
        Assert.EndsWith(" · 1 package with identical copies not sent to de-bloat: used by other packages", vm.Summary);
        vm.SelectedItem = vm.NameRows[0];
        Assert.Empty(Assert.IsType<MorphGroupDetailViewModel>(vm.Detail).Candidates);
    }

    [Fact]
    public async Task A_failed_check_shows_the_error_instead_of_faulting()
    {
        var vm = new DuplicateMorphsSectionViewModel((_, _) => Task.FromException<DuplicateMorphReport>(
            new AggregateException(new InvalidOperationException("boom"))), _ => { });

        await vm.LoadAsync();

        Assert.False(vm.IsRunning);
        Assert.Null(vm.Report);
        Assert.Equal("The check stopped: boom", vm.Summary);

        var other = new DuplicateMorphsSectionViewModel((_, _) => throw new NullReferenceException("bug"), _ => { });
        await other.LoadAsync();
        Assert.Equal("The check stopped: bug", other.Summary);
    }

    [Fact]
    public async Task A_package_on_the_startup_list_shows_its_preload_flag_and_morphs()
    {
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), _ => { });
        await vm.LoadAsync();
        vm.Show = DuplicateMorphsSectionViewModel.ShowStartup;

        vm.SelectedItem = vm.PackageRows[0];

        var detail = Assert.IsType<MorphPackageDetailViewModel>(vm.Detail);
        Assert.Equal("Lark.Faces.1", detail.Title);
        Assert.StartsWith("Preload morphs: on · 3 morphs (", detail.Subtitle);
        Assert.EndsWith(") loaded at every startup", detail.Subtitle);
        Assert.Equal(["Brow", "Chin", "Lips"], detail.Morphs);
    }

    [Fact]
    public async Task Cancel_stops_the_check_and_says_so()
    {
        var started = new TaskCompletionSource();
        var vm = new DuplicateMorphsSectionViewModel(async (_, cancel) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, cancel);
            throw new InvalidOperationException("not reached");
        }, _ => { });

        var load = vm.LoadAsync();
        await started.Task;
        Assert.True(vm.IsRunning);
        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await load;

        Assert.False(vm.IsRunning);
        Assert.Null(vm.Report);
        Assert.Equal("Check cancelled. Press Check again to finish it.", vm.Summary);
    }

    [Fact]
    public async Task Runs_when_shown_and_again_after_a_refresh_only_when_shown()
    {
        var runs = 0;
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library(), () => runs++), _ => { });

        vm.OnActivated();
        Assert.Equal(1, runs);
        await Idle(vm);
        vm.OnActivated();
        Assert.Equal(1, runs); // still current: not again

        vm.Invalidate();
        Assert.Equal(1, runs); // not shown: waits
        vm.IsSelected = true;
        vm.OnActivated();
        Assert.Equal(2, runs);
        vm.Invalidate();
        Assert.Equal(3, runs);
    }

    private static async Task Idle(DuplicateMorphsSectionViewModel vm)
    {
        for (var i = 0; i < 500 && vm.IsRunning; i++)
            await Task.Delay(10);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task Opening_a_copy_shows_it_in_the_library()
    {
        IndexRecord? opened = null;
        string? navigated = null;
        var vm = new DuplicateMorphsSectionViewModel(Runner(await Library()), r => opened = r);
        vm.NavigateRequested += (_, key) => navigated = key;
        await vm.LoadAsync();
        vm.SelectedItem = vm.NameRows[0];

        Assert.IsType<MorphGroupDetailViewModel>(vm.Detail).Copies[1].OpenCommand.Execute(null);

        Assert.Equal("Kestrel.Hana.1", opened!.FullName);
        Assert.Equal(LibrarySectionViewModel.SectionKey, navigated);
    }
}
