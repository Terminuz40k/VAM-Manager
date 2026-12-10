namespace VarManager.Core.Index;

/// <summary>How a package relates to the archive (docs/BACKLOG.md D4-1).</summary>
public enum ArchiveState
{
    /// <summary>Installed (or only in the inbox), with no archive copy of the same full name.</summary>
    NotArchived,
    /// <summary>Installed, and an archive copy (main or re-upload) is byte-identical.</summary>
    Archived,
    /// <summary>Installed, an archive copy has the same name, and none of them is identical.</summary>
    Differs,
    /// <summary>Installed, and an archive copy of the same size exists whose hash isn't known yet.</summary>
    Unverified,
    /// <summary>In the archive, not installed.</summary>
    ArchiveOnly,
    /// <summary>Installed and stripped by Var Manager (D11-3): the archive holds the untouched original.</summary>
    Stripped,
}

/// <summary>A package's archive state, and the archive copy that matched it, if any.</summary>
/// <param name="ChangedOnly">
/// With <see cref="ArchiveState.Stripped"/>: Var Manager only turned preload morphs off or on (D18-3), nothing was
/// stripped. Shown as "Changed"; it is the same state for filters, sorting and Restore original.
/// </param>
public sealed record ArchiveStatus(ArchiveState State, IndexRecord? MatchedCopy = null, bool ChangedOnly = false)
{
    /// <summary>True when the identical copy is a re-upload rather than the main archive copy.</summary>
    public bool MatchedReupload => MatchedCopy?.IsReupload == true;
}

/// <summary>
/// Works out archive status from the index alone. Hash comparison is only ever needed for a package
/// that is both installed and archived, and only against archive copies of the same size: a
/// different size already means a different file. The hashes come from <see cref="IndexRecord.Sha256"/>;
/// <see cref="HashesNeeded"/> lists the files whose hash is still missing.
/// </summary>
public static class ArchiveStatusResolver
{
    /// <summary>The status of one package file, using the hashes already in the index.</summary>
    public static ArchiveStatus For(IndexRecord record, PackageIndex index)
    {
        if (record.Location == PackageLocation.Archive)
            return new ArchiveStatus(ArchiveState.ArchiveOnly);
        var copies = ArchiveCopies(record, index);
        if (copies.Count == 0)
            return new ArchiveStatus(ArchiveState.NotArchived);

        var sameSize = copies.Where(c => c.Size == record.Size).ToList();
        if (sameSize.Count == 0)
            return new ArchiveStatus(ArchiveState.Differs);
        if (record.Sha256 is { } hash)
        {
            // Prefer the main copy over a re-upload when both are identical.
            var match = sameSize.OrderBy(c => c.IsReupload).FirstOrDefault(c => string.Equals(c.Sha256, hash, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return new ArchiveStatus(ArchiveState.Archived, match);
            if (sameSize.All(c => c.Sha256 is not null))
                return new ArchiveStatus(ArchiveState.Differs);
        }
        return new ArchiveStatus(ArchiveState.Unverified);
    }

    /// <summary>
    /// Files to hash so every installed package with a same-size archive copy can be settled:
    /// the installed file and those archive copies, wherever a hash is missing. Each path once.
    /// </summary>
    public static IReadOnlyList<IndexRecord> HashesNeeded(PackageIndex index)
    {
        var needed = new Dictionary<string, IndexRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in index.In(PackageLocation.AddonPackages))
        {
            var sameSize = ArchiveCopies(record, index).Where(c => c.Size == record.Size).ToList();
            if (sameSize.Count == 0)
                continue;
            if (record.Sha256 is null)
                needed.TryAdd(record.Path, record);
            foreach (var copy in sameSize.Where(c => c.Sha256 is null))
                needed.TryAdd(copy.Path, copy);
        }
        return needed.Values.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Archive files with the same full name: the main copy and any re-uploads.</summary>
    public static IReadOnlyList<IndexRecord> ArchiveCopies(IndexRecord record, PackageIndex index) =>
        record.FullName is null
            ? []
            : index.ByFullName(record.FullName).Where(r => r.Location == PackageLocation.Archive && !string.Equals(r.Path, record.Path, StringComparison.OrdinalIgnoreCase)).ToList();
}
