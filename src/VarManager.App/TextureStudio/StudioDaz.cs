using System.IO;
using VarManager.Textures.Daz;

namespace VarManager.App.TextureStudio;

/// <summary>The G2F figure and UV set from a DAZ scan, or why they aren't there.</summary>
/// <param name="Figure">Genesis2Female.dsf, or null.</param>
/// <param name="UvSet">Base Female.dsf (VaM's base female UV layout), or null.</param>
public sealed record G2fFiles(bool Available, string Text, string? Figure, string? UvSet);

/// <summary>What the Texture Studio needs from the DAZ library scan (T2-2) that Settings runs.</summary>
public static class StudioDaz
{
    /// <summary>The route the body swap, cleanup and brow jobs read: the G2F figure and its base UV set.</summary>
    public const string G2fRouteId = "g2f";

    public const string FigureFile = "Genesis2Female.dsf";

    public const string BaseUvSetFile = "Base Female.dsf";

    public static G2fFiles G2f(DazLibraryScan? scan)
    {
        if (scan is null)
            return new G2fFiles(false, "Looking for the DAZ files… (Settings > DAZ library)", null, null);
        var route = scan.Route(G2fRouteId);
        if (route is null)
            return new G2fFiles(false, "The DAZ requirements list has no G2F route.", null, null);
        var figure = route.Files.FirstOrDefault(f => IsFile(f.File.Path, FigureFile))?.FoundAt;
        var uvSet = route.Files.FirstOrDefault(f => IsFile(f.File.Path, BaseUvSetFile))?.FoundAt;
        return route.Available && figure is not null && uvSet is not null
            ? new G2fFiles(true, "Available: the G2F figure and its Base Female UV set were found.", figure, uvSet)
            : new G2fFiles(false, $"Not available: {route.Describe()}. {SeeList}", figure, uvSet);
    }

    /// <summary>The end of a "not available" line: the DAZ files card says what to copy where.</summary>
    public const string SeeList = "The DAZ files list above shows which files to copy and where to put them.";

    /// <summary>
    /// One row per DAZ file the routes <paramref name="routeIds"/> need, the routes they build on first
    /// (Convert's Victoria 4 route needs the G2F files too), each file once.
    /// </summary>
    /// <param name="dropRoot">The app's DAZ files folder, for the folder to put a file in; null when unknown.</param>
    public static IReadOnlyList<DazFileRow> Rows(DazLibraryScan scan, IReadOnlyList<string> routeIds, string? dropRoot)
    {
        var routes = new List<DazRouteStatus>();
        foreach (var id in routeIds)
            AddWithDependencies(scan, id, routes, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return routes.SelectMany(r => r.Files)
            .DistinctBy(f => f.File.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => Row(f, scan, dropRoot))
            .ToList();
    }

    private static void AddWithDependencies(DazLibraryScan scan, string id, List<DazRouteStatus> routes, HashSet<string> visiting)
    {
        var route = scan.Route(id);
        if (route is null || routes.Contains(route) || !visiting.Add(route.Route.Id))
            return;
        foreach (var dependency in route.Route.Requires)
            AddWithDependencies(scan, dependency, routes, visiting);
        routes.Add(route);
    }

    private static DazFileRow Row(DazFileStatus status, DazLibraryScan scan, string? dropRoot)
    {
        var pattern = status.File.Path.Replace('\\', '/');
        var (name, hint) = ReadableName(pattern[(pattern.LastIndexOf('/') + 1)..]);
        string? foundIn = null;
        string? foundShort = null;
        if (status.FoundAt is { } at)
        {
            var root = scan.Roots.FirstOrDefault(r => IsUnder(at, r));
            var isDrop = root is not null && dropRoot is not null && SamePath(root, dropRoot);
            foundIn = isDrop ? "the DAZ files folder" : "your DAZ library";
            foundShort = root is null ? at : Path.GetRelativePath(root, at);
        }
        return new DazFileRow(
            name,
            hint,
            status.File.Product,
            status.File.Library ?? LibraryFolder(pattern),
            dropRoot is null ? null : Path.Combine(dropRoot, DazDropFolder.FolderOf(pattern)),
            status.FoundAt,
            foundIn,
            foundShort);
    }

    /// <summary>
    /// Where a required file sits in a DAZ library, from its path pattern: Cayman's own files are under
    /// data\Cayman\, the figures and their UV sets under data\DAZ 3D\Genesis …\. A pattern that starts
    /// deeper (Genesis 8.1's "Female 8_1/…") gets "…" for the folders it doesn't name.
    /// </summary>
    public static string LibraryFolder(string pattern)
    {
        var parts = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var folder = string.Join('\\', parts[..^1]);
        var prefix = parts[0].Equals("Cayman", StringComparison.OrdinalIgnoreCase) ? "data"
            : parts[0].StartsWith("Genesis ", StringComparison.OrdinalIgnoreCase) ? @"data\DAZ 3D"
            : @"data\DAZ 3D\…";
        return folder.Length == 0 ? prefix + @"\" : $@"{prefix}\{folder}\";
    }

    /// <summary>"gg_*.dsf" reads as "gg_….dsf" with a hint saying what it stands for; a plain name is itself.</summary>
    public static (string Name, string? Hint) ReadableName(string fileName)
    {
        var star = fileName.IndexOf('*');
        if (star < 0)
            return (fileName, null);
        var start = fileName[..star];
        return (fileName.Replace("*", "…"), start.Length > 0 ? $"any file whose name starts with {start}" : "any file with this ending");
    }

    private static bool IsUnder(string path, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(full, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the path's file name is exactly <paramref name="fileName"/> (case ignored), so "Old Base Female.dsf" doesn't count.</summary>
    internal static bool IsFile(string path, string fileName) =>
        string.Equals(StudioSourceRow.FileName(path), fileName, StringComparison.OrdinalIgnoreCase);
}
