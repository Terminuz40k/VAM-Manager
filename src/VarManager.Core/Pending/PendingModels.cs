using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Packages;

namespace VarManager.Core.Pending;

public enum PendingStepKind
{
    /// <summary>Verified copy; never overwrites.</summary>
    Copy,
    /// <summary>Move; never overwrites.</summary>
    Move,
    /// <summary>Permanent delete, backed by an identical copy in the archive (<see cref="PendingStep.ArchiveCopy"/>).</summary>
    Delete,
    /// <summary>Delete to the Recycle Bin.</summary>
    Recycle,
    /// <summary>Change entries inside a package (<see cref="PendingStep.Repack"/>), its archive original verified first.</summary>
    Repack,
    /// <summary>Put the archive original (<see cref="PendingStep.ArchiveCopy"/>) back over a changed package.</summary>
    RestoreOriginal,
    /// <summary>Write one file from inside the package (<see cref="PendingStep.Entry"/>) to a new loose file (R1-6).</summary>
    Extract,
}

/// <summary>
/// One file operation inside an entry. The size and modified time of the source are recorded at
/// staging; Apply skips the entry if they no longer match (docs/UI.md, "Pending changes queue").
/// </summary>
public sealed record PendingStep
{
    public required PendingStepKind Kind { get; init; }

    public required string Source { get; init; }

    public string? Destination { get; init; }

    public string? ArchiveCopy { get; init; }

    /// <summary>For <see cref="PendingStepKind.Repack"/>: what changes inside the package.</summary>
    public RepackSpec? Repack { get; init; }

    /// <summary>For <see cref="PendingStepKind.Delete"/> of a stripped package: it goes against its logged original (D11-3).</summary>
    public RepackDerivation? Derived { get; init; }

    /// <summary>For <see cref="PendingStepKind.Extract"/>: the file inside the package, as "Custom/Atom/...".</summary>
    public string? Entry { get; init; }

    /// <summary>
    /// When set (an undo, D18-1), Apply skips the entry unless the source still has this SHA-256: the
    /// file the earlier Apply left, never a later one. Left out of pending.json when null.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedSha256 { get; init; }

    public long? SourceSize { get; init; }

    public DateTime? SourceModifiedUtc { get; init; }

    public static PendingStep Copy(string source, string destination) => new() { Kind = PendingStepKind.Copy, Source = source, Destination = destination };

    public static PendingStep Move(string source, string destination) => new() { Kind = PendingStepKind.Move, Source = source, Destination = destination };

    public static PendingStep Delete(string path, string archiveCopy, RepackDerivation? derived = null) =>
        new() { Kind = PendingStepKind.Delete, Source = path, ArchiveCopy = archiveCopy, Derived = derived };

    public static PendingStep Recycle(string path) => new() { Kind = PendingStepKind.Recycle, Source = path };

    public static PendingStep RepackWith(string path, string archiveCopy, RepackSpec spec) =>
        new() { Kind = PendingStepKind.Repack, Source = path, ArchiveCopy = archiveCopy, Repack = spec };

    public static PendingStep RestoreOriginal(string path, string archiveCopy) =>
        new() { Kind = PendingStepKind.RestoreOriginal, Source = path, ArchiveCopy = archiveCopy };

    public static PendingStep Extract(string package, string entry, string destination) =>
        new() { Kind = PendingStepKind.Extract, Source = package, Entry = entry, Destination = destination };

    /// <summary>True when the step takes the source away (it is gone from its place afterwards).</summary>
    public bool RemovesSource => Kind is PendingStepKind.Move or PendingStepKind.Delete or PendingStepKind.Recycle;
}

/// <summary>One entry to add with <see cref="PendingQueue.StageMany"/>: the arguments of <see cref="PendingQueue.Stage"/>.</summary>
public sealed record PendingStaging(string Action, string Title, IReadOnlyList<PendingStep> Steps, IReadOnlyList<string>? Warnings = null, string? Group = null);

/// <summary>
/// One user-facing change, for example "Archive Kestrel.Hana.3": a group name for the Pending
/// screen, a title, the steps in the order they run, and warnings from the feature that staged it.
/// </summary>
public sealed record PendingEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Group shown on the Pending screen: "Archive", "Disable", "Import from inbox", ...</summary>
    public required string Action { get; init; }

    public required string Title { get; init; }

    public DateTimeOffset StagedAt { get; init; }

    public required IReadOnlyList<PendingStep> Steps { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// A bulk group the entry was staged in, for example "Disable · creator Kestrel" (D8-2); the
    /// Pending screen groups by it instead of <see cref="Action"/>. Null for single entries.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>What the Pending screen groups by: the bulk group, else the action.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string GroupName => Group ?? Action;

    /// <summary>Total size of the files the entry works on, as recorded at staging; each file counted once.</summary>
    public long Size => Steps.DistinctBy(s => s.Source, StringComparer.OrdinalIgnoreCase).Sum(s => s.SourceSize ?? 0);
}

/// <summary>Contents of pending.json.</summary>
public sealed class PendingFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<PendingEntry> Entries { get; set; } = [];
}

public enum EntryRunStatus
{
    /// <summary>Applied; removed from the queue.</summary>
    Done,
    /// <summary>Dry-run: would apply as staged.</summary>
    WouldRun,
    /// <summary>Not run: changed since staging, or in conflict with another entry.</summary>
    Skipped,
    /// <summary>A safety rule stopped it.</summary>
    Blocked,
    /// <summary>A step failed. Steps before it ran (they are copies or verified moves); the entry stays queued.</summary>
    Failed,
    /// <summary>Apply was cancelled before this entry started.</summary>
    NotStarted,
}

public sealed record EntryRunResult(PendingEntry Entry, EntryRunStatus Status, string? Reason, IReadOnlyList<FileOpResult> Steps);

/// <summary>Bytes gained (+) or freed (−) per location by running the queue.</summary>
public sealed record SpaceChange(long AddonPackages, long Archive, long Inbox, long Other);

public sealed record QueueRunReport(
    bool DryRun,
    IReadOnlyList<EntryRunResult> Entries,
    SpaceChange Space,
    bool BlockedByVam = false,
    bool Cancelled = false)
{
    /// <summary>The id the run's action log lines carry (D18-1), so the Apply can be undone.</summary>
    public Guid ApplyId { get; init; }

    /// <summary>
    /// Why pending.json couldn't be saved after the run, or null. The entries ran; until the next save the file still
    /// lists them, and after a restart they are skipped or fail there: nothing is overwritten (D17-6).
    /// </summary>
    public string? SaveError { get; init; }

    public int Copies => Count(FileOpKind.Copy) + Count(FileOpKind.Move);

    public int DeletionsBackedByArchive => Count(FileOpKind.Delete);

    public int ToRecycleBin => Count(FileOpKind.Recycle);

    public int ChangedSinceStaging => Entries.Count(e => e.Status == EntryRunStatus.Skipped && e.Reason == PendingQueue.ChangedSinceStaging);

    public int Conflicts => Entries.Count(e => e.Status == EntryRunStatus.Skipped && e.Reason?.StartsWith(PendingQueue.ConflictPrefix, StringComparison.Ordinal) == true);

    public int Warnings => Entries.Sum(e => e.Entry.Warnings.Count);

    private int Count(FileOpKind kind) =>
        Entries.SelectMany(e => e.Steps).Count(s => s.Kind == kind && s.Succeeded);
}

public sealed record QueueProgress(int Done, int Total, string Current);
