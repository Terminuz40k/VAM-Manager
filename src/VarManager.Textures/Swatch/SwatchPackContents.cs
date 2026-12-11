using System.Text.Json.Nodes;

namespace VarManager.Textures.Swatch;

/// <summary>
/// One extra a look's package carries (T13-6, docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md section 3):
/// its kind (<see cref="SwatchPackKinds"/>) and the variant it belongs to. Several files of one variant
/// (a make-up face and its detail map, an eye map and its eye preset) share the variant name and count once.
/// </summary>
public sealed record SwatchPackItem(string Kind, string Variant);

/// <summary>One line of the swatch's pack counts: <c>10 Lips</c>.</summary>
public sealed record SwatchPackCount(string Kind, string Label, int Count)
{
    public string Text => $"{Count} {Label}";
}

/// <summary>
/// The extras' kinds the swatch counts, in the order its lines are drawn, with their labels. Kinds match
/// case-insensitively. T13-7 builds the list from the real package; the job takes it as its
/// <c>contents</c> parameter.
/// </summary>
public static class SwatchPackKinds
{
    public const string Lips = "lips";
    public const string Makeup = "makeup";
    public const string Eyes = "eyes";

    /// <summary>Kind and label, in drawing order (the spec's example: <c>10 Lips / 14 MU / 8 Eyes</c>).</summary>
    public static IReadOnlyList<(string Kind, string Label)> All { get; } =
    [
        (Lips, "Lips"),
        (Makeup, "MU"),
        (Eyes, "Eyes"),
    ];

    public static bool IsKnown(string kind) => All.Any(k => k.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The counts drawn on a swatch, from a description of the package's contents.</summary>
public static class SwatchPackCounts
{
    /// <summary>
    /// One count per kind, in <see cref="SwatchPackKinds.All"/>'s order: the number of distinct variants
    /// (names compared case-insensitively) of that kind. Kinds with no items are left out, so an empty
    /// pack gives no lines. An unknown kind throws, so a misspelt kind is never silently uncounted.
    /// </summary>
    public static IReadOnlyList<SwatchPackCount> Count(IEnumerable<SwatchPackItem> items)
    {
        var byKind = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!SwatchPackKinds.IsKnown(item.Kind))
                throw new ArgumentException($"\"{item.Kind}\" isn't a pack kind; use {string.Join(", ", SwatchPackKinds.All.Select(k => k.Kind))}.");
            if (string.IsNullOrWhiteSpace(item.Variant))
                throw new ArgumentException($"A {item.Kind} item has no variant name.");
            if (!byKind.TryGetValue(item.Kind, out var variants))
                byKind[item.Kind] = variants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            variants.Add(item.Variant.Trim());
        }
        return SwatchPackKinds.All
            .Where(k => byKind.TryGetValue(k.Kind, out var v) && v.Count > 0)
            .Select(k => new SwatchPackCount(k.Kind, k.Label, byKind[k.Kind].Count))
            .ToList();
    }

    /// <summary>
    /// The package contents as job.json holds them: an array of <c>{"kind": "lips", "variant": "Red"}</c>
    /// objects (<c>name</c> is read as the variant when <c>variant</c> is absent). Null or a missing
    /// parameter is an empty pack.
    /// </summary>
    public static IReadOnlyList<SwatchPackItem> Parse(JsonNode? node)
    {
        if (node is null)
            return [];
        if (node is not JsonArray array)
            throw new FormatException("contents should be an array of {\"kind\": ..., \"variant\": ...} objects.");
        var items = new List<SwatchPackItem>();
        foreach (var entry in array)
        {
            if (entry is not JsonObject obj)
                throw new FormatException("Every contents entry should be an object with \"kind\" and \"variant\".");
            var kind = Text(obj, "kind") ?? throw new FormatException("A contents entry has no \"kind\".");
            var variant = Text(obj, "variant") ?? Text(obj, "name") ?? throw new FormatException($"A {kind} entry has no \"variant\".");
            items.Add(new SwatchPackItem(kind, variant));
        }
        return items;
    }

    /// <summary>The items as job.json's <c>contents</c> array.</summary>
    public static JsonArray ToJson(IEnumerable<SwatchPackItem> items)
    {
        var array = new JsonArray();
        foreach (var item in items)
            array.Add(new JsonObject { ["kind"] = item.Kind, ["variant"] = item.Variant });
        return array;
    }

    private static string? Text(JsonObject obj, string key)
    {
        var node = obj.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
        return node is JsonValue value && value.TryGetValue<string>(out var s) ? s : node?.ToJsonString();
    }
}
