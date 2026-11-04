using VarManager.Core.Index;

namespace VarManager.Core.Archive;

/// <summary>
/// The packages a bulk Disable or Enable works on (D8-2): every package of a creator, tag or
/// collection, as picked by the caller on the Creator.Package id.
/// </summary>
public static class BulkSelection
{
    /// <summary>The installed files of the picked packages: what Disable takes out.</summary>
    public static IReadOnlyList<IndexRecord> Installed(PackageIndex index, Func<IndexRecord, bool> pick) =>
        index.Records.Where(r => r.Location == PackageLocation.AddonPackages && pick(r)).ToList();

    /// <summary>
    /// One archive file per picked full name that isn't installed: what Enable puts back. The main
    /// copy is preferred over a re-upload; Enable itself swaps in the file a Disable recorded.
    /// </summary>
    public static IReadOnlyList<IndexRecord> Enableable(PackageIndex index, Func<IndexRecord, bool> pick)
    {
        var installed = index.Records
            .Where(r => r.Location == PackageLocation.AddonPackages && r.FullName is not null)
            .Select(r => r.FullName!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return index.Records
            .Where(r => r.Location == PackageLocation.Archive && r.FullName is not null && !installed.Contains(r.FullName) && pick(r))
            .GroupBy(r => r.FullName!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(r => r.IsReupload).First())
            .ToList();
    }

    public static Func<IndexRecord, bool> ByCreator(string creator) =>
        r => string.Equals(r.Creator, creator, StringComparison.OrdinalIgnoreCase);

    public static Func<IndexRecord, bool> ByPackageIds(IEnumerable<string> packageIds)
    {
        var ids = packageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return r => r.PackageId is { } id && ids.Contains(id);
    }
}
