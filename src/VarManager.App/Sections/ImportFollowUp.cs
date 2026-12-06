using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.App.Sections;

/// <summary>After an Apply: the missing dependencies of packages that were just imported from the inbox (D5-3).</summary>
public static class ImportFollowUp
{
    /// <summary>"Newly imported packages need 3 missing dependencies: A.B.1, C.D.latest, E.F.2", or null.</summary>
    public static string? For(QueueRunReport report, PackageIndex index)
    {
        var imported = report.Entries
            .Where(e => e.Status == EntryRunStatus.Done && e.Entry.Action is InboxActions.ImportAction or InboxActions.SwitchAction)
            .SelectMany(e => e.Entry.Steps)
            .Where(s => s.Kind is PendingStepKind.Copy or PendingStepKind.Move && s.Destination is not null)
            .Select(s => index.ByPath(s.Destination!))
            .OfType<IndexRecord>()
            .Where(r => r.Location == PackageLocation.AddonPackages)
            .ToList();
        if (imported.Count == 0)
            return null;

        var graph = new DependencyGraph(index);
        var missing = imported
            .SelectMany(graph.MissingDependencies)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 0)
            return null;
        const int shown = 5;
        var list = string.Join(", ", missing.Take(shown)) + (missing.Count > shown ? $" and {missing.Count - shown:N0} more" : "");
        var what = missing.Count == 1 ? "1 missing dependency" : $"{missing.Count:N0} missing dependencies";
        return $"Newly imported packages need {what}: {list}";
    }
}
