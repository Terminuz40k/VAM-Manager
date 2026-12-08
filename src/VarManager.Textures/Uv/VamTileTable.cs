using System.Text.Json;

namespace VarManager.Textures.Uv;

/// <summary>
/// One VaM skin tile: which mesh it is rasterized from and which of that mesh's material groups it
/// holds (docs/phase2/SPEC.md 4.1).
/// </summary>
/// <param name="Name">face, torso, limbs or genitals.</param>
/// <param name="Mesh"><c>figure</c> for the G2F figure, <c>genitalia</c> for the separate genitalia mesh (open check O7).</param>
/// <param name="MaterialGroups">Material group names; empty means every polygon of the mesh.</param>
public sealed record VamTile(string Name, string Mesh, IReadOnlyList<string> MaterialGroups)
{
    public const string FigureMesh = "figure";
    public const string GenitaliaMesh = "genitalia";

    /// <summary>A stable text form for cache keys: a changed table must never hit an old cache.</summary>
    public string Signature => $"{Name}|{Mesh}|{string.Join(",", MaterialGroups)}";
}

/// <summary>
/// The tile table: VaM tile → material groups. It lives in a data file (<c>vam-tiles.json</c>,
/// embedded in this library) because texture hard rule 10 says tile tables are data and must never
/// be inferred from images or hard-coded. A caller can load another table file instead, for
/// example to try a different grouping without a rebuild.
/// </summary>
public sealed class VamTileTable
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private VamTileTable(IReadOnlyList<VamTile> tiles) => Tiles = tiles;

    public IReadOnlyList<VamTile> Tiles { get; }

    /// <summary>The tile named <paramref name="name"/> (case-insensitive); throws for an unknown name.</summary>
    public VamTile this[string name] =>
        Tiles.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"No VaM tile named '{name}'. Tiles: {string.Join(", ", Tiles.Select(t => t.Name))}");

    /// <summary>The table shipped with the library.</summary>
    public static VamTileTable Default { get; } = LoadDefault();

    private static VamTileTable LoadDefault()
    {
        using var stream = typeof(VamTileTable).Assembly.GetManifestResourceStream("VarManager.Textures.Uv.vam-tiles.json")
            ?? throw new InvalidOperationException("The embedded tile table vam-tiles.json is missing from the build.");
        return Load(stream, "vam-tiles.json");
    }

    public static VamTileTable Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream, path);
    }

    public static VamTileTable Load(Stream stream, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(stream, Options);
            var tiles = new List<VamTile>();
            foreach (var tile in document.RootElement.GetProperty("tiles").EnumerateArray())
            {
                var tileName = tile.GetProperty("name").GetString() ?? throw new FormatException("a tile has no name");
                var mesh = tile.TryGetProperty("mesh", out var m) ? m.GetString() ?? VamTile.FigureMesh : VamTile.FigureMesh;
                var groups = tile.TryGetProperty("materialGroups", out var g)
                    ? g.EnumerateArray().Select(e => e.GetString() ?? throw new FormatException($"tile {tileName}: a group name is not a string")).ToArray()
                    : [];
                tiles.Add(new VamTile(tileName, mesh, groups));
            }
            if (tiles.Count == 0)
                throw new FormatException("no tiles");
            return new VamTileTable(tiles);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new FormatException($"{name}: not a valid tile table: {e.Message}", e);
        }
    }
}
