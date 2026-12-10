using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Core.Shared;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Looks;

/// <summary>
/// Material equalization (T6-3, docs/phase2/SPEC.md 7.3): which skin material settings of a generated
/// look's preset come from the character and which from the new body set. VaM 1.x keeps one skin
/// material for every zone, in the <c>skin</c> storable (SPEC 12.1), so face and torso always render
/// with the same values; the groups are therefore groups of <c>skin</c> parameters:
/// <list type="bullet">
/// <item><b>Color and tint</b> (<c>Skin Color</c>, <c>Specular Color</c>, <c>Subsurface Color</c>,
/// <c>Diffuse Texture Offset</c>): always the character's. The tone match keeps the character's tone,
/// so its colors stay with it.</item>
/// <item><b>Surface</b> (<see cref="SurfaceKeys"/>: specular, gloss and bump strength and the specular
/// and gloss map offsets): the character's (<see cref="FromCharacter"/>, the default) or the body
/// set's (<see cref="FromSet"/>), chosen per set and remembered per set in user.json.</item>
/// </list>
/// Nothing else in the preset changes.
/// </summary>
public static class LookMaterial
{
    /// <summary>Keep the character's surface settings: the preset's <c>skin</c> storable is untouched (the default).</summary>
    public const string FromCharacter = "character";

    /// <summary>Take the surface settings from the body set (job parameter <c>setMaterial</c>).</summary>
    public const string FromSet = "set";

    /// <summary>The skin storable's id.</summary>
    public const string SkinStorable = "skin";

    /// <summary>
    /// The surface group: how the new set's specular, gloss and normal maps are meant to be lit. These
    /// follow the body set when its maps are used; VaM's spelling (SPEC 12.1).
    /// </summary>
    public static readonly IReadOnlyList<string> SurfaceKeys =
    [
        "Specular Intensity",
        "Gloss",
        "Specular Fresnel",
        "Diffuse Bumpiness",
        "Specular Bumpiness",
        "Specular Texture Offset",
        "Gloss Texture Offset",
    ];

    /// <summary>The color and tint group, always the character's.</summary>
    public static readonly IReadOnlyList<string> ColorKeys = ["Skin Color", "Specular Color", "Subsurface Color", "Diffuse Texture Offset"];

    /// <summary>"character" or "set", in any casing; anything else is refused.</summary>
    public static string ParseChoice(string? text)
    {
        var value = (text ?? FromCharacter).Trim();
        if (value.Equals(FromCharacter, StringComparison.OrdinalIgnoreCase))
            return FromCharacter;
        if (value.Equals(FromSet, StringComparison.OrdinalIgnoreCase))
            return FromSet;
        throw new JobException($"look: \"material\" is \"{FromCharacter}\" (the look's own specular, gloss and bump settings) or \"{FromSet}\" (the body set's), not \"{text}\".");
    }

    /// <summary>The surface key in VaM's spelling, or null when <paramref name="key"/> isn't one.</summary>
    public static string? SurfaceKey(string key) =>
        SurfaceKeys.FirstOrDefault(k => k.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The surface settings of a preset's or scene Person's <c>skin</c> storable, as VaM wrote them
    /// (strings). A setting VaM left out (at its default) isn't in the result. Null when the file has no
    /// skin storable (a partial preset says nothing about the material), isn't JSON or has no such atom.
    /// </summary>
    /// <param name="text">A .vap preset or a scene .json.</param>
    /// <param name="atom">The scene's Person atom; null for a preset or the scene's first Person.</param>
    public static Dictionary<string, string>? ReadSurface(string text, string? atom = null)
    {
        object parsed;
        try
        {
            parsed = JsonLite.Parse(text);
        }
        catch (FormatException)
        {
            return null;
        }
        if (parsed is not Dictionary<string, object> root)
            return null;
        List<object>? storables = null;
        if (root.TryGetValue("atoms", out var atoms) && atoms is List<object> list)
        {
            var person = list.OfType<Dictionary<string, object>>().FirstOrDefault(a =>
                string.IsNullOrEmpty(atom)
                    ? a.TryGetValue("type", out var type) && type is string t && t.Equals("Person", StringComparison.Ordinal)
                    : a.TryGetValue("id", out var id) && id is string i && i.Equals(atom, StringComparison.Ordinal));
            if (person is null)
                return null;
            storables = person.TryGetValue("storables", out var s) ? s as List<object> : null;
        }
        else if (root.TryGetValue("storables", out var s))
        {
            storables = s as List<object>;
        }
        if (Skin(storables) is not { } skin)
            return null;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in SurfaceKeys)
        {
            if (skin.TryGetValue(key, out var value) && Text(value) is { } v)
                result[key] = v;
        }
        return result;
    }

    /// <summary>
    /// The job parameter <c>setMaterial</c>: the body set's surface settings, VaM's spelling and string
    /// values, in <see cref="SurfaceKeys"/> order. Unknown keys are refused, so a typo can't pass silently.
    /// </summary>
    public static Dictionary<string, string> ParseSetMaterial(JsonNode? node)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (node is null)
            return result;
        if (node is not JsonObject values)
            throw new JobException($"look: \"setMaterial\" is an object of the body set's skin settings, such as {{\"Gloss\": \"6\"}}, not {node.ToJsonString()}.");
        foreach (var (name, value) in values)
        {
            var key = SurfaceKey(name)
                ?? throw new JobException($"look: \"{name}\" in \"setMaterial\" isn't a specular, gloss or bump setting. They are: {string.Join(", ", SurfaceKeys)}.");
            string? text = null;
            if (value is JsonValue v)
            {
                if (v.TryGetValue<string>(out var s))
                    text = s;
                else if (v.TryGetValue<double>(out var d))
                    text = d.ToString("R", CultureInfo.InvariantCulture);
            }
            result[key] = text ?? throw new JobException($"look: \"{name}\" in \"setMaterial\" should be a number, not {value?.ToJsonString() ?? "null"}.");
        }
        return result;
    }

    /// <summary>
    /// Writes the body set's surface settings into the preset's <c>skin</c> storable (added at the end
    /// when the preset has none and there is a value to write). An existing parameter keeps its place;
    /// a new one goes last. A setting the set leaves at VaM's default (not in its file) is removed from
    /// the preset when the preset sets unlisted parameters to their defaults
    /// (<c>setUnlistedParamsToDefault</c>, as VaM's appearance presets do), so VaM loads the default;
    /// otherwise the character's value is kept, since the default's value isn't known here. Returns one
    /// note per setting removed or kept.
    /// </summary>
    public static List<string> Apply(Dictionary<string, object> preset, IReadOnlyDictionary<string, string> setValues)
    {
        var notes = new List<string>();
        var removed = new List<string>();
        var storables = (List<object>)preset["storables"];
        var skin = Skin(storables);
        var unlistedToDefault = preset.TryGetValue("setUnlistedParamsToDefault", out var flag)
            && (flag is true || flag is string f && f.Equals("true", StringComparison.OrdinalIgnoreCase));
        foreach (var key in SurfaceKeys)
        {
            if (setValues.TryGetValue(key, out var value))
            {
                if (skin is null)
                {
                    skin = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["id"] = SkinStorable };
                    storables.Add(skin);
                }
                skin[key] = value; // case-insensitive keys: an existing one keeps its spelling and place
            }
            else if (skin is not null && skin.ContainsKey(key))
            {
                if (unlistedToDefault)
                {
                    removed.Add(key);
                    notes.Add($"\"{key}\" removed: the body set leaves it at VaM's default, and the preset sets unlisted settings to their defaults.");
                }
                else
                {
                    notes.Add($"\"{key}\" kept from the look: the body set leaves it at VaM's default, which its file doesn't record, and the preset doesn't set unlisted settings to their defaults.");
                }
            }
        }
        // Removed after every value is set: a key added after a removal would take the freed place in
        // the dictionary, and with it the written order.
        foreach (var key in removed)
            skin!.Remove(key);
        return notes;
    }

    private static Dictionary<string, object>? Skin(List<object>? storables) =>
        storables?.OfType<Dictionary<string, object>>()
            .FirstOrDefault(s => s.TryGetValue("id", out var id) && id is string text && text.Equals(SkinStorable, StringComparison.OrdinalIgnoreCase));

    private static string? Text(object? value) => value switch
    {
        string s => s,
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        _ => null,
    };
}
