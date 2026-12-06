using VarManager.Core.Archive;
using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Cleanup;

/// <summary>
/// Stages removal of duplicate extras (D9-5): one entry per extra copy, the kept copy is never
/// touched. An extra with an identical archive copy is deleted against it (Apply checks SHA-256
/// first, hard rule 2); any other extra moves to the "To be deleted" folder (R1-3), and without
/// that folder it isn't staged.
/// </summary>
public static class DuplicateRemoval
{
    public const string Action = "Remove duplicate";

    /// <summary>Stages the extras of each group that aren't queued already; returns how many.</summary>
    public static int Stage(PendingQueue queue, IEnumerable<DuplicateGroup> groups, PackageIndex index, string? addonPackages = null, string? toBeDeleted = null)
    {
        var taken = new HashSet<string>(queue.Entries.SelectMany(e => e.Steps).Select(s => s.Destination).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var queued = queue.Entries
            .Where(e => e.Action == Action)
            .SelectMany(e => e.Steps)
            .Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        foreach (var group in groups)
        {
            foreach (var extra in group.Extras)
            {
                var archived = ArchiveStatusResolver.For(extra, index) is { State: ArchiveState.Archived, MatchedCopy: { } copy } ? copy.Path : null;
                if (archived is null && string.IsNullOrEmpty(toBeDeleted))
                    continue;
                if (!queued.Add(Path.GetFullPath(extra.Path)))
                    continue;
                var where = Where(extra.Path, addonPackages);
                var title = $"Remove duplicate {group.FullName} ({where})";
                var keep = $"Keeps {Where(group.Keep!.Path, addonPackages)}.";
                if (archived is not null)
                {
                    queue.Stage(Action, title, [PendingStep.Delete(extra.Path, archived)], [keep]);
                }
                else
                {
                    var destination = DeletePlanner.FreeName(Path.GetFullPath(toBeDeleted!), Path.GetFileName(extra.Path), taken);
                    taken.Add(destination);
                    queue.Stage(Action, title, [PendingStep.Move(extra.Path, destination)], [keep, "No identical copy in the archive: it moves to the To be deleted folder."]);
                }
                staged++;
            }
        }
        return staged;
    }

    /// <summary>Extras with no identical archive copy: without a To be deleted folder they can't be removed.</summary>
    public static int NotArchived(IEnumerable<DuplicateGroup> groups, PackageIndex index) =>
        groups.SelectMany(g => g.Extras).Count(e => ArchiveStatusResolver.For(e, index).State != ArchiveState.Archived);

    /// <summary>"Staged 3 duplicates to remove · 1 already in the queue".</summary>
    public static string Notice(int extras, int staged)
    {
        var parts = new List<string> { staged == 0 ? "Nothing new to remove" : staged == 1 ? "Staged 1 duplicate to remove" : $"Staged {staged:N0} duplicates to remove" };
        if (extras > staged)
            parts.Add($"{extras - staged:N0} already in the queue");
        return string.Join(" · ", parts);
    }

    /// <summary>The copy's folder relative to AddonPackages: "Looks\Kestrel", or "top" for the root.</summary>
    public static string Where(string path, string? addonPackages)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        if (string.IsNullOrEmpty(addonPackages))
            return folder;
        var relative = Path.GetRelativePath(Path.GetFullPath(addonPackages), folder);
        return relative == "." ? "top of AddonPackages" : relative;
    }
}
