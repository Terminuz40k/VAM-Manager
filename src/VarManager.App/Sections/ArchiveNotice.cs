using VarManager.Core.Archive;

namespace VarManager.App.Sections;

/// <summary>The Library's notice after staging archive copies: what was staged, skipped and why.</summary>
public static class ArchiveNotice
{
    /// <summary>"Staged 3 for archiving · 1 already archived · 1 conflict: Kestrel.Hana.1 (a different file has that name)".</summary>
    public static string For(IReadOnlyList<ArchivePlanItem> plan, int staged)
    {
        var parts = new List<string>();
        var queuedBefore = plan.Count(i => i.Outcome == ArchivePlanOutcome.Staged) - staged;
        parts.Add(staged == 0 ? "Nothing new to archive" : $"Staged {staged:N0} for archiving");
        if (queuedBefore > 0)
            parts.Add($"{queuedBefore:N0} already in the queue");
        var already = plan.Count(i => i.Outcome == ArchivePlanOutcome.AlreadyArchived);
        if (already > 0)
            parts.Add($"{already:N0} already archived");
        var conflicts = plan.Where(i => i.Outcome == ArchivePlanOutcome.Conflict).ToList();
        if (conflicts.Count == 1)
            parts.Add($"conflict: {conflicts[0].Record.FullName} (a different file with that name is in the archive; it is not copied)");
        else if (conflicts.Count > 1)
            parts.Add($"{conflicts.Count:N0} conflicts (a different file with the same name is in the archive; they are not copied)");
        return string.Join(" · ", parts);
    }
}
