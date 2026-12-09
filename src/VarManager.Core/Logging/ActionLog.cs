using System.Text;
using System.Text.Json;
using VarManager.Core.Data;
using VarManager.Core.Files;

namespace VarManager.Core.Logging;

/// <summary>One line of actions.jsonl (CLAUDE.md hard rule 4: action, source, destination, hash, timestamp).</summary>
public sealed record ActionLogEntry
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public DateTimeOffset Timestamp { get; init; }

    /// <summary>What was done: copy, move, delete, recycle, replace.</summary>
    public required FileOpKind Action { get; init; }

    public required FileOpOutcome Result { get; init; }

    public bool DryRun { get; init; }

    public required string Source { get; init; }

    public string? Destination { get; init; }

    public string? Sha256 { get; init; }

    public long? Size { get; init; }

    public string? Message { get; init; }

    // D18-1, all optional: lines written before (and file operations outside an Apply) don't have them.

    /// <summary>The Apply (one run of the pending queue) this line belongs to.</summary>
    public Guid? ApplyId { get; init; }

    /// <summary>The pending entry this line belongs to.</summary>
    public Guid? EntryId { get; init; }

    /// <summary>The pending entry's action, as stored ("Disable", "Strip dependencies", ...).</summary>
    public string? EntryAction { get; init; }

    /// <summary>The pending entry's title ("Disable Kestrel.Hana.3").</summary>
    public string? EntryTitle { get; init; }

    /// <summary>For a repack or a restore: the archive original the step was checked against.</summary>
    public string? ArchiveCopy { get; init; }

    /// <summary>
    /// The modified time (UTC) of the file the operation left: the destination of a copy, move or
    /// extract, the replaced file of a repack. Undo checks it with size and SHA-256.
    /// </summary>
    public DateTime? ModifiedUtc { get; init; }

    public static ActionLogEntry From(FileOpResult result, DateTimeOffset timestamp, ApplyContext? context = null, DateTime? modifiedUtc = null) => new()
    {
        ApplyId = context?.ApplyId,
        EntryId = context?.EntryId,
        EntryAction = context?.Action,
        EntryTitle = context?.Title,
        ArchiveCopy = context?.ArchiveCopy,
        ModifiedUtc = modifiedUtc,
        Timestamp = timestamp,
        Action = result.Kind,
        Result = result.Outcome,
        DryRun = result.DryRun,
        Source = result.Source,
        Destination = result.Destination,
        Sha256 = result.Sha256,
        Size = result.Size,
        Message = result.Message,
    };
}

public sealed record ActionLogReadResult(IReadOnlyList<ActionLogEntry> Entries, int UnreadableLines);

public interface IActionLog
{
    void Append(ActionLogEntry entry);
}

/// <summary>
/// actions.jsonl: append-only, one JSON object per line. Precious (it can't be rebuilt from disk):
/// it is never rewritten or truncated, and a damaged line is skipped on read, not dropped.
/// </summary>
public sealed class ActionLog : IActionLog
{
    public const string FileName = "actions.jsonl";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _gate = new();

    public ActionLog(string dataDirectory)
    {
        FilePath = Path.Combine(dataDirectory, FileName);
    }

    public string FilePath { get; }

    public void Append(ActionLogEntry entry)
    {
        var line = JsonSerializer.Serialize(entry, JsonDefaults.JsonLines) + "\n";
        var bytes = Utf8NoBom.GetBytes(line);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }

    /// <summary>Every entry in file order (oldest first). Damaged lines are counted, not thrown.</summary>
    public ActionLogReadResult ReadAll()
    {
        if (!File.Exists(FilePath))
            return new ActionLogReadResult([], 0);

        var entries = new List<ActionLogEntry>();
        var unreadable = 0;
        using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                var entry = JsonSerializer.Deserialize<ActionLogEntry>(line, JsonDefaults.JsonLines);
                if (entry is null)
                    unreadable++;
                else
                    entries.Add(entry);
            }
            catch (JsonException)
            {
                unreadable++;
            }
        }
        return new ActionLogReadResult(entries, unreadable);
    }
}
