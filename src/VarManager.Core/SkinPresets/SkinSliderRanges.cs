using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;

namespace VarManager.Core.SkinPresets;

/// <summary>
/// One slider's range, read from VaM's own presets saved at all-minimum and all-maximum. The range is soft:
/// it is the slider's normal span, and VaM accepts, keeps and writes values outside it (a built-in skin
/// ships with Specular Bumpiness 1.464 on a 0..1 slider). Never clamp a value to it.
/// </summary>
public sealed class SkinSliderRange
{
    /// <summary>The storable the field is in (<c>skin</c>, …), as the minimum preset names it.</summary>
    public string Storable { get; set; } = "";

    /// <summary>The field, VaM's name (<c>Gloss</c>, <c>Specular Intensity</c>, …).</summary>
    public string Field { get; set; } = "";

    public float Min { get; set; }

    public float Max { get; set; }

    /// <summary>VaM's default (a defaults preset, else the built-in "Lexi (VaM default)" profile); null when neither lists the field.</summary>
    public float? Default { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Whether <paramref name="value"/> lies in the slider's normal span.</summary>
    public bool Contains(float value) => value >= Min && value <= Max;

    /// <summary>The span a slider shows for <paramref name="value"/>: the range, extended to include the value when it lies outside.</summary>
    public (float Min, float Max) SpanFor(float value) => (Math.Min(Min, value), Math.Max(Max, value));
}

/// <summary><c>VarManagerData\skinsliderranges.json</c> (T13-1): the slider ranges the Skin Builder uses; also the shipped default.</summary>
public sealed class SkinSliderRangeFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>What the ranges were read from: preset file names (no folders), and the profile that gave the defaults.</summary>
    public List<string> Sources { get; set; } = [];

    public DateTimeOffset Imported { get; set; }

    public List<SkinSliderRange> Ranges { get; set; } = [];

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// Slider names, ranges and defaults for the Skin Builder (T13-1, docs/phase2/SPEC.md section 16.2). Nothing
/// is hardcoded: they come from skin presets the user saved in VaM with every slider at its minimum, every
/// slider at its maximum and, optionally, at VaM's defaults. A numeric field (a string or bare token that
/// reads as a number) listed in both the minimum and the maximum preset with different values becomes a
/// range; a field with the same value in both wasn't moved, so it isn't a slider (teeth, tongue, mouth,
/// <c>renderQueue</c>). Colours (h/s/v, each 0..1) and choices (Face, Nails) are pickers and get no range.
/// </summary>
/// <remarks>
/// <para><b>Sample layout</b> (<see cref="FindSamples"/>): a folder (<see cref="FindSamplesFolder"/>: the user's
/// <c>samples\Skin presets\</c> or <c>samples\skin-presets\</c>) with <c>.vap</c> files whose names contain
/// <c>min</c>, <c>max</c> and, optionally, <c>default</c> (any case). Exactly one of each. Without a defaults
/// preset the defaults come from the built-in "Lexi (VaM default)" profile (<see cref="SkinProfiles"/>).</para>
/// <para><b>Shipped:</b> the result of importing the user's samples is embedded as
/// <c>SkinPresets/skin-slider-ranges.json</c> (<see cref="BuiltIn"/>), used when app data has none.</para>
/// <para><b>Storage:</b> <see cref="SkinSliderRangeStore"/> keeps an import as a plain data file with a
/// schema version (temp file, atomic replace, .bak; a corrupt file never stops the app). It can be
/// rebuilt from the sample presets, so backups leave it out.</para>
/// </remarks>
public static class SkinSliderRanges
{
    public const string ResourceName = "VarManager.Core.SkinPresets.skin-slider-ranges.json";

    private static readonly Lazy<string> EmbeddedText = new(() =>
    {
        using var stream = typeof(SkinSliderRanges).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is missing from the build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The ranges that ship with the app (read from the user's samples when the app was built); a fresh copy each time.</summary>
    public static SkinSliderRangeFile BuiltIn =>
        JsonSerializer.Deserialize<SkinSliderRangeFile>(EmbeddedText.Value, JsonDefaults.DataFile)
            ?? throw new InvalidOperationException($"{ResourceName} is empty.");

    /// <summary>The ranges from a minimum and a maximum preset, with defaults when given. In the minimum preset's order.</summary>
    /// <param name="defaultsProfile">Defaults for the skin storable's fields the defaults preset doesn't give (or when there is none).</param>
    public static List<SkinSliderRange> FromPresets(SkinPreset minimum, SkinPreset maximum, SkinPreset? defaults = null, SkinProfile? defaultsProfile = null)
    {
        ArgumentNullException.ThrowIfNull(minimum);
        ArgumentNullException.ThrowIfNull(maximum);
        var skinId = minimum.SkinStorableId;
        var ranges = new List<SkinSliderRange>();
        foreach (var (storableId, field, low) in Numbers(minimum))
        {
            var high = Number(maximum, storableId, field);
            if (high is null || high.Value == low)
                continue;
            var fallback = defaultsProfile is not null && string.Equals(storableId, skinId, StringComparison.OrdinalIgnoreCase)
                && defaultsProfile.Sliders.TryGetValue(field, out var profileValue) ? profileValue : (float?)null;
            ranges.Add(new SkinSliderRange
            {
                Storable = storableId,
                Field = field,
                Min = Math.Min(low, high.Value),
                Max = Math.Max(low, high.Value),
                Default = (defaults is null ? null : Number(defaults, storableId, field)) ?? fallback,
            });
        }
        return ranges;
    }

    /// <summary>
    /// The skin preset samples folder under <paramref name="samplesRoot"/>: a folder named "skin presets" in
    /// any case, with a space, dash, underscore or nothing between the words. Null when there is none.
    /// </summary>
    public static string? FindSamplesFolder(string samplesRoot)
    {
        if (!Directory.Exists(samplesRoot))
            return null;
        static string Squash(string name) =>
            new(name.Where(c => c is not (' ' or '-' or '_')).Select(char.ToLowerInvariant).ToArray());
        return Directory.EnumerateDirectories(samplesRoot)
            .Where(d => Squash(Path.GetFileName(d)) == "skinpresets")
            .OrderBy(d => d, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>
    /// The minimum, maximum and (optional) defaults preset in <paramref name="folder"/>, by name (see remarks).
    /// Throws <see cref="InvalidDataException"/> with a plain reason when the folder doesn't have them.
    /// </summary>
    public static (string Minimum, string Maximum, string? Defaults) FindSamples(string folder)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"The skin preset samples folder \"{folder}\" doesn't exist.");
        var files = Directory.EnumerateFiles(folder, "*.vap").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        string? Pick(string word, bool required)
        {
            var matches = files.Where(f => Path.GetFileNameWithoutExtension(f).Contains(word, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 1)
                throw new InvalidDataException($"More than one skin preset with \"{word}\" in its name in \"{folder}\".");
            if (matches.Count == 0 && required)
                throw new InvalidDataException($"No skin preset with \"{word}\" in its name in \"{folder}\".");
            return matches.SingleOrDefault();
        }
        return (Pick("min", true)!, Pick("max", true)!, Pick("default", false));
    }

    /// <summary>
    /// Reads the sample presets in <paramref name="folder"/> and makes the file to store. Defaults the
    /// defaults preset doesn't give come from <paramref name="defaultsProfile"/>, by default the built-in
    /// "Lexi (VaM default)" profile.
    /// </summary>
    public static SkinSliderRangeFile Import(string folder, SkinProfile? defaultsProfile = null)
    {
        var (min, max, defaults) = FindSamples(folder);
        defaultsProfile ??= SkinProfiles.VamDefault;
        var sources = new[] { min, max, defaults }.Where(p => p is not null).Select(p => Path.GetFileName(p!)).ToList();
        var ranges = FromPresets(SkinPreset.Load(min), SkinPreset.Load(max), defaults is null ? null : SkinPreset.Load(defaults), defaultsProfile);
        if (defaults is null)
            sources.Add("profile: " + defaultsProfile.Name);
        return new SkinSliderRangeFile { Sources = sources, Imported = DateTimeOffset.Now, Ranges = ranges };
    }

    private static IEnumerable<(string Storable, string Field, float Value)> Numbers(SkinPreset preset)
    {
        foreach (var id in preset.StorableIds.Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var storable = preset.Storable(id)!;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in storable.Members)
            {
                if (member.Name == "id" || member.Value is not VamJsonValue || !seen.Add(member.Name))
                    continue;
                if (Number(preset, id, member.Name) is { } value)
                    yield return (id, member.Name, value);
            }
        }
    }

    private static float? Number(SkinPreset preset, string storableId, string field) =>
        SkinPreset.ParseFloat(preset.GetField(storableId, field));
}

/// <summary>Loads and saves <see cref="SkinSliderRangeFile"/> in the VarManagerData folder.</summary>
public sealed class SkinSliderRangeStore
{
    public const string FileName = "skinsliderranges.json";

    /// <param name="dataFolder">The VarManagerData folder.</param>
    public SkinSliderRangeStore(string dataFolder) => FilePath = Path.Combine(Path.GetFullPath(dataFolder), FileName);

    public string FilePath { get; }

    /// <summary>The stored ranges; an empty file when there are none yet or the file can't be read.</summary>
    public DataFileLoadResult<SkinSliderRangeFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new SkinSliderRangeFile(), SkinSliderRangeFile.CurrentSchemaVersion);
        result.Value.Sources ??= [];
        result.Value.Ranges ??= [];
        result.Value.Ranges.RemoveAll(r => r is null || string.IsNullOrEmpty(r.Field));
        return result;
    }

    /// <summary>
    /// The ranges to use: the stored ones when app data has any (an import overrides the shipped file as a
    /// whole), else <see cref="SkinSliderRanges.BuiltIn"/>. Never throws for a missing or corrupt file.
    /// </summary>
    public (SkinSliderRangeFile File, bool IsBuiltIn) LoadOrBuiltIn()
    {
        var stored = Load().Value;
        return stored.Ranges.Count > 0 ? (stored, false) : (SkinSliderRanges.BuiltIn, true);
    }

    public void Save(SkinSliderRangeFile file) => DataFile.Save(FilePath, file);

    /// <summary>The range for a field of a storable, matched case-insensitively on the storable; null when there is none.</summary>
    public static SkinSliderRange? Find(SkinSliderRangeFile file, string storable, string field) =>
        file.Ranges.FirstOrDefault(r => string.Equals(r.Storable, storable, StringComparison.OrdinalIgnoreCase) && r.Field == field);
}
