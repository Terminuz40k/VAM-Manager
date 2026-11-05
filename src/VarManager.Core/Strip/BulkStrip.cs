using VarManager.Core.Index;
using VarManager.Core.Pending;
using VarManager.Core.Shared;

namespace VarManager.Core.Strip;

/// <summary>
/// One package in a bulk strip (D11-4): the plan to strip the dependency, or why it is skipped.
/// <see cref="Name"/> is the dependency as that package's meta.json spells it.
/// </summary>
public sealed record BulkStripItem(IndexRecord Package, string? Name, StripPlan? Plan, string? Skipped)
{
    public bool CanStage => Plan is { CanStage: true };
}

/// <summary>
/// Strips one dependency from every package that lists it (D11-4), as one group in the pending
/// queue. Only a top-level dependency is stripped: a package that has it only nested under
/// another dependency is skipped (stripping the parent is a choice for its detail pane, D11-2).
/// Each package goes through the same planner and settings as a single strip.
/// </summary>
public static class BulkStrip
{
    /// <summary>"Strip · Gale.Bob.3": the Pending group of one bulk strip.</summary>
    public static string Group(string reference) => $"Strip · {Canonical(reference)}";

    /// <summary>The top-level dependency in the package that is <paramref name="reference"/>, as spelled there; null if it is only nested.</summary>
    public static string? TopLevelName(IndexRecord record, string reference)
    {
        var wanted = Canonical(reference);
        return record.Dependencies.FirstOrDefault(d => string.Equals(Canonical(d), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="plan">Plans stripping the named dependency from one package; the app reads the package and applies the settings.</param>
    public static IReadOnlyList<BulkStripItem> Plan(string reference, IEnumerable<IndexRecord> packages, Func<IndexRecord, string, StripPlan> plan)
    {
        var items = new List<BulkStripItem>();
        foreach (var package in packages.DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (package.Location != PackageLocation.AddonPackages || package.Unreadable)
            {
                items.Add(new BulkStripItem(package, null, null, "it isn't a readable, installed package"));
                continue;
            }
            var name = TopLevelName(package, reference);
            if (name is null)
            {
                items.Add(new BulkStripItem(package, null, null, "it only has it nested under another dependency"));
                continue;
            }
            var planned = plan(package, name);
            items.Add(new BulkStripItem(package, name, planned, planned.CanStage ? null : planned.Problem));
        }
        return items;
    }

    /// <summary>Stages every item that can be staged under one group; returns how many were new.</summary>
    public static int Stage(PendingQueue queue, string reference, IEnumerable<BulkStripItem> items) =>
        items.Count(i => i.CanStage && StripPlanner.Stage(queue, i.Plan!, Group(reference)));

    /// <summary>"Staged 12 strips of Gale.Bob.3 · 1 already in the queue · 3 skipped: they only have it nested under another dependency".</summary>
    public static string Notice(string reference, IReadOnlyList<BulkStripItem> items, int staged)
    {
        var parts = new List<string>
        {
            staged == 0 ? $"Nothing new to strip of {Canonical(reference)}" : staged == 1 ? $"Staged 1 strip of {Canonical(reference)}" : $"Staged {staged:N0} strips of {Canonical(reference)}",
        };
        var already = items.Count(i => i.CanStage) - staged;
        if (already > 0)
            parts.Add($"{already:N0} already in the queue");
        foreach (var reason in items.Where(i => i.Skipped is not null).GroupBy(i => i.Skipped!).OrderByDescending(g => g.Count()))
        {
            var count = reason.Count();
            parts.Add(count == 1 ? $"1 skipped ({reason.First().Package.FullName}): {reason.Key}" : $"{count:N0} skipped: {Plural(reason.Key)}");
        }
        return string.Join(" · ", parts);
    }

    private static string Plural(string reason) =>
        reason.StartsWith("it isn't ", StringComparison.Ordinal) ? "they aren't " + reason["it isn't ".Length..].Replace("a readable, installed package", "readable, installed packages")
        : reason.StartsWith("it only has ", StringComparison.Ordinal) ? "they only have " + reason["it only has ".Length..]
        : reason;

    private static string Canonical(string reference) =>
        PackageReference.TryParse(reference, out var parsed, out _) ? parsed.ToString() : reference.Trim();
}
