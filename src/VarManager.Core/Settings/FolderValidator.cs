using VarManager.Core.Files;

namespace VarManager.Core.Settings;

public enum FolderField
{
    VamRoot,
    ArchiveRoot,
    InboxFolder,
    ToBeDeleted,
    Keep,
    DazLibrary,
}

public sealed record FolderProblem(FolderField Field, string Message);

/// <summary>Outcome of checking the folder settings. Scanning is only allowed when it is valid.</summary>
public sealed class FolderValidation
{
    public FolderValidation(IReadOnlyList<FolderProblem> problems, VamFolders? vam, string? archiveRoot, string? inboxFolder, string? toBeDeleted = null, string? keep = null, string? dazLibrary = null)
    {
        DazLibrary = dazLibrary;
        Problems = problems;
        Vam = vam;
        ArchiveRoot = archiveRoot;
        InboxFolder = inboxFolder;
        ToBeDeleted = toBeDeleted;
        Keep = keep;
    }

    public IReadOnlyList<FolderProblem> Problems { get; }

    /// <summary>
    /// True when packages can be scanned. A problem with the DAZ library (Phase 2, T2-2) doesn't
    /// count: it only affects Texture Studio, never the package library.
    /// </summary>
    public bool IsValid => Problems.All(p => p.Field == FolderField.DazLibrary);

    /// <summary>Derived VaM folders, set when the VaM root itself is usable.</summary>
    public VamFolders? Vam { get; }

    public string? ArchiveRoot { get; }

    public string? InboxFolder { get; }

    /// <summary>Where Delete moves packages (R1-3); null until the user chooses one.</summary>
    public string? ToBeDeleted { get; }

    /// <summary>Where Keep parks looks out of VaM while sorting (R1-13); null until the user chooses one.</summary>
    public string? Keep { get; }

    /// <summary>The user's DAZ library (Phase 2, T2-2); null until the user chooses one or when it doesn't exist.</summary>
    public string? DazLibrary { get; }

    public string? ProblemFor(FolderField field) => Problems.FirstOrDefault(p => p.Field == field)?.Message;
}

/// <summary>
/// Checks the folders before anything scans them. Only the VaM folder is required; the archive
/// and inbox may be left blank. Besides existence, it rejects layouts
/// that would make VaM load the archive or inbox (VaM scans AddonPackages recursively) or make
/// the archive and inbox overlap.
/// </summary>
public static class FolderValidator
{
    public static FolderValidation Validate(FolderSettings folders)
    {
        var problems = new List<FolderProblem>();

        var vamRoot = Normalize(folders.VamRoot);
        VamFolders? vam = null;
        if (vamRoot is null)
            problems.Add(new(FolderField.VamRoot, "Choose your VaM folder."));
        else if (!Directory.Exists(vamRoot))
            problems.Add(new(FolderField.VamRoot, "This folder doesn't exist."));
        else if (!Directory.Exists(new VamFolders(vamRoot).AddonPackages))
            problems.Add(new(FolderField.VamRoot, "This isn't a VaM folder: it has no AddonPackages folder."));
        else
            vam = new VamFolders(vamRoot);

        var archive = CheckOptional(folders.ArchiveRoot, FolderField.ArchiveRoot, problems);
        var inbox = CheckOptional(folders.InboxFolder, FolderField.InboxFolder, problems);

        if (vam is not null)
        {
            if (archive is not null && IsSameOrInside(archive, vam.AddonPackages))
                problems.Add(new(FolderField.ArchiveRoot, "The archive can't be inside AddonPackages: VaM would load every archived package."));
            else if (archive is not null && IsSameOrInside(vam.AddonPackages, archive))
                problems.Add(new(FolderField.ArchiveRoot, "The archive can't contain AddonPackages."));

            if (inbox is not null && IsSameOrInside(inbox, vam.AddonPackages))
                problems.Add(new(FolderField.InboxFolder, "The inbox can't be inside AddonPackages: VaM would load files before they're checked."));
            else if (inbox is not null && IsSameOrInside(vam.AddonPackages, inbox))
                problems.Add(new(FolderField.InboxFolder, "The inbox can't contain AddonPackages."));
        }

        if (archive is not null && inbox is not null
            && (IsSameOrInside(inbox, archive) || IsSameOrInside(archive, inbox))
            && problems.All(p => p.Field != FolderField.InboxFolder))
        {
            problems.Add(new(FolderField.InboxFolder, "The inbox and the archive must be separate folders, neither inside the other."));
        }

        // R1-3: deleted packages must not be loaded by VaM, scanned as archive copies or taken for downloads.
        var toBeDeleted = CheckOptional(folders.ToBeDeletedFolder, FolderField.ToBeDeleted, problems);
        if (toBeDeleted is not null)
        {
            foreach (var (other, name) in new[] { (vam?.AddonPackages, "AddonPackages"), (archive, "the archive"), (inbox, "the inbox") })
            {
                if (other is not null && (IsSameOrInside(toBeDeleted, other) || IsSameOrInside(other, toBeDeleted)))
                {
                    problems.Add(new(FolderField.ToBeDeleted, $"The To be deleted folder and {name} must be separate folders, neither inside the other."));
                    break;
                }
            }
        }

        // R1-13: kept looks must not be loaded by VaM, taken for archive copies, downloads or deleted packages.
        var keep = CheckOptional(folders.KeepFolder, FolderField.Keep, problems);
        if (keep is not null)
        {
            foreach (var (other, name) in new[] { (vam?.AddonPackages, "AddonPackages"), (archive, "the archive"), (inbox, "the inbox"), (toBeDeleted, "the To be deleted folder") })
            {
                if (other is not null && (IsSameOrInside(keep, other) || IsSameOrInside(other, keep)))
                {
                    problems.Add(new(FolderField.Keep, $"The Keep folder and {name} must be separate folders, neither inside the other."));
                    break;
                }
            }
        }

        // T2-2: the DAZ library is only read, never written, so it may sit anywhere.
        var dazLibrary = CheckOptional(folders.DazLibrary, FolderField.DazLibrary, problems);

        return new FolderValidation(problems, vam, archive, inbox,
            problems.Any(p => p.Field == FolderField.ToBeDeleted) ? null : toBeDeleted,
            problems.Any(p => p.Field == FolderField.Keep) ? null : keep,
            dazLibrary);
    }

    /// <summary>Full path without surrounding quotes, whitespace or a trailing separator; null if blank or malformed.</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var trimmed = path.Trim().Trim('"').Trim();
        if (trimmed.Length == 0)
            return null;

        try
        {
            var full = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(full);
            return full.Length > (root?.Length ?? 0) ? Path.TrimEndingDirectorySeparator(full) : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or somewhere below it (case-insensitive).</summary>
    public static bool IsSameOrInside(string path, string folder) => PathRules.IsSameOrInside(path, folder);

    /// <summary>Archive and inbox are optional: blank is fine, but a folder that is set must exist.</summary>
    private static string? CheckOptional(string? raw, FolderField field, List<FolderProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var path = Normalize(raw);
        if (path is null)
        {
            problems.Add(new(field, "This isn't a valid folder path."));
            return null;
        }
        if (!Directory.Exists(path))
        {
            problems.Add(new(field, "This folder doesn't exist."));
            return null;
        }
        return path;
    }
}
