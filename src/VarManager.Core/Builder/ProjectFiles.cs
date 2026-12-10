namespace VarManager.Core.Builder;

/// <summary>The files a project includes right now, relative to the VaM folder, and what it names that is gone.</summary>
/// <param name="Files">Every included file, sorted, each once.</param>
/// <param name="Missing">Included files and folders that aren't on disk any more.</param>
public sealed record ResolvedProject(IReadOnlyList<string> Files, IReadOnlyList<string> Missing);

/// <summary>
/// Turns a project's included folders and files into the list of files it holds now (D17-2). A folder
/// is read when the project is resolved, so a file added to it after the project was saved is included.
/// Paths are relative to the VaM folder with forward slashes; only Custom and Saves can be included.
/// </summary>
public static class ProjectFiles
{
    /// <summary>The top folders of the VaM folder a package can hold files from.</summary>
    public static readonly IReadOnlyList<string> Roots = ["Custom", "Saves"];

    public static ResolvedProject Resolve(PackageProject project, string vamRoot, CancellationToken cancellationToken = default)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };

        foreach (var folder in project.Folders.Where(f => f is not null).Select(Normalize).Where(IsAllowed).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var full = ToFull(vamRoot, folder);
            if (!Directory.Exists(full))
            {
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
            else
                missing.Add(file);
        }

        return new ResolvedProject(files.Where(f => IsIncluded(project, f)).ToList(), missing);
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
