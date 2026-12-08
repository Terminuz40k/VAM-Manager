using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>
/// The images of one skin to convert, by map type and route map name (docs/phase2/SPEC.md 15.7):
/// a diffuse image for every map of the route, and optionally specular, gloss, roughness, normal
/// and bump images. All of them go through one correspondence per tile (texture rule 6).
/// </summary>
/// <remarks>
/// Specular, gloss and roughness have no neutral value, so when one is given it must be given for
/// every map of the route. Normal and bump maps may cover only some maps (a brow displacement
/// for the head, say); the other maps read as flat.
/// </remarks>
public sealed class SkinMaps
{
    private readonly Dictionary<MapType, Dictionary<string, PlanarImage>> _images = [];

    public SkinMaps()
    {
    }

    /// <summary>Just the diffuse maps (route map name → image).</summary>
    public SkinMaps(IReadOnlyDictionary<string, PlanarImage> diffuse)
    {
        foreach (var (map, image) in diffuse)
            Add(MapType.Diffuse, map, image);
    }

    /// <summary>The map types, in <see cref="MapType"/> order.</summary>
    public IReadOnlyList<MapType> Types => _images.Keys.Order().ToList();

    /// <summary>Adds the image of one map and type; each map and type once.</summary>
    public SkinMaps Add(MapType type, string map, PlanarImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!_images.TryGetValue(type, out var maps))
            _images[type] = maps = new Dictionary<string, PlanarImage>(StringComparer.OrdinalIgnoreCase);
        if (!maps.TryAdd(map, image))
            throw new ArgumentException($"The {map} map has two {Name(type)} images.", nameof(map));
        return this;
    }

    /// <summary>The images of one type (map name → image); empty when the skin has none.</summary>
    public IReadOnlyDictionary<string, PlanarImage> Of(MapType type) =>
        _images.TryGetValue(type, out var maps) ? maps : new Dictionary<string, PlanarImage>();

    public bool Has(MapType type) => _images.ContainsKey(type);

    /// <summary>The lower-case name of a map type, as job files and reports write it.</summary>
    public static string Name(MapType type) => type.ToString().ToLowerInvariant();

    /// <summary>The output file suffix of a map type: D, N (normal and bump both make the normal map), S, G, R.</summary>
    public static string Suffix(MapType type) => type switch
    {
        MapType.Diffuse => "D",
        MapType.Normal or MapType.Bump => "N",
        MapType.Specular => "S",
        MapType.Gloss => "G",
        MapType.Roughness => "R",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>Specular, gloss and roughness: single-channel linear data, sampled like the diffuse.</summary>
    public static bool IsScalar(MapType type) => type is MapType.Specular or MapType.Gloss or MapType.Roughness;
}
