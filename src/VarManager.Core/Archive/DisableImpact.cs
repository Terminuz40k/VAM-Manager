using VarManager.Core.Index;
using VarManager.Core.OwnContent;

namespace VarManager.Core.Archive;

/// <summary>
/// Which enabled packages a Disable would break (D8-3). A package left installed is broken when a
/// reference in its meta.json, at any depth (VaM marks a package red for these), resolves to a
/// package being disabled now and to nothing once the whole batch is gone. Another installed
/// version that still satisfies the reference (".latest", ".min12") means nothing breaks, and
/// packages disabled in the same batch don't count as dependents. Your own scenes and presets in
/// Saves and Custom count too (D9-1).
/// </summary>
public sealed class DisableImpact
{
    /// <summary>Dependents named in a warning before it says "and N more".</summary>
    public const int MaxNamed = 5;

    private readonly Dictionary<string, List<IndexRecord>> _dependents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<OwnContentFile>> _ownDependents = new(StringComparer.OrdinalIgnoreCase);

    public DisableImpact(PackageIndex index, IEnumerable<IndexRecord> disabling, OwnContentIndex? own = null)
    {
        var gone = disabling.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = new DependencyGraph(index);
        var after = new DependencyGraph(new PackageIndex(index.Records.Where(r => !gone.Contains(r.Path))));
        foreach (var user in before.Installed.Where(r => !gone.Contains(r.Path)))
        {
            foreach (var reference in user.AllDependencies.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (before.Resolve(reference) is { } target && gone.Contains(target.Path) && after.Resolve(reference) is null)
                {
                    if (!_dependents.TryGetValue(target.Path, out var list))
                        _dependents[target.Path] = list = [];
                    if (!list.Contains(user))
                        list.Add(user);
                }
            }
        }
        foreach (var file in own?.WithReferences ?? [])
        {
            foreach (var reference in file.References)
            {
                if (before.Resolve(reference) is { } target && gone.Contains(target.Path) && after.Resolve(reference) is null)
                {
                    if (!_ownDependents.TryGetValue(target.Path, out var list))
                        _ownDependents[target.Path] = list = [];
                    if (!list.Contains(file))
                        list.Add(file);
                }
            }
        }
    }

    /// <summary>Your own scenes and presets that stop working when this package is disabled.</summary>
    public IReadOnlyList<OwnContentFile> OwnDependents(IndexRecord record) =>
        _ownDependents.TryGetValue(record.Path, out var list)
            ? list.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    /// <summary>The enabled packages that stop working when this one is disabled, by name.</summary>
    public IReadOnlyList<IndexRecord> Dependents(IndexRecord record) =>
        _dependents.TryGetValue(record.Path, out var list)
            ? list.OrderBy(r => r.FullName ?? r.Path, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    /// <summary>
    /// "Needed by 2 enabled packages: Kestrel.Hana.1, Velvet.Noor.2" and "Needed by 1 of your own
    /// files: Saves\scene\Evening.json", or nothing.
    /// </summary>
    public IReadOnlyList<string> Warnings(IndexRecord record)
    {
        var warnings = new List<string>();
        var dependents = Dependents(record);
        if (dependents.Count > 0)
        {
            var list = Named(dependents.Select(r => r.FullName ?? Path.GetFileName(r.Path)).ToList());
            warnings.Add(dependents.Count == 1 ? $"Needed by 1 enabled package: {list}" : $"Needed by {dependents.Count:N0} enabled packages: {list}");
        }
        var own = OwnDependents(record);
        if (own.Count > 0)
        {
            var list = Named(own.Select(f => ShortPath(f.Path)).ToList());
            warnings.Add(own.Count == 1 ? $"Needed by 1 of your own files: {list}" : $"Needed by {own.Count:N0} of your own files: {list}");
        }
        return warnings;
    }

    private static string Named(IReadOnlyList<string> names)
    {
        var more = names.Count - MaxNamed;
        return string.Join(", ", names.Take(MaxNamed)) + (more > 0 ? $" and {more:N0} more" : "");
    }

    /// <summary>"Saves\scene\Evening.json": the path from the Saves or Custom folder on.</summary>
    public static string ShortPath(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var at = Array.FindLastIndex(parts, p => p.Equals("Saves", StringComparison.OrdinalIgnoreCase) || p.Equals("Custom", StringComparison.OrdinalIgnoreCase));
        return at < 0 ? Path.GetFileName(path) : string.Join(Path.DirectorySeparatorChar, parts[at..]);
    }
}
