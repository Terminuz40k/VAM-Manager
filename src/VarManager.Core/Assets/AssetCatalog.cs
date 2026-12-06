using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Shared;

namespace VarManager.Core.Assets;

/// <summary>
/// One installed hair or clothing item (D15-2): the item, the package version it comes from (the
/// newest installed one), and the other installed packages whose scenes or presets use it.
/// </summary>
/// <param name="InLook">The item is bundled in a look rather than shipped in an asset package.</param>
/// <param name="UsedBy">Other installed packages that use it, one per package (newest installed version), by name.</param>
public sealed record AssetEntry(WearableItem Item, IndexRecord Package, bool InLook, IReadOnlyList<IndexRecord> UsedBy)
{
    public bool IsUnused => UsedBy.Count == 0;

    /// <summary>The item's creator as its .vam gives it, else the package's creator.</summary>
    public string Creator => Item.Creator ?? Package.Creator ?? "";

    /// <summary>"Creator.Package|Custom/Hair/.../Bob.vam", the same for every version of the package.</summary>
    public string Key => AssetCatalog.Key(Package.PackageId ?? Package.Path, Item.Path);
}

/// <summary>
/// Every hair and clothing item in AddonPackages and who uses it (D15-2), built from the index alone.
/// A use names a package and a path: "Creator.Package.12:/path", ".latest:" or ".minN:", or
/// "SELF:/path" for the package itself. Uses match an item by package and path whatever the version,
/// as an item keeps its path from one version to the next. Plain paths are loose files, not packages,
/// and are left out. A package using its own items (a hair pack's demo scene) doesn't count as a use.
/// </summary>
public static class AssetCatalog
{
    private const string Self = "SELF:/";

    public static IReadOnlyList<AssetEntry> Build(PackageIndex index, Func<IndexRecord, bool>? isLook = null)
    {
        // The newest installed version of each package, as the Library shows it (D14-1).
        var installed = index.In(PackageLocation.AddonPackages)
            .Where(r => r.PackageId is not null && r.Content is not null)
            .GroupBy(r => r.PackageId!, PackageName.Comparer)
            .Select(g => g.OrderByDescending(r => r.Version ?? -1).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).First())
            .ToList();

        var users = new Dictionary<string, List<IndexRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in installed)
        {
            foreach (var use in record.Content!.WearableUses ?? [])
            {
                if (Target(use, record) is not { } target || PackageName.Comparer.Equals(target.PackageId, record.PackageId))
                    continue;
                var key = Key(target.PackageId, target.Path);
                if (!users.TryGetValue(key, out var list))
                    users[key] = list = [];
                if (!list.Any(r => PackageName.Comparer.Equals(r.PackageId, record.PackageId)))
                    list.Add(record);
            }
        }

        var entries = new List<AssetEntry>();
        foreach (var record in installed)
        {
            var look = isLook?.Invoke(record) ?? false;
            foreach (var item in record.Content!.Wearables ?? [])
            {
                var used = users.TryGetValue(Key(record.PackageId!, item.Path), out var list)
                    ? list.OrderBy(r => r.FullName, StringComparer.OrdinalIgnoreCase).ToList()
                    : [];
                entries.Add(new AssetEntry(item, record, look, used));
            }
        }
        return entries;
    }

    /// <summary>The key of an item: its package id and path, case-insensitive, with "/" separators.</summary>
    public static string Key(string packageId, string path) => packageId + "|" + Normalize(path);

    /// <summary>The package id and path a use points at; null for a plain path or a reference that doesn't parse.</summary>
    public static (string PackageId, string Path)? Target(string use, IndexRecord user)
    {
        if (use.StartsWith(Self, StringComparison.OrdinalIgnoreCase))
            return user.PackageId is { } own ? (own, use[Self.Length..]) : null;
        var colon = use.IndexOf(":/", StringComparison.Ordinal);
        if (colon <= 0 || !PackageReference.TryParse(use[..colon], out var reference, out _))
            return null;
        return (reference.PackageId, use[(colon + 2)..]);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
