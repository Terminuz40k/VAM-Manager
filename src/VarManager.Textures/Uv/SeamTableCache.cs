namespace VarManager.Textures.Uv;

/// <summary>
/// Caches built <see cref="SeamTable"/>s in a folder the caller owns, like <see cref="UvMapCache"/>
/// (docs/phase2/SPEC.md 4.2 and 12: rebuildable, safe to delete). One file per source identity
/// (path, size and write time of every .dsf), tile table, naming rules and resolution, in the
/// <see cref="CacheFile"/> format. Nothing is ever written next to the .dsf files.
/// </summary>
public sealed class SeamTableCache
{
    /// <summary>Bump when the file layout or the meaning of any stored value changes.</summary>
    private const int FormatVersion = 1;

    private static readonly byte[] Magic = "VMSEAMS1"u8.ToArray();

    public SeamTableCache(string folder) => Folder = Path.GetFullPath(folder);

    public string Folder { get; }

    /// <summary>The cached table, built and saved on a miss. <paramref name="genitalia"/> adds the genitalia graft.</summary>
    public SeamTable GetOrBuild(UvMapSource figure, VamTileTable tiles, int resolution, UvMapSource? genitalia = null, SeamNaming? naming = null)
    {
        naming ??= SeamNaming.Default;
        var path = PathFor(figure, tiles, resolution, genitalia, naming, out var key);
        if (CacheFile.TryRead(path, Magic, key, SeamTable.Read) is { } cached)
            return cached;
        var table = SeamTableBuilder.Build(figure.Geometry, figure.UvSet, tiles, resolution, genitalia?.Geometry, genitalia?.UvSet, naming);
        CacheFile.Write(path, Magic, key, table.Write);
        return table;
    }

    /// <summary>True when the table is in the cache (a later <see cref="GetOrBuild"/> won't read the .dsf files).</summary>
    public bool Contains(UvMapSource figure, VamTileTable tiles, int resolution, UvMapSource? genitalia = null, SeamNaming? naming = null) =>
        CacheFile.TryRead(PathFor(figure, tiles, resolution, genitalia, naming ?? SeamNaming.Default, out var key), Magic, key, SeamTable.Read) is not null;

    private string PathFor(UvMapSource figure, VamTileTable tiles, int resolution, UvMapSource? genitalia, SeamNaming naming, out string key)
    {
        var sources = new List<UvMapSource> { figure };
        if (genitalia is not null)
            sources.Add(genitalia);
        CacheFile.CheckFolder(Folder, sources.SelectMany(s => new[] { s.GeometryPath, s.UvSetPath }));
        key = $"v{FormatVersion}|{string.Join("|", sources.Select(s => s.Identity))}|genitalia:{genitalia is not null}"
            + $"|{string.Join(";", tiles.Tiles.Select(t => t.Signature))}|{naming.Signature}|{resolution}";
        return Path.Combine(Folder, $"seams-{resolution}-{CacheFile.KeyHash(key)}.bin");
    }
}
