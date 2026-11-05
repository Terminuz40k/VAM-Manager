using VarManager.Core.Shared;

namespace VarManager.Core.Index;

/// <summary>A dependency reference from meta.json and what it resolves to among installed packages.</summary>
public sealed record ResolvedDependency(string Reference, IndexRecord? Target)
{
    public bool IsMissing => Target is null;
}

/// <summary>A reference nothing installed satisfies, the installed packages that need it, and an archive or inbox copy if one would.</summary>
public sealed record MissingDependency(string Reference, IReadOnlyList<IndexRecord> NeededBy, IndexRecord? AvailableElsewhere);

/// <summary>
/// Dependency queries over the enabled packages: the readable ones in AddonPackages, which is
/// what VaM loads. References resolve the way VaM does (exact version, .latest = newest,
/// .minN = newest at or above N). Built once per index; cycles are handled.
/// </summary>
public sealed class DependencyGraph
{
    private readonly PackageIndex _index;
    private readonly Dictionary<string, List<(PackageName Name, IndexRecord Record)>> _installedById = new(PackageName.Comparer);
    private readonly Dictionary<string, List<(PackageName Name, IndexRecord Record)>> _elsewhereById = new(PackageName.Comparer);
    private readonly Dictionary<string, IReadOnlyList<ResolvedDependency>> _direct = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<IndexRecord>> _usedBy = new(StringComparer.OrdinalIgnoreCase);

    public DependencyGraph(PackageIndex index)
    {
        _index = index;
        foreach (var record in index.Records)
        {
            if (record.Name is not { } name)
                continue;
            // An unreadable file in AddonPackages satisfies nothing, and it isn't a copy elsewhere either.
            if (record.Location == PackageLocation.AddonPackages && record.Unreadable)
                continue;
            var map = record.Location == PackageLocation.AddonPackages ? _installedById : _elsewhereById;
            if (!map.TryGetValue(name.PackageId, out var list))
                map[name.PackageId] = list = [];
            list.Add((name, record));
        }

        foreach (var record in Installed)
        {
            var resolved = record.Dependencies.Select(r => new ResolvedDependency(r, Resolve(r))).ToList();
            _direct[record.Path] = resolved;
            foreach (var target in resolved.Select(d => d.Target).OfType<IndexRecord>().DistinctBy(t => t.Path))
            {
                if (!_usedBy.TryGetValue(target.Path, out var users))
                    _usedBy[target.Path] = users = [];
                users.Add(record);
            }
        }
    }

    /// <summary>Readable packages in AddonPackages.</summary>
    public IEnumerable<IndexRecord> Installed => _installedById.Values.SelectMany(l => l).Select(x => x.Record);

    /// <summary>The installed package a reference resolves to, or null when nothing installed satisfies it.</summary>
    public IndexRecord? Resolve(string reference) => ResolveIn(_installedById, reference);

    /// <summary>A copy in the archive or inbox that would satisfy the reference (for restore).</summary>
    public IndexRecord? ResolveElsewhere(string reference) => ResolveIn(_elsewhereById, reference);

    /// <summary>The package's own (direct) references and what each resolves to.</summary>
    public IReadOnlyList<ResolvedDependency> DirectDependencies(IndexRecord record) =>
        _direct.TryGetValue(record.Path, out var deps)
            ? deps
            : record.Dependencies.Select(r => new ResolvedDependency(r, Resolve(r))).ToList();

    /// <summary>
    /// References this package needs that nothing installed satisfies: its own meta.json references
    /// at any depth (VaM marks a package red for these), each once.
    /// </summary>
    public IReadOnlyList<string> MissingDependencies(IndexRecord record) =>
        record.AllDependencies.Where(r => Resolve(r) is null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Installed packages that reference this one directly.</summary>
    public IReadOnlyList<IndexRecord> UsedBy(IndexRecord record) =>
        _usedBy.TryGetValue(record.Path, out var users) ? users : [];

    /// <summary>Every installed package that needs this one, directly or through others.</summary>
    public IReadOnlyList<IndexRecord> UsedByTransitively(IndexRecord record) =>
        Walk(record, UsedBy);

    /// <summary>
    /// Every installed package this one needs, following each package's own references through
    /// the installed set. Cycles are visited once; the package itself is not included.
    /// </summary>
    public IReadOnlyList<IndexRecord> TransitiveDependencies(IndexRecord record) =>
        Walk(record, r => DirectDependencies(r).Select(d => d.Target).OfType<IndexRecord>().ToList());

    /// <summary>
    /// Library-wide: every reference that installed packages need but nothing installed satisfies,
    /// most-needed first, with an archive or inbox copy that would satisfy it if there is one.
    /// </summary>
    public IReadOnlyList<MissingDependency> MissingReport()
    {
        var needed = new Dictionary<string, (Dictionary<string, int> Spellings, List<IndexRecord> By)>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in Installed)
        {
            foreach (var reference in MissingDependencies(record))
            {
                var key = Canonical(reference);
                if (!needed.TryGetValue(key, out var entry))
                    needed[key] = entry = (new Dictionary<string, int>(StringComparer.Ordinal), []);
                entry.Spellings[key] = entry.Spellings.GetValueOrDefault(key) + 1;
                entry.By.Add(record);
            }
        }
        // Packages spell a name in different cases; the report shows the most common spelling (ties
        // alphabetically), so it doesn't change with the order the scan read the packages in.
        return needed.Values
            .Select(e => (Display: e.Spellings.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key, e.By))
            .Select(e => new MissingDependency(e.Display, e.By, ResolveElsewhere(e.Display)))
            .OrderByDescending(m => m.NeededBy.Count)
            .ThenBy(m => m.Reference, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IndexRecord? ResolveIn(Dictionary<string, List<(PackageName Name, IndexRecord Record)>> map, string reference)
    {
        if (!PackageReference.TryParse(reference, out var parsed, out _))
            return null;
        if (!map.TryGetValue(parsed.PackageId, out var candidates))
            return null;
        return parsed.TryResolve(candidates.Select(c => c.Name), out var name)
            ? candidates.First(c => c.Name.Equals(name)).Record
            : null;
    }

    private static string Canonical(string reference) =>
        PackageReference.TryParse(reference, out var parsed, out _) ? parsed.ToString() : reference.Trim();

    private static IReadOnlyList<IndexRecord> Walk(IndexRecord start, Func<IndexRecord, IReadOnlyList<IndexRecord>> next)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start.Path };
        var result = new List<IndexRecord>();
        var queue = new Queue<IndexRecord>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            foreach (var n in next(queue.Dequeue()))
            {
                if (seen.Add(n.Path))
                {
                    result.Add(n);
                    queue.Enqueue(n);
                }
            }
        }
        return result;
    }
}
