namespace VarManager.Core.Settings;

public enum FolderField
{
    VamRoot,
    ArchiveRoot,
    InboxFolder,
}

public sealed record FolderProblem(FolderField Field, string Message);

/// <summary>Outcome of checking the folder settings. Scanning is only allowed when it is valid.</summary>
public sealed class FolderValidation
{
    public FolderValidation(IReadOnlyList<FolderProblem> problems, VamFolders? vam, string? archiveRoot, string? inboxFolder)
    {
        Problems = problems;
        Vam = vam;
        ArchiveRoot = archiveRoot;
        InboxFolder = inboxFolder;
    }

    public IReadOnlyList<FolderProblem> Problems { get; }

    public bool IsValid => Problems.Count == 0;

    /// <summary>Derived VaM folders, set when the VaM root itself is usable.</summary>
    public VamFolders? Vam { get; }

    public string? ArchiveRoot { get; }

    public string? InboxFolder { get; }

    public string? ProblemFor(FolderField field) => Problems.FirstOrDefault(p => p.Field == field)?.Message;
}

/// <summary>
/// Checks the three folders before anything scans them. Besides existence, it rejects layouts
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

        var archive = CheckExisting(folders.ArchiveRoot, FolderField.ArchiveRoot, "Choose your archive folder.", problems);
        var inbox = CheckExisting(folders.InboxFolder, FolderField.InboxFolder, "Choose your inbox folder.", problems);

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

        return new FolderValidation(problems, vam, archive, inbox);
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
    public static bool IsSameOrInside(string path, string folder)
    {
        var p = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
        var f = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    private static string? CheckExisting(string? raw, FolderField field, string missingMessage, List<FolderProblem> problems)
    {
        var path = Normalize(raw);
        if (path is null)
        {
            problems.Add(new(field, string.IsNullOrWhiteSpace(raw) ? missingMessage : "This isn't a valid folder path."));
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
