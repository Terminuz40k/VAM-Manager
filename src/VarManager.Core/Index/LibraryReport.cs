using VarManager.Core.Shared;

namespace VarManager.Core.Index;

/// <summary>
/// The numbers for the Report screen (D10-1), all from the index: AddonPackages and the archive,
/// looks versus everything else in AddonPackages, the largest installed packages, and the missing
/// dependencies with the archive copies that would fill them (restored through D4-3).
/// </summary>
public sealed record LibraryReport(
    LibraryTotals Totals,
    LocationTotal Inbox,
    LocationTotal Looks,
    LocationTotal Other,
    int Unreadable,
    int ArchivedPackages,
    int ArchiveOnly,
    IReadOnlyList<IndexRecord> Largest,
    int MissingReferences,
    int PackagesWithMissing,
    IReadOnlyList<IndexRecord> RestorableFromArchive)
{
    public const int LargestCount = 20;

    /// <param name="look">The look verdict with overrides; the app passes LookDetection with user.json.</param>
    public static LibraryReport From(PackageIndex index, Func<IndexRecord, LookVerdict> look, int largest = LargestCount)
    {
        var installed = index.In(PackageLocation.AddonPackages).ToList();
        var looks = installed.Where(r => look(r).IsLook).ToList();
        var installedNames = installed.Where(r => r.FullName is not null).Select(r => r.FullName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var archivedNames = index.In(PackageLocation.Archive).Where(r => r.FullName is not null).Select(r => r.FullName!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var graph = new DependencyGraph(index);
        var missing = graph.MissingReport();
        var restorable = missing
            .Select(m => m.AvailableElsewhere)
            .Where(r => r is { Location: PackageLocation.Archive })
            .Select(r => r!)
            .DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new LibraryReport(
            LibraryTotals.From(index),
            Total(index.In(PackageLocation.Inbox)),
            Total(looks),
            Total(installed.Except(looks)),
            installed.Count(r => r.Unreadable),
            archivedNames.Count,
            archivedNames.Count(n => !installedNames.Contains(n)),
            installed.OrderByDescending(r => r.Size).ThenBy(r => r.FullName, StringComparer.OrdinalIgnoreCase).Take(largest).ToList(),
            missing.Count,
            missing.SelectMany(m => m.NeededBy).Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            restorable);
    }

    private static LocationTotal Total(IEnumerable<IndexRecord> records)
    {
        int count = 0;
        long size = 0;
        foreach (var record in records)
        {
            count++;
            size += record.Size;
        }
        return new LocationTotal(count, size);
    }
}
