namespace VarManager.Core.Debloat;

public enum AssetKind
{
    Hair,
    Clothing,
    Morph,
    Texture,
}

/// <summary>
/// One asset a look bundles (D12-1): the files that belong together and only work together. A
/// hair or clothing item is its .vam with the .vab geometry and .vaj defaults of the same name,
/// its thumbnail, and, when it is alone in its folder, the textures and presets in that folder. A
/// morph is its .vmi with the .vmb of the same name (or a .dsf on its own). A texture is one image.
/// </summary>
/// <param name="Key">The main file: the .vam, the .vmi (or .dsf), or the image.</param>
/// <param name="Files">Every entry of the item, the main file first, as written in the .var.</param>
public sealed record AssetItem(AssetKind Kind, string Key, IReadOnlyList<string> Files)
{
    /// <summary>"Bob" from ".../Bob/Bob.vam".</summary>
    public string Name => Path.GetFileNameWithoutExtension(Key);
}

/// <summary>Groups the entries of a .var into <see cref="AssetItem"/>s. Pure: works on entry names only.</summary>
public static class AssetGrouper
{
    private const string HairFolder = "Custom/Hair/";
    private const string ClothingFolder = "Custom/Clothing/";
    private const string MorphFolder = "Custom/Atom/Person/Morphs/";
    private const string TextureFolder = "Custom/Atom/Person/Textures/";

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".tif", ".tiff", ".tga", ".bmp"];

    public static IReadOnlyList<AssetItem> Group(IEnumerable<string> entries)
    {
        var names = entries.Select(Normalize).Where(n => !n.EndsWith('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var items = new List<AssetItem>();
        items.AddRange(Wearables(names, HairFolder, AssetKind.Hair));
        items.AddRange(Wearables(names, ClothingFolder, AssetKind.Clothing));
        items.AddRange(Morphs(names));
        items.AddRange(names
            .Where(n => IsUnder(n, TextureFolder) && IsImage(n))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(n => new AssetItem(AssetKind.Texture, n, [n])));
        return items;
    }

    private static IEnumerable<AssetItem> Wearables(List<string> names, string root, AssetKind kind)
    {
        var under = names.Where(n => IsUnder(n, root)).ToList();
        var mains = under.Where(n => Has(n, ".vam")).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var mainsPerFolder = mains.GroupBy(Folder, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var main in mains)
        {
            var folder = Folder(main);
            var stem = Stem(main);
            List<string> files;
            if (mainsPerFolder[folder] == 1)
            {
                // Alone in its folder: everything in it and below belongs to it (textures, presets),
                // except what sits next to another item further down.
                var nested = mains.Where(m => m != main && Folder(m).StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                    .Select(Folder).ToList();
                files = under.Where(n => IsIn(n, folder) && !nested.Any(f => IsIn(n, f))).ToList();
            }
            else
            {
                files = under.Where(n => string.Equals(Folder(n), folder, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Stem(n), stem, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            yield return new AssetItem(kind, main, MainFirst(main, files));
        }
    }

    private static IEnumerable<AssetItem> Morphs(List<string> names)
    {
        var morphs = names.Where(n => IsUnder(n, MorphFolder)).ToList();
        foreach (var group in morphs.Where(n => Has(n, ".vmi") || Has(n, ".vmb") || Has(n, ".dsf"))
                     .GroupBy(n => n[..n.LastIndexOf('.')], StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var main = group.FirstOrDefault(n => Has(n, ".vmi")) ?? group.FirstOrDefault(n => Has(n, ".dsf"));
            if (main is null)
                continue; // a .vmb without its .vmi isn't a morph VaM can load
            yield return new AssetItem(AssetKind.Morph, main, MainFirst(main, group.ToList()));
        }
    }

    private static IReadOnlyList<string> MainFirst(string main, List<string> files) =>
        [main, .. files.Where(f => !string.Equals(f, main, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The figure a morph file is for: "female", "male", "female_genitalia"…, the folder after
    /// Custom/Atom/Person/Morphs, in lower case. "" when the file isn't in a figure folder.
    /// </summary>
    public static string MorphFigure(string path)
    {
        if (!IsUnder(path, MorphFolder))
            return "";
        var end = path.IndexOf('/', MorphFolder.Length);
        return end < 0 ? "" : path[MorphFolder.Length..end].ToLowerInvariant();
    }

    public static string Normalize(string entry) => entry.Replace('\\', '/');

    private static string Folder(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    private static string Stem(string path) => Path.GetFileNameWithoutExtension(path);

    private static bool IsIn(string path, string folder) => path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string root) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase);

    private static bool Has(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static bool IsImage(string path) => ImageExtensions.Any(x => Has(path, x));
}
