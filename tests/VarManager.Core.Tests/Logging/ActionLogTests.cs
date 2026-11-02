using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Logging;

public class ActionLogTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ActionLog _log;

    public ActionLogTests()
    {
        _log = new ActionLog(_temp.Path);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Missing_log_reads_as_empty()
    {
        var result = _log.ReadAll();

        Assert.Empty(result.Entries);
        Assert.Equal(0, result.UnreadableLines);
    }

    [Fact]
    public void Entries_are_appended_one_json_object_per_line()
    {
        _log.Append(Entry(FileOpKind.Copy, "a.var"));
        _log.Append(Entry(FileOpKind.Recycle, "b.var"));

        var lines = File.ReadAllLines(_log.FilePath);

        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.StartsWith("{", l));
        Assert.Contains("\"action\":\"copy\"", lines[0]);
        Assert.Contains("\"schemaVersion\":1", lines[0]);
        Assert.Contains("\"action\":\"recycle\"", lines[1]);
    }

    [Fact]
    public void Entries_round_trip_with_every_field()
    {
        var when = new DateTimeOffset(2026, 11, 2, 16, 58, 0, TimeSpan.FromHours(1));
        _log.Append(new ActionLogEntry
        {
            Timestamp = when,
            Action = FileOpKind.Move,
            Result = FileOpOutcome.WouldRun,
            DryRun = true,
            Source = @"C:\Inbox\Kestrel.Hana.3.var",
            Destination = @"D:\Archive\Kestrel\Kestrel.Hana.3.var",
            Sha256 = "9f2c",
            Size = 166,
            Message = "note",
        });

        var e = Assert.Single(_log.ReadAll().Entries);

        Assert.Equal(when, e.Timestamp);
        Assert.Equal(FileOpKind.Move, e.Action);
        Assert.Equal(FileOpOutcome.WouldRun, e.Result);
        Assert.True(e.DryRun);
        Assert.Equal(@"D:\Archive\Kestrel\Kestrel.Hana.3.var", e.Destination);
        Assert.Equal("9f2c", e.Sha256);
        Assert.Equal(166, e.Size);
    }

    [Fact]
    public void Damaged_lines_are_skipped_and_counted_and_the_file_is_not_rewritten()
    {
        _log.Append(Entry(FileOpKind.Copy, "a.var"));
        File.AppendAllText(_log.FilePath, "{ half a line\n\n");
        _log.Append(Entry(FileOpKind.Delete, "b.var"));
        var before = File.ReadAllBytes(_log.FilePath);

        var result = _log.ReadAll();

        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(1, result.UnreadableLines);
        Assert.Equal(before, File.ReadAllBytes(_log.FilePath));
    }

    [Fact]
    public void Appending_never_truncates_existing_entries()
    {
        for (var i = 0; i < 50; i++)
            _log.Append(Entry(FileOpKind.Copy, $"{i}.var"));

        var reopened = new ActionLog(_temp.Path);
        reopened.Append(Entry(FileOpKind.Move, "last.var"));

        var entries = reopened.ReadAll().Entries;
        Assert.Equal(51, entries.Count);
        Assert.Equal("0.var", entries[0].Source);
        Assert.Equal("last.var", entries[^1].Source);
    }

    private static ActionLogEntry Entry(FileOpKind kind, string source) => new()
    {
        Timestamp = DateTimeOffset.Now,
        Action = kind,
        Result = FileOpOutcome.Done,
        Source = source,
    };
}
