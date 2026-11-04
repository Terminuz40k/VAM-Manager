using System.IO.Compression;
using System.Text.Json;

namespace VarManager.Core.Packages;

/// <summary>
/// A scene in a package, its Person atoms and its props (atoms that are neither people nor staging);
/// both null if its JSON couldn't be read.
/// </summary>
public sealed record SceneInfo(string Path, int? PersonAtoms, int? Props = null);

/// <summary>What a package contains, from its file list and its scenes.</summary>
public sealed record ContentSummary
{
    public IReadOnlyList<SceneInfo> Scenes { get; init; } = [];

    /// <summary>
    /// Appearance presets: .vap under Custom/Atom/Person/Appearance, plus legacy look presets
    /// (.json under Saves/Person/appearance), which VaM still loads.
    /// </summary>
    public int AppearancePresets { get; init; }

    /// <summary>Hair items (one .vam each under Custom/Hair).</summary>
    public int Hair { get; init; }

    /// <summary>Clothing items (one .vam each under Custom/Clothing).</summary>
    public int Clothing { get; init; }

    /// <summary>
    /// Morphs under Custom/Atom/Person/Morphs, in VaM's .vmi format or DAZ's .dsf. A morph shipped
    /// in both formats (same path, different extension) counts once.
    /// </summary>
    public int Morphs { get; init; }

    /// <summary>Image files under Custom/Atom/Person/Textures.</summary>
    public int Textures { get; init; }

    /// <summary>Uncompressed size of every file in the package.</summary>
    public long TotalSize { get; init; }

    public int PersonAtoms => Scenes.Sum(s => s.PersonAtoms ?? 0);

    public int UnreadableScenes => Scenes.Count(s => s.PersonAtoms is null);
}

/// <summary>Builds a <see cref="ContentSummary"/> from an open .var, one entry at a time.</summary>
public static class ContentSummarizer
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".tif", ".tiff", ".tga", ".bmp"];

    public static ContentSummary Summarize(ZipArchive zip)
    {
        var scenes = new List<SceneInfo>();
        var morphs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int presets = 0, hair = 0, clothing = 0, textures = 0;
        long total = 0;

        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (path.EndsWith('/'))
                continue;
            total += entry.Length;

            if (IsUnder(path, "Saves/scene/") && Has(path, ".json"))
                scenes.Add(Scene(path, entry));
            else if ((IsUnder(path, "Custom/Atom/Person/Appearance/") && Has(path, ".vap"))
                     || (IsUnder(path, "Saves/Person/appearance/") && Has(path, ".json")))
                presets++;
            else if (IsUnder(path, "Custom/Hair/") && Has(path, ".vam"))
                hair++;
            else if (IsUnder(path, "Custom/Clothing/") && Has(path, ".vam"))
                clothing++;
            else if (IsUnder(path, "Custom/Atom/Person/Morphs/") && (Has(path, ".vmi") || Has(path, ".dsf")))
                morphs.Add(path[..path.LastIndexOf('.')]);
            else if (IsUnder(path, "Custom/Atom/Person/Textures/") && ImageExtensions.Any(x => Has(path, x)))
                textures++;
        }

        return new ContentSummary
        {
            Scenes = scenes,
            AppearancePresets = presets,
            Hair = hair,
            Clothing = clothing,
            Morphs = morphs.Count,
            Textures = textures,
            TotalSize = total,
        };
    }

    private static SceneInfo Scene(string path, ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            var counts = SceneScanner.Count(stream);
            return new SceneInfo(path, counts.Persons, counts.Props);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            return new SceneInfo(path, null);
        }
    }

    private static bool IsUnder(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    private static bool Has(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
