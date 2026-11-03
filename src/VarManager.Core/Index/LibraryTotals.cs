namespace VarManager.Core.Index;

/// <summary>File count and size of one location.</summary>
public readonly record struct LocationTotal(int Count, long Size);

/// <summary>Package count and size of AddonPackages and of the archive, for the status bar.</summary>
public sealed record LibraryTotals(LocationTotal AddonPackages, LocationTotal Archive)
{
    public static readonly LibraryTotals Empty = new(default, default);

    /// <summary>Every .var file in the index counts, unreadable ones included: they take up space too.</summary>
    public static LibraryTotals From(PackageIndex index) =>
        new(Total(index, PackageLocation.AddonPackages), Total(index, PackageLocation.Archive));

    private static LocationTotal Total(PackageIndex index, PackageLocation location)
    {
        int count = 0;
        long size = 0;
        foreach (var record in index.In(location))
        {
            count++;
            size += record.Size;
        }
        return new LocationTotal(count, size);
    }
}
