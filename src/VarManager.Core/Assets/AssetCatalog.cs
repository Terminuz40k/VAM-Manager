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
/// <param name="UsedByOwn">Your own scenes and presets (loose files in Saves and Custom) that use it, by path (D15-5).</param>
public sealed record AssetEntry(WearableItem Item, IndexRecord Package, bool InLook, IReadOnlyList<IndexRecord> UsedBy, IReadOnlyList<string>? UsedByOwn = null)
{
    public IReadOnlyList<string> OwnUses => UsedByOwn ?? [];

    /// <summary>Packages and own files that use it.</summary>
    public int UseCount => UsedBy.Count + OwnUses.Count;

    public bool IsUnused => UseCount == 0;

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
/// Your own loose scenes and presets count too, when their uses are given (D15-5).
/// </summary>
public static class AssetCatalog
{
    private const string Self = "SELF:/";

    /// <param name="ownUses">Each of your own files and the items it uses ("Creator.Package.N:/path").</param>
    public static IReadOnlyList<AssetEntry> Build(PackageIndex index, Func<IndexRecord, bool>? isLook = null, IEnumerable<(string File, IReadOnlyList<string> Uses)>? ownUses = null)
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
                if (Target(use, record.PackageId) is not { } target || PackageName.Comparer.Equals(target.PackageId, record.PackageId))
                    continue;
                var key = Key(target.PackageId, target.Path);
                if (!users.TryGetValue(key, out var list))
                    users[key] = list = [];
                if (!list.Any(r => PackageName.Comparer.Equals(r.PackageId, record.PackageId)))
                    list.Add(record);
            }
        }

        var own = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, uses) in ownUses ?? [])
        {
            foreach (var use in uses)
            {
                if (Target(use, null) is not { } target)
                    continue;
                var key = Key(target.PackageId, target.Path);
                if (!own.TryGetValue(key, out var files))
                    own[key] = files = [];
                if (!files.Contains(file, StringComparer.OrdinalIgnoreCase))
                    files.Add(file);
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
                var ownFiles = own.TryGetValue(Key(record.PackageId!, item.Path), out var files)
                    ? files.Order(StringComparer.OrdinalIgnoreCase).ToList()
                    : null;
                entries.Add(new AssetEntry(item, record, look, used, ownFiles));
            }
        }
        return entries;
    }

    /// <summary>
    /// Asset packages with nothing used (D15-6): not looks, every hair and clothing item unused, and
    /// no installed package lists any installed version of it as a dependency. One record per
    /// package, the newest installed version, by name.
    /// </summary>
    public static IReadOnlyList<IndexRecord> UnusedPackages(IReadOnlyList<AssetEntry> entries, PackageIndex index)
    {
        var graph = new DependencyGraph(index);
        return entries
            .GroupBy(e => e.Package.Path, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.All(e => !e.InLook && e.IsUnused))
            .Select(g => g.First().Package)
            .Where(p => Installed(index, p).All(r => graph.UsedBy(r).Count == 0))
            .OrderBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Every installed version of the package: Disable takes them all out.</summary>
    public static IReadOnlyList<IndexRecord> Installed(PackageIndex index, IndexRecord package) =>
        package.PackageId is { } id
            ? index.ByPackageId(id).Where(r => r.Location == PackageLocation.AddonPackages).ToList()
            : [package];

    /// <summary>The key of an item: its package id and path, case-insensitive, with "/" separators.</summary>
    public static string Key(string packageId, string path) => packageId + "|" + Normalize(path);

    /// <summary>
    /// The package id and path a use points at; null for a plain path or a reference that doesn't
    /// parse. "SELF:/" points at <paramref name="selfPackageId"/>, the package the use is in.
    /// </summary>
    public static (string PackageId, string Path)? Target(string use, string? selfPackageId)
    {
        if (use.StartsWith(Self, StringComparison.OrdinalIgnoreCase))
            return selfPackageId is { } own ? (own, use[Self.Length..]) : null;
        var colon = use.IndexOf(":/", StringComparison.Ordinal);
        if (colon <= 0 || !PackageReference.TryParse(use[..colon], out var reference, out _))
            return null;
        return (reference.PackageId, use[(colon + 2)..]);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
