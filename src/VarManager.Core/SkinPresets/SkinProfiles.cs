using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;

namespace VarManager.Core.SkinPresets;

/// <summary>
/// A slider profile (T13-1 data, used by T13-4): values for the skin storable's numeric sliders and colours,
/// by VaM's field names. A profile lists only what it sets; a slider it doesn't list is left as it is.
/// </summary>
public sealed class SkinProfile
{
    /// <summary>A stable id (<c>lexi</c>, <c>kayla</c>; a user profile gets its own).</summary>
    public string Id { get; set; } = "";

    /// <summary>The name shown in the Skin Builder.</summary>
    public string Name { get; set; } = "";

    /// <summary>Where the values come from, in plain words.</summary>
    public string? Note { get; set; }

    /// <summary>Numeric sliders of the skin storable, by VaM's field name (<c>Gloss</c>, …). Values may lie outside the slider's range.</summary>
    [JsonConverter(typeof(LenientDictionaryConverter<float>))]
    public Dictionary<string, float> Sliders { get; set; } = [];

    /// <summary>Colours of the skin storable, by VaM's field name (<c>Skin Color</c>, …), as h/s/v in 0..1 the way presets store them.</summary>
    [JsonConverter(typeof(LenientDictionaryConverter<HsvColor>))]
    public Dictionary<string, HsvColor> Colors { get; set; } = [];

    /// <summary>The Face and Nails choices, by <see cref="SkinChoices.Kinds"/>; "" or not listed is the character's own default (T13-4).</summary>
    [JsonConverter(typeof(LenientDictionaryConverter<string>))]
    public Dictionary<string, string>? Choices { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Writes the profile's sliders, colours and choices into the preset's skin storable; values are written unchanged, never clamped.</summary>
    public void ApplyTo(SkinPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        foreach (var (field, value) in Sliders)
            preset.SetSkinNumber(field, value);
        foreach (var (field, color) in Colors)
            preset.SetSkinColor(field, color);
        foreach (var (kind, choice) in Choices ?? [])
            SkinChoices.Write(preset, kind, choice ?? "");
    }

    /// <summary>A profile with the preset's skin sliders (<see cref="SkinPreset.NumberFields"/>), colours and Face and Nails choices, those it lists.</summary>
    public static SkinProfile FromPreset(SkinPreset preset, string id, string name)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var profile = new SkinProfile { Id = id, Name = name };
        foreach (var field in SkinPreset.NumberFields)
            if (preset.GetSkinNumber(field) is { } value)
                profile.Sliders[field] = value;
        foreach (var field in SkinPreset.ColorFields)
            if (preset.GetSkinColor(field) is { } color)
                profile.Colors[field] = color;
        foreach (var kind in SkinChoices.Kinds)
            if (preset.GetSkin(SkinChoices.FieldFor(preset.Character, kind)) is { Length: > 0 } choice)
                (profile.Choices ??= [])[kind] = choice;
        return profile;
    }
}

/// <summary>
/// A profile attached to a texture set as its recommended settings (T13-4). The set is known by a map and its
/// label (<c>SkinSetIdentity</c>), never by a tray entry, so sending the same set again finds it.
/// </summary>
public sealed class SkinProfileAttachment
{
    /// <summary>The profile's id; a built-in one can be attached too.</summary>
    public string ProfileId { get; set; } = "";

    /// <summary>The map the set is known by: a file name that carries a content hash, else a full path.</summary>
    public string Map { get; set; } = "";

    /// <summary>The set's label, "Convert · demo"; empty when it has no name of its own.</summary>
    public string Source { get; set; } = "";

    public DateTimeOffset Added { get; set; }

    /// <summary>True when the user took the profile off this set: it has none, also where another set of its name has one. <see cref="ProfileId"/> is empty.</summary>
    public bool Detached { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A file of slider profiles: the built-in <c>skin-profiles.json</c>, and the user's own (<c>SkinProfileStore</c>, T13-4).</summary>
public sealed class SkinProfileFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonConverter(typeof(LenientListConverter<SkinProfile>))]
    public List<SkinProfile> Profiles { get; set; } = [];

    /// <summary>Which texture set each profile is attached to, newest last (T13-4); only in the user's file.</summary>
    [JsonConverter(typeof(LenientListConverter<SkinProfileAttachment>))]
    public List<SkinProfileAttachment> Attachments { get; set; } = [];

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// The built-in slider profiles (docs/phase2/SPEC.md section 16.3): data in the embedded
/// <c>SkinPresets/skin-profiles.json</c>, nothing in code.
/// </summary>
public static class SkinProfiles
{
    public const string ResourceName = "VarManager.Core.SkinPresets.skin-profiles.json";

    /// <summary>The id of the profile with VaM's defaults for a new Person atom (Lexi's material).</summary>
    public const string VamDefaultId = "lexi";

    private static readonly Lazy<string> EmbeddedText = new(() =>
    {
        using var stream = typeof(SkinProfiles).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is missing from the build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The profiles that ship with the app, in the file's order; fresh copies each time.</summary>
    public static IReadOnlyList<SkinProfile> BuiltIn => Parse(EmbeddedText.Value).Profiles;

    /// <summary>The built-in profile with VaM's defaults (<see cref="VamDefaultId"/>).</summary>
    public static SkinProfile VamDefault => Find(BuiltIn, VamDefaultId)
        ?? throw new InvalidOperationException($"The built-in profile \"{VamDefaultId}\" is missing from {ResourceName}.");

    /// <summary>A profile by id, case-insensitively; null when there is none.</summary>
    public static SkinProfile? Find(IEnumerable<SkinProfile> profiles, string id) =>
        profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads a profile file leniently; throws <see cref="InvalidDataException"/> when it isn't one.</summary>
    public static SkinProfileFile Parse(string json)
    {
        SkinProfileFile? file;
        try
        {
            file = JsonSerializer.Deserialize<SkinProfileFile>(json, JsonDefaults.DataFile);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Not a skin profile file: {e.Message}", e);
        }
        if (file is null)
            throw new InvalidDataException("Not a skin profile file: it is empty.");
        Clean(file);
        file.Profiles.RemoveAll(p => p.Id.Length == 0);
        return file;
    }

    /// <summary>Drops nulls a hand-edited or damaged file may hold, and numbers no slider can have (they couldn't be saved again).</summary>
    internal static void Clean(SkinProfileFile file)
    {
        file.Profiles ??= [];
        file.Profiles.RemoveAll(p => p is null);
        foreach (var profile in file.Profiles)
        {
            profile.Id ??= "";
            profile.Name ??= "";
            profile.Sliders = Finite(profile.Sliders);
            profile.Colors = Finite(profile.Colors);
        }
        file.Attachments ??= [];
        file.Attachments.RemoveAll(a => a is null || (string.IsNullOrEmpty(a.ProfileId) && !a.Detached) || string.IsNullOrEmpty(a.Map));
        foreach (var attachment in file.Attachments)
        {
            attachment.ProfileId ??= "";
                attachment.Source ??= "";
        }
    }

    internal static Dictionary<string, float> Finite(Dictionary<string, float>? sliders) =>
        sliders?.Where(s => float.IsFinite(s.Value)).ToDictionary() ?? [];

    internal static Dictionary<string, HsvColor> Finite(Dictionary<string, HsvColor>? colors) =>
        colors?.Where(c => float.IsFinite(c.Value.H) && float.IsFinite(c.Value.S) && float.IsFinite(c.Value.V)).ToDictionary() ?? [];
}
