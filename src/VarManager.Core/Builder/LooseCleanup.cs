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
/// <param name="Sha256">The loose file's SHA-256 when it was compared; Apply skips the step if the file no longer has it.</param>
/// <param name="Uses">The loose files this one names by plain path (a scene's or preset's), relative to the VaM folder.</param>
public sealed record LooseCleanupItem(string Path, string FullPath, string Kind, string? Destination, bool AlreadyArchived = false, string? Reason = null,
    string? Sha256 = null, IReadOnlyList<string>? Uses = null);

/// <summary>A loose file the cleanup could archive but keeps, because a file that stays needs it.</summary>
/// <param name="Reason">Why, in words for the card.</param>
/// <param name="UsedBy">The loose file that stays and names it by plain path; null when it goes with (same name as) a file that stays.</param>
public sealed record LooseCleanupKept(LooseCleanupItem Item, string Reason, string? UsedBy = null);

/// <summary>What the cleanup archives, and the archivable files it keeps for a file that stays.</summary>
public sealed record LooseCleanupSelection(IReadOnlyList<LooseCleanupItem> Archive, IReadOnlyList<LooseCleanupKept> Kept);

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

    /// <summary>The creator in the build's file name: its archive folder, also when the project was renamed since. Null when it isn't a package name.</summary>
    public static string? CreatorOf(PackageBuildRecord record) =>
        PackageName.TryParseFileName(record.FileName, out var name, out _) ? name.Creator : null;

    /// <param name="archive">
    /// Finds an identical copy an earlier version's cleanup left in the archive (D17-6): the loose file then goes
    /// against that copy, so the archive doesn't store it twice.
    /// </param>
    /// <param name="project">The project: the creators its packages were built as say where that copy can be.</param>
    public static LooseCleanupPlan Plan(PackageBuildRecord record, string creator, string packagePath, string vamRoot, string archiveRoot, Func<string, string> hash,
        CancellationToken cancellationToken = default, LooseArchive? archive = null, PackageProject? project = null)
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
                var (kind, looseHash) = Compare(entry, full, source, hash);
                var uses = LocalFiles.Uses(vamRoot, path);
                if (kind is LooseCleanupKinds.Identical or LooseCleanupKinds.Rewritten
                    && project is not null && archive?.FindCopy(project, path, new FileInfo(full).Length, looseHash!) is { } copy)
                {
                    items.Add(new LooseCleanupItem(path, full, kind, copy, AlreadyArchived: true, Sha256: looseHash, Uses: uses));
                    continue;
                }
                if (kind is LooseCleanupKinds.Identical or LooseCleanupKinds.Rewritten && File.Exists(destination))
                {
                    // Append-only: an identical archive copy stands in for the move; a different one is never replaced.
                    if (string.Equals(hash(destination), looseHash, StringComparison.OrdinalIgnoreCase))
                        items.Add(new LooseCleanupItem(path, full, kind, destination, AlreadyArchived: true, Sha256: looseHash, Uses: uses));
                    else
                        items.Add(new LooseCleanupItem(path, full, LooseCleanupKinds.Blocked, destination,
                            Reason: "A different file is already at its place in the archive, which is never overwritten.", Uses: uses));
                    continue;
                }
                items.Add(new LooseCleanupItem(path, full, kind, kind == LooseCleanupKinds.Different ? null : destination,
                    Reason: kind == LooseCleanupKinds.Different ? "Changed since the build, so it isn't what the package holds." : null,
                    Sha256: looseHash, Uses: uses));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return LooseCleanupPlan.Fail(record.FileName, $"The built package couldn't be read: {ex.Message}");
        }
        return new LooseCleanupPlan(name, items.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <inheritdoc cref="Choose"/>
    public static IReadOnlyList<LooseCleanupItem> Select(LooseCleanupPlan plan, bool includeRewritten) => Choose(plan, includeRewritten).Archive;

    /// <summary>
    /// The files to archive: the identical ones, and the rewritten ones when <paramref name="includeRewritten"/>.
    /// A file that stays loose keeps what it needs, so nothing it uses goes missing: its companions (same folder
    /// and name, another extension: a scene's thumbnail, an item's .vaj and .vab, a morph's .vmb), and every
    /// loose file it names by plain path (a scene or preset that stays keeps its textures, presets and items).
    /// Repeated until nothing more stays. Only the build's own loose files are looked at: other loose scenes
    /// outside the package that use these files aren't.
    /// </summary>
    public static LooseCleanupSelection Choose(LooseCleanupPlan plan, bool includeRewritten)
    {
        bool Chosen(LooseCleanupItem i) => i.Kind == LooseCleanupKinds.Identical || includeRewritten && i.Kind == LooseCleanupKinds.Rewritten;
        var staying = plan.Items.Where(i => i.Kind != LooseCleanupKinds.Missing && !Chosen(i)).ToList();
        var candidates = plan.Items.Where(Chosen).ToList();
        var kept = new List<LooseCleanupKept>();
        while (true)
        {
            var stems = staying.Select(i => Stem(i.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var users = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in staying)
                foreach (var used in item.Uses ?? [])
                    users.TryAdd(used, item.Path);
            var more = new List<LooseCleanupKept>();
            foreach (var item in candidates)
            {
                if (users.TryGetValue(item.Path, out var user))
                    more.Add(new LooseCleanupKept(item, $"{user} stays loose and uses it.", user));
                else if (stems.Contains(Stem(item.Path)))
                    more.Add(new LooseCleanupKept(item, "Goes with a file that stays loose."));
            }
            if (more.Count == 0)
                break;
            kept.AddRange(more);
            staying.AddRange(more.Select(k => k.Item));
            candidates.RemoveAll(i => more.Any(k => ReferenceEquals(k.Item, i)));
        }
        return new LooseCleanupSelection(candidates, kept);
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
            // Apply skips it if the loose file changed after the comparison (its SHA-256 differs).
            var step = (item.AlreadyArchived ? PendingStep.Delete(item.FullPath, item.Destination) : PendingStep.Move(item.FullPath, item.Destination))
                with { ExpectedSha256 = item.Sha256 };
            var warnings = item.Kind == LooseCleanupKinds.Rewritten
                ? new[] { $"The package holds this file with its references rewritten to SELF:/; this loose copy is the source it was built from." }
                : null;
            stagings.Add(new PendingStaging(Action, $"Archive {item.Path}", [step], warnings, group));
        }
        return queue.StageMany(stagings).Count;
    }

    /// <returns>The kind, and the loose file's SHA-256 when it was hashed (always for Identical and Rewritten).</returns>
    private static (string Kind, string? Hash) Compare(ZipArchiveEntry entry, string full, BuiltFile source, Func<string, string> hash)
    {
        var length = new FileInfo(full).Length;
        string? looseHash = null;
        if (length == entry.Length)
        {
            looseHash = hash(full);
            if (string.Equals(looseHash, EntryHash(entry), StringComparison.OrdinalIgnoreCase))
                return (LooseCleanupKinds.Identical, looseHash);
        }
        if (source.Rewritten && length == source.Size)
        {
            looseHash ??= hash(full);
            if (string.Equals(looseHash, source.Sha256, StringComparison.OrdinalIgnoreCase)
                && string.Equals(EntryHash(entry), source.PackagedSha256, StringComparison.OrdinalIgnoreCase))
                return (LooseCleanupKinds.Rewritten, looseHash);
        }
        return (LooseCleanupKinds.Different, looseHash);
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
