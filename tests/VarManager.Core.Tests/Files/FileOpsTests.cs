using VarManager.Core.Files;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Files;

public class FileOpsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly FakeVam _vam = new();
    private readonly FakeRecycleBin _bin = new();
    private readonly FileOps _ops;

    public FileOpsTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _ops = new FileOps(() => new FileOpsLocations(_addon, _archive), _vam, _bin);
    }

    public void Dispose() => _temp.Dispose();

    // ---- Copy ----

    [Fact]
    public void Copy_creates_an_identical_verified_copy_with_the_source_mtime()
    {
        var src = Write(_inbox, "Kestrel.Hana.3.var", "hana");
        var mtime = new DateTime(2026, 3, 12, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(src, mtime);
        var dst = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.3.var");

        var r = _ops.Copy(src, dst, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.Equal("hana", File.ReadAllText(dst));
        Assert.Equal(FileHash.Sha256(src), r.Sha256);
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(dst));
        Assert.True(File.Exists(src));
        Assert.False(File.Exists(dst + FileOps.PartialSuffix));
    }

    [Fact]
    public void Copy_never_overwrites()
    {
        var src = Write(_inbox, "a.var", "new");
        var dst = Write(_archive, "a.var", "old");

        var r = _ops.Copy(src, dst, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.Contains("never overwritten", r.Message);
        Assert.Equal("old", File.ReadAllText(dst));
    }

    [Fact]
    public void Copy_of_a_missing_file_fails()
    {
        var r = _ops.Copy(Path.Combine(_inbox, "nope.var"), Path.Combine(_archive, "nope.var"), FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
    }

    // ---- Move ----

    [Fact]
    public void Move_moves_and_reports_the_hash()
    {
        var src = Write(_inbox, "b.var", "bee");
        var hash = FileHash.Sha256(src);
        var dst = Path.Combine(_addon, "sub", "b.var");

        var r = _ops.Move(src, dst, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.False(File.Exists(src));
        Assert.Equal("bee", File.ReadAllText(dst));
        Assert.Equal(hash, r.Sha256);
    }

    [Fact]
    public void Move_never_overwrites()
    {
        var src = Write(_inbox, "c.var", "new");
        var dst = Write(_addon, "c.var", "old");

        var r = _ops.Move(src, dst, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.True(File.Exists(src));
        Assert.Equal("old", File.ReadAllText(dst));
    }

    [Fact]
    public void Move_out_of_the_archive_is_blocked()
    {
        var src = Write(_archive, "d.var", "archived");

        var r = _ops.Move(src, Path.Combine(_addon, "d.var"), FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Blocked, r.Outcome);
        Assert.True(File.Exists(src));
    }

    // ---- Delete ----

    [Fact]
    public void Delete_without_an_archive_copy_goes_to_the_Recycle_Bin()
    {
        var file = Write(_addon, "e.var", "e");

        var r = _ops.Delete(file, null, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.Equal(FileOpKind.Recycle, r.Kind);
        Assert.Equal([file], _bin.Sent);
        Assert.NotNull(r.Sha256);
    }

    [Fact]
    public void Delete_with_an_identical_archive_copy_deletes_for_good()
    {
        var file = Write(_addon, "f.var", "same");
        var copy = Write(Path.Combine(_archive, "Creator"), "f.var", "same");

        var r = _ops.Delete(file, copy, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.Equal(FileOpKind.Delete, r.Kind);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(copy));
        Assert.Empty(_bin.Sent);
    }

    [Fact]
    public void Delete_with_a_different_archive_copy_keeps_the_file()
    {
        var file = Write(_addon, "g.var", "installed");
        var copy = Write(_archive, "g.var", "re-upload");

        var r = _ops.Delete(file, copy, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.Contains("SHA-256 mismatch", r.Message);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Delete_with_a_copy_outside_the_archive_keeps_the_file()
    {
        var file = Write(_addon, "h.var", "same");
        var elsewhere = Write(_inbox, "h.var", "same");

        var r = _ops.Delete(file, elsewhere, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.Contains("isn't in the archive", r.Message);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Deleting_from_the_archive_is_blocked()
    {
        var file = Write(_archive, "i.var", "keep me");

        Assert.Equal(FileOpOutcome.Blocked, _ops.Delete(file, null, FileOpOptions.Default).Outcome);
        Assert.True(File.Exists(file));
        Assert.Empty(_bin.Sent);
    }

    [Fact]
    public void A_Recycle_Bin_failure_is_reported_and_the_file_stays()
    {
        var file = Write(_addon, "j.var", "j");
        _bin.Fail = true;

        var r = _ops.Delete(file, null, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.True(File.Exists(file));
    }

    // ---- Replace ----

    [Fact]
    public void Replace_swaps_in_the_verified_new_contents()
    {
        var file = Write(_addon, "k.var", "old");

        var r = _ops.Replace(file, temp => File.WriteAllText(temp, "new"), _ => null, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Equal(FileHash.Sha256(file), r.Sha256);
        AssertNoTempFiles(_addon);
    }

    [Fact]
    public void Replace_keeps_the_original_when_the_write_fails()
    {
        var file = Write(_addon, "l.var", "original");

        var r = _ops.Replace(file, temp =>
        {
            File.WriteAllText(temp, "half");
            throw new IOException("disk full");
        }, null, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.Contains("disk full", r.Message);
        Assert.Equal("original", File.ReadAllText(file));
        AssertNoTempFiles(_addon);
    }

    [Fact]
    public void Replace_keeps_the_original_when_verification_fails()
    {
        var file = Write(_addon, "m.var", "original");

        var r = _ops.Replace(file, temp => File.WriteAllText(temp, "broken zip"), _ => "zip doesn't open", FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Failed, r.Outcome);
        Assert.Contains("zip doesn't open", r.Message);
        Assert.Equal("original", File.ReadAllText(file));
        AssertNoTempFiles(_addon);
    }

    [Fact]
    public void Replacing_an_archive_file_is_blocked()
    {
        var file = Write(_archive, "n.var", "original");
        var called = false;

        var r = _ops.Replace(file, _ => called = true, null, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Blocked, r.Outcome);
        Assert.False(called);
    }

    // ---- VaM running ----

    [Fact]
    public void Running_VaM_blocks_every_operation_that_touches_AddonPackages()
    {
        var src = Write(_inbox, "o.var", "o");
        var installed = Write(_addon, "p.var", "p");
        _vam.Running = true;

        Assert.Equal(FileOpOutcome.Blocked, _ops.Copy(src, Path.Combine(_addon, "o.var"), FileOpOptions.Default).Outcome);
        Assert.Equal(FileOpOutcome.Blocked, _ops.Move(installed, Path.Combine(_inbox, "p.var"), FileOpOptions.Default).Outcome);
        Assert.Equal(FileOpOutcome.Blocked, _ops.Delete(installed, null, FileOpOptions.Default).Outcome);
        Assert.Equal(FileOpOutcome.Blocked, _ops.Replace(installed, t => File.WriteAllText(t, "x"), null, FileOpOptions.Default).Outcome);
        Assert.Contains("VaM is running", _ops.Delete(installed, null, FileOpOptions.Default).Message);
        Assert.True(File.Exists(installed));
        Assert.False(File.Exists(Path.Combine(_addon, "o.var")));
    }

    [Fact]
    public void Running_VaM_can_be_overridden()
    {
        var src = Write(_inbox, "q.var", "q");
        _vam.Running = true;

        var r = _ops.Copy(src, Path.Combine(_addon, "q.var"), new FileOpOptions(AllowWhileVamRunning: true));

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
    }

    [Fact]
    public void Running_VaM_does_not_block_operations_outside_AddonPackages()
    {
        var src = Write(_inbox, "r.var", "r");
        _vam.Running = true;

        var r = _ops.Copy(src, Path.Combine(_archive, "r.var"), FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
    }

    // ---- Dry-run ----

    [Fact]
    public void Dry_run_changes_nothing_and_reports_what_would_happen()
    {
        var inboxFile = Write(_inbox, "s.var", "s");
        var installed = Write(_addon, "t.var", "t");
        var same = Write(_addon, "u.var", "same");
        var archived = Write(_archive, "u.var", "same");
        var before = Snapshot();
        var dry = FileOpOptions.DryRunOnly;

        var results = new[]
        {
            _ops.Copy(inboxFile, Path.Combine(_archive, "s.var"), dry),
            _ops.Move(inboxFile, Path.Combine(_addon, "s.var"), dry),
            _ops.Delete(installed, null, dry),
            _ops.Delete(same, archived, dry),
            _ops.Replace(installed, t => File.WriteAllText(t, "changed"), null, dry),
        };

        Assert.All(results, r => Assert.Equal(FileOpOutcome.WouldRun, r.Outcome));
        Assert.All(results, r => Assert.True(r.DryRun));
        Assert.Equal(before, Snapshot());
        Assert.Empty(_bin.Sent);
    }

    [Fact]
    public void Dry_run_still_reports_failures_and_blocks()
    {
        var src = Write(_inbox, "v.var", "new");
        var existing = Write(_archive, "v.var", "old");
        var archived = Write(_archive, "w.var", "w");

        Assert.Equal(FileOpOutcome.Failed, _ops.Copy(src, existing, FileOpOptions.DryRunOnly).Outcome);
        Assert.Equal(FileOpOutcome.Blocked, _ops.Delete(archived, null, FileOpOptions.DryRunOnly).Outcome);
    }

    // ---- helpers ----

    private static string Write(string folder, string name, string content)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(_temp.Path, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, File.ReadAllText);

    private static void AssertNoTempFiles(string folder) =>
        Assert.Empty(Directory.GetFiles(folder, "*" + FileOps.PartialSuffix));

    private sealed class FakeVam : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }

    private sealed class FakeRecycleBin : IRecycleBin
    {
        public List<string> Sent { get; } = [];

        public bool Fail { get; set; }

        public void Send(string path)
        {
            if (Fail)
                throw new IOException("Recycle Bin unavailable");
            Sent.Add(path);
            File.Delete(path);
        }
    }
}
