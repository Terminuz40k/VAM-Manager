using System.IO.Compression;
using System.Security.Cryptography;
using VarManager.Core.Archive;
using VarManager.Core.Pending;
using VarManager.Core.Shared;

namespace VarManager.Core.Builder;

/// <summary>What the cleanup can do with one loose file the built package holds.</summary>
public static class LooseCleanupKinds
{
    /// <summary>Byte-identical (SHA-256) to its copy in the package: archived.</summary>
    public const string Identical = "Identical";

    /// <summary>
    /// The package holds it with its references rewritten (SELF:/), so the bytes differ; the loose file is
    /// still exactly the source the build read (SHA-256 recorded at build time). Archived only when asked.
    /// </summary>
    public const string Rewritten = "Rewritten";

    /// <summary>Changed since the build: neither the packaged copy nor the source the build read. Left alone.</summary>
    public const string Different = "Different";

    /// <summary>Not in Custom or Saves any more. Nothing to do.</summary>
    public const string Missing = "Missing";

    /// <summary>A different file already has its place in the archive; the archive is never overwritten. Left alone.</summary>
    public const string Blocked = "Blocked";
}

/// <param name="Path">Relative to the VaM folder, as in the package.</param>
/// <param name="FullPath">The loose file.</param>
/// <param name="Kind">One of <see cref="LooseCleanupKinds"/>.</param>
/// <param name="Destination">Where it goes in the archive.</param>
/// <param name="AlreadyArchived">An identical copy is already at <paramref name="Destination"/>: the loose file is deleted against it instead of moved.</param>
public sealed record LooseCleanupItem(string Path, string FullPath, string Kind, string? Destination, bool AlreadyArchived = false, string? Reason = null);

/// <summary>The cleanup of one build: every packaged file found loose, and what can happen to it.</summary>
public sealed record LooseCleanupPlan(string PackageName, IReadOnlyList<LooseCleanupItem> Items, string? Error = null)
{
    public static LooseCleanupPlan Fail(string fileName, string error) =>
        new(System.IO.Path.GetFileNameWithoutExtension(fileName), [], error);

    public int Count(string kind) => Items.Count(i => i.Kind == kind);
}

/// <summary>
/// After a build (D17-4): archives the loose originals in Custom and Saves that the built package holds, so
/// VaM doesn't see the content twice. Loose files are kept like packages are: in the archive, never deleted,
/// under the creator's folder in <c>_loose\&lt;Creator.Package.N&gt;\</c> at the path they had in the VaM
/// folder, for example <c>&lt;archive&gt;\Alice\_loose\Alice.Beach.3\Saves\scene\Alice\Beach.jpg</c>. Each
/// file is checked against the copy inside the installed package itself: only a file byte-identical to it
/// (SHA-256) is archived, and, when the user ticks it, a file the package holds with rewritten references
/// whose loose copy is still exactly the source the build read. Archiving is a pending move (verified copy
/// across drives); a file whose identical copy is already in the archive is deleted against that copy. The
/// archive is append-only: an existing file is never overwritten, and the archive's scan ignores loose files.
/// </summary>
public static class LooseCleanup
{
    public const string Action = "Archive loose originals";

    /// <summary>The folder for loose files inside a creator's archive folder.</summary>
    public const string FolderName = "_loose";

    /// <summary><c>&lt;archive&gt;\&lt;Creator&gt;\_loose\&lt;Creator.Package.N&gt;</c>, using the creator's existing folder whatever its case.</summary>
    public static string DestinationFolder(string archiveRoot, string creator, string fullName) =>
        Path.Combine(ArchivePlanner.CreatorFolder(archiveRoot, creator), FolderName, fullName);

    public static LooseCleanupPlan Plan(PackageBuildRecord record, string creator, string packagePath, string vamRoot, string archiveRoot, Func<string, string> hash, CancellationToken cancellationToken = default)
    {
        var name = Path.GetFileNameWithoutExtension(record.FileName);
        var folder = DestinationFolder(archiveRoot, creator, name);
        var built = new Dictionary<string, BuiltFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in record.Files)
            built.TryAdd(file.Path, file);
        var items = new List<LooseCleanupItem>();
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            foreach (var entry in zip.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = entry.FullName.Replace('\\', '/');
                // Only files the build put there: not meta.json, never a .var, only under Custom or Saves.
                if (path.EndsWith('/') || !PackageWriter.IsPackaged(path) || path.EndsWith(PackageName.Extension, StringComparison.OrdinalIgnoreCase)
                    || !built.TryGetValue(path, out var source) || ProjectFiles.Normalize(path) != path)
                    continue;
                var full = ProjectFiles.ToFull(vamRoot, path);
                var destination = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                {
                    items.Add(new LooseCleanupItem(path, full, LooseCleanupKinds.Missing, null));
                    continue;
                }
                var kind = Compare(entry, full, source, hash);
                if (kind is LooseCleanupKinds.Identical or LooseCleanupKinds.Rewritten && File.Exists(destination))
                {
                    // Append-only: an identical archive copy stands in for the move; a different one is never replaced.
                    if (string.Equals(hash(destination), hash(full), StringComparison.OrdinalIgnoreCase))
                        items.Add(new LooseCleanupItem(path, full, kind, destination, AlreadyArchived: true));
                    else
                        items.Add(new LooseCleanupItem(path, full, LooseCleanupKinds.Blocked, destination,
                            Reason: "A different file is already at its place in the archive, which is never overwritten."));
                    continue;
                }
                items.Add(new LooseCleanupItem(path, full, kind, kind == LooseCleanupKinds.Different ? null : destination,
                    Reason: kind == LooseCleanupKinds.Different ? "Changed since the build, so it isn't what the package holds." : null));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return LooseCleanupPlan.Fail(record.FileName, $"The built package couldn't be read: {ex.Message}");
        }
        return new LooseCleanupPlan(name, items.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// The files to archive: the identical ones, and the rewritten ones when <paramref name="includeRewritten"/>.
    /// A file whose companion (same folder and name, another extension: a scene's thumbnail, an item's .vaj
    /// and .vab, a morph's .vmb) stays loose stays with it, so nothing is left half there.
    /// </summary>
    public static IReadOnlyList<LooseCleanupItem> Select(LooseCleanupPlan plan, bool includeRewritten)
    {
        bool Chosen(LooseCleanupItem i) => i.Kind == LooseCleanupKinds.Identical || includeRewritten && i.Kind == LooseCleanupKinds.Rewritten;
        var staying = plan.Items.Where(i => i.Kind != LooseCleanupKinds.Missing && !Chosen(i))
            .Select(i => Stem(i.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return plan.Items.Where(i => Chosen(i) && !staying.Contains(Stem(i.Path))).ToList();
    }

    /// <summary>Stages one entry per file, grouped under the package; files already queued for this are skipped. Returns how many were staged.</summary>
    public static int Stage(PendingQueue queue, LooseCleanupPlan plan, bool includeRewritten)
    {
        var queued = queue.Entries.Where(e => e.Action == Action).SelectMany(e => e.Steps).Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var group = $"{Action} · {plan.PackageName}";
        var stagings = new List<PendingStaging>();
        foreach (var item in Select(plan, includeRewritten))
        {
            if (item.Destination is null || !queued.Add(Path.GetFullPath(item.FullPath)))
                continue;
            var step = item.AlreadyArchived ? PendingStep.Delete(item.FullPath, item.Destination) : PendingStep.Move(item.FullPath, item.Destination);
            var warnings = item.Kind == LooseCleanupKinds.Rewritten
                ? new[] { $"The package holds this file with its references rewritten to SELF:/; this loose copy is the source it was built from." }
                : null;
            stagings.Add(new PendingStaging(Action, $"Archive {item.Path}", [step], warnings, group));
        }
        return queue.StageMany(stagings).Count;
    }

    private static string Compare(ZipArchiveEntry entry, string full, BuiltFile source, Func<string, string> hash)
    {
        var length = new FileInfo(full).Length;
        string? looseHash = null;
        if (length == entry.Length)
        {
            looseHash = hash(full);
            if (string.Equals(looseHash, EntryHash(entry), StringComparison.OrdinalIgnoreCase))
                return LooseCleanupKinds.Identical;
        }
        if (source.Rewritten && length == source.Size)
        {
            looseHash ??= hash(full);
            if (string.Equals(looseHash, source.Sha256, StringComparison.OrdinalIgnoreCase)
                && string.Equals(EntryHash(entry), source.PackagedSha256, StringComparison.OrdinalIgnoreCase))
                return LooseCleanupKinds.Rewritten;
        }
        return LooseCleanupKinds.Different;
    }

    private static string EntryHash(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string Stem(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') ? path[..dot] : path;
    }
}
