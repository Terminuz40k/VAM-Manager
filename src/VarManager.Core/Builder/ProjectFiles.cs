namespace VarManager.Core.Builder;

/// <summary>The files a project includes right now, relative to the VaM folder, and what it names that is gone.</summary>
/// <param name="Files">Every included file, sorted, each once.</param>
/// <param name="Missing">Included files and folders found neither on disk nor in the archive.</param>
public sealed record ResolvedProject(IReadOnlyList<string> Files, IReadOnlyList<string> Missing)
{
    /// <summary>The files of <see cref="Files"/> that aren't loose but kept in the archive (D17-6), by path.</summary>
    public IReadOnlyDictionary<string, ArchivedOriginal> Archived { get; init; } = KeptOriginals.None.Files;

    /// <summary>Every archived original found, also those taken out of the project since (D17-6).</summary>
    public KeptOriginals Kept { get; init; } = KeptOriginals.None;

    /// <summary>
    /// The files of <see cref="Missing"/> that were put back and then removed or renamed (D17-6), with the archived copy
    /// a build can use when the user says so.
    /// </summary>
    public IReadOnlyDictionary<string, ArchivedOriginal> Removed { get; init; } = KeptOriginals.None.Files;

    /// <summary>The file to read for one of <see cref="Files"/>: the loose file, or its copy in the archive.</summary>
    public string FullPath(string vamRoot, string file) =>
        Archived.TryGetValue(file, out var archived) ? archived.FullPath : ProjectFiles.ToFull(vamRoot, file);

    /// <summary>Why one of <see cref="Missing"/> wasn't found, in words.</summary>
    public string Reason(string missing) => 
        Removed.ContainsKey(missing) ? "put back from the archive, then removed or renamed in your VaM folder; the archive still has its copy"
        : Kept.Lost.GetValueOrDefault(missing)
            ?? (Kept.Loose.Contains(missing) ? "there a moment ago, but not when the files were listed: it was just moved, or it is hidden" : "not in Custom or Saves");
}

/// <summary>
/// Turns a project's included folders and files into the list of files it holds now (D17-2). A folder
/// is read when the project is resolved, so a file added to it after the project was saved is included.
/// Paths are relative to the VaM folder with forward slashes; only Custom and Saves can be included.
/// </summary>
public static class ProjectFiles
{
    /// <summary>The top folders of the VaM folder a package can hold files from.</summary>
    public static readonly IReadOnlyList<string> Roots = ["Custom", "Saves"];

    public static ResolvedProject Resolve(PackageProject project, string vamRoot, CancellationToken cancellationToken = default) =>
        Resolve(project, vamRoot, null, cancellationToken);

    /// <param name="archive">Where originals cleaned up after a build are found (D17-6): they are still part of the project. Loose files win.</param>
    /// <param name="useArchived">Files put back and then removed whose archived copy is to be used after all.</param>
    /// <param name="progress">Told how far checking the archived files is.</param>
    public static ResolvedProject Resolve(PackageProject project, string vamRoot, LooseArchive? archive, CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? useArchived = null, IProgress<ArchiveProgress>? progress = null)
    {
        for (var look = 1; ; look++)
        {
            var kept = archive?.Look(project, vamRoot, cancellationToken, progress) ?? KeptOriginals.None;
            var resolved = List(project, vamRoot, kept, useArchived ?? [], cancellationToken);
            // Every file a build recorded must be found or named as missing. One that was loose a moment ago and isn't
            // listed now was moved in between (a cleanup was applied): look again, then say so.
            var listed = resolved.Files.Concat(resolved.Missing).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var vanished = kept.Loose.Where(p => !listed.Contains(p) && IsIncluded(project, p)).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (vanished.Count == 0 && !resolved.Missing.Any(kept.Loose.Contains))
                return resolved;
            if (look == 2)
                return resolved with { Missing = [.. resolved.Missing, .. vanished] };
        }
    }

    private static ResolvedProject List(PackageProject project, string vamRoot, KeptOriginals kept, IReadOnlyCollection<string> useArchived, CancellationToken cancellationToken)
    {
        var archived = new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase);
        var removed = new Dictionary<string, ArchivedOriginal>(StringComparer.OrdinalIgnoreCase);
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        var agreed = project.LeftOutSince();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };

        foreach (var folder in project.Folders.Where(f => f is not null).Select(Normalize).Where(IsAllowed).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var full = ToFull(vamRoot, folder);
            if (!Directory.Exists(full))
            {
                // Its cleaned-up files stand for it, and each lost one is named below. What the user agreed to build
                // without (its files, or the folder itself) isn't asked about again.
                if (!agreed.Contains(folder) && !kept.Known.Any(f => IsUnder(f, folder) && IsIncluded(project, f)))
                    missing.Add(folder);
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(full, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                files.Add(ToRelative(vamRoot, file));
            }
        }

        foreach (var file in project.Files.Where(f => f is not null).Select(Normalize).Where(IsAllowed).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(ToFull(vamRoot, file)))
                files.Add(file);
            else if (kept.Copy(file) is null && !kept.Lost.ContainsKey(file))
                missing.Add(file);
        }

        // A file a build held that isn't loose any more: its archived copy, else it is missing. One taken out of
        // the project stays out, and one put back and then removed waits for the user to choose its copy.
        foreach (var (path, original) in kept.Files)
        {
            if (IsIncluded(project, path) && files.Add(path))
                archived[path] = original;
        }
        foreach (var (path, original) in kept.Removed)
        {
            if (!IsIncluded(project, path) || files.Contains(path))
                continue;
            if (useArchived.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(path);
                archived[path] = original;
            }
            else if (!kept.Answered.Contains(path))
            {
                removed[path] = original;
            }
        }
        missing.AddRange(kept.Lost.Keys.Concat(removed.Keys).Where(p => IsIncluded(project, p)).Order(StringComparer.OrdinalIgnoreCase));

        return new ResolvedProject(files.Where(f => IsIncluded(project, f)).ToList(), missing) { Archived = archived, Removed = removed, Kept = kept };
    }

    /// <summary>
    /// Whether a file or folder is in the package: listed as a file, or inside an included folder and not
    /// left out. The innermost included folder decides, so a folder ticked inside a left-out one counts,
    /// and a file listed on its own always counts.
    /// </summary>
    public static bool IsIncluded(PackageProject project, string path)
    {
        path = Normalize(path);
        if (path.Length == 0)
            return false;
        if (project.Files.Any(f => string.Equals(Normalize(f), path, StringComparison.OrdinalIgnoreCase)))
            return true;
        string? folder = null;
        foreach (var candidate in project.Folders.Select(Normalize))
        {
            if (candidate.Length == 0)
                continue;
            if (IsUnder(path, candidate) && (folder is null || candidate.Length > folder.Length))
                folder = candidate;
        }
        if (folder is null)
            return false;
        return !project.Excluded.Select(Normalize).Any(e =>
            e.Length > 0 && IsUnder(path, e) && IsUnder(e, folder) && !string.Equals(e, folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Puts a file or folder in the project (a tick in the picker). A folder is stored as a folder and
    /// takes over what was listed inside it; a file is listed on its own unless a folder already holds it.
    /// </summary>
    public static void Include(PackageProject project, string path, bool isFolder)
    {
        path = Normalize(path);
        if (isFolder)
        {
            project.Folders.RemoveAll(f => IsUnder(Normalize(f), path));
            project.Files.RemoveAll(f => IsUnder(Normalize(f), path));
            project.Excluded.RemoveAll(e => IsUnder(Normalize(e), path));
            project.Folders.Add(path);
            return;
        }
        project.Excluded.RemoveAll(e => string.Equals(Normalize(e), path, StringComparison.OrdinalIgnoreCase));
        // Asked for by name: its archived copy counts again, also when the file was removed after it was put back (D17-6).
        SetPutBack(project, path, false);
        if (!IsIncluded(project, path))
            project.Files.Add(path);
    }

    /// <summary>
    /// Takes a file or folder out of the project (an untick in the picker). Inside an included folder it is
    /// left out by an exclusion, so the rest of the folder, including files added later, stays in.
    /// </summary>
    public static void Exclude(PackageProject project, string path, bool isFolder)
    {
        path = Normalize(path);
        project.Files.RemoveAll(f => isFolder ? IsUnder(Normalize(f), path) : string.Equals(Normalize(f), path, StringComparison.OrdinalIgnoreCase));
        if (isFolder)
        {
            project.Folders.RemoveAll(f => IsUnder(Normalize(f), path));
            project.Excluded.RemoveAll(e => IsUnder(Normalize(e), path));
        }
        if (IsIncluded(project, path))
            project.Excluded.Add(path);
    }

    /// <summary>Marks a file as put back out of the archive, or takes the mark away (<see cref="PackageProject.PutBack"/>). True when that changed something.</summary>
    public static bool SetPutBack(PackageProject project, string path, bool marked)
    {
        var old = project.PutBack ?? [];
        if (old.Contains(path, StringComparer.OrdinalIgnoreCase) == marked)
            return false;
        // A new list: a look running in the background may still read the old one.
        var list = marked ? [.. old, path] : old.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList();
        project.PutBack = list.Count == 0 ? null : list;
        return true;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool IsUnder(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Forward slashes, no leading or trailing slash, "." dropped and ".." resolved against the part before
    /// it (a ".." with nothing before it is dropped, so a path never climbs above the VaM folder; whether
    /// it is still under Custom or Saves is <see cref="IsAllowed"/>'s question). Null gives "".
    /// </summary>
    public static string Normalize(string? path)
    {
        var parts = new List<string>();
        foreach (var part in (path ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            if (part == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }

    /// <summary>A path under Custom or Saves.</summary>
    public static bool IsAllowed(string relative) =>
        Roots.Any(r => IsUnder(relative, r));

    public static string ToFull(string vamRoot, string relative) =>
        Path.GetFullPath(Path.Combine(vamRoot, relative.Replace('/', Path.DirectorySeparatorChar)));

    public static string ToRelative(string vamRoot, string full) =>
        Path.GetRelativePath(vamRoot, full).Replace('\\', '/');
}
