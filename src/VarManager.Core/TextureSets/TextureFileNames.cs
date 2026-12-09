namespace VarManager.Core.TextureSets;

/// <summary>
/// Guesses a skin texture's zone and map type from its file name, for texture folders that no preset
/// or scene points at (T8-1): "faceD.jpg", "Torso_N.png", "limbs specular.jpg", "GenitalsG.jpg".
/// Conservative: a name with no zone word, or with two, gives nothing. A name with a zone and no
/// map word is taken as diffuse, as creators often leave the diffuse map unmarked ("Torso.png").
/// Only for folders without a preset: sets from presets and scenes use the slots as written.
/// </summary>
public static class TextureFileNames
{
    private static readonly (string Word, string Zone)[] ZoneWords =
    [
        ("face", TextureSlots.Face),
        ("head", TextureSlots.Face),
        ("torso", TextureSlots.Torso),
        ("body", TextureSlots.Torso),
        ("limbs", TextureSlots.Limbs),
        ("limb", TextureSlots.Limbs),
        ("genitals", TextureSlots.Genitals),
        ("genital", TextureSlots.Genitals),
        ("gens", TextureSlots.Genitals),
        ("gen", TextureSlots.Genitals),
    ];

    /// <summary>Map words, longest first; single letters only count right next to the zone word or alone.</summary>
    private static readonly (string Word, string Map)[] MapWords =
    [
        ("diffuse", TextureSlots.Diffuse),
        ("specular", TextureSlots.Specular),
        ("normal", TextureSlots.Normal),
        ("gloss", TextureSlots.Gloss),
        ("decal", TextureSlots.Decal),
        ("detail", TextureSlots.Detail),
        ("diff", TextureSlots.Diffuse),
        ("spec", TextureSlots.Specular),
        ("norm", TextureSlots.Normal),
        ("nrm", TextureSlots.Normal),
        ("nm", TextureSlots.Normal),
        ("col", TextureSlots.Diffuse),
        ("color", TextureSlots.Diffuse),
    ];

    /// <summary>
    /// Words that mark an overlay, another part or clothing, never a skin map: "makeup", "eyes", "nails",
    /// "decal". A word starting with one counts too ("decals", "clothing").
    /// </summary>
    private static readonly string[] Overlays =
    [
        "makeup", "eyeshadow", "lipstick", "eyes", "eye", "iris", "sclera", "mouth", "teeth", "nails", "pubes", "pubic", "hair", "tattoo",
        "brows", "eyebrows", "lashes", "lips", "nipples", "suit", "cloth", "decal",
    ];

    /// <summary>Clothing words: with one of these in the name, "body" means a garment, not the torso.</summary>
    private static readonly string[] Clothing =
    [
        "dress", "shirt", "top", "bra", "panties", "pants", "skirt", "bikini", "stocking", "stockings", "latex", "leotard", "lingerie", "outfit", "jacket", "shorts",
    ];

    /// <summary>The zone and map of a skin texture file name, or false when the name doesn't say clearly.</summary>
    public static bool TryClassify(string fileName, out string zone, out string map, out bool mapNamed)
    {
        zone = map = "";
        mapNamed = false;
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var words = Words(stem);
        if (words.Count == 0 || words.Any(w => Overlays.Any(o => w.Text.StartsWith(o, StringComparison.Ordinal))))
            return false;
        var clothing = words.Any(w => Clothing.Contains(w.Text));

        // The zone: a word equal to a zone word, or starting with one followed by a map letter ("faced" from "FaceD").
        int zoneAt = -1;
        string? suffix = null;
        for (var i = 0; i < words.Count; i++)
        {
            foreach (var (word, z) in ZoneWords)
            {
                if (word == "body" && clothing)
                    continue;
                var text = words[i].Text;
                if (text == word || (text.StartsWith(word, StringComparison.Ordinal) && IsMapSuffix(text[word.Length..])))
                {
                    if (zoneAt >= 0 && zone != z)
                        return false; // Two zones in one name.
                    zoneAt = i;
                    zone = z;
                    suffix = text.Length > word.Length ? text[word.Length..] : null;
                    break;
                }
            }
        }
        if (zoneAt < 0)
            return false;

        // The map: a suffix on the zone word, a map word, or a single letter word right before or after the zone.
        if (suffix is not null && TryMap(suffix, out map))
        {
            mapNamed = true;
            return true;
        }
        for (var i = 0; i < words.Count; i++)
        {
            if (i == zoneAt)
                continue;
            var text = words[i].Text;
            var nextToZone = Math.Abs(i - zoneAt) == 1;
            if ((text.Length > 1 || nextToZone) && TryMap(text, out map))
            {
                mapNamed = true;
                return true;
            }
            foreach (var (word, m) in MapWords)
            {
                if (word.Length >= 4 && text.Contains(word, StringComparison.Ordinal))
                {
                    map = m;
                    mapNamed = true;
                    return true;
                }
            }
        }
        map = TextureSlots.Diffuse;
        return true;
    }

    private static bool IsMapSuffix(string rest) => rest.Length == 0 || TryMap(rest, out _);

    private static bool TryMap(string text, out string map)
    {
        switch (text)
        {
            case "d":
                map = TextureSlots.Diffuse;
                return true;
            case "s":
                map = TextureSlots.Specular;
                return true;
            case "g":
                map = TextureSlots.Gloss;
                return true;
            case "n":
                map = TextureSlots.Normal;
                return true;
        }
        foreach (var (word, m) in MapWords)
        {
            if (text == word)
            {
                map = m;
                return true;
            }
        }
        map = "";
        return false;
    }

    /// <summary>Lowercase words split at non-letters and at lower-to-upper case changes ("FaceD" stays one word: "faced"; "torsoNormal" splits).</summary>
    private static List<(string Text, int Start)> Words(string stem)
    {
        var words = new List<(string, int)>();
        var start = -1;
        for (var i = 0; i <= stem.Length; i++)
        {
            var c = i < stem.Length ? stem[i] : ' ';
            var letter = char.IsAsciiLetter(c);
            // Split "torsoNormal" into "torso" + "Normal", but keep "FaceD" and "TorsoN" whole, so the letter suffix stays with its zone.
            var camel = letter && start >= 0 && char.IsUpper(c) && char.IsLower(stem[i - 1]) && i + 1 < stem.Length && char.IsLower(stem[i + 1]);
            if ((!letter || camel) && start >= 0)
            {
                words.Add((stem[start..i].ToLowerInvariant(), start));
                start = -1;
            }
            if (letter && start < 0)
                start = i;
        }
        return words;
    }
}
