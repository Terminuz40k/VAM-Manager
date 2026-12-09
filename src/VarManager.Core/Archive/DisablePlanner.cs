using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Pending;
using VarManager.Core.User;

namespace VarManager.Core.Archive;

public enum DisablePlanOutcome
{
    /// <summary>Staged: archive if needed, then delete from AddonPackages on Apply.</summary>
    Staged,
    /// <summary>Not disabled; the reason says why.</summary>
    Skipped,
}

/// <summary>
/// What disabling one installed package would do: the archive file that will back the delete, and
/// whether that copy has to be made first.
/// </summary>
public sealed record DisablePlanItem(IndexRecord Record, DisablePlanOutcome Outcome, string? ArchiveCopy, bool NeedsCopy, string? Reason = null)
{
    /// <summary>Set for a stripped package: it is deleted against its logged original, never archived itself (D11-3).</summary>
    public Packages.RepackDerivation? Derived { get; init; }
}

/// <summary>
/// Plans "Disable" (D8-1), shown as "Archive" since R1-2; the stored action name stays "Disable".
/// A package leaves AddonPackages only against an identical archive copy.
/// If the archive has none, the entry copies it there first: to the creator folder, or, when a
/// different file already has that name, to <c>_reuploads\&lt;date&gt;\</c> (hard rule 1). The delete
/// step names the archive copy, so Apply compares SHA-256 before anything is deleted (hard rule 2).
/// </summary>
public sealed class DisablePlanner
{
    public const string Action = "Disable";

    private readonly Func<string, string> _hash;
    private readonly ArchivePlanner _archive;
    private readonly Func<IndexRecord, StripRecord?> _stripped;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    /// <param name="stripped">The strip in place on a package (D11-3); the app passes the strip log.</param>
    public DisablePlanner(Func<string, string>? hash = null, Func<IndexRecord, StripRecord?>? stripped = null)
    {
        _hash = hash ?? FileHash.Sha256;
        _archive = new ArchivePlanner(_hash);
        _stripped = stripped ?? (_ => null);
    }

    /// <summary>Works out the archive copy for each package. Reads the disk; may hash.</summary>
    public IReadOnlyList<DisablePlanItem> Plan(IEnumerable<IndexRecord> records, string archiveRoot, PackageIndex index, CancellationToken cancellationToken = default)
    {
        var items = new List<DisablePlanItem>();
        foreach (var record in records.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(PlanOne(record, archiveRoot, index));
        }
        return items;
    }

    private DisablePlanItem PlanOne(IndexRecord record, string archiveRoot, PackageIndex index)
    {
        if (record.Location != PackageLocation.AddonPackages)
            return Skip(record, "Only installed packages can be archived.");
        if (ArchiveStatusResolver.For(record, index) is { State: ArchiveState.Archived, MatchedCopy: { } copy })
            return new DisablePlanItem(record, DisablePlanOutcome.Staged, copy.Path, NeedsCopy: false);
        // A stripped package isn't archived itself: its original is, and the log can rebuild it.
        if (_stripped(record) is { StrippedSha256: { } changed } strip && File.Exists(strip.ArchiveCopy))
            return new DisablePlanItem(record, DisablePlanOutcome.Staged, strip.ArchiveCopy, NeedsCopy: false)
            {
                Derived = new Packages.RepackDerivation(strip.OriginalSha256, changed),
            };

        var archived = _archive.Plan([record], archiveRoot)[0];
        switch (archived.Outcome)
        {
            case ArchivePlanOutcome.Staged:
                return new DisablePlanItem(record, DisablePlanOutcome.Staged, archived.Destination, NeedsCopy: true);
            case ArchivePlanOutcome.AlreadyArchived:
                return new DisablePlanItem(record, DisablePlanOutcome.Staged, archived.Destination, NeedsCopy: false);
            case ArchivePlanOutcome.Conflict:
                return PlanReupload(record, archived.Destination!);
            default:
                return Skip(record, archived.Reason ?? "It can't be archived.");
        }
    }

    /// <summary>The archive has a different file under this name: keep this one as a re-upload.</summary>
    private DisablePlanItem PlanReupload(IndexRecord record, string taken)
    {
        var date = File.GetLastWriteTime(record.Path).ToString("yyyy-MM-dd");
        var destination = Path.Combine(Path.GetDirectoryName(taken)!, IndexRecord.ReuploadsFolder, date, Path.GetFileName(record.Path));
        if (!File.Exists(destination))
            return new DisablePlanItem(record, DisablePlanOutcome.Staged, destination, NeedsCopy: true);
        try
        {
            if (new FileInfo(destination).Length == new FileInfo(record.Path).Length
                && string.Equals(_hash(record.Path), _hash(destination), StringComparison.OrdinalIgnoreCase))
                return new DisablePlanItem(record, DisablePlanOutcome.Staged, destination, NeedsCopy: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Skip(record, $"The archive copy couldn't be compared: {ex.Message}");
        }
        return Skip(record, "The archive has different files under this name, also in _reuploads for its date. Nothing is overwritten.");
    }

    private static DisablePlanItem Skip(IndexRecord record, string reason) =>
        new(record, DisablePlanOutcome.Skipped, null, NeedsCopy: false, reason);

    /// <summary>
    /// Stages a Disable entry per staged item not queued for disabling already; returns how many.
    /// <paramref name="warnings"/> adds warnings per package (D8-3: who still needs it).
    /// </summary>
    public static int Stage(PendingQueue queue, IEnumerable<DisablePlanItem> plan, Func<IndexRecord, IReadOnlyList<string>>? warnings = null, string? group = null)
    {
        var queued = queue.Entries
            .Where(e => e.Action == Action)
            .SelectMany(e => e.Steps)
            .Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        foreach (var item in plan.Where(i => i.Outcome == DisablePlanOutcome.Staged))
        {
            var path = Path.GetFullPath(item.Record.Path);
            if (!queued.Add(path))
                continue;
            var name = item.Record.FullName ?? Path.GetFileNameWithoutExtension(path);
            queue.Stage(Action, $"Archive {name}", Steps(item), warnings?.Invoke(item.Record), group);
            staged++;
        }
        return staged;
    }

    /// <summary>
    /// The steps for one staged item: copy to the archive first when needed, then delete against
    /// the verified archive copy.
    /// </summary>
    public static List<PendingStep> Steps(DisablePlanItem item)
    {
        var path = Path.GetFullPath(item.Record.Path);
        return item.NeedsCopy
            ? [PendingStep.Copy(path, item.ArchiveCopy!), PendingStep.Delete(path, item.ArchiveCopy!)]
            : [PendingStep.Delete(path, item.ArchiveCopy!, item.Derived)];
    }

    /// <summary>"Staged 3 to archive · 1 skipped: …". Nothing moves before Apply on the Pending screen.</summary>
    public static string Notice(IReadOnlyList<DisablePlanItem> plan, int staged)
    {
        var parts = new List<string>();
        parts.Add(staged == 0 ? "Nothing new to archive" : $"Staged {staged:N0} to archive: apply it on the Pending screen");
        var queuedBefore = plan.Count(i => i.Outcome == DisablePlanOutcome.Staged) - staged;
        if (queuedBefore > 0)
            parts.Add($"{queuedBefore:N0} already in the queue");
        var skipped = plan.Where(i => i.Outcome == DisablePlanOutcome.Skipped).ToList();
        if (skipped.Count == 1)
            parts.Add($"skipped {skipped[0].Record.FullName ?? Path.GetFileName(skipped[0].Record.Path)}: {skipped[0].Reason}");
        else if (skipped.Count > 1)
            parts.Add($"{skipped.Count:N0} skipped");
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Plans "Enable" (D8-1): the archive file that backed a package's Disable is copied back into the
/// AddonPackages subfolder it came from. A package that was never disabled here goes to the top of
/// AddonPackages, like Restore. The archive copy stays where it is.
/// </summary>
public static class EnablePlanner
{
    public const string Action = "Enable";

    public static IReadOnlyList<RestorePlanItem> Plan(IEnumerable<IndexRecord> records, string addonPackages, PackageIndex index, Func<string?, DisabledPackage?> disabled)
    {
        var items = new List<RestorePlanItem>();
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.GetFullPath(addonPackages);
        foreach (var record in records.DistinctBy(r => r.FullName ?? r.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (record.Location != PackageLocation.Archive)
            {
                items.Add(new RestorePlanItem(record, RestorePlanOutcome.Skipped, null, "Only archived packages are enabled from here."));
                continue;
            }
            if (record.FullName is not null && index.ByFullName(record.FullName).Any(r => r.Location == PackageLocation.AddonPackages))
            {
                items.Add(new RestorePlanItem(record, RestorePlanOutcome.AlreadyInstalled, null));
                continue;
            }
            var info = disabled(record.FullName);
            // The exact file that was disabled, when the archive still has it.
            var source = info is not null && index.ByPath(info.ArchiveCopy) is { Location: PackageLocation.Archive } copy ? copy : record;
            var folder = Path.GetFullPath(Path.Combine(root, info?.Folder ?? ""));
            if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                folder = root;
            var destination = Path.Combine(folder, Path.GetFileName(source.Path));
            if (File.Exists(destination) || !planned.Add(destination))
            {
                items.Add(new RestorePlanItem(source, RestorePlanOutcome.Conflict, destination,
                    "A file with that name is already in AddonPackages. It is never overwritten."));
                continue;
            }
            items.Add(new RestorePlanItem(source, RestorePlanOutcome.Staged, destination));
        }
        return items;
    }

    /// <summary>Stages a copy per staged item whose destination isn't queued already; returns how many.</summary>
    /// <param name="warning">A warning for a package's entry, or null; the app passes what a strip undone by Disable brings back (U1-5).</param>
    public static int Stage(PendingQueue queue, IEnumerable<RestorePlanItem> plan, string? group = null, Func<IndexRecord, string?>? warning = null)
    {
        var queued = queue.Entries
            .Where(e => e.Action is Action or RestorePlanner.Action)
            .SelectMany(e => e.Steps)
            .Select(s => s.Destination)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        foreach (var item in plan.Where(i => i.Outcome == RestorePlanOutcome.Staged))
        {
            if (!queued.Add(Path.GetFullPath(item.Destination!)))
                continue;
            var name = item.Record.FullName ?? Path.GetFileNameWithoutExtension(item.Record.Path);
            var warnings = warning?.Invoke(item.Record) is { } text ? new List<string> { text } : [];
            queue.Stage(Action, $"Restore {name}", [PendingStep.Copy(item.Record.Path, item.Destination!)], warnings, group);
            staged++;
        }
        return staged;
    }

    /// <summary>"Staged 2 to restore · 1 already installed".</summary>
    public static string Notice(IReadOnlyList<RestorePlanItem> plan, int staged) =>
        RestorePlanner.Notice(plan, staged);
}

/// <summary>
/// After Apply: remembers the packages that were disabled (their subfolder and the archive copy
/// that backed the delete) and forgets those copied back into AddonPackages by any entry.
/// </summary>
public static class DisabledRecords
{
    public static void Update(QueueRunReport report, UserStore user, string? addonPackages)
    {
        if (report.DryRun || string.IsNullOrEmpty(addonPackages))
            return;
        var root = Path.GetFullPath(addonPackages);
        var disabled = new List<(string, DisabledPackage)>();
        var installed = new List<string>();
        foreach (var result in report.Entries.Where(e => e.Status == EntryRunStatus.Done))
        {
            var entry = result.Entry;
            if (entry.Action == DisablePlanner.Action && entry.Steps.LastOrDefault(s => s.Kind == PendingStepKind.Delete) is { ArchiveCopy: { } copy } delete)
            {
                var folder = Path.GetRelativePath(root, Path.GetDirectoryName(Path.GetFullPath(delete.Source))!);
                disabled.Add((Path.GetFileNameWithoutExtension(delete.Source), new DisabledPackage
                {
                    Folder = folder == "." || folder.StartsWith("..", StringComparison.Ordinal) ? "" : folder,
                    ArchiveCopy = copy,
                    DisabledAt = DateTimeOffset.Now,
                }));
                continue;
            }
            installed.AddRange(entry.Steps
                .Where(s => s.Kind is PendingStepKind.Copy or PendingStepKind.Move && s.Destination is not null
                    && Path.GetFullPath(s.Destination).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .Select(s => Path.GetFileNameWithoutExtension(s.Destination!)));
        }
        if (disabled.Count > 0)
            user.RecordDisabled(disabled);
        if (installed.Count > 0)
            user.ClearDisabled(installed);
    }
}
