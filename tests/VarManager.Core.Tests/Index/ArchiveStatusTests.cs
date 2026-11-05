using VarManager.Core.Index;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

public class ArchiveStatusTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly IndexStore _store;
    private int _hashes;

    public ArchiveStatusTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _store = new IndexStore(_temp.Combine("VarManagerData"));
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, _archive, null);

    private LibraryService Service() => new(_store, hash: path =>
    {
        Interlocked.Increment(ref _hashes);
        return VarManager.Core.Files.FileHash.Sha256(path);
    });

    private string Installed(string creator, string package, int version = 1) =>
        new VarBuilder(creator, package, version).WithDescription(creator + package).Build(_addon);

    private string ArchiveCopy(string installed, string? subfolder = null)
    {
        var name = Path.GetFileName(installed);
        var folder = Path.Combine(_archive, name.Split('.')[0], subfolder ?? "");
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, name);
        File.Copy(installed, copy);
        return copy;
    }

    /// <summary>Same size, different bytes: the first local header's modified time, which readers ignore.</summary>
    private static void Alter(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[10] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
    }

    private static ArchiveState State(LibraryService service, string path) =>
        ArchiveStatusResolver.For(service.Current.ByPath(path)!, service.Current).State;

    [Fact]
    public async Task Each_state_is_found_and_only_packages_in_both_places_are_hashed()
    {
        var notArchived = Installed("Solo", "Only");
        var archived = Installed("Kestrel", "Hana");
        ArchiveCopy(archived);
        var differs = Installed("Velvet", "Noor");
        Alter(ArchiveCopy(differs));
        var otherSize = Installed("Moss", "Grove");
        File.AppendAllText(ArchiveCopy(otherSize), "x");
        var archiveOnly = ArchiveCopy(Installed("Gone", "Away"));
        File.Delete(Path.Combine(_addon, "Gone.Away.1.var"));

        var service = Service();
        var outcome = await service.RefreshAsync(Locations);

        Assert.Equal(ArchiveState.NotArchived, State(service, notArchived));
        Assert.Equal(ArchiveState.Archived, State(service, archived));
        Assert.Equal(ArchiveState.Differs, State(service, differs));
        Assert.Equal(ArchiveState.Differs, State(service, otherSize));
        Assert.Equal(ArchiveState.ArchiveOnly, State(service, archiveOnly));
        // Kestrel and Velvet: installed file and archive copy each. Moss differs by size alone.
        Assert.Equal(4, _hashes);
        Assert.Equal(4, outcome.Hashed);
    }

    [Fact]
    public async Task Hashes_are_kept_in_the_index_so_an_unchanged_library_hashes_nothing()
    {
        ArchiveCopy(Installed("Kestrel", "Hana"));
        await Service().RefreshAsync(Locations);
        _hashes = 0;

        var service = Service();
        var outcome = await service.RefreshAsync(Locations);

        Assert.Equal(0, _hashes);
        Assert.Equal(0, outcome.Hashed);
        Assert.Equal(ArchiveState.Archived, State(service, Path.Combine(_addon, "Kestrel.Hana.1.var")));
    }

    [Fact]
    public async Task A_match_with_a_re_upload_counts_as_archived()
    {
        var installed = Installed("Kestrel", "Hana");
        var reupload = ArchiveCopy(installed, Path.Combine(IndexRecord.ReuploadsFolder, "2026-10-30"));
        var main = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var");
        File.Copy(reupload, main);
        Alter(main);

        var service = Service();
        await service.RefreshAsync(Locations);

        var status = ArchiveStatusResolver.For(service.Current.ByPath(installed)!, service.Current);
        Assert.Equal(ArchiveState.Archived, status.State);
        Assert.True(status.MatchedReupload);
        Assert.True(service.Current.ByPath(reupload)!.IsReupload);
        Assert.False(service.Current.ByPath(main)!.IsReupload);
    }

    [Fact]
    public async Task The_main_copy_is_preferred_when_it_and_a_re_upload_both_match()
    {
        var installed = Installed("Kestrel", "Hana");
        ArchiveCopy(installed);
        ArchiveCopy(installed, Path.Combine(IndexRecord.ReuploadsFolder, "2026-10-30"));

        var service = Service();
        await service.RefreshAsync(Locations);

        var status = ArchiveStatusResolver.For(service.Current.ByPath(installed)!, service.Current);
        Assert.Equal(ArchiveState.Archived, status.State);
        Assert.False(status.MatchedReupload);
    }

    [Fact]
    public async Task Cancelling_the_archive_check_keeps_the_scan_and_leaves_the_rest_unverified()
    {
        var a = Installed("Kestrel", "Hana");
        ArchiveCopy(a);
        using var cts = new CancellationTokenSource();
        var service = new LibraryService(_store, hash: path =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var outcome = await service.RefreshAsync(Locations, cancellationToken: cts.Token);

        Assert.False(outcome.Cancelled);
        Assert.True(outcome.ArchiveCheckCancelled);
        Assert.Equal(2, service.Current.Count);
        Assert.Equal(ArchiveState.Unverified, State(service, a));
    }

    [Fact]
    public async Task Progress_reports_the_archive_check_as_its_own_phase()
    {
        ArchiveCopy(Installed("Kestrel", "Hana"));
        var reports = new List<ScanProgress>();

        await Service().RefreshAsync(Locations, new SyncProgress(reports));

        var checks = reports.Where(r => r.Phase == ScanPhase.CheckingArchive).ToList();
        Assert.Equal(new ScanProgress(0, 2, null, ScanPhase.CheckingArchive), checks[0]);
        // Files are hashed in parallel; the reports still count up, so the last says all done.
        Assert.Equal([0, 1, 2], checks.Select(c => c.Done));
    }

    [Fact]
    public void Re_uploads_are_recognised_by_their_folder_only_in_the_archive()
    {
        var reupload = new IndexRecord { Path = @"D:\Archive\Kestrel\_reuploads\2026-10-30\Kestrel.Hana.1.var", Location = PackageLocation.Archive };

        Assert.True(reupload.IsReupload);
        Assert.False((reupload with { Path = @"D:\Archive\Kestrel\Kestrel.Hana.1.var" }).IsReupload);
        Assert.False((reupload with { Location = PackageLocation.AddonPackages }).IsReupload);
    }

    private sealed class SyncProgress(List<ScanProgress> reports) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            lock (reports)
                reports.Add(value);
        }
    }
}
