namespace VarManager.Textures.Genitals;

/// <summary>
/// The genitals UV template the masks are built from (T11-8a, decision A8): <c>G2F GENS (defaultmat).png</c>,
/// never the "HIGH RES" one. It isn't VaM's or the app's to ship, so the user puts it in the app's DAZ
/// files folder (<c>VarManagerData\DAZ files</c>), with the other files the Texture Studio reads (T11-8d).
/// </summary>
public static class GenitalTemplate
{
    public const string FileName = "G2F GENS (defaultmat).png";

    /// <summary>
    /// The template in the first of <paramref name="folders"/> that holds it, searched with their
    /// subfolders (the first path in name order wins, so the answer never changes between runs); null when
    /// none does. Folders that are missing or unreadable are skipped.
    /// </summary>
    public static string? Find(IEnumerable<string?> folders)
    {
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                continue;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
                var found = Directory.EnumerateFiles(folder, FileName, options).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (found is not null)
                    return Path.GetFullPath(found);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // An unreadable folder is skipped; the next one may hold it.
            }
        }
        return null;
    }
}
