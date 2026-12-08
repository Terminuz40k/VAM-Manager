using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Masks;

/// <summary>
/// Caches generated region masks in a folder the caller owns, next to the UV map cache in app data
/// (docs/phase2/SPEC.md 4.3: generated per UV set and resolution, cached, never shipped or
/// committed). Rebuildable and safe to delete.
/// </summary>
/// <remarks>
/// The <see cref="CacheFile"/> format the UV caches use (SHA-256 of the payload, full key inside,
/// any failure while loading is a miss and the mask is generated again). The key holds the .dsf
/// files' identity (path, size, time), the rule file's hash, the tile, the whole tile table, the resolution and the mask
/// name, so a tuned rule or a replaced file is a miss. The values are stored as raw floats: a hit
/// gives exactly what generating would, so job outputs stay byte-identical either way. A hit reads
/// no .dsf file. The folder may not overlap a .dsf file's folder in either direction.
/// </remarks>
public sealed class RegionMaskCache
{
    /// <summary>Bump when the file layout or the meaning of any stored value changes.</summary>
    private const int FormatVersion = 2;

    private static readonly byte[] Magic = "VMMASK02"u8.ToArray();

    private readonly Dictionary<UvMapSource, RegionMaskGenerator> _generators = [];

    public RegionMaskCache(string folder) => Folder = Path.GetFullPath(folder);

    public string Folder { get; }

    /// <summary>The mask from the cache, or generated (with <paramref name="maps"/>, built for <paramref name="tile"/>) and saved.</summary>
    public PlanarImage GetOrGenerate(UvMapSource source, VamTile tile, UvTileMaps maps, string mask, MaskRuleSet? rules = null)
    {
        rules ??= MaskRuleSet.Default;
        var path = PathFor(source, tile, maps.Resolution, mask, rules, out var key);
        if (Read(path, key, maps.Resolution) is { } cached)
            return cached;

        RegionMaskGenerator? generator;
        lock (_generators)
        {
            if (!_generators.TryGetValue(source, out generator) || !ReferenceEquals(generator.Rules, rules))
                _generators[source] = generator = new RegionMaskGenerator(source.Geometry, rules);
        }
        var image = generator.Generate(maps, mask);
        var values = image[0];
        CacheFile.Write(path, Magic, key, writer =>
        {
            writer.Write(maps.Resolution);
            CacheFile.WriteFloats(writer, values);
        });
        return image;
    }

    /// <summary>True when the mask is cached (a later call reads no .dsf file).</summary>
    public bool Contains(UvMapSource source, VamTile tile, int resolution, string mask, MaskRuleSet? rules = null)
    {
        var path = PathFor(source, tile, resolution, mask, rules ?? MaskRuleSet.Default, out var key);
        return Read(path, key, resolution) is not null;
    }

    internal string PathFor(UvMapSource source, VamTile tile, int resolution, string mask, MaskRuleSet rules, out string key)
    {
        CacheFile.CheckFolder(Folder, [source.GeometryPath, source.UvSetPath]);
        // The skin groups (for finding openings) come from every tile of the default table, so all of it is in the key.
        var table = string.Join(";", VamTileTable.Default.Tiles.Select(t => t.Signature));
        key = $"v{FormatVersion}|{source.Identity}|{rules.Hash}|{tile.Signature}|{table}|{resolution}|{mask.ToLowerInvariant()}";
        var safe = string.Concat($"{tile.Name}-{mask}".Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return Path.Combine(Folder, $"mask-{safe}-{resolution}-{CacheFile.KeyHash(key)}.bin");
    }

    private static PlanarImage? Read(string path, string key, int resolution) =>
        CacheFile.TryRead(path, Magic, key, reader =>
        {
            var stored = reader.ReadInt32();
            if (stored != resolution || stored is < 1 or > 16384)
                throw new InvalidDataException($"Resolution {stored} doesn't match {resolution}.");
            var values = CacheFile.ReadFloats(reader, stored * stored);
            foreach (var v in values)
            {
                if (!(v >= 0f && v <= 1f))
                    throw new InvalidDataException("A mask value is outside 0..1.");
            }
            return PlanarImage.FromPlanes(stored, stored, values);
        });
}
