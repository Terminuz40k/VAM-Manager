using VarManager.Core.Index;

namespace VarManager.Core.Debloat;

public enum MatchStatus
{
    /// <summary>Every file has a byte-identical copy in one other installed package.</summary>
    Matched,
    /// <summary>Some files have copies elsewhere, but not all in one package (often a changed .vaj).</summary>
    Modified,
    /// <summary>No file has a copy in another installed package.</summary>
    Unmatched,
}

/// <summary>
/// How one bundled item compares with the installed packages (D12-2). For a matched item,
/// <see cref="FileMap"/> gives each of its files the entry in <see cref="Target"/> with the same bytes.
/// </summary>
public sealed record ItemMatch(AssetItem Item, MatchStatus Status, IndexRecord? Target, IReadOnlyDictionary<string, string> FileMap, long Size)
{
    /// <summary>"Creator.Package.12:/Custom/Hair/.../Bob.vam", the reference that replaces SELF:/ for a file.</summary>
    public string? TargetReference(string file) =>
        Target?.FullName is { } name && FileMap.TryGetValue(file, out var entry) ? $"{name}:/{entry}" : null;
}

/// <summary>
/// Finds byte-identical copies of a look's bundled items in other installed packages (D12-2).
/// Matching goes by SHA-256, never by path, so renamed and moved copies are found. Only same-size
/// entries are hashed, and hashes are cached. An item is matched only when one package holds all of
/// its files, laid out so VaM finds them: the .vam, .vab and .vaj (or .vmi and .vmb) that sit
/// together under one name must sit together under one name in the target too. A morph only matches
/// a morph for the same figure: VaM lists morphs per figure, so a male morph pointed at a female file
/// would be lost, even when the bytes are the same. Targets should be
/// the original asset packages, not other looks: two looks that bundle the same file would otherwise
/// each delete their copy and point at the other's, so the app only lets non-looks be targets.
/// </summary>
public sealed class AssetMatcher
{
    private readonly AssetHashCache _cache;

    public AssetMatcher(AssetHashCache cache)
    {
        _cache = cache;
    }

    /// <param name="canBeTarget">Which installed packages may be repointed to; the app passes "not a look".</param>
    /// <param name="location">
    /// Where to look for originals: AddonPackages for de-bloat, or the archive to tell the user an
    /// original they don't have installed is archived (R1-4). Only installed originals are ever repointed to.
    /// </param>
    public IReadOnlyList<ItemMatch> Match(IndexRecord look, PackageIndex index, Func<IndexRecord, bool>? canBeTarget = null, CancellationToken cancellationToken = default,
        PackageLocation location = PackageLocation.AddonPackages)
    {
        var lookEntries = _cache.Entries(look).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        var items = AssetGrouper.Group(lookEntries.Keys);
        if (items.Count == 0)
            return [];

        // Other readable packages there; never another version of the look itself.
        var candidates = index.In(location)
            .Where(r => !r.Unreadable && r.Path != look.Path && !string.Equals(r.PackageId, look.PackageId, StringComparison.OrdinalIgnoreCase))
            .Where(r => canBeTarget?.Invoke(r) ?? true)
            .ToList();
        var sizes = items.SelectMany(i => i.Files).Select(f => lookEntries[f].Size).ToHashSet();
        var bySize = new Dictionary<long, List<(IndexRecord Package, string Entry)>>();
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<AssetEntry> entries;
            try
            {
                entries = _cache.Entries(candidate);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries.Where(e => sizes.Contains(e.Size)))
            {
                if (!bySize.TryGetValue(entry.Size, out var list))
                    bySize[entry.Size] = list = [];
                list.Add((candidate, entry.Path));
            }
        }

        var results = new List<ItemMatch>();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(MatchItem(look, item, lookEntries, bySize));
        }
        _cache.Save();
        return results;
    }

    /// <summary>
    /// For many looks at once (D14-8): how many of each look's bundled items have an identical original
    /// installed, as <see cref="Match"/> would find them. The installed packages are listed once, and an
    /// item is only hashed when one package holds a same-size entry for every one of its files.
    /// </summary>
    public IReadOnlyDictionary<string, int> CountMatches(
        IReadOnlyList<IndexRecord> looks,
        PackageIndex index,
        Func<IndexRecord, bool>? canBeTarget = null,
        CancellationToken cancellationToken = default)
    {
        var bySize = new Dictionary<long, List<(IndexRecord Package, string Entry)>>();
        foreach (var candidate in index.In(PackageLocation.AddonPackages).Where(r => !r.Unreadable).Where(r => canBeTarget?.Invoke(r) ?? true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<AssetEntry> entries;
            try
            {
                entries = _cache.Entries(candidate);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (!bySize.TryGetValue(entry.Size, out var list))
                    bySize[entry.Size] = list = [];
                list.Add((candidate, entry.Path));
            }
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var look in looks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<string, AssetEntry> lookEntries;
            try
            {
                lookEntries = _cache.Entries(look).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }
            bool Other(IndexRecord p) => p.Path != look.Path && !string.Equals(p.PackageId, look.PackageId, StringComparison.OrdinalIgnoreCase);
            var count = 0;
            foreach (var item in AssetGrouper.Group(lookEntries.Keys))
            {
                // Only a package with a same-size entry for every file can hold the whole item.
                HashSet<IndexRecord>? possible = null;
                foreach (var file in item.Files)
                {
                    var holders = bySize.TryGetValue(lookEntries[file].Size, out var same)
                        ? same.Select(s => s.Package).Where(Other).ToHashSet()
                        : [];
                    if (possible is null)
                        possible = holders;
                    else
                        possible.IntersectWith(holders);
                    if (possible.Count == 0)
                        break;
                }
                if (possible is not { Count: > 0 })
                    continue;
                var narrowed = item.Files.Select(f => lookEntries[f].Size).Distinct()
                    .ToDictionary(s => s, s => bySize[s].Where(e => possible.Contains(e.Package)).ToList());
                try
                {
                    if (MatchItem(look, item, lookEntries, narrowed).Status == MatchStatus.Matched)
                        count++;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    // The look can't be read now; it counts what it could.
                }
            }
            counts[look.Path] = count;
        }
        _cache.Save();
        return counts;
    }

    private ItemMatch MatchItem(IndexRecord look, AssetItem item, Dictionary<string, AssetEntry> lookEntries, Dictionary<long, List<(IndexRecord Package, string Entry)>> bySize)
    {
        var size = item.Files.Sum(f => lookEntries[f].Size);
        // For each file: the identical entries, by package.
        var copies = new Dictionary<string, Dictionary<IndexRecord, List<string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in item.Files)
        {
            var found = new Dictionary<IndexRecord, List<string>>();
            if (bySize.TryGetValue(lookEntries[file].Size, out var sameSize))
            {
                var hash = _cache.Hash(look, file);
                foreach (var (package, entry) in sameSize)
                {
                    if (item.Kind == AssetKind.Morph && AssetGrouper.MorphFigure(entry) != AssetGrouper.MorphFigure(file))
                        continue;
                    if (string.Equals(SafeHash(package, entry), hash, StringComparison.Ordinal))
                    {
                        if (!found.TryGetValue(package, out var list))
                            found[package] = list = [];
                        list.Add(entry);
                    }
                }
            }
            copies[file] = found;
        }

        var packages = copies.Values.SelectMany(c => c.Keys).Distinct().ToList();
        if (packages.Count == 0)
            return new ItemMatch(item, MatchStatus.Unmatched, null, new Dictionary<string, string>(), size);

        var best = packages
            .Select(p => (Package: p, Map: Layout(item, p, copies)))
            .Where(c => c.Map is not null)
            .OrderByDescending(c => c.Map!.Count(m => string.Equals(m.Key, m.Value, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(c => c.Package.PackageId, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(c => c.Package.Version)
            .FirstOrDefault();
        return best.Map is null
            ? new ItemMatch(item, MatchStatus.Modified, null, new Dictionary<string, string>(), size)
            : new ItemMatch(item, MatchStatus.Matched, best.Package, best.Map, size);
    }

    /// <summary>
    /// A file map for the item into one package, or null when a file has no copy there, or the files
    /// that sit together under the main file's name don't sit together under one name there. When the
    /// package holds several copies, the one at the item's own path is taken first.
    /// </summary>
    private static Dictionary<string, string>? Layout(AssetItem item, IndexRecord package, Dictionary<string, Dictionary<IndexRecord, List<string>>> copies)
    {
        if (item.Files.Any(f => !copies[f].ContainsKey(package)))
            return null;
        var main = item.Key;
        foreach (var targetMain in copies[main][package].OrderByDescending(e => string.Equals(e, main, StringComparison.OrdinalIgnoreCase)))
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [main] = targetMain };
            var ok = true;
            foreach (var file in item.Files.Where(f => f != main))
            {
                var options = copies[file][package];
                string? pick;
                if (SameSlot(file, main))
                    pick = options.FirstOrDefault(o => SameSlot(o, targetMain) && Ext(o) == Ext(file));
                else
                    pick = options.FirstOrDefault(o => string.Equals(o, file, StringComparison.OrdinalIgnoreCase)) ?? options[0];
                if (pick is null)
                {
                    ok = false;
                    break;
                }
                map[file] = pick;
            }
            if (ok)
                return map;
        }
        return null;
    }

    /// <summary>Same folder and same name without extension: the files VaM loads together.</summary>
    private static bool SameSlot(string a, string b) =>
        string.Equals(a[..Math.Max(0, a.LastIndexOf('.'))], b[..Math.Max(0, b.LastIndexOf('.'))], StringComparison.OrdinalIgnoreCase);

    private static string Ext(string path) => Path.GetExtension(path).ToLowerInvariant();

    private string? SafeHash(IndexRecord package, string entry)
    {
        try
        {
            return _cache.Hash(package, entry);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
