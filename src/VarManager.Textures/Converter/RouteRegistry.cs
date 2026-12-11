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

    /// <summary>Every source map name of the route: the surface maps, then UDIM maps not among them.</summary>
    public IReadOnlyList<string> MapNames =>
        Maps.Select(m => m.Map).Concat(Udim.Select(u => u.Map)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Where the route's source layout puts the eye surfaces (T11-11), or null when the table has no
    /// eye section. Kept apart from <see cref="Maps"/>, so the skin conversion never sees it.
    /// </summary>
    public EyeSurfaces? Eyes { get; init; }
}

/// <summary>
/// The eye surfaces of one route (T11-11): a tile table of its own (the same shape as the skin's,
/// on the same route id) and which of its maps read the source's eye image. The others are the
/// skin's own maps (the eye socket, which takes G2F's lacrimals, is painted on the head or face map
/// of G3, G8, G8.1 and G9 skins).
/// </summary>
public sealed record EyeSurfaces(TileTable Table, IReadOnlyList<string> ImageMaps)
{
    /// <summary>True when <paramref name="map"/> reads the eye image (not a skin map).</summary>
    public bool ReadsEyeImage(string map) => ImageMaps.Contains(map, StringComparer.OrdinalIgnoreCase);

    /// <summary>The skin maps the eye surfaces read besides the eye image (head, face), in table order.</summary>
    public IReadOnlyList<string> SkinMaps => Table.MapNames.Where(m => !ReadsEyeImage(m)).ToList();
}

/// <summary>A converter route: what it needs, whether this library has it, and its tile table.</summary>
public sealed record ConverterRoute(DazRouteStatus Status, TileTable Tiles)
{
    public string Id => Status.Route.Id;

    public string Name => Status.Route.Name;

    /// <summary>Routes this one runs through first (G8.1 and G9 end with the G3 hop).</summary>
    public IReadOnlyList<string> Requires => Status.Route.Requires;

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

    /// <summary>
    /// Reads tile tables from a JSON document in the format of <c>tile-tables.json</c>. Strict: an
    /// unknown property (a misspelt "figureGroups" would otherwise read as an empty list), a wrong
    /// type or an inconsistent table fails with an <see cref="InvalidDataException"/> naming the route.
    /// </summary>
    public static IReadOnlyList<TileTable> ParseTileTables(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"tile-tables.json isn't valid JSON: {ex.Message}", ex);
        }
        using (doc)
        {
            var root = doc.RootElement;
            var where = "tile-tables.json";
            try
            {
                CheckProperties(root, "schemaVersion", "routes");
                if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
                    throw new InvalidDataException("unknown schemaVersion");

                var tables = new List<TileTable>();
                foreach (var route in Required(root, "routes").EnumerateArray())
                {
                    where = "tile-tables.json";
                    CheckProperties(route, "id", "maps", "udim", "ignoredUdim", "ignoredGraftGroups", "eyes");
                    var id = Name(Required(route, "id"), "route id");
                    where = $"tile-tables.json, route {id}";
                    var table = Table(route, id);
                    if (route.TryGetProperty("eyes", out var eyes))
                    {
                        where = $"tile-tables.json, route {id}, eyes";
                        CheckProperties(eyes, "maps", "udim", "ignoredUdim", "ignoredGraftGroups", "imageMaps");
                        var eyeTable = Table(eyes, id);
                        if (eyeTable.Maps.Count == 0 && eyeTable.Udim.Count == 0)
                            throw new InvalidDataException("the eye section names no map");
                        var imageMaps = Strings(eyes, "imageMaps");
                        if (imageMaps.Count == 0)
                            throw new InvalidDataException("\"imageMaps\" names no map that reads the eye image");
                        var stray = imageMaps.FirstOrDefault(m => !eyeTable.MapNames.Contains(m, StringComparer.OrdinalIgnoreCase));
                        if (stray is not null)
                            throw new InvalidDataException($"image map {stray} is not one of the eye section's maps");
                        table = table with { Eyes = new EyeSurfaces(eyeTable, imageMaps) };
                    }
                    if (tables.Any(t => string.Equals(t.RouteId, id, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("the route is listed twice");
                    tables.Add(table);
                }
                return tables;
            }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException or InvalidDataException)
            {
                throw new InvalidDataException($"{where}: {ex.Message}", ex);
            }
        }
    }

    /// <summary>One table (a route's skin maps, or its eye section): maps, UDIM tiles and what it ignores, checked.</summary>
    private static TileTable Table(JsonElement e, string id)
    {
        var maps = Array(e, "maps").Select(m =>
        {
            CheckProperties(m, "map", "figureGroups", "graftGroups");
            return new SourceMap(Name(Required(m, "map"), "map name"), Strings(m, "figureGroups"), Strings(m, "graftGroups"));
        }).ToList();
        var udim = Array(e, "udim").Select(u =>
        {
            CheckProperties(u, "tile", "map");
            return new UdimTile(Required(u, "tile").GetInt32(), Name(Required(u, "map"), "UDIM map name"));
        }).ToList();
        var ignoredUdim = Array(e, "ignoredUdim").Select(x => x.GetInt32()).ToList();
        var table = new TileTable(id, maps, udim, ignoredUdim, Strings(e, "ignoredGraftGroups"));
        CheckConsistent(table);
        return table;
    }

    private static JsonElement Required(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value : throw new InvalidDataException($"\"{name}\" is missing");

    private static string Name(JsonElement e, string what) =>
        e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())
            ? e.GetString()!
            : throw new InvalidDataException($"a {what} is empty or not a string");

    /// <summary>Only the known property names (exact case), plus any "comment…" or "…Comment".</summary>
    private static void CheckProperties(JsonElement e, params string[] known)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"expected an object, found {e.ValueKind}");
        foreach (var property in e.EnumerateObject())
        {
            if (!known.Contains(property.Name, StringComparer.Ordinal) && !property.Name.StartsWith("comment", StringComparison.Ordinal) && !property.Name.EndsWith("Comment", StringComparison.Ordinal))
                throw new InvalidDataException($"unknown property \"{property.Name}\" (known: {string.Join(", ", known)})");
        }
    }

    /// <summary>A surface must read from one map only, or the converter's output would depend on table order.</summary>
    private static void CheckConsistent(TileTable table)
    {
        var figure = table.Maps.SelectMany(m => m.FigureGroups).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (figure is not null)
            throw new InvalidDataException($"figure group {figure.Key} is in more than one map");
        var graft = table.Maps.SelectMany(m => m.GraftGroups).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (graft is not null)
            throw new InvalidDataException($"graft group {graft.Key} is in more than one map");
        var map = table.Maps.GroupBy(m => m.Map, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (map is not null)
            throw new InvalidDataException($"map {map.Key} is listed twice");
        var tile = table.Udim.GroupBy(u => u.Tile).FirstOrDefault(g => g.Count() > 1);
        if (tile is not null)
            throw new InvalidDataException($"UDIM tile {tile.Key} is listed twice");
        var both = table.Udim.FirstOrDefault(u => table.IgnoredUdim.Contains(u.Tile));
        if (both is not null)
            throw new InvalidDataException($"UDIM tile {both.Tile} is both mapped and ignored");
        if (table.Maps.Count > 0 && table.Udim.FirstOrDefault(u => !table.Maps.Any(m => string.Equals(m.Map, u.Map, StringComparison.OrdinalIgnoreCase))) is { } stray)
            throw new InvalidDataException($"UDIM tile {stray.Tile} names map {stray.Map}, which the route's maps don't have");
        var ignoredGraft = table.IgnoredGraftGroups.FirstOrDefault(g => table.MapForGraftGroup(g) is not null);
        if (ignoredGraft is not null)
            throw new InvalidDataException($"graft group {ignoredGraft} is both mapped and ignored");
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        Array(e, name).Select(s => Name(s, name[..^1].Replace("Groups", " group").Replace("Group", " group"))).ToList();

    private static IReadOnlyList<TileTable> LoadDefaultTables()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("tile-tables.json", StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return ParseTileTables(reader.ReadToEnd());
    }
}
