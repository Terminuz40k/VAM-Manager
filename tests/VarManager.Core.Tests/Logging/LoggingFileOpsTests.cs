using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Logging;

public class LoggingFileOpsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly ActionLog _log;
    private readonly LoggingFileOps _ops;
    private readonly DateTimeOffset _now = new(2026, 11, 2, 17, 0, 0, TimeSpan.Zero);

    public LoggingFileOpsTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _log = new ActionLog(_temp.Combine("VarManagerData"));
        var inner = new FileOps(() => new FileOpsLocations(_addon, _archive), new NeverRunning(), new DeletingRecycleBin());
        _ops = new LoggingFileOps(inner, _log, () => _now);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Every_call_writes_exactly_one_entry()
    {
        var a = Write(_inbox, "a.var");
        var b = Write(_addon, "b.var");
        var c = Write(_addon, "c.var");

        _ops.Copy(a, Path.Combine(_archive, "a.var"), FileOpOptions.Default);
        _ops.Move(a, Path.Combine(_addon, "a.var"), FileOpOptions.Default);
        _ops.Delete(b, null, FileOpOptions.Default);
        _ops.Delete(c, Path.Combine(_archive, "missing.var"), FileOpOptions.Default);
        _ops.Replace(Path.Combine(_addon, "a.var"), t => File.WriteAllText(t, "new"), null, FileOpOptions.Default);

        var entries = _log.ReadAll().Entries;
        Assert.Equal(
            [FileOpKind.Copy, FileOpKind.Move, FileOpKind.Recycle, FileOpKind.Delete, FileOpKind.Replace],
            entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(_now, e.Timestamp));
    }

    [Fact]
    public void Entries_carry_source_destination_hash_and_result()
    {
        var a = Write(_inbox, "Kestrel.Hana.3.var");
        var dst = Path.Combine(_archive, "Kestrel", "Kestrel.Hana.3.var");

        var result = _ops.Copy(a, dst, FileOpOptions.Default);

        var e = Assert.Single(_log.ReadAll().Entries);
        Assert.Equal(a, e.Source);
        Assert.Equal(dst, e.Destination);
        Assert.Equal(result.Sha256, e.Sha256);
        Assert.Equal(FileOpOutcome.Done, e.Result);
        Assert.False(e.DryRun);
    }

    [Fact]
    public void Dry_runs_are_logged_and_marked()
    {
        var a = Write(_inbox, "a.var");

        _ops.Copy(a, Path.Combine(_archive, "a.var"), FileOpOptions.DryRunOnly);

        var e = Assert.Single(_log.ReadAll().Entries);
        Assert.True(e.DryRun);
        Assert.Equal(FileOpOutcome.WouldRun, e.Result);
    }

    [Fact]
    public void Failed_and_blocked_calls_are_logged_with_the_reason()
    {
        var archived = Write(_archive, "keep.var");

        _ops.Delete(archived, null, FileOpOptions.Default);
        _ops.Copy(Path.Combine(_inbox, "missing.var"), Path.Combine(_archive, "x.var"), FileOpOptions.Default);

        var entries = _log.ReadAll().Entries;
        Assert.Equal(FileOpOutcome.Blocked, entries[0].Result);
        Assert.Contains("never deleted", entries[0].Message);
        Assert.Equal(FileOpOutcome.Failed, entries[1].Result);
    }

    [Fact]
    public void A_log_write_failure_is_reported_on_the_result()
    {
        var ops = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NeverRunning(), new DeletingRecycleBin()), new BrokenLog());
        var a = Write(_inbox, "a.var");

        var r = ops.Copy(a, Path.Combine(_archive, "a.var"), FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.Contains("action log couldn't be written", r.Message);
    }

    private static string Write(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, name);
        return path;
    }

    private sealed class NeverRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class DeletingRecycleBin : IRecycleBin
    {
        public void Send(string path) => File.Delete(path);
    }

    private sealed class BrokenLog : IActionLog
    {
        public void Append(ActionLogEntry entry) => throw new IOException("disk full");
    }
}
