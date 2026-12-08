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
/// <param name="Above">Landmarks this one must be above on the mesh (a plausibility check when it's found).</param>
public sealed record LandmarkRule(string Name, string Method, bool Sided, IReadOnlyList<string> Groups,
    IReadOnlyList<string> PolygonGroups, float Midline, float Inner, float Outer, IReadOnlyList<string> Above)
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
    public static MaskRuleSet Default => DefaultRules.Value;

    // Lazy: loading uses the static key tables below, which a field initializer here would run before.
    private static readonly Lazy<MaskRuleSet> DefaultRules = new(LoadDefault);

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

    /// <summary>A rule file; its tiles must be tiles of the default VaM tile table.</summary>
    public static MaskRuleSet Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream, path);
    }

    /// <param name="tiles">The tile names a mask may name; null means the default VaM tile table's tiles.</param>
    public static MaskRuleSet Load(Stream stream, string name, IReadOnlyCollection<string>? tiles = null)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        tiles ??= Uv.VamTileTable.Default.Tiles.Select(t => t.Name).ToArray();
        try
        {
            using var document = JsonDocument.Parse(bytes, Options);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("the file is not a JSON object");
            CheckKeys(root, RootKeys, "the file");
            var landmarks = new Dictionary<string, LandmarkRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in Required(root, "landmarks", JsonValueKind.Object, "the file").EnumerateObject())
                landmarks.Add(property.Name, ParseLandmark(property.Name, property.Value));

            var masks = new List<MaskRule>();
            foreach (var mask in Required(root, "masks", JsonValueKind.Array, "the file").EnumerateArray())
                masks.Add(ParseMask(mask, tiles));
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

    private static readonly string[] RootKeys = ["schemaVersion", "about", "landmarks", "masks"];
    private static readonly string[] LandmarkKeys = ["method", "sided", "groups", "polygonGroups", "midline", "inner", "outer", "above", "about"];
    private static readonly string[] MaskKeys = ["name", "tiles", "sided", "feather", "regions", "exclude", "skip", "about"];

    /// <summary>Per condition kind, the keys it may carry (the kind's own key first).</summary>
    private static readonly Dictionary<string, string[]> ConditionKeys = new()
    {
        [MaskCondition.Group] = [MaskCondition.Group, "grow"],
        [MaskCondition.Near] = [MaskCondition.Near, "radius"],
        [MaskCondition.Box] = [MaskCondition.Box, "lateral", "up", "forward"],
        [MaskCondition.Halfspace] = [MaskCondition.Halfspace, "normal", "offset"],
        [MaskCondition.Mask] = [MaskCondition.Mask],
    };

    /// <summary>A misspelt key would silently fall back to a default: refuse every key the format doesn't know.</summary>
    private static void CheckKeys(JsonElement e, IReadOnlyCollection<string> known, string where)
    {
        foreach (var property in e.EnumerateObject())
        {
            if (!known.Contains(property.Name, StringComparer.Ordinal))
                throw new FormatException($"{where}: unknown key '{property.Name}' (known: {string.Join(", ", known)})");
        }
    }

    private static JsonElement Required(JsonElement e, string property, JsonValueKind kind, string where)
    {
        if (!e.TryGetProperty(property, out var value))
            throw new FormatException($"{where} has no '{property}'");
        if (value.ValueKind != kind)
            throw new FormatException($"{where}: '{property}' should be a JSON {kind.ToString().ToLowerInvariant()}");
        return value;
    }

    /// <summary>Every landmark and mask a rule names exists, and mask references don't loop.</summary>
    private void Validate()
    {
        foreach (var landmark in Landmarks.Values)
        {
            foreach (var above in landmark.Above)
            {
                if (!Landmarks.ContainsKey(above))
                    throw new FormatException($"landmark {landmark.Name}: 'above' names unknown landmark '{above}'");
                if (string.Equals(above, landmark.Name, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException($"landmark {landmark.Name} can't be above itself");
            }
        }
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
        var where = $"landmark {name}";
        if (e.ValueKind != JsonValueKind.Object)
            throw new FormatException($"{where} should be a JSON object");
        CheckKeys(e, LandmarkKeys, where);
        var method = String(e, "method") ?? throw new FormatException($"{where} has no method");
        if (method is not (LandmarkRule.GroupCentroid or LandmarkRule.Opening or LandmarkRule.MidlinePit))
            throw new FormatException($"{where}: unknown method '{method}'");
        var midline = Number(e, "midline", 1f, where);
        var inner = Number(e, "inner", 1.5f, where);
        var outer = Number(e, "outer", 4f, where);
        if (!(midline > 0))
            throw new FormatException($"{where}: midline must be more than 0 cm");
        if (!(inner >= 0 && inner < outer))
            throw new FormatException($"{where}: inner and outer must satisfy 0 <= inner < outer");
        var groups = Strings(e, "groups");
        var polygonGroups = Strings(e, "polygonGroups");
        if (method == LandmarkRule.MidlinePit ? polygonGroups.Length == 0 : groups.Length == 0)
            throw new FormatException($"{where}: {method} needs {(method == LandmarkRule.MidlinePit ? "polygonGroups" : "groups")}");
        return new LandmarkRule(name, method, Bool(e, "sided", where), groups, polygonGroups, midline, inner, outer, Strings(e, "above"));
    }

    private static MaskRule ParseMask(JsonElement e, IReadOnlyCollection<string> knownTiles)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new FormatException("a mask should be a JSON object");
        var name = String(e, "name") ?? throw new FormatException("a mask has no name");
        if (name.Length == 0 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new FormatException($"mask name '{name}': use letters, digits and _ only");
        var where = $"mask {name}";
        CheckKeys(e, MaskKeys, where);
        var tiles = Strings(e, "tiles");
        if (tiles.Length == 0)
            throw new FormatException($"{where} names no tiles");
        foreach (var tile in tiles)
        {
            if (!knownTiles.Contains(tile, StringComparer.OrdinalIgnoreCase))
                throw new FormatException($"{where}: unknown tile '{tile}' (tiles: {string.Join(", ", knownTiles)})");
        }
        var feather = Number(e, "feather", 0f, where);
        if (!(feather >= 0))
            throw new FormatException($"{where}: feather must be 0 cm or more");
        var regions = Regions(e, "regions", name);
        var skip = String(e, "skip");
        if (regions.Count == 0 && skip is null)
            throw new FormatException($"{where} has no regions");
        return new MaskRule(name, tiles, Bool(e, "sided", where), feather, regions, Regions(e, "exclude", name), skip, String(e, "about"));
    }

    private static List<MaskCondition[]> Regions(JsonElement e, string property, string mask)
    {
        var result = new List<MaskCondition[]>();
        if (!e.TryGetProperty(property, out var regions))
            return result;
        if (regions.ValueKind != JsonValueKind.Array)
            throw new FormatException($"mask {mask}: {property} is a list of regions");
        foreach (var region in regions.EnumerateArray())
        {
            if (region.ValueKind != JsonValueKind.Array)
                throw new FormatException($"mask {mask}: a region is a list of conditions");
            var conditions = region.EnumerateArray().Select(c => ParseCondition(c, mask)).ToArray();
            if (conditions.Length == 0)
                throw new FormatException($"mask {mask}: an empty region");
            result.Add(conditions);
        }
        return result;
    }

    private static MaskCondition ParseCondition(JsonElement e, string mask)
    {
        var where = $"mask {mask}";
        if (e.ValueKind != JsonValueKind.Object)
            throw new FormatException($"{where}: a condition should be a JSON object");
        var kinds = ConditionKeys.Keys.Where(k => e.TryGetProperty(k, out _)).ToList();
        if (kinds.Count == 0)
            throw new FormatException($"{where}: a condition needs one of group, near, box, halfspace or mask");
        if (kinds.Count > 1)
            throw new FormatException($"{where}: a condition has one kind, not {string.Join(" and ", kinds)}");
        var kind = kinds[0];
        CheckKeys(e, ConditionKeys[kind], $"{where}, {kind} condition");

        switch (kind)
        {
            case MaskCondition.Group:
            {
                var grow = Number(e, "grow", 0f, where);
                if (!(grow >= 0))
                    throw new FormatException($"{where}: grow must be 0 cm or more");
                var groups = Strings(e, MaskCondition.Group);
                if (groups.Length == 0)
                    throw new FormatException($"{where}: a group condition names no groups");
                return new MaskCondition(MaskCondition.Group, groups, grow, null, 0, [null, null, null], [0, 0, 0], 0, null);
            }
            case MaskCondition.Near:
            {
                var radius = Number(e, "radius", 0f, where);
                if (!(radius >= 0))
                    throw new FormatException($"{where}: radius must be 0 cm or more");
                return new MaskCondition(MaskCondition.Near, [], 0, Name(e, kind, where), radius, [null, null, null], [0, 0, 0], 0, null);
            }
            case MaskCondition.Box:
            {
                var ranges = new[] { Range(e, "lateral", where), Range(e, "up", where), Range(e, "forward", where) };
                if (ranges.All(r => r is null))
                    throw new FormatException($"{where}: a box needs at least one of lateral, up or forward");
                return new MaskCondition(MaskCondition.Box, [], 0, Name(e, kind, where), 0, ranges, [0, 0, 0], 0, null);
            }
            case MaskCondition.Halfspace:
            {
                var normal = Floats(e, "normal", where);
                if (normal.Length != 3)
                    throw new FormatException($"{where}: a halfspace normal is [lateral, up, forward]");
                var length = MathF.Sqrt(normal.Sum(v => v * v));
                if (!(length > 0) || !float.IsFinite(length))
                    throw new FormatException($"{where}: a halfspace normal can't be zero");
                return new MaskCondition(MaskCondition.Halfspace, [], 0, Name(e, kind, where), 0, [null, null, null],
                    normal.Select(v => v / length).ToArray(), Number(e, "offset", 0f, where), null);
            }
            default:
                return new MaskCondition(MaskCondition.Mask, [], 0, null, 0, [null, null, null], [0, 0, 0], 0, Name(e, kind, where));
        }
    }

    private static string Name(JsonElement e, string kind, string where) =>
        String(e, kind) is { Length: > 0 } value ? value : throw new FormatException($"{where}: '{kind}' should name a {(kind == MaskCondition.Mask ? "mask" : "landmark")}");

    private static float[]? Range(JsonElement e, string property, string where)
    {
        if (!e.TryGetProperty(property, out _))
            return null;
        var values = Floats(e, property, where);
        if (values.Length != 2 || values[0] > values[1])
            throw new FormatException($"{where}: {property} is [min, max]");
        return values;
    }

    private static string? String(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement e, string property, string where)
    {
        if (!e.TryGetProperty(property, out var value))
            return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new FormatException($"{where}: {property} is true or false"),
        };
    }

    private static float Number(JsonElement e, string property, float fallback, string where)
    {
        if (!e.TryGetProperty(property, out var value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out var number) || !float.IsFinite(number))
            throw new FormatException($"{where}: {property} should be a finite number");
        return number;
    }

    private static float[] Floats(JsonElement e, string property, string where)
    {
        if (!e.TryGetProperty(property, out var value))
            return [];
        if (value.ValueKind != JsonValueKind.Array)
            throw new FormatException($"{where}: {property} should be a list of numbers");
        return value.EnumerateArray().Select(v =>
            v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f)
                ? f
                : throw new FormatException($"{where}: {property} should be a list of finite numbers")).ToArray();
    }

    private static string[] Strings(JsonElement e, string property)
    {
        if (!e.TryGetProperty(property, out var value))
            return [];
        if (value.ValueKind == JsonValueKind.String)
            return [value.GetString()!];
        if (value.ValueKind != JsonValueKind.Array)
            throw new FormatException($"{property}: a name or a list of names");
        return value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new FormatException($"{property}: not a string")).ToArray();
    }
}
