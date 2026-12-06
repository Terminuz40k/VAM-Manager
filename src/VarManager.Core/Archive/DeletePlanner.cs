using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Archive;

/// <summary>
/// Plans "Delete" (R1-3). Nothing is ever deleted straight from AddonPackages: Delete moves an
/// installed package to the user's "To be deleted" folder, where it stays until the user deletes
/// it there. A name already in that folder (or already queued for it) gets a " (2)" suffix, so
/// nothing is overwritten. Packages only in the archive can't be deleted: the archive is
/// append-only (hard rule 1).
/// </summary>
public static class DeletePlanner
{
    public const string Action = "Delete";

    /// <summary>
    /// Stages a move per installed package not queued for deletion already. Returns how many were
    /// staged; <paramref name="skipped"/> counts the selected packages that aren't installed.
    /// </summary>
    public static int Stage(PendingQueue queue, IEnumerable<IndexRecord> records, string toBeDeleted, out int skipped,
        Func<IndexRecord, IReadOnlyList<string>>? warnings = null)
    {
        var folder = Path.GetFullPath(toBeDeleted);
        var queued = queue.Entries.Where(e => e.Action == Action).SelectMany(e => e.Steps).ToList();
        var sources = queued.Select(s => s.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var taken = queued.Select(s => s.Destination).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        skipped = 0;
        foreach (var record in records.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (record.Location != PackageLocation.AddonPackages)
            {
                skipped++;
                continue;
            }
            var path = Path.GetFullPath(record.Path);
            if (!sources.Add(path))
                continue;
            var destination = FreeName(folder, Path.GetFileName(path), taken);
            taken.Add(destination);
            var name = record.FullName ?? Path.GetFileNameWithoutExtension(path);
            queue.Stage(Action, $"Delete {name}", [PendingStep.Move(path, destination)], warnings?.Invoke(record));
            staged++;
        }
        return staged;
    }

    /// <summary>"a.var", else "a (2).var", "a (3).var" ...: the first name not on disk or in <paramref name="taken"/>.</summary>
    public static string FreeName(string folder, string fileName, ISet<string>? taken = null)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = Path.Combine(folder, fileName);
        for (var n = 2; File.Exists(candidate) || taken?.Contains(candidate) == true; n++)
            candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
        return candidate;
    }

    /// <summary>"Staged 2 to delete: they move to the To be deleted folder on Apply · 1 not installed".</summary>
    public static string Notice(int selected, int staged, int skipped)
    {
        var parts = new List<string>
        {
            staged == 0 ? "Nothing new to delete"
                : $"Staged {staged:N0} to delete: on Apply {(staged == 1 ? "it moves" : "they move")} to the To be deleted folder",
        };
        var queuedBefore = selected - skipped - staged;
        if (queuedBefore > 0)
            parts.Add($"{queuedBefore:N0} already in the queue");
        if (skipped > 0)
            parts.Add($"{skipped:N0} only in the archive, which is never deleted from");
        return string.Join(" · ", parts);
    }
}
