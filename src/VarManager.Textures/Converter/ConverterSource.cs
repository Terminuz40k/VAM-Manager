using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// The DAZ files of one converter route, whichever kind it is: a hop A route on the G2F mesh (g2f,
/// v4, g3 — G8 skins use g3) or a hop B route through the G8 mesh (g81, g9). Gives the route's
/// correspondence per VaM tile and its source islands, from a cache when there is one.
/// </summary>
public sealed class ConverterSource
{
    private ConverterSource(HopASource? hopA, HopBSource? hopB)
    {
        HopA = hopA;
        HopB = hopB;
    }

    public ConverterSource(HopASource source)
        : this(source, null)
    {
    }

    public ConverterSource(HopBSource source)
        : this(null, source)
    {
    }

    /// <summary>The hop A route, or null for a hop B route.</summary>
    public HopASource? HopA { get; }

    /// <summary>The hop B route, or null for a hop A route.</summary>
    public HopBSource? HopB { get; }

    public string RouteId => HopA?.RouteId ?? HopB!.RouteId;

    /// <summary>The route's own tile table: its source maps.</summary>
    public TileTable Tiles => HopA?.Tiles ?? HopB!.Tiles;

    /// <summary>The G2F figure and VaM's UV set: the layout of every output texel.</summary>
    public UvMapSource Target => (HopA ?? HopB!.HopA).Target;

    /// <summary>Every .dsf the route reads.</summary>
    public IEnumerable<string> AllPaths => HopA?.AllPaths ?? HopB!.AllPaths;

    /// <summary>
    /// The route's eye surfaces (T11-11): the same files with the route's eye table (and, on a hop B
    /// route, hop A's), so a correspondence of VaM's eye map reads the source's eye image and, where
    /// the table says so, a skin map. Throws when the route's table has no eye section.
    /// </summary>
    public ConverterSource ForEyes()
    {
        static TileTable EyesOf(TileTable table) => table.Eyes?.Table
            ?? throw new InvalidDataException($"Route {table.RouteId}'s tile table has no eye section (tile-tables.json).");
        if (HopA is not null)
            return new ConverterSource(HopA.WithTiles(EyesOf(HopA.Tiles)));
        var hopB = HopB!;
        return new ConverterSource(hopB.WithTiles(EyesOf(hopB.Tiles), hopB.HopA.WithTiles(EyesOf(hopB.HopA.Tiles)), Converter.HopB.EyeReachUv, registerEyeDiscs: true));
    }

    /// <summary>The route's eye surfaces as its tile table gives them (which maps read the eye image); null without an eye section.</summary>
    public EyeSurfaces? EyeSurfaces => Tiles.Eyes;

    /// <summary>
    /// The correspondence of <paramref name="tile"/>: from <paramref name="cache"/> when given (built
    /// and saved on a miss), else built with <paramref name="target"/> (the tile's UV maps) when given.
    /// </summary>
    public TileCorrespondence Correspondence(VamTile tile, int resolution, CorrespondenceCache? cache, UvMapCache? uvMaps,
        UvTileMaps? target = null, Action<string>? log = null)
    {
        if (cache is not null)
            return HopA is not null ? cache.GetOrBuild(HopA, tile, resolution, uvMaps) : cache.GetOrBuild(HopB!, tile, resolution, uvMaps);
        return HopA is not null ? Converter.HopA.Build(HopA, tile, resolution, target, log) : Converter.HopB.Build(HopB!, tile, resolution, target, log);
    }

    /// <summary>The source islands, from <paramref name="cache"/> when given.</summary>
    public SourceIslands Islands(CorrespondenceCache? cache, Action<string>? log = null)
    {
        if (cache is not null)
            return HopA is not null ? cache.GetOrBuildIslands(HopA) : cache.GetOrBuildIslands(HopB!);
        return HopA is not null ? SourceIslands.Build(HopA) : SourceIslands.Build(HopB!, log);
    }

    /// <summary>
    /// The route's files as the library scan found them. Throws <see cref="DazFilesMissingException"/>
    /// naming every missing file and its product when the route (or a route it needs) isn't available.
    /// </summary>
    /// <param name="characterUvSetPath">The character's own UV set, for the g2f route only.</param>
    public static ConverterSource FromScan(DazLibraryScan scan, string routeId, string? characterUvSetPath = null)
    {
        var status = scan.Route(routeId) ?? throw new ArgumentException(
            $"Unknown route {routeId}. Routes: {string.Join(", ", scan.Routes.Select(r => r.Route.Id))} (G8 skins use g3).", nameof(routeId));
        if (!status.Available)
            throw new DazFilesMissingException(DescribeMissing(scan, routeId));
        if (HopBSource.HopBRoutes.Contains(status.Route.Id, StringComparer.OrdinalIgnoreCase))
            return new ConverterSource(HopBSource.FromScan(scan, status.Route.Id));
        return new ConverterSource(HopASource.FromScan(scan, status.Route.Id, characterUvSetPath));
    }

    /// <summary>
    /// What the route lacks, file by file: its own missing files, then those of the routes it runs
    /// through (G9 needs the G3 route's files too), each with the product it comes from.
    /// </summary>
    public static string DescribeMissing(DazLibraryScan scan, string routeId)
    {
        var lines = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Collect(string id)
        {
            if (!seen.Add(id) || scan.Route(id) is not { } status)
                return;
            foreach (var file in status.Files.Where(f => !f.Found))
                lines.Add($"  {file.File.Path}  ({file.File.Product})");
            foreach (var required in status.Route.Requires)
                Collect(required);
        }
        Collect(routeId);
        var name = scan.Route(routeId)?.Route.Name ?? routeId;
        var where = scan.Roots.Count == 0 ? "no DAZ folders were given" : $"looked in {string.Join("; ", scan.Roots)}";
        return lines.Count == 0
            ? $"Route {routeId} ({name}) is not available ({where})."
            : $"Route {routeId} ({name}) needs DAZ files that weren't found ({where}):{Environment.NewLine}{string.Join(Environment.NewLine, lines)}";
    }
}

/// <summary>A route can't run because DAZ files are missing; the message names each file and its product.</summary>
public sealed class DazFilesMissingException(string message) : InvalidOperationException(message);
