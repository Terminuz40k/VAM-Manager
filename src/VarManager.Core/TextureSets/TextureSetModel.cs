namespace VarManager.Core.TextureSets;

/// <summary>
/// The skin zones and map types of VaM's <c>textures</c> storable (docs/phase2/SPEC.md 12.1): one slot
/// per zone and map, named <c>&lt;zone&gt;&lt;Map&gt;Url</c> ("faceDiffuseUrl"). Stored in index.json in
/// these lowercase spellings; never change what a stored value means.
/// </summary>
public static class TextureSlots
{
    public const string Face = "face";
    public const string Torso = "torso";
    public const string Limbs = "limbs";
    public const string Genitals = "genitals";

    public const string Diffuse = "diffuse";
    public const string Specular = "specular";
    public const string Gloss = "gloss";
    public const string Normal = "normal";
    public const string Decal = "decal";
    public const string Detail = "detail";

    /// <summary>In VaM's order: face first, genitals last.</summary>
    public static readonly IReadOnlyList<string> Zones = [Face, Torso, Limbs, Genitals];

    public static readonly IReadOnlyList<string> Maps = [Diffuse, Specular, Gloss, Normal, Decal, Detail];

    /// <summary>The storable key for a slot: ("face", "diffuse") gives "faceDiffuseUrl".</summary>
    public static string Key(string zone, string map) => zone + char.ToUpperInvariant(map[0]) + map[1..] + "Url";

    /// <summary>Splits "faceDiffuseUrl" into its zone and map; false for any other key.</summary>
    public static bool TryParseKey(string key, out string zone, out string map)
    {
        foreach (var z in Zones)
        {
            if (!key.StartsWith(z, StringComparison.Ordinal) || !key.EndsWith("Url", StringComparison.Ordinal))
                continue;
            var middle = key[z.Length..^3];
            foreach (var m in Maps)
            {
                if (middle.Length == m.Length && middle[0] == char.ToUpperInvariant(m[0]) && string.Equals(middle[1..], m[1..], StringComparison.Ordinal))
                {
                    zone = z;
                    map = m;
                    return true;
                }
            }
        }
        zone = map = "";
        return false;
    }

    /// <summary>Order for sorting maps: zone, then map type, as in <see cref="Zones"/> and <see cref="Maps"/>.</summary>
    public static int Order(string zone, string map)
    {
        var z = IndexOf(Zones, zone);
        var m = IndexOf(Maps, map);
        return (z < 0 ? Zones.Count : z) * 16 + (m < 0 ? Maps.Count : m);
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }
}

/// <summary>
/// One filled slot of a texture set, as the preset or scene writes it (T8-1).
/// </summary>
/// <param name="Zone">"face", "torso", "limbs" or "genitals" (<see cref="TextureSlots"/>).</param>
/// <param name="Map">"diffuse", "specular", "gloss", "normal", "decal" or "detail".</param>
/// <param name="Path">
/// The path as written: <c>SELF:/Custom/…</c>, <c>Creator.Package.latest:/Custom/…</c>, a VaM-relative
/// <c>Custom/…</c> path, or a bare file name next to the preset or scene.
/// </param>
/// <param name="Width">Width in pixels when the image is in the same package (or folder) and its header could be read; null otherwise.</param>
/// <param name="Height">Height in pixels, as <paramref name="Width"/>.</param>
public sealed record TextureSlotPath(string Zone, string Map, string Path, int? Width = null, int? Height = null);

/// <summary>
/// A texture set found in a preset or scene (T8-1): the filled skin slots of one <c>textures</c>
/// storable. Stored in index.json (in <c>IndexContent.TextureSets</c>) and owncontent.json.
/// </summary>
public sealed record TextureSetFound
{
    /// <summary>The preset or scene: an entry in the package ("Custom/Atom/Person/Appearance/…/x.vap"), or a loose file's full path.</summary>
    public required string Source { get; init; }

    /// <summary>The Person atom's id in a scene ("Person#2"); null for a preset.</summary>
    public string? Atom { get; init; }

    /// <summary>
    /// The VaM character from the <c>geometry</c> storable ("Female 1"); null when the file doesn't say.
    /// No file names the UV set; it follows from the character (open check O2).
    /// </summary>
    public string? Character { get; init; }

    public IReadOnlyList<TextureSlotPath> Maps { get; init; } = [];
}

/// <summary>An image under Custom/Atom/Person/Textures in a package, with its size from the header (T8-1).</summary>
/// <param name="Path">The entry, "Custom/Atom/Person/Textures/Creator/Look/faceD.jpg".</param>
public sealed record TextureImage(string Path, int? Width = null, int? Height = null);
