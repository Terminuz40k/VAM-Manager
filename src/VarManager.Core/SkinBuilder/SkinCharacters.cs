using VarManager.Core.Shared;

namespace VarManager.Core.SkinBuilder;

/// <summary>How the grid's maps and the character's UV set go together (<see cref="SkinUvCheck"/>).</summary>
public enum SkinUvState
{
    /// <summary>The grid holds no map.</summary>
    NoMaps,

    /// <summary>Nothing says which UV set the maps are made for, so nothing can be checked.</summary>
    MapsUnknown,

    /// <summary>The maps' UV set is known, but no character is chosen or the chosen one's UV set isn't known.</summary>
    CharacterUnknown,

    Match,

    /// <summary>The character uses another UV set than the maps.</summary>
    Mismatch,

    /// <summary>The maps themselves are made for different UV sets: no character fits them all.</summary>
    Mixed,
}

/// <summary>The result of checking the grid's maps against the character's UV set (T13-3).</summary>
/// <param name="UvSet">The UV set the maps are made for (the one most of them are, when mixed), without VaM's prefix; empty when not known.</param>
/// <param name="CharacterUvSet">The chosen character's UV set, or empty when not known.</param>
/// <param name="Matching">The characters known to use <paramref name="UvSet"/>, by name; empty when it isn't known.</param>
/// <param name="Others">The slots whose map is made for another UV set than <paramref name="UvSet"/>.</param>
/// <param name="UnknownMaps">How many maps nothing is known about.</param>
public sealed record SkinUvCheck(SkinUvState State, string UvSet, string CharacterUvSet, IReadOnlyList<string> Matching,
    IReadOnlyList<(SkinSlotEntry Slot, string UvSet)> Others, int UnknownMaps)
{
    /// <summary>The character and the maps don't go together.</summary>
    public bool IsProblem => State is SkinUvState.Mismatch or SkinUvState.Mixed;
}

/// <summary>
/// Which characters go with the maps in the Skin Builder's grid (T13-3). Which UV set each character uses
/// comes from the plugin's report (T8-3, <see cref="TextureSets.CharacterUvSetStore"/>); which UV set a map
/// is made for comes from the tool that made it (Convert always writes VaM's base female layout), else
/// from the character its look named.
/// </summary>
public static class SkinCharacters
{
    /// <summary>The UV set every Convert route writes: VaM's base female layout.</summary>
    public const string ConvertedUvSet = "Base Female";

    /// <summary>
    /// The character a new Person atom loads with, preferred among the ones that fit. Its UV set was read
    /// from VaM itself (docs/phase2/SPEC.md 12.1), so a converted skin has a character to go with before the
    /// plugin has reported the rest.
    /// </summary>
    public const string VamDefault = "Lexi";

    /// <summary>The reported characters, plus <see cref="VamDefault"/> when the report doesn't list it.</summary>
    public static IReadOnlyList<CharacterUvSet> WithDefault(IReadOnlyList<CharacterUvSet> reported) =>
        Find(reported, VamDefault) is not null ? reported
            : [.. reported, new CharacterUvSet { Character = VamDefault, UvSet = ConvertedUvSet, Gender = CharacterUvSets.Female }];

    /// <summary>The UV set a map is made for, or empty when nothing says.</summary>
    public static string UvSetOf(SkinSlotEntry slot, IReadOnlyList<CharacterUvSet> known) =>
        CharacterUvSets.Normalize(slot.UvSet.Length > 0 ? slot.UvSet : UvSetOf(slot.Character, known));

    /// <summary>The UV set a character uses, or empty when it isn't known.</summary>
    public static string UvSetOf(string character, IReadOnlyList<CharacterUvSet> known) =>
        CharacterUvSets.Normalize(Find(known, character)?.UvSet);

    /// <summary>Checks the maps against each other and against the character.</summary>
    public static SkinUvCheck Check(IReadOnlyList<SkinSlotEntry> slots, string character, IReadOnlyList<CharacterUvSet> known)
    {
        var characterUvSet = UvSetOf(character, known);
        if (slots.Count == 0)
            return new SkinUvCheck(SkinUvState.NoMaps, "", characterUvSet, [], [], 0);
        var made = slots.Select(s => (Slot: s, UvSet: UvSetOf(s, known))).ToList();
        var unknown = made.Count(m => m.UvSet.Length == 0);
        // The UV set most maps are made for; on a tie, the first slot's (face first).
        var main = made.Where(m => m.UvSet.Length > 0).GroupBy(m => m.UvSet, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "";
        if (main.Length == 0)
            return new SkinUvCheck(SkinUvState.MapsUnknown, "", characterUvSet, [], [], unknown);
        var matching = CharacterUvSets.CharactersFor(known, main);
        var others = made.Where(m => m.UvSet.Length > 0 && !CharacterUvSets.Same(m.UvSet, main)).ToList();
        var state = others.Count > 0 ? SkinUvState.Mixed
            : characterUvSet.Length == 0 ? SkinUvState.CharacterUnknown
            : CharacterUvSets.Same(characterUvSet, main) ? SkinUvState.Match
            : SkinUvState.Mismatch;
        return new SkinUvCheck(state, main, characterUvSet, matching, others, unknown);
    }

    /// <summary>
    /// The character to start with, or empty for none: the one the maps' look named when it fits, else
    /// VaM's default character, else the first female one by name, else the first. When nothing says which
    /// UV set the maps are for, only the look's own character.
    /// </summary>
    public static string Default(IReadOnlyList<SkinSlotEntry> slots, IReadOnlyList<CharacterUvSet> known)
    {
        var named = slots.Select(s => s.Character).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var check = Check(slots, "", known);
        if (check.UvSet.Length == 0)
            return named.Count == 1 ? named[0] : "";
        return named.Concat([VamDefault]).FirstOrDefault(n => check.Matching.Contains(n, StringComparer.OrdinalIgnoreCase))
            ?? check.Matching.FirstOrDefault(m => string.Equals(Find(known, m)?.Gender, CharacterUvSets.Female, StringComparison.OrdinalIgnoreCase))
            ?? check.Matching.FirstOrDefault() ?? "";
    }

    private static CharacterUvSet? Find(IReadOnlyList<CharacterUvSet> known, string character) =>
        character.Length == 0 ? null : known.FirstOrDefault(k => string.Equals(k.Character, character, StringComparison.OrdinalIgnoreCase));
}
