using System.Text.Json;
using VarManager.Core.Data;

namespace VarManager.Core.SkinPresets;

/// <summary>A dropdown of a character's skin menu: the preset field it writes, VaM's starting choice, and every choice.</summary>
public sealed record SkinChoiceList(string Field, string Default, IReadOnlyList<string> Choices);

/// <summary>A character's Face and Nails dropdowns; null when its skin has none.</summary>
public sealed record SkinCharacterChoices(string Character, SkinChoiceList? Face = null, SkinChoiceList? Nails = null);

/// <summary>
/// The Face and Nails choices of VaM's skin menu (T13-4, docs/phase2/SPEC.md section 16.7). Each character's skin
/// has its own names ("Makeup 1", "Nude", "Color 3"), many have no Nails, and one calls the field "Nail". They
/// are data, read from VaM 1.20's own character files: the embedded <c>SkinPresets/skin-choices.json</c>.
/// </summary>
public static class SkinChoices
{
    public const string ResourceName = "VarManager.Core.SkinPresets.skin-choices.json";

    private sealed record ChoiceFile(List<SkinCharacterChoices> Characters);

    private static readonly Lazy<IReadOnlyList<SkinCharacterChoices>> Embedded = new(() =>
    {
        using var stream = typeof(SkinChoices).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is missing from the build.");
        return JsonSerializer.Deserialize<ChoiceFile>(stream, JsonDefaults.DataFile)?.Characters
            ?? throw new InvalidOperationException($"{ResourceName} is empty.");
    });

    public static IReadOnlyList<SkinCharacterChoices> All => Embedded.Value;

    /// <summary>The two dropdowns: <see cref="SkinPreset.FaceChoice"/> and <see cref="SkinPreset.NailsChoice"/>.</summary>
    public static readonly IReadOnlyList<string> Kinds = [SkinPreset.FaceChoice, SkinPreset.NailsChoice];

    /// <summary>A character's dropdowns, or null for a character this version doesn't know (its choices aren't known either).</summary>
    public static SkinCharacterChoices? For(string? character) =>
        All.FirstOrDefault(c => string.Equals(c.Character, character, StringComparison.OrdinalIgnoreCase));

    /// <summary>One dropdown of a character (<paramref name="kind"/>: Face or Nails), or null when it has none or isn't known.</summary>
    public static SkinChoiceList? For(string? character, string kind) =>
        kind == SkinPreset.NailsChoice ? For(character)?.Nails : For(character)?.Face;

    /// <summary>The preset field a dropdown writes: "Face", "Nails", or the character's own name for it.</summary>
    public static string FieldFor(string? character, string kind) => For(character, kind)?.Field ?? kind;

    /// <summary>
    /// The choice as the character has it, or "" for the character's own default: nothing chosen, or a choice of
    /// another character that this one doesn't have. A character that isn't known keeps the choice as it is.
    /// </summary>
    public static string Effective(string? character, string kind, string choice)
    {
        if (choice.Length == 0 || For(character) is null)
            return choice;
        return For(character, kind)?.Choices.FirstOrDefault(c => string.Equals(c, choice, StringComparison.OrdinalIgnoreCase)) ?? "";
    }

    /// <summary>
    /// Writes a choice into a preset's skin storable for the preset's character. The character's default is
    /// written by leaving the field out when the preset resets what it doesn't list, else by name. A field that
    /// already says the same isn't touched. The other name the field has on some characters ("Nail", "Nails") is
    /// taken out: left over from another character, it would say nothing true about this one.
    /// </summary>
    public static void Write(SkinPreset preset, string kind, string choice)
    {
        var list = For(preset.Character, kind);
        var field = list?.Field ?? kind;
        var value = Effective(preset.Character, kind, choice);
        var current = preset.GetSkin(field);
        if (For(preset.Character) is not null)
        {
            foreach (var other in All.Select(c => For(c.Character, kind)?.Field).OfType<string>().Distinct().Where(f => f != field))
                if (preset.GetSkin(other) is not null)
                    preset.RemoveField(preset.SkinStorableId!, other);
        }
        // The preset already says it; the character's default may be there by name.
        if (current is not null && (current == value || (value.Length == 0 && current == list?.Default)))
            return;
        if (value.Length == 0 && preset.SetUnlistedParamsToDefault != true)
            value = list?.Default ?? "";
        if (value.Length > 0)
            preset.SetSkin(field, value);
        else if (current is not null)
            preset.RemoveField(preset.SkinStorableId!, field);
    }
}
