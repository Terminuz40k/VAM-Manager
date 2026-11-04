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
/// What can leave AddonPackages (D9): packages nothing uses. Everything here only reads the index
/// and your own content; staging Disable for the results is the Cleanup section's job (D9-5).
/// </summary>
public sealed class CleanupAnalyzer
{
    private readonly PackageIndex _index;
    private readonly DependencyGraph _graph;
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    public CleanupAnalyzer(PackageIndex index, OwnContentIndex? own = null)
    {
        _index = index;
        _graph = new DependencyGraph(index);
        foreach (var user in _graph.Installed)
        {
            foreach (var reference in user.AllDependencies)
            {
                if (_graph.Resolve(reference) is { } target && !string.Equals(target.Path, user.Path, StringComparison.OrdinalIgnoreCase))
                    _used.Add(Key(target));
            }
        }
        foreach (var file in own?.WithReferences ?? [])
        {
            foreach (var reference in file.References)
            {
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
