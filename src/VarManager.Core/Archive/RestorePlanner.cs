using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Archive;

public enum RestorePlanOutcome
{
    /// <summary>Staged: copy into AddonPackages on Apply.</summary>
    Staged,
    /// <summary>The same full name is installed already; nothing to restore.</summary>
    AlreadyInstalled,
    /// <summary>A file with that name is at the destination; it is never overwritten.</summary>
    Conflict,
    /// <summary>Not an archive file; nothing to restore from here.</summary>
    Skipped,
}

/// <summary>What restoring one archived package would do.</summary>
public sealed record RestorePlanItem(IndexRecord Record, RestorePlanOutcome Outcome, string? Destination, string? Reason = null);

/// <summary>
/// Plans "Restore from archive" (D4-3): a copy of an archived package goes to the top of
/// AddonPackages under its own file name. The archive copy stays where it is (the archive is
/// append-only). Nothing on disk changes here; <see cref="Stage"/> adds the copies to the queue.
/// </summary>
public static class RestorePlanner
{
    public const string Action = "Restore";

    /// <summary>Works out each package's destination and whether it needs copying.</summary>
    public static IReadOnlyList<RestorePlanItem> Plan(IEnumerable<IndexRecord> records, string addonPackages, PackageIndex index)
    {
        var items = new List<RestorePlanItem>();
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The same archive file can be asked for twice (two references it satisfies); plan it once.
        foreach (var record in records.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (record.Location != PackageLocation.Archive)
            {
                items.Add(new RestorePlanItem(record, RestorePlanOutcome.Skipped, null, "Only archived packages are restored from here."));
                continue;
            }
            if (record.FullName is not null && index.ByFullName(record.FullName).Any(r => r.Location == PackageLocation.AddonPackages))
            {
                items.Add(new RestorePlanItem(record, RestorePlanOutcome.AlreadyInstalled, null));
                continue;
            }
            var destination = Path.Combine(Path.GetFullPath(addonPackages), Path.GetFileName(record.Path));
            // Two archive copies (main and re-upload) of one package: restore the first one asked for.
            if (File.Exists(destination) || !planned.Add(destination))
            {
                items.Add(new RestorePlanItem(record, RestorePlanOutcome.Conflict, destination,
                    "A file with that name is already in AddonPackages. It is never overwritten."));
                continue;
            }
            items.Add(new RestorePlanItem(record, RestorePlanOutcome.Staged, destination));
        }
        return items;
    }

    /// <summary>
    /// Stages a copy for every <see cref="RestorePlanOutcome.Staged"/> item whose destination isn't
    /// queued for restoring already; returns how many were staged.
    /// </summary>
    public static int Stage(PendingQueue queue, IEnumerable<RestorePlanItem> plan)
    {
        var queued = queue.Entries
            .Where(e => e.Action == Action)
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
            var warnings = item.Record.IsReupload ? new[] { "This is an archived re-upload, not the first copy of the package." } : null;
            queue.Stage(Action, $"Restore {name}", [PendingStep.Copy(item.Record.Path, item.Destination!)], warnings);
            staged++;
        }
        return staged;
    }

    /// <summary>"Staged 2 to restore · 1 already installed · 1 conflict: …".</summary>
    public static string Notice(IReadOnlyList<RestorePlanItem> plan, int staged)
    {
        var parts = new List<string>();
        var queuedBefore = plan.Count(i => i.Outcome == RestorePlanOutcome.Staged) - staged;
        parts.Add(staged == 0 ? "Nothing new to restore" : $"Staged {staged:N0} to restore");
        if (queuedBefore > 0)
            parts.Add($"{queuedBefore:N0} already in the queue");
        var installed = plan.Count(i => i.Outcome == RestorePlanOutcome.AlreadyInstalled);
        if (installed > 0)
            parts.Add($"{installed:N0} already installed");
        var conflicts = plan.Where(i => i.Outcome == RestorePlanOutcome.Conflict).ToList();
        if (conflicts.Count == 1)
            parts.Add($"conflict: {conflicts[0].Record.FullName} (a file with that name is in AddonPackages; it is not overwritten)");
        else if (conflicts.Count > 1)
            parts.Add($"{conflicts.Count:N0} conflicts (a file with the same name is in AddonPackages; they are not overwritten)");
        return string.Join(" · ", parts);
    }
}
