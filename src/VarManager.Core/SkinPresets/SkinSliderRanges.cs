using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;

namespace VarManager.Core.SkinPresets;

/// <summary>One slider's range, read from VaM's own presets saved at all-minimum and all-maximum.</summary>
public sealed class SkinSliderRange
{
    /// <summary>The storable the field is in (<c>skin</c>, <c>textures</c>, <c>teeth</c>, …), as the minimum preset names it.</summary>
    public string Storable { get; set; } = "";

    /// <summary>The field, VaM's name (<c>Gloss</c>, <c>Specular Intensity</c>, …).</summary>
    public string Field { get; set; } = "";

    public float Min { get; set; }

    public float Max { get; set; }

    /// <summary>VaM's default, from the defaults preset; null when there was none or it doesn't list the field.</summary>
    public float? Default { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary><c>VarManagerData\skinsliderranges.json</c> (T13-1): the slider ranges the Skin Builder uses.</summary>
public sealed class SkinSliderRangeFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The file names the ranges were read from (names only, no folders).</summary>
    public List<string> Sources { get; set; } = [];

    public DateTimeOffset Imported { get; set; }

    public List<SkinSliderRange> Ranges { get; set; } = [];

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// Slider names, ranges and defaults for the Skin Builder (T13-1, docs/phase2/SPEC.md "Skin Builder"). Nothing
/// is hardcoded: they come from skin presets the user saved in VaM with every slider at its minimum, every
/// slider at its maximum and, optionally, at VaM's defaults. Every numeric field (a string or bare token
/// that reads as a number) listed in both the minimum and maximum preset becomes a range; colours (h/s/v)
/// and choices (Face, Nails) don't, they are pickers.
/// </summary>
/// <remarks>
/// <para><b>Sample layout</b> (<see cref="FindSamples"/>): a folder (the user's <c>samples\skin-presets\</c>)
/// with <c>.vap</c> files whose names contain <c>min</c>, <c>max</c> and, optionally, <c>default</c>
/// (any case). Exactly one of each.</para>
/// <para><b>Blocked on samples:</b> those presets aren't on the machine yet; the computation and the file
/// are built and tested on synthetic presets, and the import runs once the samples are there (T13-4 loads
/// the file at start and offers the import).</para>
/// <para><b>Storage:</b> <see cref="SkinSliderRangeStore"/> keeps the result as a plain data file with a
/// schema version (temp file, atomic replace, .bak; a corrupt file never stops the app). It can be
/// rebuilt from the sample presets, so backups leave it out.</para>
/// </remarks>
public static class SkinSliderRanges
{
    /// <summary>The ranges from a minimum and a maximum preset, with defaults when given. In the minimum preset's order.</summary>
    public static List<SkinSliderRange> FromPresets(SkinPreset minimum, SkinPreset maximum, SkinPreset? defaults = null)
    {
        ArgumentNullException.ThrowIfNull(minimum);
        ArgumentNullException.ThrowIfNull(maximum);
        var ranges = new List<SkinSliderRange>();
        foreach (var (storableId, field, low) in Numbers(minimum))
        {
            var high = Number(maximum, storableId, field);
            if (high is null)
                continue;
            ranges.Add(new SkinSliderRange
            {
                Storable = storableId,
                Field = field,
                Min = Math.Min(low, high.Value),
                Max = Math.Max(low, high.Value),
                Default = defaults is null ? null : Number(defaults, storableId, field),
            });
        }
        return ranges;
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

    /// <summary>Reads the sample presets in <paramref name="folder"/> and makes the file to store.</summary>
    public static SkinSliderRangeFile Import(string folder)
    {
        var (min, max, defaults) = FindSamples(folder);
        return new SkinSliderRangeFile
        {
            Sources = new[] { min, max, defaults }.Where(p => p is not null).Select(p => Path.GetFileName(p!)).ToList(),
            Imported = DateTimeOffset.Now,
            Ranges = FromPresets(SkinPreset.Load(min), SkinPreset.Load(max), defaults is null ? null : SkinPreset.Load(defaults)),
        };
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

    public void Save(SkinSliderRangeFile file) => DataFile.Save(FilePath, file);

    /// <summary>The range for a field of a storable, matched case-insensitively on the storable; null when there is none.</summary>
    public static SkinSliderRange? Find(SkinSliderRangeFile file, string storable, string field) =>
        file.Ranges.FirstOrDefault(r => string.Equals(r.Storable, storable, StringComparison.OrdinalIgnoreCase) && r.Field == field);
}
