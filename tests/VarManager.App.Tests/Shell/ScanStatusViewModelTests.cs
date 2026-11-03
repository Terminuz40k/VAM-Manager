using VarManager.App.Shell;
using VarManager.Core.Index;

namespace VarManager.App.Tests.Shell;

public class ScanStatusViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 16, 52, 0, TimeSpan.Zero);

    private bool _canScan = true;
    private TaskCompletionSource<RefreshOutcome> _pending = new();
    private CancellationToken _token;
    private int _calls;

    private ScanStatusViewModel Create(DateTimeOffset? lastScan = null) =>
        new((progress, ct) =>
            {
                _calls++;
                _token = ct;
                return _pending.Task;
            },
            () => _canScan,
            lastScan,
            () => Now);

    private static RefreshOutcome Done(int files = 10, int added = 2, int unreadable = 1) =>
        new(new ScanResult(new PackageIndex(scannedAt: Now), files, added, unreadable, TimeSpan.FromSeconds(3.2), false, Added: added), null);

    [Fact]
    public void Idle_text_says_when_the_last_scan_was()
    {
        Assert.Equal("Not scanned yet", Create().Text);
        Assert.StartsWith("Scanned today ", Create(Now.AddHours(-2)).Text);
        Assert.StartsWith("Scanned yesterday ", Create(Now.AddDays(-1)).Text);
        Assert.StartsWith("Scanned 2026-10-20 ", Create(Now.AddDays(-13)).Text);
    }

    [Fact]
    public void Without_valid_folders_Refresh_is_disabled_and_the_text_says_why()
    {
        _canScan = false;
        var vm = Create();

        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.Equal("Choose your folders in Settings to scan", vm.Text);
    }

    [Fact]
    public async Task While_scanning_progress_shows_files_done_out_of_total()
    {
        var vm = Create();
        var run = vm.RefreshAsync();

        Assert.True(vm.IsScanning);
        Assert.True(vm.IsProgressIndeterminate);
        Assert.Equal("Looking for packages…", vm.Text);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null));

        vm.OnProgress(new ScanProgress(1234, 6214, "x.var"));

        Assert.Equal($"Scanning {1234:N0} / {6214:N0}", vm.Text);
        Assert.Equal(1234.0 / 6214, vm.ProgressFraction!.Value, 6);
        Assert.False(vm.IsProgressIndeterminate);

        _pending.SetResult(Done());
        await run;
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task After_a_scan_the_time_and_counts_are_shown()
    {
        var vm = Create();
        var run = vm.RefreshAsync();
        _pending.SetResult(Done(files: 6214, added: 12, unreadable: 3));
        await run;

        Assert.StartsWith("Scanned today ", vm.Text);
        Assert.Contains("6,214 packages", vm.LastResult!.Replace(".", ","));
        Assert.Contains("12 new", vm.LastResult);
        Assert.Contains("3 unreadable", vm.LastResult);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_signals_the_refresh_and_says_the_previous_index_is_kept()
    {
        var vm = Create(Now.AddHours(-1));
        var run = vm.RefreshAsync();

        vm.CancelCommand.Execute(null);

        Assert.True(_token.IsCancellationRequested);
        _pending.SetResult(new RefreshOutcome(new ScanResult(null, 10, 3, 0, TimeSpan.Zero, Cancelled: true), null));
        await run;
        Assert.Equal("Scan cancelled; the previous index is kept", vm.Text);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task A_second_Refresh_while_scanning_does_nothing()
    {
        var vm = Create();
        var first = vm.RefreshAsync();

        await vm.RefreshAsync();

        Assert.Equal(1, _calls);
        _pending.SetResult(Done());
        await first;
    }

    [Fact]
    public async Task A_save_problem_is_shown()
    {
        var vm = Create();
        var run = vm.RefreshAsync();
        _pending.SetResult(Done() with { SaveError = "index.json couldn't be saved: disk full" });
        await run;

        Assert.Equal("index.json couldn't be saved: disk full", vm.Text);
    }

    [Fact]
    public async Task A_failed_scan_is_shown_not_thrown()
    {
        var vm = Create();
        var run = vm.RefreshAsync();
        _pending.SetException(new IOException("drive disconnected"));
        await run;

        Assert.Equal("Scan failed: drive disconnected", vm.Text);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public void Folder_changes_update_the_text()
    {
        _canScan = false;
        var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _canScan = true;
        vm.OnFoldersChanged();

        Assert.Contains(nameof(ScanStatusViewModel.Text), changed);
        Assert.Equal("Not scanned yet", vm.Text);
    }
}
