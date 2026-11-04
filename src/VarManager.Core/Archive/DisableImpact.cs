using VarManager.Core.Index;

namespace VarManager.Core.Archive;

/// <summary>
/// Which enabled packages a Disable would break (D8-3). A package left installed is broken when a
/// reference in its meta.json, at any depth (VaM marks a package red for these), resolves to a
/// package being disabled now and to nothing once the whole batch is gone. Another installed
/// version that still satisfies the reference (".latest", ".min12") means nothing breaks, and
/// packages disabled in the same batch don't count as dependents.
/// </summary>
public sealed class DisableImpact
{
    /// <summary>Dependents named in a warning before it says "and N more".</summary>
    public const int MaxNamed = 5;

    private readonly Dictionary<string, List<IndexRecord>> _dependents = new(StringComparer.OrdinalIgnoreCase);

    public DisableImpact(PackageIndex index, IEnumerable<IndexRecord> disabling)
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
    }

    /// <summary>The enabled packages that stop working when this one is disabled, by name.</summary>
    public IReadOnlyList<IndexRecord> Dependents(IndexRecord record) =>
        _dependents.TryGetValue(record.Path, out var list)
            ? list.OrderBy(r => r.FullName ?? r.Path, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    /// <summary>"Needed by 2 enabled packages: Kestrel.Hana.1, Velvet.Noor.2", or nothing.</summary>
    public IReadOnlyList<string> Warnings(IndexRecord record)
    {
        var dependents = Dependents(record);
        if (dependents.Count == 0)
            return [];
        var names = dependents.Take(MaxNamed).Select(r => r.FullName ?? Path.GetFileName(r.Path)).ToList();
        var more = dependents.Count - names.Count;
        var list = string.Join(", ", names) + (more > 0 ? $" and {more:N0} more" : "");
        return [dependents.Count == 1 ? $"Needed by 1 enabled package: {list}" : $"Needed by {dependents.Count:N0} enabled packages: {list}"];
    }
}
