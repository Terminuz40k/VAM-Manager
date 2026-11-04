using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Archive;

public enum ArchivePlanOutcome
{
    /// <summary>Staged: copy to the archive on Apply.</summary>
    Staged,
    /// <summary>An identical file is already at the destination; nothing to do.</summary>
    AlreadyArchived,
    /// <summary>A different file with the same name is at the destination; it is never overwritten.</summary>
    Conflict,
    /// <summary>Not a package in AddonPackages, or its name doesn't parse; nothing to archive.</summary>
    Skipped,
}

/// <summary>What archiving one package would do, and where to.</summary>
public sealed record ArchivePlanItem(IndexRecord Record, ArchivePlanOutcome Outcome, string? Destination, string? Reason = null);

/// <summary>
/// Plans "Archive" (D4-2): each installed package is copied to <c>&lt;archive&gt;\&lt;Creator&gt;\</c>, using an
/// existing creator folder whatever its case, or a new one named as the creator is spelled. The
/// archive is append-only (hard rule 1): when the destination file exists it is compared by
/// SHA-256 and either counts as already archived or is reported as a conflict, never overwritten.
/// Nothing on disk changes here; <see cref="Stage"/> adds the copies to the pending queue.
/// </summary>
public sealed class ArchivePlanner
{
    public const string Action = "Archive";

    private readonly Func<string, string> _hash;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    public ArchivePlanner(Func<string, string>? hash = null)
    {
        _hash = hash ?? FileHash.Sha256;
    }

    /// <summary>Works out each package's destination and whether it needs copying. Reads the disk; may hash.</summary>
    public IReadOnlyList<ArchivePlanItem> Plan(IEnumerable<IndexRecord> records, string archiveRoot, CancellationToken cancellationToken = default)
    {
        var creatorFolders = ExistingCreatorFolders(archiveRoot);
        var items = new List<ArchivePlanItem>();
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(PlanOne(record, archiveRoot, creatorFolders));
        }
        return items;
    }

    /// <summary>
    /// Stages a copy for every <see cref="ArchivePlanOutcome.Staged"/> item that isn't queued for
    /// archiving already; returns how many were staged.
    /// </summary>
    public static int Stage(PendingQueue queue, IEnumerable<ArchivePlanItem> plan)
    {
        var queued = queue.Entries
            .Where(e => e.Action == Action)
            .SelectMany(e => e.Steps)
            .Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        foreach (var item in plan.Where(i => i.Outcome == ArchivePlanOutcome.Staged))
        {
            if (!queued.Add(Path.GetFullPath(item.Record.Path)))
                continue;
            var name = item.Record.FullName ?? Path.GetFileNameWithoutExtension(item.Record.Path);
            queue.Stage(Action, $"Archive {name}", [PendingStep.Copy(item.Record.Path, item.Destination!)]);
            staged++;
        }
        return staged;
    }

    /// <summary>The destination for a creator: an existing folder matched case-insensitively, else a new one.</summary>
    public static string CreatorFolder(string archiveRoot, string creator, IReadOnlyDictionary<string, string>? existing = null)
    {
        existing ??= ExistingCreatorFolders(archiveRoot);
        return existing.TryGetValue(creator, out var folder) ? folder : Path.Combine(Path.GetFullPath(archiveRoot), creator);
    }

    private ArchivePlanItem PlanOne(IndexRecord record, string archiveRoot, IReadOnlyDictionary<string, string> creatorFolders)
    {
        if (record.Location != PackageLocation.AddonPackages)
            return new ArchivePlanItem(record, ArchivePlanOutcome.Skipped, null, "Only installed packages are archived from here.");
        if (record.Creator is null || record.FullName is null)
            return new ArchivePlanItem(record, ArchivePlanOutcome.Skipped, null, "The file name isn't Creator.Package.Version.var, so there is no creator folder for it.");

        var destination = Path.Combine(CreatorFolder(archiveRoot, record.Creator, creatorFolders), Path.GetFileName(record.Path));
        if (!File.Exists(destination))
            return new ArchivePlanItem(record, ArchivePlanOutcome.Staged, destination);

        try
        {
            var same = new FileInfo(destination).Length == new FileInfo(record.Path).Length
                && string.Equals(_hash(record.Path), _hash(destination), StringComparison.OrdinalIgnoreCase);
            return same
                ? new ArchivePlanItem(record, ArchivePlanOutcome.AlreadyArchived, destination)
                : new ArchivePlanItem(record, ArchivePlanOutcome.Conflict, destination,
                    "A different file with the same name is already in the archive. It is never overwritten; a re-upload goes to _reuploads from the inbox.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ArchivePlanItem(record, ArchivePlanOutcome.Conflict, destination, $"The archive copy couldn't be compared: {ex.Message}");
        }
    }

    private static Dictionary<string, string> ExistingCreatorFolders(string archiveRoot)
    {
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(archiveRoot))
            return folders;
        foreach (var dir in Directory.EnumerateDirectories(Path.GetFullPath(archiveRoot)))
            folders.TryAdd(Path.GetFileName(dir), dir);
        return folders;
    }
}
