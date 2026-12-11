using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// Caches hop A and composed hop B correspondences in a folder the caller owns (app data in the app, a temp or out/
/// folder in tests); docs/phase2/SPEC.md 15.4: a route's correspondence depends only on the route
/// and the resolution, so it is built once and every skin on that route only samples. One file per
/// route + tile table + source files + tile + resolution. Nothing is ever written next to the .dsf files.
/// </summary>
/// <remarks>
/// The same approach as <see cref="UvMapCache"/>: the full key is stored inside and checked on load
/// (a hash collision or an old format is a miss, never wrong data), a damaged file is rebuilt, and
/// saves go through a temp file that then replaces the old one. A file holds the per-texel map and
/// graft bytes, then u, v only for texels that read a source, then (format 3) a flag and the
/// derivative's 4 half-precision values for the same texels, deflate-compressed.
/// </remarks>
public sealed class CorrespondenceCache
{
    /// <summary>
    /// Bump when the file layout or the meaning of any stored value changes.
    /// 3 (T11-6a): the per-texel derivative (<see cref="TileCorrespondence.Jacobian"/>) follows u, v.
    /// </summary>
    private const int FormatVersion = 3;

    private static readonly byte[] Magic = "VMCORR03"u8.ToArray();

    private readonly Action<string>? _log;

    /// <param name="folder">Where cache files go.</param>
    /// <param name="log">Receives one line per lookup: a cache hit, or a build and save.</param>
    public CorrespondenceCache(string folder, Action<string>? log = null)
    {
        Folder = Path.GetFullPath(folder);
        _log = log;
    }

    public string Folder { get; }

    /// <summary>
    /// The cached correspondence of <paramref name="tile"/> at <paramref name="resolution"/>, built and
    /// saved on a miss. <paramref name="uvMaps"/>, when given, caches the tile's rasterized UV maps too.
    /// </summary>
    public TileCorrespondence GetOrBuild(HopASource source, VamTile tile, int resolution, UvMapCache? uvMaps = null)
    {
        var path = PathFor(source, tile, resolution, out var key);
        var watch = Stopwatch.StartNew();
        if (TryLoad(path, key) is { } cached)
        {
            _log?.Invoke($"correspondence cache hit: route {source.RouteId}, tile {tile.Name}, {resolution} ({Path.GetFileName(path)}, {watch.ElapsedMilliseconds} ms)");
            return cached;
        }
        var target = uvMaps?.GetOrBuild(source.Target, tile, resolution);
        var built = HopA.Build(source, tile, resolution, target, _log);
        Save(path, key, built);
        _log?.Invoke($"correspondence cache miss: route {source.RouteId}, tile {tile.Name}, {resolution} built and saved in {watch.ElapsedMilliseconds} ms ({Path.GetFileName(path)})");
        return built;
    }

    /// <summary>True when the correspondence is in the cache (a later <see cref="GetOrBuild"/> reads no .dsf).</summary>
    public bool Contains(HopASource source, VamTile tile, int resolution) =>
        TryLoad(PathFor(source, tile, resolution, out var key), key) is not null;

    /// <summary>
    /// The cached composed correspondence of a hop B route (G8.1, G9), built and saved on a miss.
    /// Hop A's result (the <c>g3</c> route) is cached too and shared with G8 skins; a hit on the
    /// composed file reads neither hop A's cache nor any .dsf.
    /// </summary>
    public TileCorrespondence GetOrBuild(HopBSource source, VamTile tile, int resolution, UvMapCache? uvMaps = null)
    {
        var path = PathFor(source, tile, resolution, out var key);
        var watch = Stopwatch.StartNew();
        if (TryLoad(path, key) is { } cached)
        {
            _log?.Invoke($"correspondence cache hit: route {source.RouteId}, tile {tile.Name}, {resolution} ({Path.GetFileName(path)}, {watch.ElapsedMilliseconds} ms)");
            return cached;
        }
        var hopA = GetOrBuild(source.HopA, tile, resolution, uvMaps);
        var built = HopB.Compose(hopA, source.Lookup(_log), out _, _log, source.ReachUv, source.EyeDiscs(_log));
        Save(path, key, built);
        _log?.Invoke($"correspondence cache miss: route {source.RouteId}, tile {tile.Name}, {resolution} built and saved in {watch.ElapsedMilliseconds} ms ({Path.GetFileName(path)})");
        return built;
    }

    /// <summary>True when the composed correspondence is in the cache.</summary>
    public bool Contains(HopBSource source, VamTile tile, int resolution) =>
        TryLoad(PathFor(source, tile, resolution, out var key), key) is not null;

    /// <summary>
    /// The cached source islands of a hop A route (T11-4 source padding), built and saved on a miss.
    /// They depend on the route's files and tile table only, not on a tile or resolution.
    /// </summary>
    public SourceIslands GetOrBuildIslands(HopASource source)
    {
        CheckFolder(source.AllPaths);
        var key = $"v{FormatVersion}|islands v{SourceIslands.AlgorithmVersion}|{TableSignature(source.Tiles)}|{source.Identity}";
        return GetOrBuildIslands(source.RouteId, key, () => SourceIslands.Build(source));
    }

    /// <summary>The cached source islands of a hop B route (its target layout), built and saved on a miss.</summary>
    public SourceIslands GetOrBuildIslands(HopBSource source)
    {
        CheckFolder(source.AllPaths);
        var key = $"v{FormatVersion}|islands v{SourceIslands.AlgorithmVersion}|hopB v{HopB.AlgorithmVersion}|{TableSignature(source.Tiles)}|{TableSignature(source.HopA.Tiles)}|{source.Identity}";
        return GetOrBuildIslands(source.RouteId, key, () => SourceIslands.Build(source, _log));
    }

    private SourceIslands GetOrBuildIslands(string routeId, string key, Func<SourceIslands> build)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        var safe = string.Concat(routeId.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_'));
        var path = Path.Combine(Folder, $"islands-{safe}-{hash}.bin");
        if (TryLoad(path, key, IslandMagic, ReadIslands) is { } cached)
        {
            _log?.Invoke($"source islands cache hit: route {routeId} ({Path.GetFileName(path)})");
            return cached;
        }
        var built = build();
        Save(path, key, IslandMagic, writer =>
        {
            writer.Write(built.RouteId);
            WriteStrings(writer, built.Maps);
            for (var m = 0; m < built.Maps.Count; m++)
            {
                var triangles = built.Triangles(m);
                writer.Write(triangles.Length);
                writer.Flush();
                writer.BaseStream.Write(MemoryMarshal.AsBytes(triangles.AsSpan()));
            }
            // Island ids per triangle (−1 count: none).
            for (var m = 0; m < built.Maps.Count; m++)
            {
                var components = built.Components(m);
                writer.Write(components?.Length ?? -1);
                writer.Flush();
                if (components is not null)
                    writer.BaseStream.Write(MemoryMarshal.AsBytes(components.AsSpan()));
            }
            // 3D corners per triangle (−1 count: none; islands v3).
            for (var m = 0; m < built.Maps.Count; m++)
            {
                var positions = built.Positions(m);
                writer.Write(positions?.Length ?? -1);
                writer.Flush();
                if (positions is not null)
                    writer.BaseStream.Write(MemoryMarshal.AsBytes(positions.AsSpan()));
            }
        });
        _log?.Invoke($"source islands cache miss: route {routeId} built and saved ({Path.GetFileName(path)})");
        return built;
    }

    private static readonly byte[] IslandMagic = "VMISLE03"u8.ToArray();

    private static SourceIslands? ReadIslands(BinaryReader reader)
    {
        var route = reader.ReadString();
        var maps = ReadStrings(reader);
        var triangles = new float[maps.Length][];
        for (var m = 0; m < maps.Length; m++)
        {
            var count = reader.ReadInt32();
            if (count < 0 || count % 6 != 0 || count > 60_000_000)
                return null;
            triangles[m] = new float[count];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(triangles[m].AsSpan()));
        }
        int[][]? components = new int[maps.Length][];
        for (var m = 0; m < maps.Length; m++)
        {
            var count = reader.ReadInt32();
            if (count == -1)
            {
                components = null;
                continue;
            }
            if (count != triangles[m].Length / 6 || components is null)
                return null;
            components[m] = new int[count];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(components[m].AsSpan()));
        }
        float[][]? positions = new float[maps.Length][];
        for (var m = 0; m < maps.Length; m++)
        {
            var count = reader.ReadInt32();
            if (count == -1)
            {
                positions = null;
                continue;
            }
            if (count != triangles[m].Length / 6 * 9 || positions is null)
                return null;
            positions[m] = new float[count];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(positions[m].AsSpan()));
        }
        // The constructor refuses non-finite values (InvalidDataException): a miss, never bad data.
        return new SourceIslands(route, maps, triangles, components, positions);
    }

    internal string PathFor(HopASource source, VamTile tile, int resolution, out string key)
    {
        CheckFolder(source.AllPaths);
        key = $"v{FormatVersion}|{TableSignature(source.Tiles)}|{source.Identity}|{tile.Signature}|{resolution}";
        return FileFor(source.RouteId, tile, resolution, key);
    }

    /// <summary>Hop B's key holds hop A's whole key, so anything that changes hop A misses here too.</summary>
    internal string PathFor(HopBSource source, VamTile tile, int resolution, out string key)
    {
        PathFor(source.HopA, tile, resolution, out var hopAKey);
        CheckFolder(source.AllPaths);
        // The eye surfaces (T11-11): their reach and registration are in the key; the skin's keys are as before.
        var reach = (source.ReachUv > 0 ? FormattableString.Invariant($" reach {source.ReachUv:R}") : "")
            + (source.RegisterEyeDiscs ? " eyes v1 (disc registration, reach on unpainted)" : "");
        key = $"v{FormatVersion}|hopB v{HopB.AlgorithmVersion} gap {HopBLookup.GapUv:R}{reach}|{TableSignature(source.Tiles)}|{source.Identity}|{hopAKey}";
        return FileFor(source.RouteId, tile, resolution, key);
    }

    private void CheckFolder(IEnumerable<string> dsfPaths)
    {
        foreach (var dsf in dsfPaths)
        {
            // Texture rule 1: never write into the DAZ library. The cache may not be the .dsf's
            // folder, inside it, or a folder that contains it (such as the library root).
            var dsfFolder = Path.GetDirectoryName(Path.GetFullPath(dsf))!;
            if (OutputGuard.IsInside(Folder, dsfFolder) || OutputGuard.IsInside(dsfFolder, Folder))
                throw new InvalidOperationException($"The correspondence cache folder {Folder} overlaps the folder of {dsf}: derived data never goes into the DAZ library.");
        }
    }

    private string FileFor(string routeId, VamTile tile, int resolution, string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        var safe = string.Concat((routeId + "-" + tile.Name).Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_'));
        return Path.Combine(Folder, $"corr-{safe}-{resolution}-{hash}.bin");
    }

    /// <summary>A changed tile table must never hit an old cache.</summary>
    private static string TableSignature(TileTable table) =>
        table.RouteId + ":" + string.Join(";", table.Maps.Select(m => $"{m.Map}={string.Join(",", m.FigureGroups)}/{string.Join(",", m.GraftGroups)}"))
        + ":udim=" + string.Join(",", table.Udim.Select(u => $"{u.Tile}={u.Map}")) + ":ignoredUdim=" + string.Join(",", table.IgnoredUdim)
        + ":ignored=" + string.Join(",", table.IgnoredGraftGroups);

    private static TileCorrespondence? TryLoad(string path, string key) =>
        TryLoad(path, key, Magic, ReadCorrespondence);

    private static TileCorrespondence? ReadCorrespondence(BinaryReader reader)
    {
        var route = reader.ReadString();
        var tile = reader.ReadString();
        var resolution = reader.ReadInt32();
        var maps = ReadStrings(reader);
        var grafts = ReadStrings(reader);
        var unmapped = reader.ReadInt32();
        var stats = new GraftProjectionStats(reader.ReadInt32(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        if (resolution <= 0)
            return null;
        var n = checked(resolution * resolution);
        if (unmapped < 0 || unmapped > n || stats.Texels < 0 || stats.Texels > n)
            return null;
        var map = new sbyte[n];
        var graft = new sbyte[n];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(map.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(graft.AsSpan()));
        var mapped = 0;
        for (var i = 0; i < n; i++)
        {
            if (map[i] < -1 || map[i] >= maps.Length || graft[i] < -1 || graft[i] >= grafts.Length)
                return null;
            if (map[i] >= 0)
                mapped++;
        }
        var packedU = new float[mapped];
        var packedV = new float[mapped];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(packedU.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(packedV.AsSpan()));
        Half[]? jacobian = null;
        if (reader.ReadBoolean())
        {
            var packedJ = new Half[4L * mapped];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(packedJ.AsSpan()));
            jacobian = new Half[4L * n];
            Array.Fill(jacobian, Half.NaN);
            for (long i = 0, j = 0; i < n; i++)
            {
                if (map[i] >= 0)
                {
                    packedJ.AsSpan((int)(4 * j), 4).CopyTo(jacobian.AsSpan((int)(4 * i), 4));
                    j++;
                }
            }
        }
        var u = new float[n];
        var v = new float[n];
        for (int i = 0, j = 0; i < n; i++)
        {
            if (map[i] >= 0)
            {
                u[i] = packedU[j];
                v[i] = packedV[j++];
            }
            else
            {
                u[i] = v[i] = float.NaN;
            }
        }
        return new TileCorrespondence(route, tile, resolution, maps, map, u, v, grafts, graft, unmapped, stats, jacobian);
    }

    /// <summary>
    /// Reads a cache file: the magic, the SHA-256 of the payload, then the deflated payload starting
    /// with the full key. Anything wrong (other format, damage, another key, a reader that refuses
    /// the values) is a miss, never an exception.
    /// </summary>
    private static T? TryLoad<T>(string path, string key, byte[] magic, Func<BinaryReader, T?> read)
        where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var file = File.OpenRead(path);
            var header = new byte[magic.Length + HashLength];
            file.ReadExactly(header);
            if (!header.AsSpan(0, magic.Length).SequenceEqual(magic))
                return null;
            // Raw deflate has no checksum: the SHA-256 of the payload after the header catches any damage.
            if (!SHA256.HashData(file).AsSpan().SequenceEqual(header.AsSpan(magic.Length)))
                return null;
            file.Position = header.Length;
            using var deflate = new DeflateStream(file, CompressionMode.Decompress);
            using var reader = new BinaryReader(new BufferedStream(deflate, 1 << 20));
            if (reader.ReadString() != key)
                return null;
            return read(reader);
        }
        catch (Exception)
        {
            // A cache file is only ever a shortcut: anything wrong with it means rebuild, never a crash.
            return null;
        }
    }

    private const int HashLength = 32;

    private static void Save(string path, string key, TileCorrespondence c) =>
        Save(path, key, Magic, writer =>
        {
            writer.Write(c.RouteId);
            writer.Write(c.Tile);
            writer.Write(c.Resolution);
            WriteStrings(writer, c.Maps);
            WriteStrings(writer, c.Grafts);
            writer.Write(c.UnmappedTexels);
            var s = c.Projection;
            writer.Write(s.Texels);
            writer.Write(s.MeanCm);
            writer.Write(s.P50Cm);
            writer.Write(s.P99Cm);
            writer.Write(s.MaxCm);
            writer.Flush();
            writer.BaseStream.Write(MemoryMarshal.AsBytes(c.Map.AsSpan()));
            writer.BaseStream.Write(MemoryMarshal.AsBytes(c.Graft.AsSpan()));
            var mapped = c.MappedTexels;
            var packedU = new float[mapped];
            var packedV = new float[mapped];
            for (int i = 0, j = 0; i < c.TexelCount; i++)
            {
                if (c.Map[i] >= 0)
                {
                    packedU[j] = c.U[i];
                    packedV[j++] = c.V[i];
                }
            }
            writer.BaseStream.Write(MemoryMarshal.AsBytes(packedU.AsSpan()));
            writer.BaseStream.Write(MemoryMarshal.AsBytes(packedV.AsSpan()));
            writer.Write(c.Jacobian is not null);
            if (c.Jacobian is { } jacobian)
            {
                writer.Flush();
                var packedJ = new Half[4L * mapped];
                for (long i = 0, j = 0; i < c.TexelCount; i++)
                {
                    if (c.Map[i] >= 0)
                    {
                        jacobian.AsSpan((int)(4 * i), 4).CopyTo(packedJ.AsSpan((int)(4 * j), 4));
                        j++;
                    }
                }
                writer.BaseStream.Write(MemoryMarshal.AsBytes(packedJ.AsSpan()));
            }
        });

    /// <summary>Writes a cache file through a temp file (see <see cref="TryLoad{T}"/> for the layout).</summary>
    private static void Save(string path, string key, byte[] magic, Action<BinaryWriter> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                file.Write(magic);
                file.Write(new byte[HashLength]); // filled in below, once the payload is written
                using var deflate = new DeflateStream(file, CompressionLevel.Fastest, leaveOpen: true);
                using var writer = new BinaryWriter(new BufferedStream(deflate, 1 << 20));
                writer.Write(key);
                write(writer);
            }
            using (var file = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite))
            {
                file.Position = magic.Length + HashLength;
                var hash = SHA256.HashData(file);
                file.Position = magic.Length;
                file.Write(hash);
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

    private static string[] ReadStrings(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count is < 0 or > sbyte.MaxValue)
            throw new InvalidDataException("bad name count");
        var values = new string[count];
        for (var i = 0; i < count; i++)
            values[i] = reader.ReadString();
        return values;
    }

    private static void WriteStrings(BinaryWriter writer, IReadOnlyList<string> values)
    {
        writer.Write(values.Count);
        foreach (var value in values)
            writer.Write(value);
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
}
