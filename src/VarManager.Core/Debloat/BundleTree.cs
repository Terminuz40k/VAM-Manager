using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace VarManager.Core.Debloat;

/// <summary>
/// Which skin map a texture is (R1-5): the slot a scene or preset of the look puts it in, else a
/// guess from its file name ("faceD.jpg", "Torso_Normal.png", "Lips Decal.png").
/// </summary>
public static partial class SkinSlots
{
    public const string Diffuse = "Diffuse";
    public const string Specular = "Specular";
    public const string Gloss = "Gloss";
    public const string Normal = "Normal";
    public const string Detail = "Detail";
    public const string Decal = "Decal";
    public const string Other = "Other";

    /// <summary>The order the Skin folder lists them in.</summary>
    public static readonly string[] Order = [Diffuse, Specular, Gloss, Normal, Detail, Decal, Other];

    // VaM's skin storable: "faceDiffuseUrl" : "SELF:/Custom/Atom/Person/Textures/.../faceD.jpg".
    [GeneratedRegex("\"\\w*?(Diffuse|Specular|Gloss|Normal|Detail|Decal)Url\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SlotUrl();

    /// <summary>Adds the slot of every SELF:/ texture a scene or preset text names to <paramref name="slots"/>.</summary>
    public static void FromJson(string text, IDictionary<string, string> slots)
    {
        foreach (Match m in SlotUrl().Matches(text))
        {
            var url = m.Groups[2].Value.Replace('\\', '/');
            if (url.StartsWith(ReferenceRewriter.SelfPrefix, StringComparison.OrdinalIgnoreCase))
                url = url[ReferenceRewriter.SelfPrefix.Length..];
            else if (url.Contains(":/", StringComparison.Ordinal))
                continue; // a file in another package
            var slot = char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value[1..].ToLowerInvariant();
            slots.TryAdd(url, slot);
        }
    }

    /// <summary>A guess from the file name, for a texture nothing in the look puts in a slot.</summary>
    public static string Guess(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        var lower = stem.ToLowerInvariant();
        if (lower.Contains("decal"))
            return Decal;
        if (lower.Contains("normal") || lower.EndsWith("_nm") || lower.EndsWith("_nrm"))
            return Normal;
        if (lower.Contains("spec"))
            return Specular;
        if (lower.Contains("gloss") || lower.Contains("rough"))
            return Gloss;
        if (lower.Contains("diffuse") || lower.Contains("albedo") || lower.Contains("color"))
            return Diffuse;
        if (lower.Contains("detail"))
            return Detail;
        // VaM's own naming: faceD, torsoS, limbsG, genitalsN; also face_d.
        var last = stem.Length > 1 ? stem[^1] : ' ';
        var before = stem.Length > 1 ? stem[^2] : ' ';
        if (char.IsUpper(last) && (char.IsLower(before) || before is '_' or '-' or ' ')
            || before is '_' or '-' or ' ')
        {
            switch (char.ToUpperInvariant(last))
            {
                case 'D': return Diffuse;
                case 'S': return Specular;
                case 'G': return Gloss;
                case 'N': return Normal;
            }
        }
        return Other;
    }
}

/// <summary>What else a look carries that the folder view lists (R1-5): presets, and the skin slots its scenes use.</summary>
public sealed record BundleContents(IReadOnlyList<string> Presets, IReadOnlyDictionary<string, string> TextureSlots)
{
    public static readonly BundleContents Empty = new([], new Dictionary<string, string>());

    private const string PersonFolder = "Custom/Atom/Person/";
    private const string LegacyPresets = "Saves/Person/";

    /// <summary>Preset files: .vap under Custom/Atom/Person/&lt;type&gt;/, and the older .json under Saves/Person/&lt;type&gt;/.</summary>
    public static bool IsPreset(string entry) =>
        entry.StartsWith(PersonFolder, StringComparison.OrdinalIgnoreCase) && entry.EndsWith(".vap", StringComparison.OrdinalIgnoreCase)
        || entry.StartsWith(LegacyPresets, StringComparison.OrdinalIgnoreCase) && entry.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Appearance" for Custom/Atom/Person/Appearance/x.vap or Saves/Person/appearance/x.json.</summary>
    public static string PresetType(string entry)
    {
        var root = entry.StartsWith(PersonFolder, StringComparison.OrdinalIgnoreCase) ? PersonFolder : LegacyPresets;
        var rest = entry[root.Length..];
        var slash = rest.IndexOf('/');
        if (slash <= 0)
            return "Other";
        var type = rest[..slash];
        return char.ToUpperInvariant(type[0]) + type[1..];
    }

    /// <summary>Reads a .var's entry names and the skin slots in its scenes and presets. Reads the disk.</summary>
    public static BundleContents Read(string varPath)
    {
        using var zip = ZipFile.OpenRead(varPath);
        var presets = new List<string>();
        var slots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = AssetGrouper.Normalize(entry.FullName);
            if (IsPreset(name))
                presets.Add(name);
            var isScene = name.StartsWith("Saves/scene/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            if (!isScene && !IsPreset(name))
                continue;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            SkinSlots.FromJson(reader.ReadToEnd(), slots);
        }
        return new BundleContents(presets.Order(StringComparer.OrdinalIgnoreCase).ToList(), slots);
    }
}

/// <summary>A folder in the bundled content view: subfolders, items, and preset files.</summary>
public sealed record BundleFolder(string Name, IReadOnlyList<BundleFolder> Folders, IReadOnlyList<BundledItem> Items, IReadOnlyList<string> Presets)
{
    /// <summary>Everything below, items and presets counted alike.</summary>
    public int Count => Items.Count + Presets.Count + Folders.Sum(f => f.Count);
}

/// <summary>
/// Sorts a look's bundled content into folders by what it is (R1-5): Hair and Clothing (by
/// Female/Male when both occur), Morphs by their folder (female, female_genitalia, ...), Skin by
/// map (Diffuse, Specular, Gloss, Normal, Detail, Decal, Other), and Presets by type.
/// </summary>
public static class BundleTree
{
    public static IReadOnlyList<BundleFolder> Build(BundleReport report, BundleContents? contents = null)
    {
        contents ??= BundleContents.Empty;
        var folders = new List<BundleFolder>();
        Add(folders, "Hair", BySubfolder(Of(report, AssetKind.Hair), 2, alwaysSplit: false));
        Add(folders, "Clothing", BySubfolder(Of(report, AssetKind.Clothing), 2, alwaysSplit: false));
        Add(folders, "Morphs", BySubfolder(Of(report, AssetKind.Morph), 4, alwaysSplit: true));
        var skin = Of(report, AssetKind.Texture)
            .GroupBy(i => contents.TextureSlots.GetValueOrDefault(i.Item.Key) ?? SkinSlots.Guess(i.Item.Key))
            .OrderBy(g => Array.IndexOf(SkinSlots.Order, g.Key))
            .Select(g => new BundleFolder(g.Key, [], Sorted(g), []))
            .ToList();
        Add(folders, "Skin", (skin, []));
        var presets = contents.Presets
            .GroupBy(BundleContents.PresetType, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BundleFolder(g.Key, [], [], g.Order(StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
        if (presets.Count > 0)
            folders.Add(new BundleFolder("Presets", presets, [], []));
        return folders;
    }

    private static void Add(List<BundleFolder> folders, string name, (List<BundleFolder> Folders, List<BundledItem> Items) content)
    {
        if (content.Folders.Count > 0 || content.Items.Count > 0)
            folders.Add(new BundleFolder(name, content.Folders, content.Items, []));
    }

    private static IEnumerable<BundledItem> Of(BundleReport report, AssetKind kind) => report.Items.Where(i => i.Item.Kind == kind);

    /// <summary>
    /// Subfolders named by the path segment at <paramref name="at"/> ("Female" in Custom/Hair/Female/...,
    /// "female_genitalia" in Custom/Atom/Person/Morphs/female_genitalia/...). Without
    /// <paramref name="alwaysSplit"/>, a single subfolder is flattened.
    /// </summary>
    private static (List<BundleFolder>, List<BundledItem>) BySubfolder(IEnumerable<BundledItem> items, int at, bool alwaysSplit)
    {
        var groups = items
            .GroupBy(i => Segment(i.Item.Key, at), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (groups.Count == 0)
            return ([], []);
        if (groups.Count == 1 && !alwaysSplit)
            return ([], Sorted(groups[0]));
        return (groups.Select(g => new BundleFolder(g.Key, [], Sorted(g), [])).ToList(), []);
    }

    /// <summary>The path segment at <paramref name="at"/>, when a file name follows it; else "Other".</summary>
    private static string Segment(string path, int at)
    {
        var parts = path.Split('/');
        return parts.Length > at + 1 ? parts[at] : "Other";
    }

    private static List<BundledItem> Sorted(IEnumerable<BundledItem> items) =>
        items.OrderBy(i => i.Status).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
}
