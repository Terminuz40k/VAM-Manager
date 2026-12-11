using VarManager.App.Sections;
using VarManager.Core.Debloat;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>D18-5: the Health check screen under Tools.</summary>
public sealed class HealthCheckSectionTests : IDisposable
{
    private static readonly DateTimeOffset RanAt = new(2026, 12, 10, 14, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly UserStore _user;

    public HealthCheckSectionTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _user = new UserStore(_temp.Combine("VarManagerData"));
        _user.Load();
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>Two old versions of a package and a missing dependency nobody has, from synthetic packages.</summary>
    private async Task<PackageIndex> Library()
    {
        new VarBuilder("Gale", "Bob", 1).AddHair("Bob").Build(_addon);
        new VarBuilder("Gale", "Bob", 2).AddHair("Bob").Build(_addon);
        new VarBuilder("Gale", "Bob", 3).AddHair("Bob").Build(_addon);
        new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana").DependsOn("Moss.Gone.latest").Build(_addon);
        var service = new LibraryService(new IndexStore(_temp.Combine("VarManagerData")));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        return service.Current;
    }

    private Func<IProgress<string>, CancellationToken, Task<HealthReport>> Runner(PackageIndex index, Action? onRun = null) =>
        (progress, cancel) =>
        {
            onRun?.Invoke();
            progress.Report("Gathering problems…");
            return Task.Run(() => HealthCheck.Gather(new HealthInputs
            {
                Index = index,
                BundledOriginals = _ => 0,
                Note = r => r.PackageId == "Kestrel.Hana" ? "Try with the other hair" : null,
                Ignored = _user.HealthIgnored(),
            }, RanAt), cancel);
        };

    private HealthGroupViewModel Group(HealthCheckSectionViewModel vm, string type) => vm.Groups.Single(g => g.Group.Type == type);

    [Fact]
    public async Task Before_a_run_it_says_so_and_a_run_shows_a_summary_groups_and_the_date()
    {
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, _ => { });

        Assert.True(vm.ShowIntro);
        Assert.Equal("Not run yet", vm.LastRunText);
        Assert.Equal("Run health check", vm.RunText);

        await vm.RunAsync();

        Assert.True(vm.ShowResults);
        Assert.Equal("Run again", vm.RunText);
        Assert.Equal(RanAt, _user.HealthLastRun());
        Assert.StartsWith("Last run ", vm.LastRunText);
        Assert.Equal("4 problems in 3 groups · morphs not checked", vm.Summary);
        Assert.Equal(HealthProblemTypes.All, vm.Groups.Select(g => g.Group.Type));
        var old = Group(vm, HealthProblemTypes.OldVersion);
        Assert.Equal(["Gale.Bob.1", "Gale.Bob.2"], old.Rows.Select(r => r.Title).Order());
        Assert.StartsWith("2 · ", old.CountText);
        Assert.True(old.IsExpanded);
        Assert.Equal("None", Group(vm, HealthProblemTypes.Duplicate).CountText);
        Assert.Equal("Not checked", Group(vm, HealthProblemTypes.DuplicateMorph).CountText);
        Assert.Equal("Try with the other hair", Assert.Single(Group(vm, HealthProblemTypes.Note).Rows).Detail);
    }

    [Fact]
    public async Task Fix_stages_through_the_owning_feature_once_and_says_what_happened()
    {
        var staged = new List<IReadOnlyList<HealthProblem>>();
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, _ => { }, problems =>
        {
            staged.Add(problems);
            return Task.FromResult(new HealthFixResult($"Staged {problems.Count}", problems.Select(p => p.Key).ToList()));
        });
        await vm.RunAsync();
        Assert.Equal("4 problems in 3 groups · 3 can be fixed here · morphs not checked", vm.Summary);
        var old = Group(vm, HealthProblemTypes.OldVersion);
        Assert.True(old.HasFixAll);
        Assert.Equal("Fix all 2", old.FixAllText);
        var row = old.Rows[0];
        Assert.True(row.HasFix);
        Assert.Equal("Archive", row.FixText);

        row.FixCommand.Execute(null);
        await Task.Yield();

        var sent = Assert.Single(Assert.Single(staged));
        Assert.Equal(HealthFixKinds.Disable, sent.FixKind);
        Assert.Equal("Staged 1", vm.Notice);
        var after = Group(vm, HealthProblemTypes.OldVersion);
        Assert.Equal("Staged", after.Rows.Single(r => r.Problem.Key == sent.Key).FixText);
        Assert.False(after.HasFixAll);
        // Lines already staged aren't counted as "can be fixed here".
        Assert.Equal("4 problems in 3 groups · 2 can be fixed here · morphs not checked", vm.Summary);

        // Fix all only sends what isn't staged yet.
        await vm.FixAsync(after.Rows.Select(r => r.Problem).ToList());
        Assert.Single(staged[1]);
        Assert.NotEqual(sent.Key, staged[1][0].Key);
        // Notes have no fix.
        Assert.False(Group(vm, HealthProblemTypes.Note).Rows[0].HasFix);
    }

    [Fact]
    public async Task Ignore_hides_a_line_now_and_on_later_runs_and_Show_ignored_brings_it_back()
    {
        var index = await Library();
        var vm = new HealthCheckSectionViewModel(Runner(index), _user, _ => { });
        await vm.RunAsync();
        var note = Assert.Single(Group(vm, HealthProblemTypes.Note).Rows);

        note.IgnoreCommand.Execute(null);

        Assert.Empty(Group(vm, HealthProblemTypes.Note).Rows);
        Assert.Equal("None · 1 ignored", Group(vm, HealthProblemTypes.Note).CountText);
        Assert.Equal("3 problems in 2 groups · 1 ignored · morphs not checked", vm.Summary);
        Assert.Contains("note|Kestrel.Hana", _user.HealthIgnored());

        // A later run, even in a new session, keeps it hidden.
        var restarted = new UserStore(_temp.Combine("VarManagerData"));
        restarted.Load();
        var again = new HealthCheckSectionViewModel(Runner(index), restarted, _ => { });
        await again.RunAsync();
        Assert.Empty(Group(again, HealthProblemTypes.Note).Rows);
        Assert.True(again.HasIgnored);

        again.ShowIgnored = true;
        var shown = Assert.Single(Group(again, HealthProblemTypes.Note).Rows);
        Assert.True(shown.IsIgnored);
        Assert.Equal("Stop ignoring", shown.IgnoreText);
        shown.IgnoreCommand.Execute(null);
        Assert.Empty(restarted.HealthIgnored());
        Assert.False(Assert.Single(Group(again, HealthProblemTypes.Note).Rows).IsIgnored);
    }

    private static void Neck(string creator, string package, int size, string folder) => new VarBuilder(creator, package, 1)
        .AddFile("Custom/Atom/Person/Morphs/female/Gale/Neck.vmi", "{ \"displayName\" : \"Thin Neck\" }")
        .AddFile("Custom/Atom/Person/Morphs/female/Gale/Neck.vmb", new byte[size])
        .Build(folder);

    [Fact]
    public async Task A_morph_name_ignored_by_an_earlier_version_hides_every_size_and_can_be_shown_again_one_by_one()
    {
        foreach (var creator in new[] { "Ann", "Bea", "Cid" })
            Neck(creator, "Long", 700, _addon);
        foreach (var creator in new[] { "Ann", "Bea" })
        {
            Neck(creator, "Short", 500, _addon);
            Neck(creator, "Wide", 900, _addon);
        }
        // As 0.9.13 wrote it: figure and name, no size, in the spelling it showed.
        var data = Directory.CreateDirectory(_temp.Combine("Older")).FullName;
        var file = Path.Combine(data, UserStore.FileName);
        File.WriteAllText(file, """{ "schemaVersion": 1, "healthCheck": { "ignored": [ "duplicate-morph|female/thin neck", "note|Kestrel.Hana" ] } }""");
        var before = File.ReadAllText(file);
        var user = new UserStore(data);
        user.Load();
        var service = new LibraryService(new IndexStore(data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        var morphs = new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(data)).Find(service.Current);
        var vm = new HealthCheckSectionViewModel(
            (_, _) => Task.FromResult(HealthCheck.Gather(new HealthInputs { Index = service.Current, Morphs = morphs, Ignored = user.HealthIgnored() }, RanAt)),
            user, _ => { });
        Assert.Equal(before, File.ReadAllText(file));

        await vm.RunAsync();
        Assert.Equal("None · 3 ignored", Group(vm, HealthProblemTypes.DuplicateMorph).CountText);

        vm.ShowIgnored = true;
        Group(vm, HealthProblemTypes.DuplicateMorph).Rows.Single(r => r.Detail.Contains("500 bytes")).IgnoreCommand.Execute(null);

        // Only the one chosen comes back; the others are now ignored by their own key.
        Assert.Contains("500 bytes", Assert.Single(Group(vm, HealthProblemTypes.DuplicateMorph).Group.Shown).Detail);
        var restarted = new UserStore(data);
        restarted.Load();
        Assert.Equal(["duplicate-morph|female/Thin Neck|700", "duplicate-morph|female/Thin Neck|900", "note|Kestrel.Hana"],
            restarted.HealthIgnored().Order(StringComparer.OrdinalIgnoreCase));

        // Ignored again, it is stored with its size.
        Group(vm, HealthProblemTypes.DuplicateMorph).Rows.Single(r => !r.IsIgnored).IgnoreCommand.Execute(null);
        Assert.Contains("duplicate-morph|female/Thin Neck|500", user.HealthIgnored());
        Assert.Empty(Group(vm, HealthProblemTypes.DuplicateMorph).Group.Shown);
    }

    [Fact]
    public async Task Ignore_all_hides_the_whole_group()
    {
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, _ => { });
        await vm.RunAsync();
        var old = Group(vm, HealthProblemTypes.OldVersion);
        Assert.True(old.CanIgnoreAll);

        old.IgnoreAllCommand.Execute(null);

        Assert.Equal("None · 2 ignored", Group(vm, HealthProblemTypes.OldVersion).CountText);
        Assert.Equal(2, _user.HealthIgnored().Count);
    }

    [Fact]
    public async Task Selecting_a_line_shows_its_packages_and_Open_goes_to_the_Library()
    {
        IndexRecord? opened = null;
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, r => opened = r);
        string? navigated = null;
        vm.NavigateRequested += (_, key) => navigated = key;
        await vm.RunAsync();
        var missing = Assert.Single(Group(vm, HealthProblemTypes.MissingDependency).Rows);

        missing.SelectCommand.Execute(null);

        Assert.True(missing.IsSelected);
        var detail = Assert.IsType<HealthDetailViewModel>(vm.Detail);
        Assert.Equal("Moss.Gone.latest", detail.Title);
        Assert.Equal("Missing dependencies", detail.Subtitle);
        Assert.Equal("Kestrel.Hana.1", Assert.Single(detail.Packages).Name);
        detail.Packages[0].OpenCommand!.Execute(null);
        Assert.Equal(LibrarySectionViewModel.SectionKey, navigated);
        Assert.Equal("Kestrel.Hana.1", opened!.FullName);
    }

    [Fact]
    public async Task A_change_to_the_library_marks_the_list_out_of_date_until_run_again()
    {
        var runs = 0;
        var vm = new HealthCheckSectionViewModel(Runner(await Library(), () => runs++), _user, _ => { });
        vm.Invalidate();
        Assert.False(vm.IsStale);

        await vm.RunAsync();
        vm.Invalidate();
        Assert.True(vm.IsStale);

        await vm.RunAsync();
        Assert.False(vm.IsStale);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task A_cancelled_run_keeps_the_screen_usable()
    {
        var vm = new HealthCheckSectionViewModel((_, _) => Task.FromException<HealthReport>(new OperationCanceledException()), _user, _ => { });

        await vm.RunAsync();

        Assert.False(vm.IsRunning);
        Assert.Equal("Check cancelled. Run it again to finish it.", vm.Summary);
        Assert.True(vm.RunCommand.CanExecute(null));
        Assert.Null(_user.HealthLastRun());
    }

    [Fact]
    public async Task While_the_list_is_out_of_date_Fix_and_Fix_all_wait_for_a_new_run()
    {
        var calls = 0;
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, _ => { }, problems =>
        {
            calls++;
            return Task.FromResult(new HealthFixResult("Staged", problems.Select(p => p.Key).ToList()));
        });
        await vm.RunAsync();

        vm.Invalidate();

        var old = Group(vm, HealthProblemTypes.OldVersion);
        Assert.False(old.Rows[0].FixCommand.CanExecute(null));
        Assert.False(old.FixAllCommand.CanExecute(null));
        await vm.FixAsync(old.Rows.Select(r => r.Problem).ToList());
        Assert.Equal(0, calls);

        await vm.RunAsync();
        Assert.True(Group(vm, HealthProblemTypes.OldVersion).Rows[0].FixCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_library_change_while_the_check_runs_leaves_the_result_out_of_date()
    {
        var index = await Library();
        var gate = new TaskCompletionSource();
        var vm = new HealthCheckSectionViewModel(async (progress, cancel) =>
        {
            await gate.Task;
            return HealthCheck.Gather(new HealthInputs { Index = index }, RanAt);
        }, _user, _ => { });

        var run = vm.RunAsync();
        vm.Invalidate();
        gate.SetResult();
        await run;

        Assert.True(vm.ShowResults);
        Assert.True(vm.IsStale);
    }

    [Fact]
    public async Task A_fix_the_feature_refused_is_not_marked_staged()
    {
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, _ => { },
            _ => Task.FromResult(new HealthFixResult("Choose an archive folder in Settings first.", [])));
        await vm.RunAsync();
        var row = Group(vm, HealthProblemTypes.OldVersion).Rows[0];

        await vm.FixAsync([row.Problem]);

        Assert.Equal("Choose an archive folder in Settings first.", vm.Notice);
        Assert.Equal("Archive", Group(vm, HealthProblemTypes.OldVersion).Rows[0].FixText);
        Assert.Contains("3 can be fixed here", vm.Summary);
    }

    [Fact]
    public async Task A_fix_that_throws_is_shown_as_a_notice()
    {
        var vm = new HealthCheckSectionViewModel(Runner(await Library()), _user, _ => { },
            _ => throw new IOException("the disk is full"));
        await vm.RunAsync();

        await vm.FixAsync([Group(vm, HealthProblemTypes.OldVersion).Rows[0].Problem]);

        Assert.Equal("The fix couldn't be staged: the disk is full", vm.Notice);
        Assert.True(Group(vm, HealthProblemTypes.OldVersion).Rows[0].FixCommand.CanExecute(null));
    }

    [Fact]
    public async Task Before_the_bloat_check_has_finished_its_group_says_not_checked_yet()
    {
        var index = await Library();
        var vm = new HealthCheckSectionViewModel((_, _) => Task.FromResult(HealthCheck.Gather(new HealthInputs { Index = index }, RanAt)), _user, _ => { });

        await vm.RunAsync();

        Assert.Equal("Not checked yet", Group(vm, HealthProblemTypes.Bloat).CountText);
        Assert.Contains("de-bloat check not finished yet", vm.Summary);
    }
}
