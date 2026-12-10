using VarManager.Core.Cleanup;
using VarManager.Core.Index;
using VarManager.Core.Strip;

namespace VarManager.Core.Health;

/// <summary>What a Fix staged: the notices of the features, and the keys of the problems now in the Pending queue.</summary>
public sealed record HealthFixResult(string Notice, IReadOnlyCollection<string> StagedKeys);

/// <summary>
/// The staging functions of the features that own each fix (D18-5): the same ones their own screens
/// call. A missing one means that fix isn't offered by the app.
/// </summary>
public sealed class HealthFixActions
{
    /// <summary>The index now; fixes look their packages up in it again, so a list from before a change can't stage stale records.</summary>
    public required Func<PackageIndex> Current { get; init; }

    /// <summary>True when the Pending queue has a step whose source is this path.</summary>
    public required Func<string, bool> IsQueued { get; init; }

    public Func<IReadOnlyList<IndexRecord>, Task<string>>? Restore { get; init; }

    public Func<MissingDependency, Task<string>>? StripDependency { get; init; }

    public Func<IReadOnlyList<IndexRecord>, Task<string>>? MoveToBeDeleted { get; init; }

    public Func<IReadOnlyList<DuplicateGroup>, Task<string>>? RemoveDuplicates { get; init; }

    public Func<IReadOnlyList<IndexRecord>, Task<string>>? Disable { get; init; }

    public Func<IReadOnlyList<IndexRecord>, Task<string>>? StripCode { get; init; }

    public Func<IReadOnlyList<IndexRecord>, Task<string>>? Debloat { get; init; }
}

/// <summary>
/// Sends each Fix to the feature that owns it (<see cref="HealthFixKinds"/>), after checking its
/// packages are still where the check saw them. A problem counts as staged only when every file its
/// fix works on is in the Pending queue afterwards, so a fix a feature refused isn't marked staged.
/// </summary>
public static class HealthFixer
{
    public const string ChangedNotice = "changed since the check: run it again";

    public static async Task<HealthFixResult> StageAsync(IReadOnlyList<HealthProblem> problems, HealthFixActions actions)
    {
        var index = actions.Current();
        var notices = new List<string>();
        var changed = new List<HealthProblem>();
        var sent = new List<(HealthProblem Problem, IReadOnlyList<string> Paths)>();
        foreach (var kind in problems.Where(p => p.CanFix).GroupBy(p => p.FixKind!))
        {
            var ready = new List<(HealthProblem Problem, IReadOnlyList<IndexRecord> Targets, IReadOnlyList<string> Paths)>();
            foreach (var problem in kind)
            {
                var current = Current(problem, index);
                if (current is null)
                    changed.Add(problem);
                else
                    ready.Add((problem, current.Value.Targets, current.Value.Paths));
            }
            if (ready.Count == 0)
                continue;
            var targets = ready.SelectMany(r => r.Targets).DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var staged = true;
            switch (kind.Key)
            {
                case HealthFixKinds.Restore when actions.Restore is { } restore:
                    notices.Add(await restore(targets));
                    break;
                case HealthFixKinds.StripDependency when actions.StripDependency is { } strip:
                    foreach (var missing in ready.Select(r => r.Problem.Subject).OfType<MissingDependency>())
                        notices.Add(await strip(missing));
                    break;
                case HealthFixKinds.MoveToBeDeleted when actions.MoveToBeDeleted is { } delete:
                    notices.Add(await delete(targets));
                    break;
                case HealthFixKinds.RemoveDuplicates when actions.RemoveDuplicates is { } remove:
                    notices.Add(await remove(ready.Select(r => r.Problem.Subject).OfType<DuplicateGroup>().ToList()));
                    break;
                case HealthFixKinds.Disable when actions.Disable is { } disable:
                    notices.Add(await disable(targets));
                    break;
                case HealthFixKinds.StripCode when actions.StripCode is { } code:
                    notices.Add(await code(targets));
                    break;
                case HealthFixKinds.Debloat when actions.Debloat is { } debloat:
                    notices.Add(await debloat(targets));
                    break;
                default:
                    staged = false;
                    break;
            }
            if (staged)
                sent.AddRange(ready.Select(r => (r.Problem, r.Paths)));
        }
        if (changed.Count > 0)
            notices.Add(changed.Count == 1 ? $"{changed[0].Title} {ChangedNotice}" : $"{changed.Count:N0} lines {ChangedNotice}");
        var keys = sent.Where(s => s.Paths.Count > 0 && s.Paths.All(actions.IsQueued)).Select(s => s.Problem.Key).ToList();
        return new HealthFixResult(string.Join(" · ", notices.Where(n => !string.IsNullOrWhiteSpace(n))), keys);
    }

    /// <summary>
    /// The problem's fix targets as the index has them now, and the files that are in the queue once
    /// it is staged; null when a package is gone, moved or changed since the check.
    /// </summary>
    private static (IReadOnlyList<IndexRecord> Targets, IReadOnlyList<string> Paths)? Current(HealthProblem problem, PackageIndex index)
    {
        IndexRecord? Same(IndexRecord record) =>
            index.ByPath(record.Path) is { } now && now.Location == record.Location && now.Size == record.Size && now.ModifiedUtc == record.ModifiedUtc ? now : null;

        switch (problem.Subject)
        {
            case MissingDependency missing when problem.FixKind == HealthFixKinds.StripDependency:
            {
                // Still missing, and the packages that list it are unchanged.
                if (new DependencyGraph(index).Resolve(missing.Reference) is not null)
                    return null;
                var listing = missing.NeededBy.Where(r => BulkStrip.TopLevelName(r, missing.Reference) is not null).ToList();
                if (listing.Count == 0 || listing.Any(r => Same(r) is null))
                    return null;
                return ([], listing.Select(r => r.Path).ToList());
            }
            case DuplicateGroup group:
            {
                if (group.Copies.Any(c => Same(c) is null))
                    return null;
                return ([], group.Extras.Select(e => e.Path).ToList());
            }
        }
        var targets = new List<IndexRecord>();
        foreach (var target in problem.FixTargets)
        {
            if (Same(target) is not { } now)
                return null;
            targets.Add(now);
        }
        if (problem.Subject is MissingDependency stillMissing && new DependencyGraph(index).Resolve(stillMissing.Reference) is not null)
            return null;
        return (targets, targets.Select(t => t.Path).ToList());
    }
}
