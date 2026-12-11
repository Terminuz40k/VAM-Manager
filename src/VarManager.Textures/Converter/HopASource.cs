using VarManager.Textures.Daz;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// A geograft's two files: its geometry (with <c>graft.vertex_pairs</c> and <c>hidden_polys</c>) and
/// the UV set that holds its source-layout UVs. Parsed only when a correspondence has to be built.
/// </summary>
public sealed class GraftFiles
{
    private DsfGeometry? _geometry;
    private DsfUvSet? _uvSet;

    public GraftFiles(string geometryPath, string uvSetPath)
    {
        GeometryPath = Path.GetFullPath(geometryPath);
        UvSetPath = Path.GetFullPath(uvSetPath);
    }

    public string GeometryPath { get; }

    public string UvSetPath { get; }

    /// <summary>The graft's name for logs and sheets: its file name without the extension.</summary>
    public string Name => Path.GetFileNameWithoutExtension(GeometryPath);

    public DsfGeometry Geometry => _geometry ??= DsfReader.LoadGeometry(GeometryPath);

    public DsfUvSet UvSet => _uvSet ??= DsfReader.LoadUvSet(UvSetPath);

    internal bool AnyLoaded => _geometry is not null || _uvSet is not null;
}

/// <summary>
/// Everything hop A of one route reads (docs/phase2/SPEC.md 15.2, 15.4): the G2F figure and its
/// <c>Base Female</c> UV set (VaM's layout, the target), the route's source-layout UV set on the same
/// mesh, the route's geografts, and the route's tile table (15.5). Files are parsed lazily, so a
/// correspondence cache hit reads no .dsf at all.
/// </summary>
public sealed class HopASource
{
    /// <summary>Routes whose source layout lives on the G2F mesh itself; the others also need hop B (<see cref="HopBSource"/>).</summary>
    public static readonly IReadOnlyList<string> HopARoutes = ["g2f", "v4", "g3"];

    private DsfUvSet? _sourceUvSet;

    /// <summary>The source this one shares its files with (<see cref="WithTiles"/>), or null.</summary>
    private readonly HopASource? _shared;

    public HopASource(TileTable tiles, string figurePath, string baseUvSetPath, string sourceUvSetPath, IReadOnlyList<GraftFiles>? grafts = null)
    {
        if (tiles.Maps.Count == 0)
            throw new ArgumentException($"Route {tiles.RouteId} has no figure tile table; it is not a hop A route.", nameof(tiles));
        Tiles = tiles;
        Target = new UvMapSource(figurePath, baseUvSetPath);
        SourceUvSetPath = Path.GetFullPath(sourceUvSetPath);
        Grafts = grafts ?? [];
    }

    private HopASource(HopASource shared, TileTable tiles)
    {
        if (tiles.Maps.Count == 0)
            throw new ArgumentException($"Route {tiles.RouteId}'s table has no figure groups; it is not a hop A table.", nameof(tiles));
        if (!string.Equals(tiles.RouteId, shared.RouteId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A table of route {tiles.RouteId} on route {shared.RouteId}'s files.", nameof(tiles));
        _shared = shared._shared ?? shared;
        Tiles = tiles;
        Target = shared.Target;
        SourceUvSetPath = shared.SourceUvSetPath;
        Grafts = shared.Grafts;
    }

    /// <summary>
    /// The same files with another table of the route (its eye surfaces, T11-11): parsed files are
    /// shared, the correspondence and islands are the table's own.
    /// </summary>
    public HopASource WithTiles(TileTable tiles) => new(this, tiles);

    public string RouteId => Tiles.RouteId;

    /// <summary>Which source map each figure and graft material group reads from.</summary>
    public TileTable Tiles { get; }

    /// <summary>The G2F figure and VaM's UV set: the layout every texel of the output lives in.</summary>
    public UvMapSource Target { get; }

    public string SourceUvSetPath { get; }

    public IReadOnlyList<GraftFiles> Grafts { get; }

    public DsfGeometry Figure => Target.Geometry;

    /// <summary>The route's source layout on the G2F mesh (a character set, Victoria 4, or the G3 kit's set).</summary>
    public DsfUvSet SourceUvSet => _shared?.SourceUvSet ?? (_sourceUvSet ??= DsfReader.LoadUvSet(SourceUvSetPath));

    /// <summary>True once any file has been parsed (tests use it to prove a cache hit read no .dsf).</summary>
    internal bool AnyLoaded => _shared?.AnyLoaded ?? (Target.AnyLoaded || _sourceUvSet is not null || Grafts.Any(g => g.AnyLoaded));

    /// <summary>
    /// Path + size + last write time of every file, in a fixed order: a changed, replaced or extra
    /// file misses the cache.
    /// </summary>
    internal string Identity =>
        string.Join("|", new[] { Target.Identity, FileIdentity(SourceUvSetPath) }
            .Concat(Grafts.Select(g => FileIdentity(g.GeometryPath) + "|" + FileIdentity(g.UvSetPath))));

    internal IEnumerable<string> AllPaths =>
        new[] { Target.GeometryPath, Target.UvSetPath, SourceUvSetPath }.Concat(Grafts.SelectMany(g => new[] { g.GeometryPath, g.UvSetPath }));

    private static string FileIdentity(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException($"DSF file not found: {path}", path);
        return $"{path.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
    }

    /// <summary>
    /// The files of a hop A route as the library scan found them (T2-2). <paramref name="characterUvSetPath"/>
    /// is the character's own UV set for the <c>g2f</c> route (one of <see cref="DazLibraryScan.G2fUvSets"/>)
    /// and must be null for the other routes. Throws with the scan's own message when the route
    /// isn't available, and for routes that need hop B.
    /// </summary>
    public static HopASource FromScan(DazLibraryScan scan, string routeId, string? characterUvSetPath = null)
    {
        if (!HopARoutes.Contains(routeId, StringComparer.OrdinalIgnoreCase))
            throw new NotSupportedException($"Route {routeId} starts on the G8 mesh and needs hop B as well; use HopBSource.FromScan.");
        var status = scan.Route(routeId) ?? throw new ArgumentException($"Unknown route {routeId}.", nameof(routeId));
        if (!status.Available)
            throw new InvalidOperationException(status.Describe());
        var figureRoute = scan.Route("g2f") ?? throw new InvalidOperationException("The scan has no g2f route.");
        var figure = Found(figureRoute, "/Genesis2Female.dsf");
        var baseUv = Found(figureRoute, "/Base Female.dsf");
        var tiles = RouteRegistry.TilesFor(routeId) ?? throw new InvalidDataException($"No tile table for route {routeId}.");

        if (string.Equals(routeId, "g2f", StringComparison.OrdinalIgnoreCase))
        {
            if (characterUvSetPath is null)
                throw new ArgumentException("The g2f route needs the character's UV set.", nameof(characterUvSetPath));
            return new HopASource(tiles, figure, baseUv, characterUvSetPath);
        }
        if (characterUvSetPath is not null)
            throw new ArgumentException($"Route {routeId} brings its own UV set; a character UV set is only for the g2f route.", nameof(characterUvSetPath));

        // A graft is a required geometry file whose folder also holds a required "UV Sets/" file;
        // that file is the graft's source-layout UVs. The one UV set left over is the figure's.
        var files = status.Files.Select(f => (Pattern: f.File.Path.Replace('\\', '/'), Path: f.FoundAt!)).ToList();
        var grafts = new List<GraftFiles>();
        var graftUvSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => !f.Pattern.Contains("/UV Sets/", StringComparison.OrdinalIgnoreCase)))
        {
            var folder = file.Pattern[..(file.Pattern.LastIndexOf('/') + 1)];
            var uv = files.FirstOrDefault(f => f.Pattern.StartsWith(folder + "UV Sets/", StringComparison.OrdinalIgnoreCase));
            if (uv.Path is null)
                continue;
            grafts.Add(new GraftFiles(file.Path, uv.Path));
            graftUvSets.Add(uv.Pattern);
        }
        var sourceSets = files.Where(f => f.Pattern.Contains("/UV Sets/", StringComparison.OrdinalIgnoreCase) && !graftUvSets.Contains(f.Pattern)).ToList();
        if (sourceSets.Count != 1)
            throw new InvalidDataException($"Route {routeId} lists {sourceSets.Count} figure UV sets in daz-requirements.json; hop A needs exactly one.");
        return new HopASource(tiles, figure, baseUv, sourceSets[0].Path, grafts);
    }

    private static string Found(DazRouteStatus status, string suffix) =>
        status.Files.FirstOrDefault(f => f.File.Path.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))?.FoundAt
        ?? throw new InvalidOperationException($"Route {status.Route.Id}: no file ending in {suffix} was found.");
}
