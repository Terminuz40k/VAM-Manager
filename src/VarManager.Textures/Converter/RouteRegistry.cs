using System.Reflection;
using System.Text.Json;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Converter;

/// <summary>
/// One source map of a route and the surfaces it paints: material groups of the figure mesh and,
/// where the route uses geografts, of the graft (SPEC 15.5).
/// </summary>
public sealed record SourceMap(string Map, IReadOnlyList<string> FigureGroups, IReadOnlyList<string> GraftGroups);

/// <summary>A UDIM tile of a route's source layout and the map it holds.</summary>
public sealed record UdimTile(int Tile, string Map);

/// <summary>The verified tile table of one route (SPEC 15.5).</summary>
public sealed record TileTable(
    string RouteId,
    IReadOnlyList<SourceMap> Maps,
    IReadOnlyList<UdimTile> Udim,
    IReadOnlyList<int> IgnoredUdim,
    IReadOnlyList<string> IgnoredGraftGroups)
{
    /// <summary>The source map a figure material group reads from; null when the route doesn't paint it.</summary>
    public string? MapForFigureGroup(string group) =>
        Maps.FirstOrDefault(m => m.FigureGroups.Contains(group, StringComparer.OrdinalIgnoreCase))?.Map;

    /// <summary>The source map a graft material group reads from; null for ignored or unknown groups.</summary>
    public string? MapForGraftGroup(string group) =>
        Maps.FirstOrDefault(m => m.GraftGroups.Contains(group, StringComparer.OrdinalIgnoreCase))?.Map;

    /// <summary>The map in a UDIM tile of the source layout; null for an ignored or unknown tile.</summary>
    public string? MapForUdim(int tile) => Udim.FirstOrDefault(u => u.Tile == tile)?.Map;
}

/// <summary>A converter route: what it needs, whether this library has it, and its tile table.</summary>
public sealed record ConverterRoute(DazRouteStatus Status, TileTable Tiles)
{
    public string Id => Status.Route.Id;

    public string Name => Status.Route.Name;

    public bool Available => Status.Available;

    /// <summary>One line for the user: "available", or what to install.</summary>
    public string Describe() => Status.Describe();
}

/// <summary>
/// The legacy skin converter's routes (T11-1): the files each needs (SPEC 15.2, from
/// <c>daz-requirements.json</c>), whether the user's DAZ library has them (T2-2 scan), and the
/// verified tile tables (SPEC 15.5, from <c>tile-tables.json</c>). Both tables are data, never code.
/// </summary>
public static class RouteRegistry
{
    private static readonly Lazy<IReadOnlyList<TileTable>> DefaultTables = new(LoadDefaultTables);

    /// <summary>The tile tables from the embedded <c>tile-tables.json</c>.</summary>
    public static IReadOnlyList<TileTable> TileTables => DefaultTables.Value;

    public static TileTable? TilesFor(string routeId) =>
        TileTables.FirstOrDefault(t => string.Equals(t.RouteId, routeId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every route with its availability in <paramref name="scan"/>, in the order of the requirements file.</summary>
    public static IReadOnlyList<ConverterRoute> Routes(DazLibraryScan scan) =>
        scan.Routes.Select(status => new ConverterRoute(status,
            TilesFor(status.Route.Id) ?? throw new InvalidDataException($"No tile table for route {status.Route.Id}."))).ToList();

    /// <summary>One route from <paramref name="scan"/>; null for an unknown id.</summary>
    public static ConverterRoute? Route(DazLibraryScan scan, string id) =>
        Routes(scan).FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads tile tables from a JSON document in the format of <c>tile-tables.json</c>.</summary>
    public static IReadOnlyList<TileTable> ParseTileTables(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
            throw new InvalidDataException("Unknown tile table schemaVersion.");

        var tables = new List<TileTable>();
        foreach (var route in root.GetProperty("routes").EnumerateArray())
        {
            var id = route.GetProperty("id").GetString() ?? throw new InvalidDataException("A tile table has no route id.");
            var maps = Array(route, "maps").Select(m => new SourceMap(
                m.GetProperty("map").GetString() ?? throw new InvalidDataException($"A map of route {id} has no name."),
                Strings(m, "figureGroups"),
                Strings(m, "graftGroups"))).ToList();
            var udim = Array(route, "udim").Select(u => new UdimTile(
                u.GetProperty("tile").GetInt32(),
                u.GetProperty("map").GetString() ?? throw new InvalidDataException($"A UDIM tile of route {id} has no map."))).ToList();
            var ignoredUdim = Array(route, "ignoredUdim").Select(e => e.GetInt32()).ToList();
            tables.Add(new TileTable(id, maps, udim, ignoredUdim, Strings(route, "ignoredGraftGroups")));
        }

        foreach (var table in tables)
            CheckConsistent(table);
        return tables;
    }

    /// <summary>A surface must read from one map only, or the converter's output would depend on table order.</summary>
    private static void CheckConsistent(TileTable table)
    {
        var figure = table.Maps.SelectMany(m => m.FigureGroups).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (figure is not null)
            throw new InvalidDataException($"Route {table.RouteId}: figure group {figure.Key} is in more than one map.");
        var graft = table.Maps.SelectMany(m => m.GraftGroups).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (graft is not null)
            throw new InvalidDataException($"Route {table.RouteId}: graft group {graft.Key} is in more than one map.");
        var tile = table.Udim.GroupBy(u => u.Tile).FirstOrDefault(g => g.Count() > 1);
        if (tile is not null || table.Udim.Any(u => table.IgnoredUdim.Contains(u.Tile)))
            throw new InvalidDataException($"Route {table.RouteId}: a UDIM tile is listed twice.");
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        Array(e, name).Select(s => s.GetString() ?? "").ToList();

    private static IReadOnlyList<TileTable> LoadDefaultTables()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("tile-tables.json", StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return ParseTileTables(reader.ReadToEnd());
    }
}
