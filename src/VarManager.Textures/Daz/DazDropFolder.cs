using System.Text;

namespace VarManager.Textures.Daz;

/// <summary>
/// The app's own folder for the DAZ files Texture Studio needs (user decision, T2-2):
/// <c>VarManagerData\DAZ files\</c>. The app creates an empty folder for each required file plus a
/// README saying what goes where, and the user drops their own copies in. It lives next to the exe,
/// so it moves with the portable app; it is never in git or in the exe (texture hard rule 7).
/// </summary>
public static class DazDropFolder
{
    public const string FolderName = "DAZ files";

    public const string ReadmeName = "README.txt";

    /// <summary>The drop-in folder inside the app's data directory.</summary>
    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, FolderName);

    /// <summary>
    /// True for a folder that is a DAZ files folder: named <see cref="FolderName"/> with the README in it.
    /// A job's DAZ roots (convert's "daz") are plain paths, so the job scans such a root whole, the
    /// same way the studio's scan did (<see cref="DazLibraryScanner.Scan(IReadOnlyList{string}, IReadOnlyList{DazRoute}?, CancellationToken, IReadOnlyCollection{string}?)"/>).
    /// </summary>
    public static bool IsDropFolder(string folder) =>
        string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), FolderName, StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(folder, ReadmeName));

    /// <summary>
    /// Creates the folder, one subfolder per required file and the README. Never deletes, moves or
    /// changes the user's files; only the README is rewritten, and only when its text changed.
    /// </summary>
    public static string Ensure(string dataDirectory, IReadOnlyList<DazRoute>? routes = null)
    {
        routes ??= DazLibraryScanner.Routes;
        var root = PathIn(dataDirectory);
        Directory.CreateDirectory(root);
        foreach (var folder in Folders(routes))
            Directory.CreateDirectory(Path.Combine(root, folder));

        var readme = Path.Combine(root, ReadmeName);
        var text = Readme(routes);
        if (!File.Exists(readme) || File.ReadAllText(readme) != text)
            File.WriteAllText(readme, text, new UTF8Encoding(false));
        return root;
    }

    /// <summary>The folder (relative, with the OS separator) each required file goes in, each once, in file order.</summary>
    public static IReadOnlyList<string> Folders(IReadOnlyList<DazRoute> routes) =>
        routes.SelectMany(r => r.Files)
            .Select(f => FolderOf(f.Path))
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The folder (relative, with the OS separator) a required file's path pattern goes in: the pattern without its file name.</summary>
    public static string FolderOf(string pattern)
    {
        var parts = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(Path.DirectorySeparatorChar, parts[..^1]);
    }

    private static string Readme(IReadOnlyList<DazRoute> routes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("DAZ files for Var Manager's Texture Studio");
        sb.AppendLine("==========================================");
        sb.AppendLine();
        sb.AppendLine("Copy the files below from your DAZ library into the matching folders here.");
        sb.AppendLine("Var Manager only reads them. Keep this folder when you update the app, so you");
        sb.AppendLine("don't have to find the files again. They are your licensed DAZ content: don't");
        sb.AppendLine("share this folder.");
        sb.AppendLine();
        sb.AppendLine("In your DAZ library the files are under data\\DAZ 3D\\ or data\\Cayman\\.");
        sb.AppendLine("'*' in a name stands for any characters. Settings > DAZ library shows what is");
        sb.AppendLine("still missing. You only need the routes for the skins you convert.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in routes)
        {
            sb.AppendLine();
            sb.AppendLine($"{route.Name}");
            foreach (var file in route.Files)
            {
                var path = file.Path.Replace('/', '\\');
                var again = seen.Add(path) ? "" : " (same file as above)";
                sb.AppendLine($"  {path}{again}");
                sb.AppendLine($"      from: {file.Product}");
                if (file.Library is not null)
                    sb.AppendLine($"      in your DAZ library: {file.Library}");
            }
            if (route.Requires.Count > 0)
                sb.AppendLine($"  also needs: {string.Join(", ", route.Requires.Select(id => routes.FirstOrDefault(r => r.Id == id)?.Name ?? id))}");
        }
        return sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
    }
}
