using System.IO.Compression;
using System.Text.Json;
using VarManager.Core.Packages;

namespace VarManager.Core.TextureSets;

/// <summary>What a package holds for the texture set index (T8-1).</summary>
public sealed record PackageTextures(IReadOnlyList<TextureSetFound> Sets, IReadOnlyList<TextureImage> Images)
{
    public static readonly PackageTextures None = new([], []);
}

/// <summary>
/// Collects a package's texture sets and texture images while its entries are visited (T8-1):
/// the sets of every preset and scene (through <see cref="Collector"/>, which rides along with the
/// scene scan), and the size of every image under Custom/Atom/Person/Textures, read from its header.
/// <see cref="Finish"/> fills in the size of each set's maps that are in the same package.
/// </summary>
public sealed class PackageTextureScan
{
    public const string TexturesFolder = "Custom/Atom/Person/Textures/";

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".tif", ".tiff", ".tga", ".bmp"];

    private readonly List<TextureSetFound> _sets = [];
    private readonly List<ZipArchiveEntry> _images = [];

    /// <summary>Pass to <see cref="SceneScanner.Count"/> for each preset or scene, then call <see cref="Collected"/>.</summary>
    public TextureSlotCollector Collector { get; } = new();

    /// <summary>Files that can hold a <c>textures</c> storable: presets under Custom/Atom/Person, legacy ones under Saves/Person, scenes.</summary>
    public static bool IsSetSource(string entry) =>
        (IsUnder(entry, "Custom/Atom/Person/") && Has(entry, ".vap"))
        || ((IsUnder(entry, "Saves/Person/") || IsUnder(entry, "Saves/scene/")) && Has(entry, ".json"));

    public static bool IsTextureImage(string entry) => IsUnder(entry, TexturesFolder) && IsImage(entry);

    public static bool IsImage(string path) => ImageExtensions.Any(x => Has(path, x));

    /// <summary>Takes the sets the collector found in <paramref name="source"/> (also after a JSON error: atoms read whole before it count).</summary>
    public void Collected(string source)
    {
        foreach (var found in Collector.Take())
            _sets.Add(ToFound(found, source));
    }

    public void AddImage(ZipArchiveEntry entry) => _images.Add(entry);

    /// <summary>
    /// Reads the image headers and returns what was found. Maps that point into this package
    /// (<c>SELF:/</c> or a bare file name next to the preset) get their size from the image's header.
    /// </summary>
    public PackageTextures Finish(ZipArchive zip)
    {
        var sizes = new Dictionary<string, (int? W, int? H)>(StringComparer.OrdinalIgnoreCase);
        var images = new List<TextureImage>(_images.Count);
        foreach (var entry in _images)
        {
            var path = Normalize(entry.FullName);
            var (w, h) = ReadSize(entry);
            sizes[path] = (w, h);
            images.Add(new TextureImage(path, w, h));
        }

        if (_sets.Count == 0)
            return new PackageTextures([], images);

        Dictionary<string, ZipArchiveEntry>? byName = null;
        var sets = new List<TextureSetFound>(_sets.Count);
        foreach (var set in _sets)
        {
            var maps = new List<TextureSlotPath>(set.Maps.Count);
            foreach (var map in set.Maps)
            {
                var local = TexturePaths.LocalEntry(map.Path, set.Source);
                if (local is null)
                {
                    maps.Add(map);
                    continue;
                }
                if (!sizes.TryGetValue(local, out var size))
                {
                    // A map outside the Textures folder (a bare name next to a scene): read it once.
                    byName ??= zip.Entries.Where(e => !e.FullName.EndsWith('/'))
                        .GroupBy(e => Normalize(e.FullName), StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    size = byName.TryGetValue(local, out var entry) && IsImage(local) ? ReadSize(entry) : (null, null);
                    sizes[local] = size;
                }
                maps.Add(map with { Width = size.W, Height = size.H });
            }
            sets.Add(set with { Maps = maps });
        }
        return new PackageTextures(sets, images);
    }

    /// <summary>
    /// The texture sets and images of a package on disk, for a record indexed before T8-1: reads only
    /// presets, scenes and image headers. Throws on I/O errors (a locked file), so the caller can retry later.
    /// </summary>
    public static PackageTextures ScanFile(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return Scan(zip);
    }

    public static PackageTextures Scan(ZipArchive zip)
    {
        var scan = new PackageTextureScan();
        foreach (var entry in zip.Entries)
        {
            var path = Normalize(entry.FullName);
            if (path.EndsWith('/'))
                continue;
            if (IsSetSource(path))
                scan.Read(entry, path);
            else if (IsTextureImage(path))
                scan.AddImage(entry);
        }
        return scan.Finish(zip);
    }

    /// <summary>Streams one preset or scene through the collector; a broken file adds what was read before the error.</summary>
    public void Read(ZipArchiveEntry entry, string path)
    {
        try
        {
            using var stream = entry.Open();
            SceneScanner.Count(stream, null, Collector);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or InvalidOperationException)
        {
            // Keep what was complete before the error.
        }
        Collected(path);
    }

    /// <summary>Turns collected slots into a set, maps in VaM's zone and map order.</summary>
    public static TextureSetFound ToFound(CollectedTextures found, string source)
    {
        var maps = new List<TextureSlotPath>();
        foreach (var (key, value) in found.Slots)
        {
            if (TextureSlots.TryParseKey(key, out var zone, out var map))
                maps.Add(new TextureSlotPath(zone, map, value));
        }
        maps.Sort((a, b) => TextureSlots.Order(a.Zone, a.Map).CompareTo(TextureSlots.Order(b.Zone, b.Map)));
        // A legacy preset (Saves/Person/*.json) holds its Person as an atom, but it is a preset: no atom.
        var atom = IsLegacyPreset(source) ? null : found.Atom;
        return new TextureSetFound { Source = source, Atom = atom, Character = found.Character, Maps = maps };
    }

    /// <summary>A legacy look preset under Saves/Person, as an entry or a loose file's full path.</summary>
    public static bool IsLegacyPreset(string source)
    {
        var path = "/" + source.Replace('\\', '/').TrimStart('/');
        return path.Contains("/Saves/Person/", StringComparison.OrdinalIgnoreCase);
    }

    private static (int? W, int? H) ReadSize(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            return ImageHeader.TryRead(stream, out var w, out var h, entry.Name) ? (w, h) : (null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any broken image: no size, and the scan goes on.
            return (null, null);
        }
    }

    private static string Normalize(string entry) => entry.Replace('\\', '/').TrimStart('/');

    private static bool IsUnder(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    private static bool Has(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
