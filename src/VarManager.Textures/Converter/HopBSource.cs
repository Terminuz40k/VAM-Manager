using VarManager.Textures.Daz;

namespace VarManager.Textures.Converter;

/// <summary>
/// A hop B geograft (the G9 kit on G8): its geometry and two UV sets on it, one in the figure's base
/// (G8) layout and one in the route's target layout. The base set is what lets hop B use the graft
/// without any 3D projection (docs/phase2/SPEC.md 15.4 hop B step 2). Parsed only when needed.
/// </summary>
public sealed class LayoutGraftFiles
{
    private DsfGeometry? _geometry;
    private DsfUvSet? _baseUvSet;
    private DsfUvSet? _targetUvSet;

    public LayoutGraftFiles(string geometryPath, string baseUvSetPath, string targetUvSetPath)
    {
        GeometryPath = Path.GetFullPath(geometryPath);
        BaseUvSetPath = Path.GetFullPath(baseUvSetPath);
        TargetUvSetPath = Path.GetFullPath(targetUvSetPath);
    }

    public string GeometryPath { get; }

    /// <summary>The graft's UVs in the figure's base layout (the G9 kit's <c>default</c> set).</summary>
    public string BaseUvSetPath { get; }

    /// <summary>The graft's UVs in the route's target layout (the G9 kit's <c>Genesis 9</c> set).</summary>
    public string TargetUvSetPath { get; }

    /// <summary>The graft's name for logs and sheets: its file name without the extension.</summary>
    public string Name => Path.GetFileNameWithoutExtension(GeometryPath);

    public DsfGeometry Geometry => _geometry ??= DsfReader.LoadGeometry(GeometryPath);

    public DsfUvSet BaseUvSet => _baseUvSet ??= DsfReader.LoadUvSet(BaseUvSetPath);

    public DsfUvSet TargetUvSet => _targetUvSet ??= DsfReader.LoadUvSet(TargetUvSetPath);

    internal bool AnyLoaded => _geometry is not null || _baseUvSet is not null || _targetUvSet is not null;

    internal IEnumerable<string> AllPaths => [GeometryPath, BaseUvSetPath, TargetUvSetPath];
}

/// <summary>
/// Everything a hop B route reads (docs/phase2/SPEC.md 15.2, 15.4): the G8 figure with its base UV
/// set (the layout hop A ends in, shared with G3), the route's target-layout UV set on the same mesh
/// (G8.1 or the G9 kit's set), the route's grafts, its tile table, and the hop A source (the
/// <c>g3</c> route) that runs first. Files are parsed lazily, so a correspondence cache hit reads no .dsf.
/// </summary>
public sealed class HopBSource
{
    /// <summary>Routes that start on the G8 mesh: hop A (g3 route) to the G8 base layout, then hop B.</summary>
    public static readonly IReadOnlyList<string> HopBRoutes = ["g81", "g9"];

    private DsfGeometry? _figure;
    private DsfUvSet? _baseUvSet;
    private DsfUvSet? _targetUvSet;
    private HopBLookup? _lookup;

    /// <summary>The source this one shares its files with (<see cref="WithTiles"/>), or null.</summary>
    private readonly HopBSource? _shared;

    public HopBSource(HopASource hopA, TileTable tiles, string figurePath, string baseUvSetPath, string targetUvSetPath,
        IReadOnlyList<LayoutGraftFiles>? grafts = null)
    {
        if (tiles.Maps.Count == 0 && tiles.Udim.Count == 0)
            throw new ArgumentException($"Route {tiles.RouteId} has neither material groups nor UDIM tiles in its tile table.", nameof(tiles));
        if (hopA.Tiles.Udim.Count == 0)
            throw new ArgumentException($"Hop A route {hopA.RouteId} doesn't say which base-layout UDIM tile each of its maps is; it can't precede hop B.", nameof(hopA));
        HopA = hopA;
        Tiles = tiles;
        FigurePath = Path.GetFullPath(figurePath);
        BaseUvSetPath = Path.GetFullPath(baseUvSetPath);
        TargetUvSetPath = Path.GetFullPath(targetUvSetPath);
        Grafts = grafts ?? [];
    }

    private HopBSource(HopBSource shared, TileTable tiles, HopASource hopA)
        : this(hopA, tiles, shared.FigurePath, shared.BaseUvSetPath, shared.TargetUvSetPath, shared.Grafts)
    {
        if (!string.Equals(tiles.RouteId, shared.RouteId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A table of route {tiles.RouteId} on route {shared.RouteId}'s files.", nameof(tiles));
        _shared = shared._shared ?? shared;
    }

    /// <summary>
    /// The same files with other tables (the route's eye surfaces and hop A's, T11-11): parsed files
    /// are shared; the lookup, correspondence and islands are the tables' own.
    /// </summary>
    /// <param name="reachUv">The hop B reach past a triangle's edge for points it misses (<see cref="ReachUv"/>).</param>
    /// <param name="registerEyeDiscs">Register hop A's eye discs onto the base layout's (<see cref="RegisterEyeDiscs"/>).</param>
    public HopBSource WithTiles(TileTable tiles, HopASource hopA, double reachUv = 0, bool registerEyeDiscs = false) =>
        new(this, tiles, hopA) { ReachUv = reachUv, RegisterEyeDiscs = registerEyeDiscs };

    /// <summary>
    /// True for the eye surfaces (T11-11): hop A's eye points are moved disc by disc from the G3 eye
    /// layout onto the G8 base layout's discs before the lookup (<see cref="EyeDiscs"/>).
    /// </summary>
    public bool RegisterEyeDiscs { get; private init; }

    private EyeDiscRegistration? _eyeDiscs;
    private bool _eyeDiscsMeasured;

    /// <summary>
    /// The eye registration (<see cref="RegisterEyeDiscs"/>), measured from hop A's source UV set on
    /// its mesh and the base UV set on the G8 mesh; null when it's off or either side has no discs.
    /// </summary>
    public EyeDiscRegistration? EyeDiscs(Action<string>? log = null)
    {
        if (!RegisterEyeDiscs || _eyeDiscsMeasured)
            return _eyeDiscs;
        _eyeDiscsMeasured = true;
        var map = HopA.Tiles.MapForFigureGroup("Irises");
        var from = EyeDiscRegistration.Measure(HopA.Figure, HopA.SourceUvSet);
        var to = EyeDiscRegistration.Measure(Figure, BaseUvSet);
        if (map is null || from is null || to is null || from.Count != to.Count)
        {
            log?.Invoke($"hop B {RouteId}: eye discs not registered (hop A {from?.Count ?? 0} disc(s), base layout {to?.Count ?? 0}).");
            return null;
        }
        _eyeDiscs = new EyeDiscRegistration(map, from, to);
        log?.Invoke($"hop B {RouteId}: eye discs registered: {_eyeDiscs.Signature}");
        return _eyeDiscs;
    }

    /// <summary>
    /// Above 0 (the eye surfaces, T11-11): a point hop B misses takes the closest point of the nearest
    /// painted triangle within this reach (<see cref="HopBLookup.Reach"/>). 0 for the skin.
    /// </summary>
    public double ReachUv { get; private init; }

    public string RouteId => Tiles.RouteId;

    /// <summary>The route that maps VaM's tiles into the G8 base layout (the <c>g3</c> route).</summary>
    public HopASource HopA { get; }

    /// <summary>Which target map each G8 surface, graft surface or target UDIM tile reads from.</summary>
    public TileTable Tiles { get; }

    public string FigurePath { get; }

    /// <summary>The G8 base UV set: the layout hop A delivers (UDIM 1001–1004 for the skin).</summary>
    public string BaseUvSetPath { get; }

    /// <summary>The route's layout on the G8 mesh (G8.1 base, or the G9 kit's set).</summary>
    public string TargetUvSetPath { get; }

    public IReadOnlyList<LayoutGraftFiles> Grafts { get; }

    public DsfGeometry Figure => _shared?.Figure ?? (_figure ??= DsfReader.LoadGeometry(FigurePath));

    public DsfUvSet BaseUvSet => _shared?.BaseUvSet ?? (_baseUvSet ??= DsfReader.LoadUvSet(BaseUvSetPath));

    public DsfUvSet TargetUvSet => _shared?.TargetUvSet ?? (_targetUvSet ??= DsfReader.LoadUvSet(TargetUvSetPath));

    /// <summary>The inverse lookup, built on first use and shared by every tile of this source.</summary>
    public HopBLookup Lookup(Action<string>? log = null) => _lookup ??= Converter.HopB.BuildLookup(this, log);

    /// <summary>True once any file of either hop has been parsed (tests use it to prove a cache hit read no .dsf).</summary>
    internal bool AnyLoaded => HopA.AnyLoaded || (_shared?.AnyLoaded ?? (_figure is not null || _baseUvSet is not null || _targetUvSet is not null || Grafts.Any(g => g.AnyLoaded)));

    /// <summary>Path + size + last write time of every hop B file, in a fixed order (hop A has its own).</summary>
    internal string Identity => string.Join("|", OwnPaths.Select(FileIdentity));

    internal IEnumerable<string> OwnPaths => new[] { FigurePath, BaseUvSetPath, TargetUvSetPath }.Concat(Grafts.SelectMany(g => g.AllPaths));

    internal IEnumerable<string> AllPaths => OwnPaths.Concat(HopA.AllPaths);

    private static string FileIdentity(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException($"DSF file not found: {path}", path);
        return $"{path.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
    }

    /// <summary>
    /// The files of a hop B route (<c>g81</c> or <c>g9</c>) as the library scan found them (T2-2),
    /// with the <c>g3</c> route as hop A. Throws with the scan's own message when the route isn't
    /// available.
    /// </summary>
    /// <remarks>
    /// The route's own files sort themselves: the figure and its base set by name; a graft is a
    /// geometry file whose folder holds a <c>UV Sets/</c> subfolder with two sets, of which the one
    /// named like the figure's target set is the graft's target set and the other its base set. The
    /// one figure UV set left over is the target layout.
    /// </remarks>
    public static HopBSource FromScan(DazLibraryScan scan, string routeId)
    {
        if (!HopBRoutes.Contains(routeId, StringComparer.OrdinalIgnoreCase))
            throw new NotSupportedException($"Route {routeId} is not a hop B route; use HopASource.FromScan.");
        var status = scan.Route(routeId) ?? throw new ArgumentException($"Unknown route {routeId}.", nameof(routeId));
        if (!status.Available)
            throw new InvalidOperationException(status.Describe());
        var hopA = HopASource.FromScan(scan, "g3");
        var tiles = RouteRegistry.TilesFor(routeId) ?? throw new InvalidDataException($"No tile table for route {routeId}.");

        var files = status.Files.Select(f => (Pattern: f.File.Path.Replace('\\', '/'), Path: f.FoundAt!)).ToList();
        var figure = files.FirstOrDefault(f => f.Pattern.EndsWith("/Genesis8Female.dsf", StringComparison.OrdinalIgnoreCase));
        var baseSet = files.FirstOrDefault(f => f.Pattern.EndsWith("Genesis 8/Female/UV Sets/DAZ 3D/Base/Base Female.dsf", StringComparison.OrdinalIgnoreCase));
        if (figure.Path is null || baseSet.Path is null)
            throw new InvalidDataException($"Route {routeId} in daz-requirements.json lacks the G8 figure or its base UV set.");

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { figure.Pattern, baseSet.Pattern };
        var graftParts = new List<(string Geometry, List<(string Pattern, string Path)> Sets)>();
        foreach (var file in files.Where(f => !used.Contains(f.Pattern) && !f.Pattern.Contains("/UV Sets/", StringComparison.OrdinalIgnoreCase)))
        {
            var folder = file.Pattern[..(file.Pattern.LastIndexOf('/') + 1)];
            var sets = files.Where(f => f.Pattern.StartsWith(folder + "UV Sets/", StringComparison.OrdinalIgnoreCase)).ToList();
            if (sets.Count != 2)
                throw new InvalidDataException($"Route {routeId}: graft {file.Pattern} needs exactly two UV sets (base and target layout) in daz-requirements.json, not {sets.Count}.");
            graftParts.Add((file.Path, sets));
            used.Add(file.Pattern);
            foreach (var set in sets)
                used.Add(set.Pattern);
        }
        var targets = files.Where(f => !used.Contains(f.Pattern) && f.Pattern.Contains("/UV Sets/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (targets.Count != 1)
            throw new InvalidDataException($"Route {routeId} lists {targets.Count} target UV sets for the figure in daz-requirements.json; hop B needs exactly one.");
        var targetName = Path.GetFileName(targets[0].Pattern);

        var grafts = new List<LayoutGraftFiles>();
        foreach (var (geometry, sets) in graftParts)
        {
            var target = sets.Where(s => string.Equals(Path.GetFileName(s.Pattern), targetName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (target.Count != 1)
                throw new InvalidDataException($"Route {routeId}: graft {Path.GetFileName(geometry)} has no UV set named {targetName} (its target layout).");
            var other = sets.Single(s => s.Pattern != target[0].Pattern);
            grafts.Add(new LayoutGraftFiles(geometry, other.Path, target[0].Path));
        }
        return new HopBSource(hopA, tiles, figure.Path, baseSet.Path, targets[0].Path, grafts);
    }
}
