using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VarManager.Textures.Masks;

/// <summary>
/// How to find one landmark on the mesh at runtime (docs/phase2/SPEC.md 4.3). Landmarks are never
/// stored as vertex indices or coordinates: those would be values derived from DAZ files (texture
/// hard rule 7). The rule names a method and the material or polygon groups it looks at.
/// </summary>
/// <param name="Method"><see cref="GroupCentroid"/>, <see cref="Opening"/> or <see cref="MidlinePit"/>.</param>
/// <param name="Sided">One landmark per side of the body (L is the figure's left, +x), or one on the midline.</param>
/// <param name="Groups">Material groups the method looks at.</param>
/// <param name="PolygonGroups">Polygon groups the method looks at (midlinePit).</param>
/// <param name="Midline">midlinePit: how far from x = 0 (cm) a vertex may be and still count as midline.</param>
/// <param name="Inner">midlinePit: neighbours closer than this (cm, along y) are part of the pit.</param>
/// <param name="Outer">midlinePit: neighbours farther than this (cm, along y) are ignored.</param>
public sealed record LandmarkRule(string Name, string Method, bool Sided, IReadOnlyList<string> Groups,
    IReadOnlyList<string> PolygonGroups, float Midline, float Inner, float Outer)
{
    /// <summary>The centroid of the groups' vertices (per side when sided).</summary>
    public const string GroupCentroid = "groupCentroid";

    /// <summary>The hole in the skin (boundary loop of the skin surfaces) nearest to the groups' centroid.</summary>
    public const string Opening = "opening";

    /// <summary>The deepest local dent on the front midline of the polygon groups (the navel).</summary>
    public const string MidlinePit = "midlinePit";
}

/// <summary>
/// One condition of a mask rule, as a signed distance in cm: negative or zero inside, positive
/// outside, growing about 1 cm per cm (so feathering and the generator's fast skips work in cm).
/// </summary>
/// <param name="Kind"><see cref="Group"/>, <see cref="Near"/>, <see cref="Box"/>, <see cref="Halfspace"/> or <see cref="Mask"/>.</param>
/// <param name="Groups">group: the material groups.</param>
/// <param name="Grow">group: grow the groups by this much (cm).</param>
/// <param name="Landmark">near, box, halfspace: the landmark the condition is measured from.</param>
/// <param name="Radius">near: distance from the landmark (its point, or its loop) in cm.</param>
/// <param name="Ranges">box: [min, max] in cm along lateral, up and forward (null = unbounded).</param>
/// <param name="Normal">halfspace: direction in (lateral, up, forward); inside where position · normal ≤ offset.</param>
/// <param name="Offset">halfspace: the plane offset in cm, along the unit normal.</param>
/// <param name="MaskName">mask: another mask's name (with _L/_R for one side).</param>
/// <remarks>
/// Lateral is measured away from the midline: for a sided landmark it is (x − landmark x) × side,
/// so negative is toward the nose or sternum; for a midline landmark it is |x − landmark x|. Up is
/// +y, forward is +z (G2F faces +z).
/// </remarks>
public sealed record MaskCondition(string Kind, IReadOnlyList<string> Groups, float Grow, string? Landmark,
    float Radius, float[]?[] Ranges, float[] Normal, float Offset, string? MaskName)
{
    public const string Group = "group";
    public const string Near = "near";
    public const string Box = "box";
    public const string Halfspace = "halfspace";
    public const string Mask = "mask";
}

/// <summary>
/// One generated mask: a union of regions (each an intersection of conditions), minus the excluded
/// regions, feathered outward by <see cref="Feather"/> cm.
/// </summary>
/// <param name="Sided">Generates <c>name_L</c> and <c>name_R</c>, each clipped to its side of the body.</param>
/// <param name="Skip">When set, the mask isn't generated and this says why (for example open check O7).</param>
public sealed record MaskRule(string Name, IReadOnlyList<string> Tiles, bool Sided, float Feather,
    IReadOnlyList<MaskCondition[]> Regions, IReadOnlyList<MaskCondition[]> Exclude, string? Skip, string? About)
{
    /// <summary>The mask names this rule produces: itself, or its _L and _R halves.</summary>
    public IEnumerable<string> OutputNames => Sided ? [Name + "_L", Name + "_R"] : [Name];
}

/// <summary>
/// The region mask rules (docs/phase2/SPEC.md 4.3): landmarks and masks in cm over the G2F mesh. A
/// data file (<c>region-masks.json</c>, embedded), so the rules can be tuned without touching code
/// and one rule works for every UV set and character. Holds no values taken from DAZ files.
/// </summary>
public sealed class MaskRuleSet
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private MaskRuleSet(IReadOnlyDictionary<string, LandmarkRule> landmarks, IReadOnlyList<MaskRule> masks, string hash)
    {
        Landmarks = landmarks;
        Masks = masks;
        Hash = hash;
    }

    public IReadOnlyDictionary<string, LandmarkRule> Landmarks { get; }

    public IReadOnlyList<MaskRule> Masks { get; }

    /// <summary>SHA-256 of the rule file's bytes: part of every cache key, so a tuned rule never hits an old mask.</summary>
    public string Hash { get; }

    /// <summary>The rules shipped with the library.</summary>
    public static MaskRuleSet Default { get; } = LoadDefault();

    /// <summary>
    /// The rule for a mask name: the rule itself, or a sided rule's half (<c>brow_search_L</c>).
    /// <paramref name="side"/> is +1 for _L, −1 for _R, 0 for the rule's own name.
    /// </summary>
    public MaskRule Find(string name, out int side)
    {
        foreach (var rule in Masks)
        {
            if (string.Equals(rule.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                side = 0;
                return rule;
            }
            if (rule.Sided && name.Length == rule.Name.Length + 2 && name.StartsWith(rule.Name, StringComparison.OrdinalIgnoreCase)
                && name[rule.Name.Length] == '_')
            {
                var letter = char.ToUpperInvariant(name[^1]);
                if (letter is 'L' or 'R')
                {
                    side = letter == 'L' ? 1 : -1;
                    return rule;
                }
            }
        }
        throw new KeyNotFoundException($"No region mask named '{name}'. Masks: {string.Join(", ", Masks.SelectMany(m => m.OutputNames))}");
    }

    /// <summary>The mask names generated for a tile, in file order.</summary>
    public IEnumerable<string> NamesFor(string tile) =>
        Masks.Where(m => m.Tiles.Contains(tile, StringComparer.OrdinalIgnoreCase)).SelectMany(m => m.OutputNames);

    private static MaskRuleSet LoadDefault()
    {
        using var stream = typeof(MaskRuleSet).Assembly.GetManifestResourceStream("VarManager.Textures.Masks.region-masks.json")
            ?? throw new InvalidOperationException("The embedded mask rules region-masks.json are missing from the build.");
        return Load(stream, "region-masks.json");
    }

    public static MaskRuleSet Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream, path);
    }

    public static MaskRuleSet Load(Stream stream, string name)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        try
        {
            using var document = JsonDocument.Parse(bytes, Options);
            var root = document.RootElement;
            var landmarks = new Dictionary<string, LandmarkRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in root.GetProperty("landmarks").EnumerateObject())
                landmarks.Add(property.Name, ParseLandmark(property.Name, property.Value));

            var masks = new List<MaskRule>();
            foreach (var mask in root.GetProperty("masks").EnumerateArray())
                masks.Add(ParseMask(mask));
            if (masks.Count == 0)
                throw new FormatException("no masks");
            if (masks.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
                throw new FormatException($"mask '{twice.Key}' is defined twice");

            var set = new MaskRuleSet(landmarks, masks, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            set.Validate();
            return set;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new FormatException($"{name}: not a valid mask rule file: {e.Message}", e);
        }
    }

    /// <summary>Every landmark and mask a rule names exists, and mask references don't loop.</summary>
    private void Validate()
    {
        foreach (var mask in Masks)
        {
            foreach (var condition in mask.Regions.Concat(mask.Exclude).SelectMany(r => r))
            {
                if (condition.Landmark is { } landmark && !Landmarks.ContainsKey(landmark))
                    throw new FormatException($"mask {mask.Name}: unknown landmark '{landmark}'");
                if (condition.MaskName is { } other)
                    _ = Find(other, out _);
            }
            CheckCycle(mask, []);
        }
    }

    private void CheckCycle(MaskRule mask, HashSet<string> path)
    {
        if (!path.Add(mask.Name))
            throw new FormatException($"mask {mask.Name} refers to itself through {string.Join(" → ", path)}");
        foreach (var condition in mask.Regions.Concat(mask.Exclude).SelectMany(r => r))
        {
            if (condition.MaskName is { } other)
                CheckCycle(Find(other, out _), path);
        }
        path.Remove(mask.Name);
    }

    private static LandmarkRule ParseLandmark(string name, JsonElement e)
    {
        var method = String(e, "method") ?? throw new FormatException($"landmark {name} has no method");
        if (method is not (LandmarkRule.GroupCentroid or LandmarkRule.Opening or LandmarkRule.MidlinePit))
            throw new FormatException($"landmark {name}: unknown method '{method}'");
        return new LandmarkRule(name, method, Bool(e, "sided"), Strings(e, "groups"), Strings(e, "polygonGroups"),
            Number(e, "midline", 1f), Number(e, "inner", 1.5f), Number(e, "outer", 4f));
    }

    private static MaskRule ParseMask(JsonElement e)
    {
        var name = String(e, "name") ?? throw new FormatException("a mask has no name");
        if (name.Length == 0 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new FormatException($"mask name '{name}': use letters, digits and _ only");
        var regions = Regions(e, "regions", name);
        var skip = String(e, "skip");
        if (regions.Count == 0 && skip is null)
            throw new FormatException($"mask {name} has no regions");
        return new MaskRule(name, Strings(e, "tiles"), Bool(e, "sided"), Number(e, "feather", 0f), regions,
            Regions(e, "exclude", name), skip, String(e, "about"));
    }

    private static List<MaskCondition[]> Regions(JsonElement e, string property, string mask)
    {
        var result = new List<MaskCondition[]>();
        if (!e.TryGetProperty(property, out var regions))
            return result;
        foreach (var region in regions.EnumerateArray())
        {
            var conditions = region.EnumerateArray().Select(c => ParseCondition(c, mask)).ToArray();
            if (conditions.Length == 0)
                throw new FormatException($"mask {mask}: an empty region");
            result.Add(conditions);
        }
        return result;
    }

    private static MaskCondition ParseCondition(JsonElement e, string mask)
    {
        if (e.TryGetProperty(MaskCondition.Group, out _))
        {
            return new MaskCondition(MaskCondition.Group, Strings(e, MaskCondition.Group), Number(e, "grow", 0f), null, 0,
                [null, null, null], [0, 0, 0], 0, null);
        }
        if (String(e, MaskCondition.Near) is { } near)
            return new MaskCondition(MaskCondition.Near, [], 0, near, Number(e, "radius", 0f), [null, null, null], [0, 0, 0], 0, null);
        if (String(e, MaskCondition.Box) is { } box)
        {
            var ranges = new[] { Range(e, "lateral", mask), Range(e, "up", mask), Range(e, "forward", mask) };
            return new MaskCondition(MaskCondition.Box, [], 0, box, 0, ranges, [0, 0, 0], 0, null);
        }
        if (String(e, MaskCondition.Halfspace) is { } plane)
        {
            var normal = Floats(e, "normal");
            if (normal.Length != 3)
                throw new FormatException($"mask {mask}: a halfspace normal is [lateral, up, forward]");
            var length = MathF.Sqrt(normal.Sum(v => v * v));
            if (!(length > 0))
                throw new FormatException($"mask {mask}: a halfspace normal can't be zero");
            return new MaskCondition(MaskCondition.Halfspace, [], 0, plane, 0, [null, null, null],
                normal.Select(v => v / length).ToArray(), Number(e, "offset", 0f), null);
        }
        if (String(e, MaskCondition.Mask) is { } other)
            return new MaskCondition(MaskCondition.Mask, [], 0, null, 0, [null, null, null], [0, 0, 0], 0, other);
        throw new FormatException($"mask {mask}: a condition needs one of group, near, box, halfspace or mask");
    }

    private static float[]? Range(JsonElement e, string property, string mask)
    {
        if (!e.TryGetProperty(property, out _))
            return null;
        var values = Floats(e, property);
        if (values.Length != 2 || values[0] > values[1])
            throw new FormatException($"mask {mask}: {property} is [min, max]");
        return values;
    }

    private static string? String(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static float Number(JsonElement e, string property, float fallback) =>
        e.TryGetProperty(property, out var value) ? value.GetSingle() : fallback;

    private static float[] Floats(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) ? value.EnumerateArray().Select(v => v.GetSingle()).ToArray() : [];

    private static string[] Strings(JsonElement e, string property)
    {
        if (!e.TryGetProperty(property, out var value))
            return [];
        if (value.ValueKind == JsonValueKind.String)
            return [value.GetString()!];
        return value.EnumerateArray().Select(v => v.GetString() ?? throw new FormatException($"{property}: not a string")).ToArray();
    }
}
