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
/// gutter is long runs of −1), in the <see cref="CacheFile"/> format: the full key is checked on
/// load, a damaged file is rebuilt, saves are atomic.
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
        CacheFile.CheckFolder(Folder, [source.GeometryPath, source.UvSetPath]);
        key = $"v{FormatVersion}|{source.Identity}|{tile.Signature}|{resolution}";
        var safeTile = string.Concat(tile.Name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
        return Path.Combine(Folder, $"uvmaps-{safeTile}-{resolution}-{CacheFile.KeyHash(key)}.bin");
    }

    private static UvTileMaps? TryLoad(string path, string key) =>
        CacheFile.TryRead(path, Magic, key, reader =>
        {
            var tile = reader.ReadString();
            var resolution = reader.ReadInt32();
            var surfaceNames = CacheFile.ReadStrings(reader);
            var islandCount = reader.ReadInt32();
            var n = reader.ReadInt32();
            var polygon = CacheFile.ReadInts(reader, n);
            var island = CacheFile.ReadInts(reader, n);
            var surface = CacheFile.ReadInts(reader, n);
            var uv = CacheFile.ReadFloats(reader, 6 * n);
            var positions = CacheFile.ReadFloats(reader, 9 * n);
            var triangle = CacheFile.ReadInts(reader, checked(resolution * resolution));
            return new UvTileMaps(tile, resolution, surfaceNames, islandCount, polygon, island, surface, uv, positions, triangle);
        });

    private static void Save(string path, string key, UvTileMaps maps) =>
        CacheFile.Write(path, Magic, key, writer =>
        {
            writer.Write(maps.Tile);
            writer.Write(maps.Resolution);
            CacheFile.WriteStrings(writer, maps.SurfaceNames);
            writer.Write(maps.IslandCount);
            writer.Write(maps.TriangleCount);
            CacheFile.WriteInts(writer, maps.TrianglePolygon);
            CacheFile.WriteInts(writer, maps.TriangleIsland);
            CacheFile.WriteInts(writer, maps.TriangleSurface);
            CacheFile.WriteFloats(writer, maps.TriangleUv);
            CacheFile.WriteFloats(writer, maps.TrianglePositions);
            CacheFile.WriteInts(writer, maps.Triangle);
        });
}
