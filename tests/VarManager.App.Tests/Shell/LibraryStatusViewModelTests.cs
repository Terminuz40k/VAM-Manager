using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Index;

namespace VarManager.App.Tests.Shell;

public class LibraryStatusViewModelTests
{
    [Fact]
    public void Totals_show_count_and_size_of_AddonPackages_and_the_archive()
    {
        var vm = new LibraryStatusViewModel(new LibraryTotals(new(6214, 412L << 30), new(8903, 790L << 30)));

        Assert.Equal($"{6214:N0} pkgs · {Formatting.Bytes(412L << 30)}", vm.AddonPackagesText);
        Assert.Equal($"archive {8903:N0} · {Formatting.Bytes(790L << 30)}", vm.ArchiveText);
    }

    [Fact]
    public void New_totals_update_both_texts()
    {
        var vm = new LibraryStatusViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Totals = new LibraryTotals(new(1, 10), new(2, 20));

        Assert.Contains(nameof(vm.AddonPackagesText), changed);
        Assert.Contains(nameof(vm.ArchiveText), changed);
        Assert.StartsWith("1 pkgs", vm.AddonPackagesText);
    }

    [Fact]
    public void Selection_is_hidden_when_nothing_is_selected()
    {
        var vm = new LibraryStatusViewModel();
        Assert.False(vm.HasSelection);
        Assert.Equal("", vm.SelectionText);

        vm.SetSelection(3, (long)(1.2 * (1L << 30)));
        Assert.True(vm.HasSelection);
        Assert.Equal($"3 selected · {Formatting.Bytes((long)(1.2 * (1L << 30)))}", vm.SelectionText);

        vm.SetSelection(0, 0);
        Assert.False(vm.HasSelection);
    }

    [Fact]
    public async Task The_VaM_indicator_follows_the_process_check()
    {
        var detector = new FakeDetector();
        var vm = new LibraryStatusViewModel();
        using var indicator = new VamIndicator(detector, vm);

        await indicator.CheckAsync();
        Assert.False(vm.IsVamRunning);

        detector.Running = true;
        await indicator.CheckAsync();
        Assert.True(vm.IsVamRunning);

        detector.Running = false;
        await indicator.CheckAsync();
        Assert.False(vm.IsVamRunning);
    }

    [Fact]
    public void The_check_runs_often_enough_to_show_within_5_seconds()
    {
        Assert.True(VamIndicator.Interval < TimeSpan.FromSeconds(5));
    }

    private sealed class FakeDetector : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }
}
