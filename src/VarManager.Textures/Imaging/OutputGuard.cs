namespace VarManager.Textures.Imaging;

/// <summary>
/// Texture hard rule 1: never write into an input folder. Checks whether an output path lies in an
/// input's folder or anywhere below it, after resolving symbolic links and junctions on the way.
/// </summary>
public static class OutputGuard
{
    /// <summary>True when <paramref name="outputPath"/> is inside <paramref name="folder"/> or one of its subfolders.</summary>
    public static bool IsInside(string outputPath, string folder)
    {
        var output = Resolve(Path.GetFullPath(outputPath));
        var root = Resolve(Path.GetFullPath(folder));
        return WithSeparator(output).StartsWith(WithSeparator(root), StringComparison.OrdinalIgnoreCase);
    }

    private static string WithSeparator(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        return Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
    }

    /// <summary>Throws when <paramref name="outputPath"/> lies in the folder of any of <paramref name="inputPaths"/>.</summary>
    public static void EnsureOutsideInputs(string outputPath, params string[] inputPaths)
    {
        foreach (var input in inputPaths)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(input));
            if (folder is not null && IsInside(outputPath, folder))
                throw new InvalidOperationException(
                    $"Won't write {outputPath}: it is inside the input's folder {folder} (texture rule 1). Choose another output folder.");
        }
    }

    /// <summary>
    /// Replaces the deepest existing ancestor that is a link (symbolic link or junction) with its
    /// final target, repeatedly, so two spellings of the same folder compare equal. 8.3 short names
    /// aren't expanded.
    /// </summary>
    private static string Resolve(string fullPath)
    {
        var path = Path.TrimEndingDirectorySeparator(fullPath);
        for (var guard = 0; guard < 32; guard++)
        {
            var changed = false;
            for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (!info.Exists || info.LinkTarget is null)
                    continue;
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target is null)
                    break;
                var rest = Path.GetRelativePath(current, path);
                path = Path.TrimEndingDirectorySeparator(rest == "." ? target.FullName : Path.Combine(target.FullName, rest));
                changed = true;
                break;
            }
            if (!changed)
                return path;
        }
        return path;
    }
}
