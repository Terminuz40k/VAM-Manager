using VarManager.Core.Files;
using VarManager.Core.Index;

namespace VarManager.Core.Inbox;

/// <summary>What an inbox file is, compared with everything installed and archived (docs/SPEC.md, "Inbox").</summary>
public enum InboxClass
{
    /// <summary>The same file name with the same SHA-256 is already installed or archived (re-uploads included).</summary>
    Duplicate,
    /// <summary>The same file name is installed or archived, but none of those copies is identical.</summary>
    Reupload,
    /// <summary>The package is present in a newer version, and this file name is not present at all.</summary>
    OlderVersion,
    /// <summary>The package is present, only in older versions.</summary>
    NewerVersion,
    /// <summary>Nothing of this package is installed or archived.</summary>
    New,
    /// <summary>The file name isn't Creator.Package.Version.var, so it can't be compared.</summary>
    Unrecognised,
}

/// <summary>
/// One inbox file's class. <see cref="SameName"/> are the installed and archived files with this
/// file name; <see cref="Identical"/> is the one that matched byte for byte, for a duplicate;
/// <see cref="NewestPresent"/> is the newest installed or archived version of the package.
/// </summary>
public sealed record InboxItem(
    IndexRecord Record,
    InboxClass Class,
    IReadOnlyList<IndexRecord> SameName,
    IndexRecord? Identical,
    IndexRecord? NewestPresent);

/// <summary>
/// Classifies inbox files against the index. Only same-name copies of the same size are hashed: a
/// different size already makes it a re-upload. Hashes come through <c>hash</c>, which the app backs
/// with the index's stored hashes.
/// </summary>
public sealed class InboxClassifier
{
    private readonly Func<string, string> _hash;

    public InboxClassifier(Func<string, string>? hash = null)
    {
        _hash = hash ?? FileHash.Sha256;
    }

    /// <summary>Classifies every inbox file in the index, in file-name order.</summary>
    public IReadOnlyList<InboxItem> ClassifyAll(PackageIndex index, CancellationToken cancellationToken = default)
    {
        var items = new List<InboxItem>();
        foreach (var record in index.In(PackageLocation.Inbox).OrderBy(r => Path.GetFileName(r.Path), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(Classify(record, index));
        }
        return items;
    }

    public InboxItem Classify(IndexRecord record, PackageIndex index)
    {
        if (record.Name is not { } name)
            return new InboxItem(record, InboxClass.Unrecognised, [], null, null);

        var present = index.ByPackageId(name.PackageId)
            .Where(r => r.Location != PackageLocation.Inbox && r.Version is not null)
            .ToList();
        var newest = present.OrderByDescending(r => r.Version).ThenBy(r => r.IsReupload).FirstOrDefault();
        var fileName = Path.GetFileName(record.Path);
        var sameName = present
            .Where(r => string.Equals(Path.GetFileName(r.Path), fileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Location)
            .ThenBy(r => r.IsReupload)
            .ToList();

        if (sameName.Count > 0)
        {
            var identical = FindIdentical(record, sameName);
            return identical is null
                ? new InboxItem(record, InboxClass.Reupload, sameName, null, newest)
                : new InboxItem(record, InboxClass.Duplicate, sameName, identical, newest);
        }
        if (newest is null)
            return new InboxItem(record, InboxClass.New, [], null, null);
        return newest.Version > name.Version
            ? new InboxItem(record, InboxClass.OlderVersion, [], null, newest)
            : new InboxItem(record, InboxClass.NewerVersion, [], null, newest);
    }

    private IndexRecord? FindIdentical(IndexRecord record, IReadOnlyList<IndexRecord> sameName)
    {
        // Archive copies first (main before re-uploads): a duplicate of one can be deleted for good.
        var sameSize = sameName
            .Where(r => r.Size == record.Size)
            .OrderBy(r => r.Location == PackageLocation.Archive ? 0 : 1)
            .ThenBy(r => r.IsReupload)
            .ToList();
        if (sameSize.Count == 0)
            return null;
        try
        {
            var hash = _hash(record.Path);
            return sameSize.FirstOrDefault(r => string.Equals(_hash(r.Path), hash, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't compare: treat it as different, which never deletes anything.
            return null;
        }
    }
}
