using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Masks;

/// <summary>
/// Caches generated region masks in a folder the caller owns, next to the UV map cache in app data
/// (docs/phase2/SPEC.md 4.3: generated per UV set and resolution, cached, never shipped or
/// committed). Rebuildable and safe to delete.
/// </summary>
/// <remarks>
/// The key holds the .dsf files' identity (path, size, time), the rule file's hash, the tile and
/// resolution and the mask name, so a tuned rule or a replaced file is a miss. The values are
/// stored as raw floats (deflated): a cache hit gives exactly what generating would, so job
/// outputs stay byte-identical either way. A hit reads no .dsf file.
/// </remarks>
public sealed class RegionMaskCache
{
    private const int FormatVersion = 1;

    private static readonly byte[] Magic = "VMMASK01"u8.ToArray();

    private readonly Dictionary<UvMapSource, RegionMaskGenerator> _generators = [];

    public RegionMaskCache(string folder) => Folder = Path.GetFullPath(folder);

    public string Folder { get; }

    /// <summary>The mask from the cache, or generated (with <paramref name="maps"/>, built for <paramref name="tile"/>) and saved.</summary>
    public PlanarImage GetOrGenerate(UvMapSource source, VamTile tile, UvTileMaps maps, string mask, MaskRuleSet? rules = null)
    {
        rules ??= MaskRuleSet.Default;
        var path = PathFor(source, tile, maps.Resolution, mask, rules, out var key);
        if (TryLoad(path, key, maps.Resolution) is { } cached)
            return cached;

        RegionMaskGenerator? generator;
        lock (_generators)
        {
            if (!_generators.TryGetValue(source, out generator) || !ReferenceEquals(generator.Rules, rules))
                _generators[source] = generator = new RegionMaskGenerator(source.Geometry, rules);
        }
        var image = generator.Generate(maps, mask);
        Save(path, key, image[0]);
        return image;
    }

    /// <summary>True when the mask is cached (a later call reads no .dsf file).</summary>
    public bool Contains(UvMapSource source, VamTile tile, int resolution, string mask, MaskRuleSet? rules = null)
    {
        var path = PathFor(source, tile, resolution, mask, rules ?? MaskRuleSet.Default, out var key);
        return TryLoad(path, key, resolution) is not null;
    }

    private string PathFor(UvMapSource source, VamTile tile, int resolution, string mask, MaskRuleSet rules, out string key)
    {
        foreach (var dsf in new[] { source.GeometryPath, source.UvSetPath })
        {
            if (string.Equals(Path.GetDirectoryName(dsf), Folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The mask cache folder must not be the folder of {dsf}: derived data never goes next to DAZ files.");
        }
        key = $"v{FormatVersion}|{source.Identity}|{rules.Hash}|{tile.Signature}|{resolution}|{mask.ToLowerInvariant()}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        var safe = string.Concat($"{tile.Name}-{mask}".Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return Path.Combine(Folder, $"mask-{safe}-{resolution}-{hash}.bin");
    }

    private static PlanarImage? TryLoad(string path, string key, int resolution)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var file = File.OpenRead(path);
            var magic = new byte[Magic.Length];
            file.ReadExactly(magic);
            if (!magic.AsSpan().SequenceEqual(Magic))
                return null;
            using var deflate = new DeflateStream(file, CompressionMode.Decompress);
            using var reader = new BinaryReader(deflate);
            if (reader.ReadString() != key || reader.ReadInt32() != resolution)
                return null;
            var values = new float[checked(resolution * resolution)];
            deflate.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
            return PlanarImage.FromPlanes(resolution, resolution, values);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or OverflowException
            or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Save(string path, string key, float[] values)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = File.Create(temp))
            {
                file.Write(Magic);
                using var deflate = new DeflateStream(file, CompressionLevel.Fastest);
                using var writer = new BinaryWriter(deflate);
                writer.Write(key);
                writer.Write((int)Math.Sqrt(values.Length));
                writer.Flush();
                deflate.Write(MemoryMarshal.AsBytes(values.AsSpan()));
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A cache that can't be written only costs a regeneration next time.
            try
            {
                File.Delete(temp);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
