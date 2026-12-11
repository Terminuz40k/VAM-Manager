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

    private VamTileTable(IReadOnlyList<VamTile> tiles, VamTile? eyes, IReadOnlyList<string> irisGroups)
    {
        Tiles = tiles;
        Eyes = eyes;
        IrisGroups = irisGroups;
    }

    /// <summary>The skin tiles (face, torso, limbs, genitals).</summary>
    public IReadOnlyList<VamTile> Tiles { get; }

    /// <summary>
    /// The eye map (T11-11): VaM's eye texture in G2F's base eye layout (iris discs in the bottom
    /// half, sclera discs in the top half). Not one of <see cref="Tiles"/>, so nothing that walks the
    /// skin tiles (the skin conversion, the seam table, masks) ever sees it. Null in a table without one.
    /// </summary>
    public VamTile? Eyes { get; }

    /// <summary>The eye map's surfaces that make its iris half (kept when the sclera isn't converted).</summary>
    public IReadOnlyList<string> IrisGroups { get; }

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
            VamTile? eyes = null;
            IReadOnlyList<string> irisGroups = [];
            if (document.RootElement.TryGetProperty("eyes", out var e))
            {
                var eyeName = e.GetProperty("name").GetString() ?? throw new FormatException("the eye tile has no name");
                var eyeGroups = e.GetProperty("materialGroups").EnumerateArray()
                    .Select(x => x.GetString() ?? throw new FormatException("eye tile: a group name is not a string")).ToArray();
                if (eyeGroups.Length == 0)
                    throw new FormatException("the eye tile names no material groups");
                eyes = new VamTile(eyeName, e.TryGetProperty("mesh", out var em) ? em.GetString() ?? VamTile.FigureMesh : VamTile.FigureMesh, eyeGroups);
                irisGroups = e.TryGetProperty("irisGroups", out var ig)
                    ? ig.EnumerateArray().Select(x => x.GetString() ?? throw new FormatException("eye tile: an iris group is not a string")).ToArray()
                    : [];
                var stray = irisGroups.FirstOrDefault(g => !eyeGroups.Contains(g, StringComparer.OrdinalIgnoreCase));
                if (stray is not null)
                    throw new FormatException($"eye tile: iris group {stray} is not one of its material groups");
                if (tiles.Any(t => string.Equals(t.Name, eyeName, StringComparison.OrdinalIgnoreCase)))
                    throw new FormatException($"the eye tile's name {eyeName} is a skin tile's too");
            }
            return new VamTileTable(tiles, eyes, irisGroups);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new FormatException($"{name}: not a valid tile table: {e.Message}", e);
        }
    }
}
