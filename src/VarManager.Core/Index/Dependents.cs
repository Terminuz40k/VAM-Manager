using VarManager.Core.OwnContent;

namespace VarManager.Core.Index;

/// <summary>What kind of thing uses a package (D18-6), in the order the detail pane lists them.</summary>
public enum DependentKind
{
    Look,
    Scene,
    Package,
    OwnContent,
}

/// <summary>One user of a package: another package, or one of your own files in Saves or Custom.</summary>
public sealed record Dependent(DependentKind Kind, IndexRecord? Package, string? File)
{
    /// <summary>"Creator.Package.12", or the own file's name.</summary>
    public string Name => Package is not null
        ? Package.FullName ?? System.IO.Path.GetFileName(Package.Path)
        : System.IO.Path.GetFileName(File ?? "");
}

/// <summary>
/// Who uses each package (D18-6): the packages that reference it directly in meta.json, split
/// into looks, scenes and other packages, and your own scenes and presets (D9-1). References
/// resolve through <see cref="DependencyGraph"/>, so <c>.latest</c>, <c>.minN</c> and exact
/// versions pick the same target the dependency graph does.
/// <para>
/// Built once per index load or refresh. The installed view uses the library's graph; the view
/// that includes archived and kept packages is built on first use, by resolving as if each
/// package stored in the archive or Keep folder (one copy per full name, installed first) were
/// installed. Counts are keyed by full name, so duplicate copies share them.
/// </para>
/// </summary>
public sealed class DependentsIndex
{
    public static readonly DependentsIndex Empty = new(new PackageIndex());

    private readonly Dictionary<string, List<Dependent>> _installed;
    private readonly Lazy<Dictionary<string, List<Dependent>>> _withStored;

    /// <param name="graph">The library's graph over <paramref name="index"/>; built here when null.</param>
    /// <param name="own">Your own content; null counts no own files.</param>
    /// <param name="isLook">Whether a package is a look; null counts none as looks.</param>
    public DependentsIndex(PackageIndex index, DependencyGraph? graph = null, OwnContentIndex? own = null, Func<IndexRecord, bool>? isLook = null)
    {
        isLook ??= _ => false;
        var ownFiles = own?.WithReferences.ToList() ?? [];
        _installed = Build(graph ?? new DependencyGraph(index), r => r, ownFiles, isLook);
        _withStored = new Lazy<Dictionary<string, List<Dependent>>>(() => BuildWithStored(index, ownFiles, isLook));
    }

    /// <summary>How many packages and own files use this package directly.</summary>
    public int Count(IndexRecord target, bool includeStored) =>
        Map(includeStored).TryGetValue(Key(target), out var list) ? list.Count : 0;

    /// <summary>The users of this package: looks, then scenes, other packages and own files, each by name.</summary>
    public IReadOnlyList<Dependent> For(IndexRecord target, bool includeStored) =>
        Map(includeStored).TryGetValue(Key(target), out var list) ? list : [];

    private Dictionary<string, List<Dependent>> Map(bool includeStored) => includeStored ? _withStored.Value : _installed;

    private static string Key(IndexRecord record) => record.FullName ?? record.Path;

    /// <summary>
    /// Every installed package plus one copy of each package stored only in the archive or Keep
    /// folder (the kept copy first, then the main archive copy; re-uploads and the inbox don't
    /// count), resolved by a graph that sees them all as installed.
    /// </summary>
    private static Dictionary<string, List<Dependent>> BuildWithStored(PackageIndex index, List<OwnContentFile> own, Func<IndexRecord, bool> isLook)
    {
        var originals = new Dictionary<string, IndexRecord>(StringComparer.OrdinalIgnoreCase);
        var records = new List<IndexRecord>();
        foreach (var group in index.Records
                     .Where(r => r.Location != PackageLocation.Inbox && !r.IsReupload)
                     .GroupBy(Key, StringComparer.OrdinalIgnoreCase))
        {
            // An unreadable file satisfies nothing: a readable stored copy stands in for an unreadable installed one.
            var readable = group.Where(r => !r.Unreadable).ToList();
            var installed = readable.Where(r => r.Location == PackageLocation.AddonPackages).ToList();
            var chosen = installed.Count > 0 ? installed
                : readable.Count > 0 ? [readable.OrderBy(r => r.Location == PackageLocation.Keep ? 0 : 1).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).First()]
                : [];
            foreach (var record in chosen)
            {
                originals[record.Path] = record;
                records.Add(record.Location == PackageLocation.AddonPackages ? record : record with { Location = PackageLocation.AddonPackages });
            }
        }
        var graph = new DependencyGraph(new PackageIndex(records));
        return Build(graph, r => originals.GetValueOrDefault(r.Path, r), own, isLook);
    }

    private static Dictionary<string, List<Dependent>> Build(
        DependencyGraph graph, Func<IndexRecord, IndexRecord> original, List<OwnContentFile> own, Func<IndexRecord, bool> isLook)
    {
        var map = new Dictionary<string, List<Dependent>>(StringComparer.OrdinalIgnoreCase);
        // One entry per user and target: two copies of one full name, or two references that
        // resolve to the same package, still count once.
        var seen = new HashSet<(string Target, string User)>(PairComparer.Instance);

        void Add(string target, string user, Dependent dependent)
        {
            if (!seen.Add((target, user)))
                return;
            if (!map.TryGetValue(target, out var list))
                map[target] = list = [];
            list.Add(dependent);
        }

        foreach (var resolved in graph.Installed)
        {
            var user = original(resolved);
            var kind = isLook(user) ? DependentKind.Look
                : user.Content is { Scenes.Count: > 0 } ? DependentKind.Scene
                : DependentKind.Package;
            var userKey = Key(user);
            foreach (var dependency in graph.DirectDependencies(resolved))
            {
                if (dependency.Target is not { } target)
                    continue;
                var targetKey = Key(target);
                // A package that names itself doesn't use itself.
                if (StringComparer.OrdinalIgnoreCase.Equals(targetKey, userKey))
                    continue;
                Add(targetKey, userKey, new Dependent(kind, user, null));
            }
        }
        foreach (var file in own)
        {
            foreach (var reference in file.References)
            {
                if (graph.Resolve(reference) is { } target)
                    Add(Key(target), "\u0001" + file.Path, new Dependent(DependentKind.OwnContent, null, file.Path));
            }
        }
        foreach (var list in map.Values)
            list.Sort(Compare);
        return map;
    }

    private static int Compare(Dependent a, Dependent b)
    {
        var byKind = a.Kind.CompareTo(b.Kind);
        if (byKind != 0)
            return byKind;
        var byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        return byName != 0 ? byName : StringComparer.OrdinalIgnoreCase.Compare(a.Package?.Path ?? a.File, b.Package?.Path ?? b.File);
    }

    private sealed class PairComparer : IEqualityComparer<(string Target, string User)>
    {
        public static readonly PairComparer Instance = new();

        public bool Equals((string Target, string User) x, (string Target, string User) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Target, y.Target) && StringComparer.OrdinalIgnoreCase.Equals(x.User, y.User);

        public int GetHashCode((string Target, string User) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Target), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.User));
    }
}
