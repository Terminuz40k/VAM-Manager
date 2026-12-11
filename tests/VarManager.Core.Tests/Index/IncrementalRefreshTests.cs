using System.Diagnostics;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

[Collection(PerformanceCollection.Name)]
public class IncrementalRefreshTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly List<string> _reads = [];
    private readonly LibraryScanner _scanner;

    public IncrementalRefreshTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _scanner = new LibraryScanner(path =>
        {
            lock (_reads)
                _reads.Add(Path.GetFileName(path));
            return VarReader.Read(path);
        });
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, _archive, _inbox);

    [Fact]
    public void Unchanged_files_are_not_read_again_and_keep_their_record()
    {
        new VarBuilder("A", "One", 1).Build(_addon);
        new VarBuilder("A", "Two", 1).Build(_archive);
        var first = _scanner.FullScan(Locations).Index!;
        var withHash = first.ByFullName("A.One.1").Single() with { Sha256 = "cached-hash" };
        first.Upsert(withHash);
        _reads.Clear();

        var result = _scanner.Refresh(first, Locations);

        Assert.Empty(_reads);
        Assert.Equal(2, result.Unchanged);
        Assert.Equal(0, result.Parsed);
        Assert.Equal("cached-hash", result.Index!.ByFullName("A.One.1").Single().Sha256);
    }

    [Fact]
    public void Added_changed_and_deleted_files_are_all_reflected()
    {
        var keep = new VarBuilder("A", "Keep", 1).Build(_addon);
        var change = new VarBuilder("A", "Change", 1).AddTexture("old").Build(_addon);
        var delete = new VarBuilder("A", "Delete", 1).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        first.Upsert(first.ByPath(change)! with { Sha256 = "stale-hash" });
        _reads.Clear();

        File.WriteAllBytes(change, new VarBuilder("A", "Change", 1).AddTexture("new", 9000).DependsOn("X.Y.1").BuildBytes());
        File.Delete(delete);
        new VarBuilder("B", "Added", 2).Build(_inbox);

        var result = _scanner.Refresh(first, Locations);
        var index = result.Index!;

        Assert.Equal(["A.Change.1.var", "B.Added.2.var"], _reads.Order());
        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Changed);
        Assert.Equal(1, result.Removed);
        Assert.Equal(1, result.Unchanged);
        Assert.NotNull(index.ByPath(keep));
        Assert.Null(index.ByPath(delete));
        Assert.Equal(["X.Y.1"], index.ByPath(change)!.Dependencies);
        Assert.Null(index.ByPath(change)!.Sha256);
        Assert.Equal(PackageLocation.Inbox, index.ByFullName("B.Added.2").Single().Location);
        Assert.Equal(3, index.Count);
    }

    [Fact]
    public void A_file_whose_mtime_changed_is_read_again()
    {
        var path = new VarBuilder("A", "B", 1).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        _reads.Clear();
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));

        var result = _scanner.Refresh(first, Locations);

        Assert.Equal(["A.B.1.var"], _reads);
        Assert.Equal(1, result.Changed);
    }

    [Fact]
    public void A_file_moved_to_another_folder_is_a_removal_and_an_addition()
    {
        var path = new VarBuilder("A", "B", 1).Build(_inbox);
        var first = _scanner.FullScan(Locations).Index!;
        var moved = Path.Combine(_addon, "A.B.1.var");
        File.Move(path, moved);

        var result = _scanner.Refresh(first, Locations);

        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Removed);
        Assert.Equal(PackageLocation.AddonPackages, result.Index!.ByFullName("A.B.1").Single().Location);
    }

    [Fact]
    public void A_package_that_became_readable_loses_its_reason()
    {
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Broken).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        Assert.True(first.ByPath(path)!.Unreadable);

        File.WriteAllBytes(path, new VarBuilder("A", "B", 1).AddTexture("fixed").BuildBytes());
        var refreshed = _scanner.Refresh(first, Locations).Index!;

        Assert.False(refreshed.ByPath(path)!.Unreadable);
        Assert.Null(refreshed.ByPath(path)!.Reason);
    }

    [Fact]
    public void The_index_passed_in_is_not_modified()
    {
        var path = new VarBuilder("A", "B", 1).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        File.Delete(path);

        _scanner.Refresh(first, Locations);

        Assert.NotNull(first.ByPath(path));
    }

    [Fact]
    public void A_cancelled_refresh_leaves_the_current_index_as_it_was()
    {
        for (var i = 0; i < 30; i++)
            new VarBuilder("A", $"P{i}", 1).Build(_addon);
        var first = new PackageIndex();
        using var cts = new CancellationTokenSource();
        var scanner = new LibraryScanner(path => { cts.Cancel(); return VarReader.Read(path); });

        var result = scanner.Refresh(first, Locations, cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Null(result.Index);
        Assert.Equal(0, first.Count);
    }

    [Fact]
    public void Refresh_with_no_changes_on_10000_packages_takes_under_10_seconds()
    {
        FixtureLibrary.Generate(_addon, 10_000);
        var first = new LibraryScanner().FullScan(Locations).Index!;
        var store = new IndexStore(_temp.Combine("VarManagerData"));
        store.Save(first);

        var watch = Stopwatch.StartNew();
        var loaded = store.Load().Index;
        var result = new LibraryScanner().Refresh(loaded, Locations);
        watch.Stop();

        Assert.Equal(10_000, result.Unchanged);
        Assert.Equal(0, result.Parsed);
        Assert.Equal(10_000, result.Index!.Count);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }
}
