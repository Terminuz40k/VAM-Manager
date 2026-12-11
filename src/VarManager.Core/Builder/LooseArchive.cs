using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Pending;

namespace VarManager.Core.Builder;

/// <summary>A project file that is no longer loose, with its verified copy in the archive (D17-6).</summary>
/// <param name="Path">Relative to the VaM folder, in the case the build recorded.</param>
/// <param name="FullPath">The copy in the archive; only ever read.</param>
/// <param name="Recorded">What the project's build recorded: the copy has this size and SHA-256.</param>
public sealed record ArchivedOriginal(string Path, string FullPath, BuiltFile Recorded);

/// <summary>The files a project's builds held that aren't in Custom or Saves any more, as they are now (D17-6).</summary>
/// <param name="Files">Those with a verified copy in the archive, by path; also the ones taken out of the project since.</param>
/// <param name="Lost">Those found nowhere, by path, with the reason in words. Files the user already agreed to leave out aren't in it.</param>
public sealed record KeptOriginals(IReadOnlyDictionary<string, ArchivedOriginal> Files, IReadOnlyDictionary<string, string> Lost)
{
    public static KeptOriginals None { get; } = new(
        new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>
/// The Package Builder's one view of "which files are there" (D17-6): the loose file in the VaM folder first,
/// else the verified copy a cleanup left in the archive. The check, the build, the offers and "Add it" all
/// ask this, so a cleaned-up file is never a broken link in one place and present in another.
/// </summary>
public sealed class ProjectDisk(string vamRoot, KeptOriginals? kept = null) : IVamFiles
{
    private readonly DiskVamFiles _disk = new(vamRoot);
    private readonly KeptOriginals _kept = kept ?? KeptOriginals.None;

    public string? Find(string relative) => _disk.Find(relative) ?? _kept.Files.GetValueOrDefault(ProjectFiles.Normalize(relative))?.Path;

    public bool IsArchived(string relative) => _kept.Files.ContainsKey(ProjectFiles.Normalize(relative)) && _disk.Find(relative) is null;

    /// <summary>The file to read for a path: the loose one, else the archived copy; null when there is neither.</summary>
    public string? Locate(string relative)
    {
        var full = ProjectFiles.ToFull(vamRoot, relative);
        return File.Exists(full) ? full : _kept.Files.GetValueOrDefault(ProjectFiles.Normalize(relative))?.FullPath;
    }
}

/// <summary>
/// Finds the loose originals a cleanup moved to the archive (<see cref="LooseCleanup"/>):
/// <c>&lt;archive&gt;\&lt;Creator&gt;\_loose\&lt;Creator.Package.N&gt;\</c>, whichever version they were cleaned
/// up after (D17-6). A copy counts only when its size and SHA-256 are the ones recorded when the project was
/// built. Reads only: the archive is never changed. Hashes are remembered by path, size and date.
/// </summary>
/// <param name="root">The archive folder from Settings, read each time; null when not set.</param>
public sealed class LooseArchive(Func<string?> root, HashCache hashes)
{
    private const string NotFound = "not in Custom or Saves, and no copy of it is in the archive";
    private const string Mismatch = "the copy in the archive isn't the file the last build read";
    private const string Unreachable = "the archive folder can't be reached, so a cleaned-up copy can't be read";

    /// <summary>One hash at a time, so two looks that run together don't hash the same files twice.</summary>
    private readonly Lock _gate = new();

    /// <summary>Looks up every file the project's builds recorded that isn't loose now. Off the UI thread: it may hash.</summary>
    public KeptOriginals Look(PackageProject project, string vamRoot, CancellationToken cancellationToken = default)
    {
        var files = new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase);
        var lost = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var archive = root();
        var unreachable = !string.IsNullOrEmpty(archive) && !Directory.Exists(archive);
        List<string>? folders = null;
        foreach (var (recorded, leftOut) in project.RecordedFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = recorded.Path;
            if (!PackageWriter.IsPackaged(path) || ProjectFiles.Normalize(path) != path || File.Exists(ProjectFiles.ToFull(vamRoot, path)))
                continue;
            folders ??= Folders(archive, Creators(project));
            if (Find(folders, path, recorded.Size, recorded.Sha256, out var mismatch) is { } copy)
                files[path] = new ArchivedOriginal(path, copy, recorded);
            else if (unreachable || !leftOut)
                lost[path] = unreachable ? Unreachable : mismatch ? Mismatch : NotFound;
        }
        return files.Count == 0 && lost.Count == 0 ? KeptOriginals.None : new KeptOriginals(files, lost);
    }

    /// <summary>
    /// A copy of the loose file <paramref name="path"/> the creator's archive already holds, with this size and
    /// SHA-256: the archive never stores an identical file twice (hard rule 1). Null when there is none.
    /// </summary>
    public string? FindCopy(string creator, string path, long size, string sha256) =>
        Find(Folders(root(), [creator]), path, size, sha256, out _);

    /// <summary>Drops a remembered hash, after the file turned out to hold something else.</summary>
    public void Forget(string path) => hashes.Forget(path);

    private string? Find(IEnumerable<string> folders, string path, long size, string sha256, out bool mismatch)
    {
        mismatch = false;
        if (string.IsNullOrEmpty(sha256))
            return null;
        foreach (var folder in folders)
        {
            var copy = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                var info = new FileInfo(copy);
                if (!info.Exists)
                    continue;
                if (info.Length == size)
                {
                    lock (_gate)
                    {
                        if (string.Equals(hashes.GetSha256(copy), sha256, StringComparison.OrdinalIgnoreCase))
                            return copy;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A copy that can't be read can't be checked, so it isn't used.
            }
            mismatch = true;
        }
        return null;
    }

    /// <summary>The creators the project's packages were built under (it may have been renamed since), and its own.</summary>
    private static IEnumerable<string> Creators(PackageProject project) =>
        project.Builds.Select(LooseCleanup.CreatorOf).Append(project.Creator).OfType<string>()
            .Where(c => PackageNameRules.Check(c, "creator") is null).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every <c>_loose\&lt;package&gt;</c> folder of the creators.</summary>
    private static List<string> Folders(string? archive, IEnumerable<string> creators)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(archive) || !Directory.Exists(archive))
            return list;
        foreach (var creator in creators)
        {
            try
            {
                var loose = Path.Combine(ArchivePlanner.CreatorFolder(archive, creator), LooseCleanup.FolderName);
                if (Directory.Exists(loose))
                    list.AddRange(Directory.EnumerateDirectories(loose).Order(StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable: its files count as not found, and the build asks.
            }
        }
        return list;
    }
}

/// <summary>
/// Puts a project's cleaned-up files back in Custom and Saves, to edit them in VaM (D17-6): one pending copy
/// per file out of the archive, which keeps its own. Never over a file that is there, checked by SHA-256 on
/// Apply, and undone (D18-1) by removing the copy against the archive. VaM must be closed, as for the cleanup.
/// </summary>
public static class LoosePutBack
{
    public const string Action = "Put loose files back";

    /// <summary>Stages the archived files given; those loose again or already queued are skipped. Returns how many were staged.</summary>
    public static int Stage(PendingQueue queue, PackageProject project, IEnumerable<ArchivedOriginal> files, string vamRoot)
    {
        var queued = queue.Entries.SelectMany(e => e.Steps).Select(s => s.Destination).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stagings = new List<PendingStaging>();
        foreach (var file in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var destination = ProjectFiles.ToFull(vamRoot, file.Path);
            if (File.Exists(destination) || !queued.Add(destination))
                continue;
            stagings.Add(new PendingStaging(Action, $"Put back {file.Path}",
                [PendingStep.Copy(file.FullPath, destination) with { ExpectedSha256 = file.Recorded.Sha256 }], null, $"{Action} · {project.DisplayName}"));
        }
        return queue.StageMany(stagings).Count;
    }
}
