using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.SkinPresets;

namespace VarManager.Core.SkinBuilder;

/// <summary>A filled slot of the Skin Builder's grid (T13-3): a reference to a map file, never a copy.</summary>
public sealed class SkinSlotEntry
{
    /// <summary>The slot by VaM's own field name: "faceDiffuseUrl" … "genitalsDecalUrl" (<see cref="SkinPreset.TextureKey"/>).</summary>
    public string Slot { get; set; } = "";

    /// <summary>The map: the file's full path.</summary>
    public string Path { get; set; } = "";

    /// <summary>What the tray said the map is (<see cref="SkinTrayKinds"/>), or empty for a file picked by hand.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Where it came from, for the user: "Convert · demo"; empty for a file picked by hand.</summary>
    public string Source { get; set; } = "";

    /// <summary>The UV set the map is made for when the tool knows it ("Base Female" for a converted map), or empty.</summary>
    public string UvSet { get; set; } = "";

    /// <summary>The VaM character the map's look named, or empty; it gives the UV set when <see cref="UvSet"/> doesn't.</summary>
    public string Character { get; set; } = "";

    /// <summary>Fields written by a newer version of the app, kept as they are.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>The skin preset being built: the grid's slots, the character, the genital auto-blend and the sliders.</summary>
public sealed class SkinGridFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The filled slots; an empty slot has no entry.</summary>
    public List<SkinSlotEntry> Slots { get; set; } = [];

    /// <summary>True once the user changed a slot or pressed Fill grid: a new set no longer replaces the grid by itself.</summary>
    public bool Edited { get; set; }

    /// <summary>The VaM character, or empty.</summary>
    public string Character { get; set; } = "";

    /// <summary>True when the user picked the character; otherwise it follows the maps.</summary>
    public bool CharacterChosen { get; set; }

    /// <summary>VaM limits the blend's lighten, hue and saturation values to -1..1.</summary>
    public const float BlendLimit = 1f;

    /// <summary>
    /// VaM's genital auto-blend, used while the genitals slots are empty (<see cref="SkinGrid"/>). These start as
    /// VaM's own defaults: the color blend off, the specular, gloss and normal blend on, the three values 0.
    /// </summary>
    public bool AutoBlendGenitalTextures { get; set; }

    public bool AutoBlendGenitalSpecGlossNormalTextures { get; set; } = true;

    public float AutoBlendGenitalLightenDarken { get; set; }

    public float AutoBlendGenitalHueOffset { get; set; }

    public float AutoBlendGenitalSaturationOffset { get; set; }

    /// <summary>The skin sliders (T13-4). A file from before them has none and loads with VaM's defaults, the Lexi profile.</summary>
    public SkinSliderSettings? Sliders { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// The skin preset being built in the Skin Builder (T13-3): <c>VarManagerData\skinbuilder.json</c>, so the
/// work survives a restart. Plain file with a schema version, saved by temp file and atomic replace with
/// a .bak (<see cref="DataFile"/>); a corrupt file never stops the app. Precious (in
/// <see cref="UpgradeBackup"/> and the D18-4 backup): the user's choice of maps and character can't be
/// rebuilt from the disk. It only references map files.
/// </summary>
public sealed class SkinGridStore(string path)
{
    public const string FileName = "skinbuilder.json";

    public string FilePath { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>The preset being built; empty before <see cref="Load"/>.</summary>
    public SkinGrid Grid { get; private set; } = new(new SkinGridFile());

    public DataFileLoadResult<SkinGridFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new SkinGridFile(), SkinGridFile.CurrentSchemaVersion);
        var file = result.Value;
        // Lenient: nulls a hand-edited or damaged file may hold are dropped, never a crash.
        file.Slots ??= [];
        file.Slots.RemoveAll(s => s is null || string.IsNullOrWhiteSpace(s.Slot) || string.IsNullOrWhiteSpace(s.Path));
        // One map per slot, or emptying a slot would bring up the second one.
        file.Slots = [.. file.Slots.DistinctBy(s => s.Slot, StringComparer.OrdinalIgnoreCase)];
        // A number too large for a float reads as infinity, which can't be saved again.
        file.AutoBlendGenitalLightenDarken = ClampBlend(file.AutoBlendGenitalLightenDarken);
        file.AutoBlendGenitalHueOffset = ClampBlend(file.AutoBlendGenitalHueOffset);
        file.AutoBlendGenitalSaturationOffset = ClampBlend(file.AutoBlendGenitalSaturationOffset);
        file.Character ??= "";
        foreach (var slot in file.Slots)
        {
            slot.Kind ??= "";
            slot.Source ??= "";
            slot.UvSet ??= "";
            slot.Character ??= "";
        }
        Grid = new SkinGrid(file);
        return result;
    }

    /// <summary>A blend value inside VaM's limits.</summary>
    public static float ClampBlend(float value) => Math.Clamp(value, -SkinGridFile.BlendLimit, SkinGridFile.BlendLimit);

    /// <summary>Saves the grid. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file can't be written.</summary>
    public void Save() => DataFile.Save(FilePath, Grid.File);
}
