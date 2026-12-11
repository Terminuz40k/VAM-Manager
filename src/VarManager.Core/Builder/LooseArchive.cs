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
    /// <summary>
    /// Those put back and then removed or renamed by the user, with a verified copy in the archive: not used unless
    /// the user says so.
    /// </summary>
    public IReadOnlyDictionary<string, ArchivedOriginal> Removed { get; init; } = new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those an applied build was made without, after asking: not asked about again.</summary>
    public IReadOnlySet<string> Answered { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those that were in Custom or Saves at this look.</summary>
    public IReadOnlySet<string> Loose { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every path that isn't loose and is accounted for.</summary>
    internal IEnumerable<string> Known => Files.Keys.Concat(Lost.Keys).Concat(Removed.Keys).Concat(Answered);

    /// <summary>Every path with a verified copy in the archive.</summary>
    public IEnumerable<string> CopyPaths => Files.Keys.Concat(Removed.Keys);

    /// <summary>The archived copy of a file, also of one put back and then removed; null when there is none.</summary>
    public ArchivedOriginal? Copy(string path) => Files.GetValueOrDefault(path) ?? Removed.GetValueOrDefault(path);

    public static KeptOriginals None { get; } = new(
        new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>How far a look in the archive is: files compared with what the builds recorded.</summary>
public sealed record ArchiveProgress(int Done, int Total);

/// <summary>
/// The Package Builder's one view of "which files are there" (D17-6): the loose file in the VaM folder first,
/// else the verified copy a cleanup left in the archive. The check, the build, the offers and "Add it" all
/// ask this, so a cleaned-up file is never a broken link in one place and present in another.
/// </summary>
public sealed class ProjectDisk(string vamRoot, KeptOriginals? kept = null) : IVamFiles
{
    private readonly DiskVamFiles _disk = new(vamRoot);
    private readonly KeptOriginals _kept = kept ?? KeptOriginals.None;

    public string? Find(string relative) => _disk.Find(relative) ?? _kept.Copy(ProjectFiles.Normalize(relative))?.Path;

    public bool IsArchived(string relative) => _kept.Copy(ProjectFiles.Normalize(relative)) is not null && _disk.Find(relative) is null;

    /// <summary>The file to read for a path: the loose one, else the archived copy; null when there is neither.</summary>
    public string? Locate(string relative)
    {
        var full = ProjectFiles.ToFull(vamRoot, relative);
        return File.Exists(full) ? full : _kept.Copy(ProjectFiles.Normalize(relative))?.FullPath;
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
    /// <param name="progress">Told before each file that has to be hashed; nothing is reported when every hash is remembered.</param>
    public KeptOriginals Look(PackageProject project, string vamRoot, CancellationToken cancellationToken = default, IProgress<ArchiveProgress>? progress = null)
    {
        if (project.Builds.Count == 0)
            return KeptOriginals.None;
        var recorded = project.RecordedFiles();
        var files = new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase);
        var removed = new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase);
        var lost = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var answered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var loose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var archive = root();
        var unreachable = !string.IsNullOrEmpty(archive) && !Directory.Exists(archive);
        var putBack = (project.PutBack ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A file the project lists on its own is asked about until it is taken out, whatever was answered before.
        var alone = project.Files.OfType<string>().Select(ProjectFiles.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var gone = new List<(BuiltFile File, bool LeftOut)>();
        foreach (var (file, leftOut) in recorded)
        {
            if (!PackageWriter.IsPackaged(file.Path) || ProjectFiles.Normalize(file.Path) != file.Path)
                continue;
            if (File.Exists(ProjectFiles.ToFull(vamRoot, file.Path)))
                loose.Add(file.Path);
            else
                gone.Add((file, leftOut && !alone.Contains(file.Path)));
        }
        var trimmed = project.Builds.Where(b => b.Trimmed).ToList();
        var folders = gone.Count > 0 || trimmed.Count > 0 ? Folders(archive, Creators(project)) : [];
        for (var i = 0; i < gone.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (file, leftOut) = gone[i];
            var path = file.Path;
            var done = new ArchiveProgress(i, gone.Count);
            var wasPutBack = putBack.Contains(path);
            if (Find(folders, path, file.Size, file.Sha256, out var mismatch, () => progress?.Report(done)) is { } copy)
            {
                (wasPutBack ? removed : files)[path] = new ArchivedOriginal(path, copy, file);
                if (wasPutBack && leftOut)
                    answered.Add(path);
            }
            else if (leftOut && (wasPutBack || !unreachable))
            {
                answered.Add(path);
            }
            else
            {
                lost[path] = unreachable ? Unreachable : mismatch ? Mismatch : NotFound;
            }
        }

        // Version 0.9.13 dropped the whole file list of builds older than the newest three, so for a file cleaned up
        // after one of them nothing says which content is right. It isn't used, but it is named: a build asks.
        var seen = recorded.Select(r => r.File.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var build in Enumerable.Reverse(trimmed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(build.FileName);
            var leftOut = project.LeftOutSince(build);
            foreach (var (path, folder) in folders.Where(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)).SelectMany(FilesIn))
            {
                if (!PackageWriter.IsPackaged(path) || !seen.Add(path) || File.Exists(ProjectFiles.ToFull(vamRoot, path)))
                    continue;
                if (leftOut.Contains(path) && !alone.Contains(path))
                    answered.Add(path);
                else
                    lost[path] = $"a copy from version {build.Version} is in the archive, but an older Var Manager didn't keep what is needed to check it. If it is the right file, copy it back from {folder}";
            }
        }
        return new KeptOriginals(files, lost) { Removed = removed, Answered = answered, Loose = loose };
    }

    /// <summary>The files in a <c>_loose\&lt;package&gt;</c> folder, by the path they had in the VaM folder.</summary>
    private static List<(string Path, string Folder)> FilesIn(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Select(f => (ProjectFiles.ToRelative(folder, f), folder)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// A copy of the loose file <paramref name="path"/> the archive already holds for the project, under any creator
    /// its packages were built as (the project may have been renamed since), with this size and
    /// SHA-256: the archive never stores an identical file twice (hard rule 1). Null when there is none.
    /// </summary>
    public string? FindCopy(PackageProject project, string path, long size, string sha256) =>
        Find(Folders(root(), Creators(project)), path, size, sha256, out _);

    /// <summary>Drops a remembered hash, after the file turned out to hold something else.</summary>
    public void Forget(string path) => hashes.Forget(path);

    private string? Find(IEnumerable<string> folders, string path, long size, string sha256, out bool mismatch, Action? hashing = null)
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
                        if (hashes.TryGetCached(copy) is null)
                            hashing?.Invoke();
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
