using System.IO.Compression;
using System.Text.Json;
using VarManager.Core.TextureSets;

namespace VarManager.Core.Packages;

/// <summary>
/// A scene in a package, its Person atoms and its props (atoms that are neither people nor staging);
/// both null if its JSON couldn't be read.
/// </summary>
public sealed record SceneInfo(string Path, int? PersonAtoms, int? Props = null);

/// <summary>
/// A hair or clothing item in a package (D15-1): its .vam entry and what the .vam says about it.
/// The texts are null when the .vam leaves them out or can't be read.
/// </summary>
/// <param name="Path">The .vam entry, "Custom/Hair/Female/Creator/Bob/Bob.vam".</param>
/// <param name="Name">"displayName".</param>
/// <param name="Creator">"creatorName": who made the item, which may differ from the package's creator.</param>
/// <param name="Tags">"tags", comma-separated as VaM writes them ("Head,Long").</param>
/// <param name="ItemType">"itemType": "HairFemale", "ClothingMale" and so on.</param>
public sealed record WearableItem(string Path, string? Name = null, string? Creator = null, string? Tags = null, string? ItemType = null)
{
    public const string HairFolder = "Custom/Hair/";
    public const string ClothingFolder = "Custom/Clothing/";

    public bool IsHair => Path.StartsWith(HairFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>The display name, or the file name without ".vam".</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Name.Trim();

    /// <summary>"Female" or "Male", from the folder after Custom/Hair or Custom/Clothing; null when there is none.</summary>
    public string? Gender
    {
        get
        {
            var parts = Path.Split('/');
            if (parts.Length < 4)
                return null;
            return parts[2].ToLowerInvariant() switch
            {
                "female" => "Female",
                "male" => "Male",
                _ => null,
            };
        }
    }
}

/// <summary>What a package contains, from its file list and its scenes.</summary>
public sealed record ContentSummary
{
    public IReadOnlyList<SceneInfo> Scenes { get; init; } = [];

    /// <summary>Every hair and clothing item, in entry order (D15-1).</summary>
    public IReadOnlyList<WearableItem> Wearables { get; init; } = [];

    /// <summary>
    /// The hair and clothing items the package's scenes and presets use, as written there:
    /// "Creator.Package.12:/Custom/…/Bob.vam", "SELF:/Custom/…" or a plain path (D15-1).
    /// </summary>
    public IReadOnlyList<string> WearableUses { get; init; } = [];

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

    /// <summary>Texture sets in its presets and scenes (T8-1).</summary>
    public IReadOnlyList<TextureSetFound> TextureSets { get; init; } = [];

    /// <summary>Images under Custom/Atom/Person/Textures with their size (T8-1).</summary>
    public IReadOnlyList<TextureImage> TextureImages { get; init; } = [];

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
        var wearables = new List<WearableItem>();
        var uses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int presets = 0, hair = 0, clothing = 0, textures = 0;
        long total = 0;
        var textureScan = new PackageTextureScan();

        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (path.EndsWith('/'))
                continue;
            total += entry.Length;

            // Presets of any kind (appearance, hair, clothing) can put items on a Person (D15-1).
            if ((IsUnder(path, "Custom/Atom/Person/") && Has(path, ".vap")) || (IsUnder(path, "Saves/Person/") && Has(path, ".json")))
            {
                CollectUses(entry, uses, textureScan.Collector);
                textureScan.Collected(path);
            }

            if (IsUnder(path, "Saves/scene/") && Has(path, ".json"))
            {
                scenes.Add(Scene(path, entry, uses, textureScan.Collector));
                textureScan.Collected(path);
            }
            else if ((IsUnder(path, "Custom/Atom/Person/Appearance/") && Has(path, ".vap"))
                     || (IsUnder(path, "Saves/Person/appearance/") && Has(path, ".json")))
                presets++;
            else if (IsUnder(path, WearableItem.HairFolder) && Has(path, ".vam"))
            {
                hair++;
                wearables.Add(Wearable(path, entry));
            }
            else if (IsUnder(path, WearableItem.ClothingFolder) && Has(path, ".vam"))
            {
                clothing++;
                wearables.Add(Wearable(path, entry));
            }
            else if (IsUnder(path, "Custom/Atom/Person/Morphs/") && (Has(path, ".vmi") || Has(path, ".dsf")))
                morphs.Add(path[..path.LastIndexOf('.')]);
            else if (IsUnder(path, "Custom/Atom/Person/Textures/") && ImageExtensions.Any(x => Has(path, x)))
            {
                textures++;
                textureScan.AddImage(entry);
            }
        }

        var found = textureScan.Finish(zip);

        return new ContentSummary
        {
            Scenes = scenes,
            Wearables = wearables,
            WearableUses = uses.Order(StringComparer.OrdinalIgnoreCase).ToList(),
            AppearancePresets = presets,
            Hair = hair,
            Clothing = clothing,
            Morphs = morphs.Count,
            Textures = textures,
            TotalSize = total,
            TextureSets = found.Sets,
            TextureImages = found.Images,
        };
    }

    private static SceneInfo Scene(string path, ZipArchiveEntry entry, ISet<string> uses, TextureSlotCollector textures)
    {
        try
        {
            using var stream = entry.Open();
            var counts = SceneScanner.Count(stream, uses, textures);
            return new SceneInfo(path, counts.Persons, counts.Props);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or InvalidOperationException)
        {
            return new SceneInfo(path, null);
        }
    }

    /// <summary>The items a preset uses; a broken preset adds what was read before the error.</summary>
    private static void CollectUses(ZipArchiveEntry entry, ISet<string> uses, TextureSlotCollector textures)
    {
        try
        {
            using var stream = entry.Open();
            SceneScanner.Count(stream, uses, textures);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or InvalidOperationException)
        {
            // The rest of the package still counts.
        }
    }

    /// <summary>Bigger than this, a .vam isn't the small metadata file VaM writes: only its path is kept.</summary>
    private const long MaxVamSize = 256 * 1024;

    private static readonly JsonDocumentOptions Lenient = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>The item with the texts its .vam gives; just the path when the .vam can't be read.</summary>
    private static WearableItem Wearable(string path, ZipArchiveEntry entry)
    {
        if (entry.Length > MaxVamSize)
            return new WearableItem(path);
        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var doc = JsonDocument.Parse(reader.ReadToEnd(), Lenient);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new WearableItem(path);
            var root = doc.RootElement;
            return new WearableItem(path, Text(root, "displayName"), Text(root, "creatorName"), Text(root, "tags"), Text(root, "itemType"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            return new WearableItem(path);
        }
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text.Trim() : null;

    private static bool IsUnder(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    private static bool Has(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
