using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VarManager.Textures.Uv;

/// <summary>One naming rule: which seam edges it matches and what it calls them.</summary>
/// <param name="Tiles">Two tile names (either order), or null for any.</param>
/// <param name="Surfaces">Two surface (material group) names (either order), or null for any.</param>
/// <param name="CrossTile">True: only edges between two tiles; false: only within one tile; null: either.</param>
/// <param name="Name">The seam name, with optional {tileA}, {tileB}, {surfaceA}, {surfaceB} placeholders.</param>
/// <param name="Part">An optional finer name (neck, shoulder, hip), same placeholders.</param>
/// <param name="Color">Overlay color as #rrggbb, or null for the default.</param>
public sealed record SeamNamingRule(IReadOnlyList<string>? Tiles, IReadOnlyList<string>? Surfaces, bool? CrossTile,
    string Name, string? Part, string? Color)
{
    internal bool Matches(string tileA, string tileB, string surfaceA, string surfaceB) =>
        (CrossTile is null || CrossTile == !string.Equals(tileA, tileB, StringComparison.OrdinalIgnoreCase))
        && PairMatches(Tiles, tileA, tileB)
        && PairMatches(Surfaces, surfaceA, surfaceB);

    private static bool PairMatches(IReadOnlyList<string>? pair, string a, string b)
    {
        if (pair is null)
            return true;
        static bool Eq(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        return (Eq(pair[0], a) && Eq(pair[1], b)) || (Eq(pair[0], b) && Eq(pair[1], a));
    }
}

/// <summary>
/// The seam naming rules (docs/phase2/SPEC.md 4.2): face|torso (neck), torso|limbs (shoulders,
/// hips), torso|genitals, and generic names for the rest. They live in a data file
/// (<c>seam-names.json</c>, embedded) for the same reason as the tile table: which surfaces meet
/// where is a fact about the mesh, and a different figure or UV set may need other rules without a
/// rebuild.
/// </summary>
public sealed class SeamNaming
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private SeamNaming(IReadOnlyList<SeamNamingRule> rules, string signature)
    {
        Rules = rules;
        Signature = signature;
    }

    public IReadOnlyList<SeamNamingRule> Rules { get; }

    /// <summary>A hash of the rules, for cache keys: changed rules never hit an old seam table.</summary>
    public string Signature { get; }

    public static SeamNaming Default { get; } = LoadDefault();

    private static SeamNaming LoadDefault()
    {
        using var stream = typeof(SeamNaming).Assembly.GetManifestResourceStream("VarManager.Textures.Uv.seam-names.json")
            ?? throw new InvalidOperationException("The embedded seam naming rules seam-names.json are missing from the build.");
        return Load(stream, "seam-names.json");
    }

    public static SeamNaming Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream, path);
    }

    public static SeamNaming Load(Stream stream, string name)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        try
        {
            using var document = JsonDocument.Parse(bytes, Options);
            var rules = new List<SeamNamingRule>();
            foreach (var rule in document.RootElement.GetProperty("rules").EnumerateArray())
            {
                var ruleName = rule.GetProperty("name").GetString() ?? throw new FormatException("a rule has no name");
                rules.Add(new SeamNamingRule(
                    Pair(rule, "tiles", ruleName),
                    Pair(rule, "surfaces", ruleName),
                    rule.TryGetProperty("crossTile", out var cross) ? cross.GetBoolean() : null,
                    ruleName,
                    rule.TryGetProperty("part", out var part) ? part.GetString() : null,
                    rule.TryGetProperty("color", out var color) ? color.GetString() : null));
            }
            if (rules.Count == 0)
                throw new FormatException("no rules");
            var signature = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
            return new SeamNaming(rules, signature);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new FormatException($"{name}: not valid seam naming rules: {e.Message}", e);
        }
    }

    private static IReadOnlyList<string>? Pair(JsonElement rule, string property, string ruleName)
    {
        if (!rule.TryGetProperty(property, out var value))
            return null;
        var items = value.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        if (items.Length != 2)
            throw new FormatException($"rule {ruleName}: '{property}' needs exactly two names");
        return items;
    }

    /// <summary>
    /// The rule for one seam edge and its expanded name and part. An edge no rule matches gets
    /// <c>{tileA}|{tileB}</c> or <c>{tileA}:{surfaceA}|{surfaceB}</c>, so every seam has a name.
    /// </summary>
    public (int Rule, string Name, string? Part) Resolve(string tileA, string tileB, string surfaceA, string surfaceB)
    {
        for (var i = 0; i < Rules.Count; i++)
        {
            var rule = Rules[i];
            if (rule.Matches(tileA, tileB, surfaceA, surfaceB))
                return (i, Expand(rule.Name, tileA, tileB, surfaceA, surfaceB), rule.Part is null ? null : Expand(rule.Part, tileA, tileB, surfaceA, surfaceB));
        }
        var fallback = string.Equals(tileA, tileB, StringComparison.OrdinalIgnoreCase) ? $"{tileA}:{surfaceA}|{surfaceB}" : $"{tileA}|{tileB}";
        return (Rules.Count, fallback, null);
    }

    private static string Expand(string template, string tileA, string tileB, string surfaceA, string surfaceB) =>
        new StringBuilder(template)
            .Replace("{tileA}", tileA).Replace("{tileB}", tileB)
            .Replace("{surfaceA}", surfaceA).Replace("{surfaceB}", surfaceB)
            .ToString();
}
