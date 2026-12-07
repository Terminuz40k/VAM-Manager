using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Uv;

/// <summary>
/// The mesh and UV set files one tile is built from. The .dsf files are read only when a tile has
/// to be built, so a cache hit never parses them.
/// </summary>
public sealed class UvMapSource
{
    private DsfGeometry? _geometry;
    private DsfUvSet? _uvSet;

    public UvMapSource(string geometryPath, string uvSetPath)
    {
        GeometryPath = Path.GetFullPath(geometryPath);
        UvSetPath = Path.GetFullPath(uvSetPath);
    }

    public string GeometryPath { get; }

    public string UvSetPath { get; }

    public DsfGeometry Geometry => _geometry ??= DsfReader.LoadGeometry(GeometryPath);

    public DsfUvSet UvSet => _uvSet ??= DsfReader.LoadUvSet(UvSetPath);

    /// <summary>True once either file has been parsed (tests use it to prove a cache hit read no .dsf).</summary>
    internal bool AnyLoaded => _geometry is not null || _uvSet is not null;

    /// <summary>Path + size + last write time of both files: a changed or replaced file misses the cache.</summary>
    internal string Identity => FileIdentity(GeometryPath) + "|" + FileIdentity(UvSetPath);

    private static string FileIdentity(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException($"DSF file not found: {path}", path);
        return $"{path.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
    }
}

/// <summary>
/// Caches built <see cref="UvTileMaps"/> in a folder the caller owns (app data in the app, a temp or
/// out/ folder in tests); docs/phase2/SPEC.md 4.2 and 12: rebuildable, safe to delete. One file per
/// source identity + tile + resolution. Nothing is ever written next to the .dsf files.
/// </summary>
/// <remarks>
/// A file holds the per-triangle tables and the per-texel triangle map, deflate-compressed (the
/// gutter is long runs of −1). The full cache key is stored inside and checked on load, so a hash
/// collision or a file from another version is a miss, not wrong data. A damaged file is rebuilt.
/// Saves go to a temp file first and then replace the old one, so a crash never leaves half a file.
/// </remarks>
public sealed class UvMapCache
{
    /// <summary>Bump when the file layout or the meaning of any stored value changes.</summary>
    private const int FormatVersion = 1;

    private static readonly byte[] Magic = "VMUVMAP1"u8.ToArray();

    public UvMapCache(string folder) => Folder = Path.GetFullPath(folder);

    public string Folder { get; }

    /// <summary>The cached maps for this tile and resolution, built and saved on a miss.</summary>
    public UvTileMaps GetOrBuild(UvMapSource source, VamTile tile, int resolution)
    {
        var path = PathFor(source, tile, resolution, out var key);
        if (TryLoad(path, key) is { } cached)
            return cached;
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, tile, resolution);
        Save(path, key, maps);
        return maps;
    }

    /// <summary>True when the tile is in the cache (a later <see cref="GetOrBuild"/> won't read the .dsf files).</summary>
    public bool Contains(UvMapSource source, VamTile tile, int resolution) =>
        TryLoad(PathFor(source, tile, resolution, out var key), key) is not null;

    internal string PathFor(UvMapSource source, VamTile tile, int resolution, out string key)
    {
        foreach (var dsf in new[] { source.GeometryPath, source.UvSetPath })
        {
            if (string.Equals(Path.GetDirectoryName(dsf), Folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The UV map cache folder must not be the folder of {dsf}: derived data never goes next to DAZ files.");
        }
        key = $"v{FormatVersion}|{source.Identity}|{tile.Signature}|{resolution}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        var safeTile = string.Concat(tile.Name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
        return Path.Combine(Folder, $"uvmaps-{safeTile}-{resolution}-{hash}.bin");
    }

    private static UvTileMaps? TryLoad(string path, string key)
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
            using var reader = new BinaryReader(new BufferedStream(deflate, 1 << 20));
            if (reader.ReadString() != key)
                return null;
            var tile = reader.ReadString();
            var resolution = reader.ReadInt32();
            var surfaceNames = new string[reader.ReadInt32()];
            for (var i = 0; i < surfaceNames.Length; i++)
                surfaceNames[i] = reader.ReadString();
            var islandCount = reader.ReadInt32();
            var n = reader.ReadInt32();
            var polygon = ReadInts(reader, n);
            var island = ReadInts(reader, n);
            var surface = ReadInts(reader, n);
            var uv = ReadFloats(reader, 6 * n);
            var positions = ReadFloats(reader, 9 * n);
            var triangle = ReadInts(reader, checked(resolution * resolution));
            return new UvTileMaps(tile, resolution, surfaceNames, islandCount, polygon, island, surface, uv, positions, triangle);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or OverflowException
            or OutOfMemoryException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Save(string path, string key, UvTileMaps maps)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                file.Write(Magic);
                using var deflate = new DeflateStream(file, CompressionLevel.Fastest);
                using var writer = new BinaryWriter(new BufferedStream(deflate, 1 << 20));
                writer.Write(key);
                writer.Write(maps.Tile);
                writer.Write(maps.Resolution);
                writer.Write(maps.SurfaceNames.Length);
                foreach (var name in maps.SurfaceNames)
                    writer.Write(name);
                writer.Write(maps.IslandCount);
                writer.Write(maps.TriangleCount);
                WriteInts(writer, maps.TrianglePolygon);
                WriteInts(writer, maps.TriangleIsland);
                WriteInts(writer, maps.TriangleSurface);
                WriteFloats(writer, maps.TriangleUv);
                WriteFloats(writer, maps.TrianglePositions);
                WriteInts(writer, maps.Triangle);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            // A cache that can't be written only costs a rebuild next time.
            TryDelete(temp);
        }
        catch (UnauthorizedAccessException)
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static int[] ReadInts(BinaryReader reader, int count)
    {
        var values = new int[count];
        reader.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    private static float[] ReadFloats(BinaryReader reader, int count)
    {
        var values = new float[count];
        reader.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    private static void WriteInts(BinaryWriter writer, int[] values)
    {
        writer.Flush();
        writer.BaseStream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private static void WriteFloats(BinaryWriter writer, float[] values)
    {
        writer.Flush();
        writer.BaseStream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
    }
}
