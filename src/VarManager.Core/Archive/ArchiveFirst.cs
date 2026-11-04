using VarManager.Core.Index;

namespace VarManager.Core.Archive;

/// <summary>
/// Before a package is changed, the archive must hold its original (hard rule 7). Finds the
/// verified archive copy, or plans one for the same pending entry to make first.
/// </summary>
public static class ArchiveFirst
{
    /// <param name="changed">The past tense for the message, "de-bloated" or "stripped".</param>
    /// <returns>The archive copy, whether the entry must copy it there first, or why it can't.</returns>
    public static (string? Copy, bool NeedsCopy, string? Problem) Resolve(IndexRecord record, PackageIndex index, string? archiveRoot, ArchivePlanner planner, string changed = "changed")
    {
        if (ArchiveStatusResolver.For(record, index) is { State: ArchiveState.Archived, MatchedCopy: { } copy })
            return (copy.Path, false, null);
        if (string.IsNullOrEmpty(archiveRoot))
            return (null, false, $"Choose an archive folder in Settings first: the original is archived before it is {changed}.");
        var archived = planner.Plan([record], archiveRoot)[0];
        if (archived.Outcome is not (ArchivePlanOutcome.Staged or ArchivePlanOutcome.AlreadyArchived))
            return (null, false, archived.Reason ?? "The original can't be archived first.");
        return (archived.Destination, archived.Outcome == ArchivePlanOutcome.Staged, null);
    }
}
