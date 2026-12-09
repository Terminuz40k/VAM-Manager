namespace VarManager.Core.Files;

public enum FileOpKind
{
    Copy,
    Move,
    /// <summary>Permanent delete, only allowed when an identical archive copy is verified.</summary>
    Delete,
    /// <summary>Delete to the Recycle Bin.</summary>
    Recycle,
    /// <summary>Atomic replace of a file's contents (repack).</summary>
    Replace,
    /// <summary>Writes one file from inside a package to a new loose file (R1-6); the package is only read.</summary>
    Extract,
}

public enum FileOpOutcome
{
    /// <summary>The operation ran and was verified.</summary>
    Done,
    /// <summary>Dry-run: every check passed; nothing was changed.</summary>
    WouldRun,
    /// <summary>A safety rule stopped it (archive is append-only, VaM is running, ...).</summary>
    Blocked,
    /// <summary>It was attempted, or would be, and failed; nothing was changed.</summary>
    Failed,
}

/// <summary>Per-call switches. The pending queue passes these through on Dry-run and Apply.</summary>
public sealed record FileOpOptions(bool DryRun = false, bool AllowWhileVamRunning = false)
{
    /// <summary>
    /// The Apply and pending entry the operation runs for, written to the action log so an Apply can be
    /// undone (D18-1). Null outside the queue; file operations themselves ignore it.
    /// </summary>
    public ApplyContext? Context { get; init; }

    public static FileOpOptions Default { get; } = new();

    public static FileOpOptions DryRunOnly { get; } = new(DryRun: true);
}

/// <summary>
/// Which Apply (one run of the queue) and which pending entry a file operation belongs to (D18-1).
/// <paramref name="ArchiveCopy"/> is the step's archive original, for a repack or a restore.
/// </summary>
public sealed record ApplyContext(Guid ApplyId, Guid EntryId, string Action, string Title, string? ArchiveCopy = null);

/// <summary>What happened to one file operation: enough for the action log and the review lists.</summary>
public sealed record FileOpResult(
    FileOpKind Kind,
    string Source,
    string? Destination,
    FileOpOutcome Outcome,
    string? Sha256 = null,
    long? Size = null,
    string? Message = null,
    bool DryRun = false,
    long? Freed = null,
    IReadOnlyList<string>? Details = null)
{
    // Freed: for a replace (repack), the bytes it saves (negative when the file grows).
    // Details: the Message one item per line for the review lists (D14-6); the action log keeps the Message.
    public bool Succeeded => Outcome is FileOpOutcome.Done or FileOpOutcome.WouldRun;
}
