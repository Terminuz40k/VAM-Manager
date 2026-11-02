using VarManager.App.Sections;
using VarManager.Core.Files;
using VarManager.Core.Logging;

namespace VarManager.App.Tests.Sections;

public class LogSectionViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 2, 16, 0, 0, TimeSpan.Zero);

    private readonly List<ActionLogEntry> _entries =
    [
        Entry(T0.AddMinutes(1), FileOpKind.Copy, "a.var"),
        Entry(T0.AddMinutes(3), FileOpKind.Recycle, "b.var"),
        Entry(T0.AddMinutes(2), FileOpKind.Copy, "c.var", dryRun: true),
        Entry(T0.AddMinutes(4), FileOpKind.Move, "d.var", FileOpOutcome.Blocked),
    ];

    private int _unreadable;

    [Fact]
    public async Task Lists_entries_newest_first()
    {
        var vm = Create();

        await vm.ReloadAsync();

        Assert.Equal(["d.var", "b.var", "c.var", "a.var"], vm.Rows.Select(r => r.Source));
        Assert.Equal("4 entries", vm.Summary);
    }

    [Fact]
    public async Task Filters_by_action()
    {
        var vm = Create();
        await vm.ReloadAsync();

        vm.SelectedFilter = vm.Filters.Single(f => f.Kind == FileOpKind.Copy);

        Assert.Equal(["c.var", "a.var"], vm.Rows.Select(r => r.Source));
        Assert.Equal("2 entries of 4", vm.Summary);

        vm.SelectedFilter = vm.Filters[0];

        Assert.Equal(4, vm.Rows.Count);
    }

    [Fact]
    public async Task Filter_is_kept_across_a_reload()
    {
        var vm = Create();
        await vm.ReloadAsync();
        vm.SelectedFilter = vm.Filters.Single(f => f.Kind == FileOpKind.Copy);
        _entries.Add(Entry(T0.AddMinutes(9), FileOpKind.Copy, "new.var"));

        await vm.ReloadAsync();

        Assert.Equal(["new.var", "c.var", "a.var"], vm.Rows.Select(r => r.Source));
    }

    [Fact]
    public async Task Dry_runs_and_problems_are_marked()
    {
        var vm = Create();
        await vm.ReloadAsync();

        Assert.Equal("Would run (dry-run)", vm.Rows.Single(r => r.Source == "c.var").Result);
        Assert.True(vm.Rows.Single(r => r.Source == "d.var").IsProblem);
        Assert.False(vm.Rows.Single(r => r.Source == "a.var").IsProblem);
        Assert.Equal("Recycle Bin", vm.Rows.Single(r => r.Source == "b.var").Action);
    }

    [Fact]
    public async Task Empty_log_explains_itself()
    {
        _entries.Clear();
        var vm = Create();

        await vm.ReloadAsync();

        Assert.Empty(vm.Rows);
        Assert.StartsWith("Nothing has been logged yet", vm.Summary);
    }

    [Fact]
    public async Task Damaged_lines_are_reported()
    {
        _unreadable = 2;
        var vm = Create();

        await vm.ReloadAsync();

        Assert.Contains("2 damaged lines skipped", vm.Summary);
    }

    [Fact]
    public async Task A_read_error_is_shown_not_thrown()
    {
        var vm = new LogSectionViewModel(() => throw new IOException("locked"));

        await vm.ReloadAsync();

        Assert.Contains("locked", vm.Summary);
        Assert.Empty(vm.Rows);
    }

    private LogSectionViewModel Create() => new(() => new ActionLogReadResult(_entries.ToList(), _unreadable));

    private static ActionLogEntry Entry(DateTimeOffset at, FileOpKind kind, string source, FileOpOutcome result = FileOpOutcome.Done, bool dryRun = false) => new()
    {
        Timestamp = at,
        Action = kind,
        Result = dryRun ? FileOpOutcome.WouldRun : result,
        DryRun = dryRun,
        Source = source,
    };
}
