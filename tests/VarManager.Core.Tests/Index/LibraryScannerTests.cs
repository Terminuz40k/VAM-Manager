using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

public class LibraryScannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;

    public LibraryScannerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, _archive, _inbox);

    [Fact]
    public void Each_var_is_recorded_with_its_location()
    {
        new VarBuilder("Kestrel", "Hana", 3).Build(Path.Combine(_addon, "Looks"));
        new VarBuilder("Kestrel", "Hana", 3).Build(Path.Combine(_archive, "Kestrel"));
        new VarBuilder("Kestrel", "Hana", 2).Build(Path.Combine(_archive, "Kestrel", "_reuploads", "2026-10-30"));
        new VarBuilder("Velvetbox", "Juno", 3).Build(_inbox);

        var index = new LibraryScanner().FullScan(Locations).Index!;

        Assert.Equal(4, index.Count);
        Assert.Equal(PackageLocation.AddonPackages, index.ByPath(Path.Combine(_addon, "Looks", "Kestrel.Hana.3.var"))!.Location);
        Assert.Equal(2, index.ByFullName("Kestrel.Hana.3").Count);
        Assert.Single(index.ByFullName("Kestrel.Hana.2"), r => r.Location == PackageLocation.Archive);
        Assert.Equal(PackageLocation.Inbox, index.ByFullName("Velvetbox.Juno.3").Single().Location);
        Assert.NotNull(index.ScannedAt);
    }

    [Fact]
    public void The_Keep_folder_is_scanned_recursively_as_its_own_location_and_saved_as_keep()
    {
        var keep = Directory.CreateDirectory(_temp.Combine("Keep")).FullName;
        new VarBuilder("Kestrel", "Hana", 3).Build(keep);
        new VarBuilder("Velvet", "Noor", 1).Build(Path.Combine(keep, "Later"));
        new VarBuilder("Kestrel", "Hana", 3).Build(Path.Combine(_archive, "Kestrel"));

        var index = new LibraryScanner().FullScan(new ScanLocations(_addon, _archive, _inbox, keep)).Index!;

        Assert.Equal(3, index.Count);
        Assert.Equal(PackageLocation.Keep, index.ByPath(Path.Combine(keep, "Kestrel.Hana.3.var"))!.Location);
        Assert.Equal(PackageLocation.Keep, index.ByFullName("Velvet.Noor.1").Single().Location);
        Assert.Equal(2, index.ByFullName("Kestrel.Hana.3").Count);

        var data = Directory.CreateDirectory(_temp.Combine("Data")).FullName;
        var store = new IndexStore(data);
        store.Save(index);
        Assert.Contains("\"keep\"", File.ReadAllText(store.FilePath));
        Assert.Equal(PackageLocation.Keep, store.Load().Index!.ByFullName("Velvet.Noor.1").Single().Location);
    }

    [Fact]
    public void AddonPackages_is_scanned_recursively_and_the_inbox_only_at_its_top_level()
    {
        new VarBuilder("A", "Deep", 1).Build(Path.Combine(_addon, "a", "b", "c"));
        new VarBuilder("B", "Top", 1).Build(_inbox);
        new VarBuilder("B", "Nested", 1).Build(Path.Combine(_inbox, "unzipped"));

        var index = new LibraryScanner().FullScan(Locations).Index!;

        Assert.Single(index.ByFullName("A.Deep.1"));
        Assert.Single(index.ByFullName("B.Top.1"));
        Assert.Empty(index.ByFullName("B.Nested.1"));
    }

    [Fact]
    public void Files_that_are_not_var_are_ignored()
    {
        new VarBuilder("A", "B", 1).Build(_addon);
        File.WriteAllText(Path.Combine(_addon, "readme.txt"), "x");
        File.WriteAllText(Path.Combine(_addon, "A.B.2.var.vmpart"), "partial copy");
        File.WriteAllText(Path.Combine(_addon, "A.B.3.vars"), "x");
        File.WriteAllText(Path.Combine(_addon, "A.B.4.var.disabled"), "x");
        File.WriteAllText(Path.Combine(_addon, "notes.json"), "{}");
        Directory.CreateDirectory(Path.Combine(_addon, "folder.var"));

        var result = new LibraryScanner().FullScan(Locations);

        Assert.Equal(1, result.Files);
        Assert.Equal(["A.B.1"], result.Index!.Records.Select(r => r.FullName));
    }

    [Fact]
    public void Upper_case_extensions_count()
    {
        File.WriteAllBytes(Path.Combine(_addon, "A.B.1.VAR"), new VarBuilder("A", "B", 1).BuildBytes());

        Assert.Equal(1, new LibraryScanner().FullScan(Locations).Index!.Count);
    }

    [Fact]
    public void Missing_or_unset_locations_are_skipped()
    {
        new VarBuilder("A", "B", 1).Build(_addon);

        var result = new LibraryScanner().FullScan(new ScanLocations(_addon, null, _temp.Combine("does-not-exist")));

        Assert.Equal(1, result.Index!.Count);
    }

    [Fact]
    public void Unreadable_packages_are_indexed_and_counted_and_the_scan_goes_on()
    {
        new VarBuilder("A", "Good", 1).Build(_addon);
        new VarBuilder("A", "BadMeta", 1).WithMetaStyle(MetaStyle.Broken).Build(_addon);
        new VarBuilder("A", "BadZip", 1).AddTexture("t", 4096).AsBrokenZip().Build(_addon);
        File.WriteAllBytes(Path.Combine(_addon, "Not a package name.var"), [1, 2, 3]);

        var result = new LibraryScanner().FullScan(Locations);

        Assert.Equal(4, result.Index!.Count);
        Assert.Equal(3, result.Unreadable);
        Assert.All(result.Index.Records.Where(r => r.Unreadable), r => Assert.NotNull(r.Reason));
    }

    [Fact]
    public void Progress_counts_files_done_out_of_total()
    {
        for (var i = 0; i < 20; i++)
            new VarBuilder("A", $"P{i}", 1).Build(_addon);
        var reports = new List<ScanProgress>();

        new LibraryScanner().FullScan(Locations, new SyncProgress(reports));

        Assert.Equal(new ScanProgress(0, 20, null), reports[0]);
        Assert.Equal(20, reports[^1].Done);
        Assert.All(reports, r => Assert.Equal(20, r.Total));
    }

    [Fact]
    public void Cancelling_returns_no_index()
    {
        for (var i = 0; i < 50; i++)
            new VarBuilder("A", $"P{i}", 1).Build(_addon);
        using var cts = new CancellationTokenSource();
        var scanner = new LibraryScanner(path =>
        {
            cts.Cancel();
            return VarReader.Read(path);
        });

        var result = scanner.FullScan(Locations, cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Null(result.Index);
    }

    [Fact]
    public void A_fixture_library_of_10000_packages_indexes_completely()
    {
        var library = FixtureLibrary.Generate(_addon, 10_000);

        var result = new LibraryScanner().FullScan(Locations);

        Assert.False(result.Cancelled);
        Assert.Equal(10_000, result.Files);
        Assert.Equal(10_000, result.Index!.Count);
        Assert.Equal(library.Unreadable, result.Unreadable);
        Assert.Equal(library.Looks, result.Index.Records.Count(r => r.Content?.Scenes.Count > 0));
        Assert.All(library.Files, f => Assert.NotNull(result.Index.ByPath(f)));
    }

    private sealed class SyncProgress(List<ScanProgress> sink) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            lock (sink)
                sink.Add(value);
        }
    }
}
