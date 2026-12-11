using System.IO.Compression;

namespace VarManager.Textures.Converter;

/// <summary>
/// The images of a texture set for the bulk set job (T11-13): from folders (with their subfolders),
/// .var packages (their image entries, read only) and single image files. Each comes back as a job
/// input: a full path, or <c>C:\...\Creator.Package.1.var:/Custom/...</c> for a package entry
/// (<see cref="VarManager.Core.Packages.PackageEntryReader"/>). Nothing is ever written.
/// </summary>
public static class SetSources
{
    /// <summary>
    /// Every image of <paramref name="paths"/> in a fixed order: each path in the order given, its
    /// images by path (ordinal, case-insensitive); a file listed twice counts once. A package's images
    /// that are only the thumbnail of a preset or scene (an image next to a file of the same name) are left out.
    /// </summary>
    public static IReadOnlyList<string> Collect(IEnumerable<string> paths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var given in paths)
        {
            var path = Path.GetFullPath(given);
            IEnumerable<string> found;
            if (Directory.Exists(path))
                found = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Where(f => SourceMapAssigner.ImageExtensions.Contains(Path.GetExtension(f)))
                    .Order(StringComparer.OrdinalIgnoreCase);
            else if (File.Exists(path) && string.Equals(Path.GetExtension(path), ".var", StringComparison.OrdinalIgnoreCase))
                found = PackageImages(path).Select(entry => $"{path}:/{entry}");
            else if (File.Exists(path))
                found = SourceMapAssigner.ImageExtensions.Contains(Path.GetExtension(path))
                    ? [path]
                    : throw new ArgumentException($"\"{path}\" isn't an image, a folder or a .var package.");
            else
                throw new FileNotFoundException($"\"{path}\" doesn't exist.", path);
            foreach (var file in found)
            {
                if (seen.Add(file))
                    result.Add(file);
            }
        }
        return result;
    }

    /// <summary>The image entries of a package (forward slashes), sorted, without preset and scene thumbnails.</summary>
    public static IReadOnlyList<string> PackageImages(string varPath)
    {
        using var zip = ZipFile.OpenRead(varPath);
        var names = zip.Entries.Where(e => e.Length > 0 && !e.FullName.EndsWith('/')).Select(e => e.FullName.Replace('\\', '/').TrimStart('/')).ToList();
        var stems = new HashSet<string>(names.Where(n => !SourceMapAssigner.ImageExtensions.Contains(Path.GetExtension(n)))
            .Select(StemOf), StringComparer.OrdinalIgnoreCase);
        return names.Where(n => SourceMapAssigner.ImageExtensions.Contains(Path.GetExtension(n)) && !stems.Contains(StemOf(n)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

        static string StemOf(string entry) => entry[..^Path.GetExtension(entry).Length];
    }

    /// <summary>The file name without extension of an input (a path or a package entry).</summary>
    public static string NameOf(string input)
    {
        var slash = Math.Max(input.LastIndexOf('/'), input.LastIndexOf('\\'));
        return Path.GetFileNameWithoutExtension(input[(slash + 1)..]);
    }
}
