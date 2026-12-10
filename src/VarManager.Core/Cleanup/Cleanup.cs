using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Shared;

namespace VarManager.Core.Cleanup;

/// <summary>A package the Cleanup section lists, its size, and why it is listed.</summary>
public sealed record CleanupItem(IndexRecord Record, string Reason)
{
    public long Size => Record.Size;
}

/// <summary>
/// One full name installed more than once (D9-4): every copy, deepest folder first, and the one to
/// keep. Packages you sorted into subfolders are the ones you chose to keep, while new downloads
/// land at the top, so the deepest copy is kept. When two or more copies share the deepest folder
/// level, <see cref="Keep"/> is null until you pick one (<see cref="WithKeep"/>).
/// </summary>
public sealed record DuplicateGroup(string FullName, IReadOnlyList<IndexRecord> Copies, IndexRecord? Keep)
{
    /// <summary>True while the copy to keep is yours to pick: nothing is removed until then.</summary>
    public bool NeedsChoice => Keep is null;

    /// <summary>The copies that go; none while <see cref="NeedsChoice"/>.</summary>
    public IReadOnlyList<IndexRecord> Extras => Keep is null ? [] : Copies.Where(c => c != Keep).ToList();

    /// <summary>The space the extras take.</summary>
    public long ExtraSize => Extras.Sum(e => e.Size);

    /// <summary>True when every copy has the same size and a known, equal SHA-256.</summary>
    public bool KnownIdentical =>
        Copies.All(c => c.Size == Copies[0].Size && c.Sha256 is not null && string.Equals(c.Sha256, Copies[0].Sha256, StringComparison.OrdinalIgnoreCase));

    /// <summary>The same group keeping <paramref name="copy"/>, which must be one of <see cref="Copies"/>.</summary>
    public DuplicateGroup WithKeep(IndexRecord copy) =>
        Copies.Contains(copy) ? this with { Keep = copy } : throw new ArgumentException("Not a copy of this duplicate.", nameof(copy));
}

/// <summary>
/// What can leave AddonPackages (D9): packages nothing uses, old versions nothing pins, and duplicates. Everything here only reads the index
/// and your own content; staging Disable for the results is the Cleanup section's job (D9-5).
/// </summary>
public sealed class CleanupAnalyzer
{
    private readonly PackageIndex _index;
    private readonly DependencyGraph _graph;
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);

    public CleanupAnalyzer(PackageIndex index, OwnContentIndex? own = null)
    {
        _index = index;
        _graph = new DependencyGraph(index);
        foreach (var user in _graph.Installed)
        {
            foreach (var reference in user.AllDependencies)
            {
                Pin(reference);
                if (_graph.Resolve(reference) is { } target && !string.Equals(target.Path, user.Path, StringComparison.OrdinalIgnoreCase))
                    _used.Add(Key(target));
            }
        }
        foreach (var file in own?.WithReferences ?? [])
        {
            foreach (var reference in file.References)
            {
                Pin(reference);
                if (_graph.Resolve(reference) is { } target)
                    _used.Add(Key(target));
            }
        }
    }

    /// <summary>
    /// True when an installed package or one of your own files resolves a reference to it. Two
    /// copies of one full name count together: which copy a reference picks is arbitrary, and
    /// duplicates are listed on their own (D9-4).
    /// </summary>
    public bool IsUsed(IndexRecord record) => _used.Contains(Key(record));

    private static string Key(IndexRecord record) => record.FullName ?? record.Path;

    /// <summary>
    /// Duplicates (D9-4): every full name installed more than once, with every path. The copy to
    /// keep is the one in the most subfolders; a tie at that depth is left for you to pick, and
    /// those groups come first. Then most space to free first.
    /// </summary>
    public IReadOnlyList<DuplicateGroup> Duplicates() => DuplicatesIn(_index);

    /// <summary>
    /// <see cref="Duplicates()"/> without building the analyzer: duplicates need only the index, so the
    /// health check's per-package problems (U2-2's Needs review card) skip the dependency walk.
    /// </summary>
    public static IReadOnlyList<DuplicateGroup> DuplicatesIn(PackageIndex index) =>
        index.Records
            .Where(r => r.Location == PackageLocation.AddonPackages && r.FullName is not null)
            .GroupBy(r => r.FullName!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g =>
            {
                var copies = g.OrderByDescending(Depth).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
                var tied = Depth(copies[1]) == Depth(copies[0]);
                return new DuplicateGroup(copies[0].FullName!, copies, tied ? null : copies[0]);
            })
            .OrderByDescending(d => d.NeedsChoice)
            .ThenByDescending(d => d.ExtraSize)
            .ThenBy(d => d.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static int Depth(IndexRecord record) =>
        record.Path.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar);

    /// <summary>Remembers "Creator.Package.12" for an exact reference; latest and minN pin nothing.</summary>
    private void Pin(string reference)
    {
        if (PackageReference.TryParse(reference, out var parsed, out _) && parsed.Kind == ReferenceKind.Exact)
            _pinned.Add(parsed.ToString());
    }

    /// <summary>True when an installed package or one of your own files references exactly this version.</summary>
    public bool IsPinned(IndexRecord record) => record.FullName is not null && _pinned.Contains(record.FullName);

    /// <summary>
    /// Old versions (D9-3): installed versions of a package with a newer version installed, that no
    /// exact reference (from an installed package or your own content) pins. "latest" and "minN"
    /// references are satisfied by the newer version, so they don't keep an old one.
    /// </summary>
    public IReadOnlyList<CleanupItem> OldVersions()
    {
        var items = new List<CleanupItem>();
        foreach (var package in _graph.Installed.Where(r => r.PackageId is not null && r.Version is not null).GroupBy(r => r.PackageId!, StringComparer.OrdinalIgnoreCase))
        {
            var newest = package.Max(r => r.Version!.Value);
            foreach (var old in package.Where(r => r.Version < newest && !IsPinned(r)))
                items.Add(new CleanupItem(old, $"Version {old.Version} · version {newest} is installed and nothing references version {old.Version} exactly"));
        }
        return items
            .OrderByDescending(i => i.Size)
            .ThenBy(i => i.Record.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Unused packages (D9-2): installed, readable, not a look (by the heuristic or your override),
    /// and nothing installed or of your own (Saves, Custom) references them, at any depth. Largest
    /// first. The reason says what the package holds, so a scene pack you open yourself stands out.
    /// </summary>
    /// <param name="look">The look verdict with overrides; the app passes LookDetection with user.json.</param>
    public IReadOnlyList<CleanupItem> Unused(Func<IndexRecord, LookVerdict> look) =>
        _graph.Installed
            .Where(r => !r.Unreadable && !IsUsed(r) && !look(r).IsLook)
            .OrderByDescending(r => r.Size)
            .ThenBy(r => r.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(r => new CleanupItem(r, UnusedReason(r)))
            .ToList();

    private static string UnusedReason(IndexRecord record)
    {
        var holds = Holds(record.Content);
        return holds.Length == 0
            ? "Not a look, and nothing installed or of your own uses it"
            : $"Not a look, and nothing installed or of your own uses it · holds {holds}";
    }

    /// <summary>"2 scenes, 3 hair items, 140 morphs", from the content summary.</summary>
    public static string Holds(IndexContent? content)
    {
        if (content is null)
            return "";
        var parts = new List<string>();
        void Add(int n, string one, string many)
        {
            if (n > 0)
                parts.Add(n == 1 ? $"1 {one}" : $"{n:N0} {many}");
        }
        Add(content.Scenes.Count, "scene", "scenes");
        Add(content.AppearancePresets, "appearance preset", "appearance presets");
        Add(content.Hair, "hair item", "hair items");
        Add(content.Clothing, "clothing item", "clothing items");
        Add(content.Morphs, "morph", "morphs");
        Add(content.Textures, "texture", "textures");
        return string.Join(", ", parts);
    }
}
