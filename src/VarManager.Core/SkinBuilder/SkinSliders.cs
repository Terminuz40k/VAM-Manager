using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.SkinPresets;

namespace VarManager.Core.SkinBuilder;

/// <summary>The sliders of the skin preset being built (T13-4), as <c>skinbuilder.json</c> keeps them.</summary>
public sealed class SkinSliderSettings
{
    /// <summary>The profile the values were loaded from or saved as; they may differ from it since (<see cref="SkinSliders.IsChanged"/>).</summary>
    public string ProfileId { get; set; } = SkinProfiles.VamDefaultId;

    /// <summary>Numeric sliders by VaM's field name. A value outside the slider's span is kept.</summary>
    [JsonConverter(typeof(LenientDictionaryConverter<float>))]
    public Dictionary<string, float> Sliders { get; set; } = [];

    /// <summary>Colours by VaM's field name, as h/s/v the way presets store them.</summary>
    [JsonConverter(typeof(LenientDictionaryConverter<HsvColor>))]
    public Dictionary<string, HsvColor> Colors { get; set; } = [];

    /// <summary>The Face and Nails choices (<see cref="SkinChoices.Kinds"/>); "" or not listed is the character's own default.</summary>
    [JsonConverter(typeof(LenientDictionaryConverter<string>))]
    public Dictionary<string, string> Choices { get; set; } = [];

    /// <summary>Fields written by a newer version of the app, kept as they are.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>What filling the grid from a set with an attached profile did with the sliders.</summary>
/// <param name="Profile">The set's attached profile.</param>
/// <param name="Loaded">True when it was loaded; false when the sliders were kept, because the user had changed them.</param>
public sealed record SkinAttachedLoad(SkinProfile Profile, bool Loaded);

/// <summary>
/// The skin sliders beside the slots of a <see cref="SkinGrid"/> (T13-4): three colours, nine numbers and the Face
/// and Nails choices, by VaM's own field names. Values are never clamped: a slider's span is a guide, not a limit.
/// </summary>
/// <remarks>
/// <b>Which values may be replaced.</b> Sliders that equal the profile they came from hold nothing that isn't saved.
/// Sliders that differ were changed by hand (<see cref="IsChanged"/>), and only the user replaces those: a set's
/// attached profile loads by itself over the first kind only (<see cref="LoadAttached"/>).
/// </remarks>
public sealed class SkinSliders
{
    private readonly SkinGridFile _file;

    internal SkinSliders(SkinGridFile file)
    {
        _file = file;
        var settings = file.Sliders ??= new SkinSliderSettings();
        // Lenient: nulls and numbers no slider can have (a damaged or hand-edited file) are dropped.
        settings.ProfileId ??= "";
        settings.Sliders = SkinProfiles.Finite(settings.Sliders);
        settings.Colors = SkinProfiles.Finite(settings.Colors);
        settings.Choices ??= [];
        // A file without sliders, or with some missing, gets VaM's defaults for those.
        var defaults = SkinProfiles.VamDefault;
        foreach (var field in SkinPreset.NumberFields)
            settings.Sliders.TryAdd(field, defaults.Sliders[field]);
        foreach (var field in SkinPreset.ColorFields)
            settings.Colors.TryAdd(field, defaults.Colors[field]);
    }

    /// <summary>The stored form.</summary>
    public SkinSliderSettings Settings => _file.Sliders!;

    public float Number(string field) => Settings.Sliders[field];

    /// <summary>Sets a numeric slider; any finite value is kept as it is.</summary>
    public void SetNumber(string field, float value)
    {
        if (!SkinPreset.NumberFields.Contains(field))
            throw new ArgumentException($"\"{field}\" isn't a skin slider.", nameof(field));
        if (float.IsFinite(value))
            Settings.Sliders[field] = value;
    }

    public HsvColor Color(string field) => Settings.Colors[field];

    public void SetColor(string field, HsvColor color)
    {
        if (!SkinPreset.ColorFields.Contains(field))
            throw new ArgumentException($"\"{field}\" isn't a skin color.", nameof(field));
        if (float.IsFinite(color.H) && float.IsFinite(color.S) && float.IsFinite(color.V))
            Settings.Colors[field] = color;
    }

    /// <summary>
    /// The Face or Nails choice as the user made it, or "" for the character's own default. It may be one the
    /// character doesn't have (<see cref="SkinChoices.Effective"/>): it counts again when the character does.
    /// </summary>
    public string Choice(string kind) => Settings.Choices.GetValueOrDefault(kind) ?? "";

    public void SetChoice(string kind, string choice) => Settings.Choices[kind] = choice;

    // ---- Profiles -----------------------------------------------------------------------------

    /// <summary>Sets every slider the profile lists, and the choices (the character's defaults when it lists none).</summary>
    public void Load(SkinProfile profile)
    {
        foreach (var field in SkinPreset.NumberFields)
            if (profile.Sliders.TryGetValue(field, out var value))
                SetNumber(field, value);
        foreach (var field in SkinPreset.ColorFields)
            if (profile.Colors.TryGetValue(field, out var color))
                SetColor(field, color);
        foreach (var kind in SkinChoices.Kinds)
            SetChoice(kind, ChoiceOf(profile, kind));
        Settings.ProfileId = profile.Id;
    }

    /// <summary>
    /// True when the sliders hold something their profile doesn't: the user changed one, or the profile is gone
    /// or doesn't list it. Those are never replaced without the user asking.
    /// </summary>
    /// <param name="profile">The profile <see cref="SkinSliderSettings.ProfileId"/> names, or null when there is none any more.</param>
    public bool IsChanged(SkinProfile? profile) =>
        profile is null
        || SkinPreset.NumberFields.Any(f => !profile.Sliders.TryGetValue(f, out var v) || v != Number(f))
        || SkinPreset.ColorFields.Any(f => !profile.Colors.TryGetValue(f, out var c) || c != Color(f))
        || SkinChoices.Kinds.Any(k => ChoiceOf(profile, k) != Choice(k));

    private static string ChoiceOf(SkinProfile profile, string kind) => profile.Choices?.GetValueOrDefault(kind) ?? "";

    /// <summary>Puts the sliders' values into a profile, to save them.</summary>
    internal void CopyTo(SkinProfile profile)
    {
        foreach (var field in SkinPreset.NumberFields)
            profile.Sliders[field] = Number(field);
        foreach (var field in SkinPreset.ColorFields)
            profile.Colors[field] = Color(field);
        profile.Choices ??= [];
        foreach (var kind in SkinChoices.Kinds)
            profile.Choices[kind] = Choice(kind);
    }

    /// <summary>
    /// A set's maps went into the grid: its attached profile is loaded, unless the user changed the sliders by
    /// hand. Null when the set has none, or the sliders already are that profile.
    /// </summary>
    public SkinAttachedLoad? LoadAttached(SkinProfileStore profiles, SkinSetIdentity? set)
    {
        if (profiles.AttachedTo(set) is not { } attached)
            return null;
        var changed = IsChanged(profiles.Find(Settings.ProfileId));
        if (!changed && string.Equals(attached.Id, Settings.ProfileId, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!changed)
            Load(attached);
        return new SkinAttachedLoad(attached, !changed);
    }

    /// <summary>A copy of the settings, for <see cref="Restore"/>.</summary>
    public SkinSliderSettings Snapshot() => new()
    {
        ProfileId = Settings.ProfileId,
        Sliders = new(Settings.Sliders),
        Colors = new(Settings.Colors),
        Choices = new(Settings.Choices),
        Extra = Settings.Extra,
    };

    /// <summary>Puts a <see cref="Snapshot"/> back.</summary>
    public void Restore(SkinSliderSettings settings) => _file.Sliders = settings;

    // ---- Preset -------------------------------------------------------------------------------

    /// <summary>
    /// Writes the sliders into the preset's skin storable, each in VaM's own field: numbers and colours as they
    /// are, Face and Nails for the preset's character. A field that already has the value isn't touched.
    /// </summary>
    internal void WriteTo(SkinPreset preset)
    {
        foreach (var field in SkinPreset.NumberFields)
            if (preset.GetSkinNumber(field) != Number(field))
                preset.SetSkinNumber(field, Number(field));
        foreach (var field in SkinPreset.ColorFields)
            if (preset.GetSkinColor(field) != Color(field))
                preset.SetSkinColor(field, Color(field));
        foreach (var kind in SkinChoices.Kinds)
            SkinChoices.Write(preset, kind, Choice(kind));
    }
}
