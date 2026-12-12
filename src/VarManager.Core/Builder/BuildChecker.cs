namespace VarManager.Core.Builder;

/// <summary>
/// Runs the reference check (D17-3) on a project as it is on disk now: resolves its files, reads the
/// JSON it holds and hands everything to <see cref="BuildRewriter"/>. Reads only; nothing is written.
/// </summary>
public static class BuildChecker
{
    /// <summary>Files that come with a file of the same name, as VaM's builder adds them with it.</summary>
    private static readonly Dictionary<string, string[]> Companions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".json"] = [".jpg"],
        [".vap"] = [".jpg"],
        [".vam"] = [".jpg", ".vaj", ".vab"],
        [".scene"] = [".jpg"],
        [".assetbundle"] = [".jpg"],
        [".vmi"] = [".vmb"],
    };

    public static BuildCheck Run(PackageProject project, string vamRoot, BuildCatalogue catalogue, CancellationToken cancellationToken = default, LooseArchive? archive = null,
        IProgress<ArchiveProgress>? progress = null)
    {
        var resolved = ProjectFiles.Resolve(project, vamRoot, archive, cancellationToken, progress: progress);
        return BuildRewriter.Check(new BuildInput
        {
            Creator = project.Creator,
            PackageName = project.PackageName,
            Files = resolved.Files,
            ReadText = relative => Read(resolved.FullPath(vamRoot, relative)),
            Disk = new ProjectDisk(vamRoot, resolved.Kept),
            Catalogue = catalogue,
            StandardOption = ReferenceOptions.Normalize(project.StandardReferenceOption, ReferenceOptions.Latest),
            ScriptOption = ReferenceOptions.Normalize(project.ScriptReferenceOption, ReferenceOptions.Exact),
            Fixes = project.ReferenceFixes.Where(f => f.Key is not null && !string.IsNullOrEmpty(f.Value))
                .ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal),
        }, cancellationToken);
    }

    /// <summary>
    /// The file "Add it" puts in the project, with the files that go with it when they exist (a morph's
    /// .vmb, an item's .vaj and .vab, a thumbnail), as VaM's builder adds them.
    /// </summary>
    /// <param name="kept">Originals kept in the archive (D17-6): found like loose files.</param>
    public static IReadOnlyList<string> WithCompanions(string vamRoot, string relative, KeptOriginals? kept = null)
    {
        var list = new List<string> { relative };
        var ext = Path.GetExtension(relative);
        if (!Companions.TryGetValue(ext, out var extensions))
            return list;
        var disk = new ProjectDisk(vamRoot, kept);
        foreach (var companion in extensions)
        {
            if (disk.Find(relative[..^ext.Length] + companion) is { } found && !list.Contains(found, StringComparer.OrdinalIgnoreCase))
                list.Add(found);
        }
        return list;
    }

    private static string? Read(string full)
    {
        try
        {
            return BuildText.Decode(File.ReadAllBytes(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
