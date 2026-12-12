namespace VarManager.Core.Files;

/// <summary>Path comparisons used by the safety rules. Windows paths: case-insensitive.</summary>
public static class PathRules
{
    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or somewhere below it.</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        var p = WithSeparator(Path.GetFullPath(path));
        var f = WithSeparator(Path.GetFullPath(folder));
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The path with one separator at its end. A drive root (E:\) already has one: trimming never removes it,
    /// so adding another would give a doubled separator and nothing would ever be found inside a root folder (U2-6 review).
    /// </summary>
    private static string WithSeparator(string full) =>
        Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The one move allowed inside the archive (D16-1, user decision): a whole .var renamed into another
    /// folder of the same archive, on the same drive, with its file name unchanged (case included), never
    /// into or out of <c>_reuploads</c>. Its bytes never change and it never leaves the archive. Undo
    /// moves it back under the same rule.
    /// </summary>
    public static bool IsArchiveSortMove(string source, string destination, string? archiveRoot) =>
        !string.IsNullOrEmpty(archiveRoot)
        && IsSameOrInside(source, archiveRoot)
        && IsSameOrInside(destination, archiveRoot)
        && SameVolume(source, destination)
        && string.Equals(Path.GetExtension(source), ".var", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFileName(source), Path.GetFileName(destination), StringComparison.Ordinal)
        && !InReuploads(source, archiveRoot) && !InReuploads(destination, archiveRoot);

    /// <summary>
    /// Whether a file action needs VaM closed (hard rule 5): any of <paramref name="touched"/> in AddonPackages,
    /// or <paramref name="removed"/> (a file taken away or changed) in the VaM folder's Custom or Saves, which
    /// VaM reads loose (D17-4's cleanup of loose originals). Writing a new file there doesn't need it, except one
    /// put back out of the archive (<see cref="PutBack"/>).
    /// </summary>
    public static bool NeedsVamClosed(IEnumerable<string> touched, string? removed, string? addonPackages, string? vamRoot)
    {
        if (!string.IsNullOrEmpty(addonPackages) && touched.Any(p => IsSameOrInside(p, addonPackages)))
            return true;
        return removed is not null && IsLoose(removed, vamRoot);
    }

    /// <summary>
    /// The file a copy puts back out of the archive (D17-6: cleaned-up originals, or the undo of a cleanup), which
    /// counts as changed for <see cref="NeedsVamClosed"/>; null for a copy from anywhere else.
    /// </summary>
    public static string? PutBack(string source, string? destination, string? archiveRoot) =>
        !string.IsNullOrEmpty(archiveRoot) && IsSameOrInside(source, archiveRoot) ? destination : null;

    /// <summary>True for a path in the VaM folder's Custom or Saves folder.</summary>
    public static bool IsLoose(string path, string? vamRoot) =>
        !string.IsNullOrEmpty(vamRoot)
        && (IsSameOrInside(path, Path.Combine(vamRoot, "Custom")) || IsSameOrInside(path, Path.Combine(vamRoot, "Saves")));

    private static bool InReuploads(string path, string archiveRoot)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(archiveRoot), Path.GetFullPath(path));
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(s => string.Equals(s, Index.IndexRecord.ReuploadsFolder, StringComparison.OrdinalIgnoreCase));
    }
}
