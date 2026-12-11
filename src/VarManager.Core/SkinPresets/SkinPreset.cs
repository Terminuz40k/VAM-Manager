using System.Globalization;
using VarManager.Core.Packages;

namespace VarManager.Core.SkinPresets;

/// <summary>A skin region with its own texture slots in VaM's <c>textures</c> storable.</summary>
public enum SkinRegion
{
    Face,
    Torso,
    Limbs,
    Genitals,
}

/// <summary>A texture slot kind of a skin region.</summary>
public enum SkinMap
{
    Diffuse,
    Specular,
    Gloss,
    Normal,
    Detail,
    Decal,
}

/// <summary>A colour as VaM stores it in a preset: hue, saturation and value, each 0 to 1.</summary>
public readonly record struct HsvColor(float H, float S, float V);

/// <summary>
/// A VaM skin preset (<c>Custom/Atom/Person/Skin/*.vap</c>, T13-1, docs/phase2/SPEC.md "Skin Builder"):
/// typed access to the fields the Skin Builder uses, on top of a <see cref="VamJsonDocument"/> that keeps
/// everything else exactly as written.
/// </summary>
/// <remarks>
/// <para><b>Lossless.</b> Reading and writing an unchanged preset gives the same bytes: the text is kept
/// as read (BOM, spacing, member order, unknown storables and fields, number formats). Setting a field
/// replaces only that value's text; a field the preset lacks is added after the storable's last field,
/// in VaM's format. Values are written as strings, the way VaM writes them (<c>"0.8"</c>, <c>"true"</c>).</para>
/// <para><b>Storables.</b> <c>geometry</c> carries <c>character</c> (which also picks the UV set, T8-3);
/// the skin material storable is <c>skin</c> for most characters, but some characters name it after
/// themselves, so the skin storable is <c>skin</c> when present, else the first storable with a
/// <c>Skin Color</c>; <c>textures</c> holds the per-region URLs and the genital auto-blend settings;
/// <c>teeth</c>, <c>tongue</c>, <c>mouth</c> and anything else are kept untouched. Storable ids match
/// case-insensitively (as Phase 1's <c>PresetTransform</c> does); field names match exactly, as in VaM.</para>
/// <para>Getters are lenient: a number that doesn't parse reads as null, a boolean is <c>true</c> or
/// <c>false</c> in any case. A missing storable is added on the first set.</para>
/// </remarks>
public sealed class SkinPreset
{
    public const string PresetFolder = "Custom/Atom/Person/Skin";

    public const string GeometryStorable = "geometry";
    public const string SkinStorable = "skin";
    public const string TexturesStorable = "textures";

    public const string SetUnlistedParamsToDefaultKey = "setUnlistedParamsToDefault";
    public const string StorablesKey = "storables";
    public const string CharacterKey = "character";

    // The skin storable's fields the Skin Builder edits (VaM's own names; ranges are data, see SkinSliderRanges).
    public const string SkinColor = "Skin Color";
    public const string SpecularColor = "Specular Color";
    public const string SubsurfaceColor = "Subsurface Color";
    public const string SpecularIntensity = "Specular Intensity";
    public const string Gloss = "Gloss";
    public const string SpecularFresnel = "Specular Fresnel";
    public const string SpecularTextureOffset = "Specular Texture Offset";
    public const string GlossTextureOffset = "Gloss Texture Offset";
    public const string DiffuseTextureOffset = "Diffuse Texture Offset";
    public const string DiffuseBumpiness = "Diffuse Bumpiness";
    public const string SpecularBumpiness = "Specular Bumpiness";
    public const string GlobalIlluminationFilter = "Global Illumination Filter";
    public const string FaceChoice = "Face";
    public const string NailsChoice = "Nails";

    // The textures storable's genital auto-blend fields.
    public const string AutoBlendGenitalTexturesKey = "autoBlendGenitalTextures";
    public const string AutoBlendGenitalSpecGlossNormalTexturesKey = "autoBlendGenitalSpecGlossNormalTextures";
    public const string AutoBlendGenitalLightenDarkenKey = "autoBlendGenitalLightenDarken";
    public const string AutoBlendGenitalHueOffsetKey = "autoBlendGenitalHueOffset";
    public const string AutoBlendGenitalSaturationOffsetKey = "autoBlendGenitalSaturationOffset";

    /// <summary>The colour fields, in the order the Skin Builder shows them.</summary>
    public static readonly IReadOnlyList<string> ColorFields = [SkinColor, SpecularColor, SubsurfaceColor];

    /// <summary>The numeric skin fields, in the order the Skin Builder shows them.</summary>
    public static readonly IReadOnlyList<string> NumberFields =
    [
        SpecularIntensity, Gloss, SpecularFresnel, SpecularTextureOffset, GlossTextureOffset, DiffuseTextureOffset,
        DiffuseBumpiness, SpecularBumpiness, GlobalIlluminationFilter,
    ];

    private VamJsonDocument _document;

    private SkinPreset(VamJsonDocument document)
    {
        if (document.Root is not VamJsonObject)
            throw new FormatException("A skin preset is a JSON object.");
        _document = document;
    }

    /// <summary>The preset's document as it is now.</summary>
    public VamJsonDocument Document => _document;

    /// <summary>Parses preset text. Throws <see cref="FormatException"/> when it isn't a JSON object.</summary>
    public static SkinPreset Parse(string text) => new(VamJsonDocument.Parse(text));

    /// <summary>Parses preset bytes (UTF-8, BOM remembered).</summary>
    public static SkinPreset Parse(byte[] bytes) => new(VamJsonDocument.Parse(bytes));

    /// <summary>
    /// Reads a preset from a plain file or from inside a package, in the forms Phase 2 accepts
    /// (<see cref="PackageEntryReader"/>): <c>C:\…\Creator.Package.1.var:/Custom/…</c>, or
    /// <c>Creator.Package.1:/Custom/…</c> looked up in <paramref name="packagesFolder"/>. Read-only.
    /// </summary>
    public static SkinPreset Load(string path, string? packagesFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (PackageEntryReader.TryParse(path, out var entry))
        {
            using var stream = PackageEntryReader.Open(entry!, packagesFolder);
            CheckSize(stream.Length, path);
            return Parse(stream.ToArray());
        }
        CheckSize(new FileInfo(path).Length, path);
        return Parse(File.ReadAllBytes(path));
    }

    /// <summary>The largest preset read: real ones are a few KB, so anything this big isn't a skin preset.</summary>
    public const long MaxPresetBytes = 16L * 1024 * 1024;

    private static void CheckSize(long length, string path)
    {
        if (length > MaxPresetBytes)
            throw new InvalidDataException($"\"{path}\" is {length} bytes; a skin preset over {MaxPresetBytes} bytes isn't read.");
    }

    /// <summary>A new preset: <c>setUnlistedParamsToDefault</c>, the character, and empty skin and textures storables.</summary>
    public static SkinPreset Create(string character)
    {
        var text = VamJsonDocument.Write(new List<KeyValuePair<string, object?>>
        {
            new(SetUnlistedParamsToDefaultKey, "true"),
            new(StorablesKey, new List<object?>
            {
                new List<KeyValuePair<string, object?>> { new("id", GeometryStorable), new(CharacterKey, character) },
                new List<KeyValuePair<string, object?>> { new("id", SkinStorable) },
                new List<KeyValuePair<string, object?>> { new("id", TexturesStorable) },
            }),
        }, 0);
        return Parse(text);
    }

    /// <summary>The preset as text, BOM included when the source had one.</summary>
    public string ToJson() => _document.ToJson();

    /// <summary>The preset as UTF-8 bytes, BOM only when the source had one.</summary>
    public byte[] ToBytes() => _document.ToBytes();

    /// <summary>Writes the preset to a temp file beside <paramref name="path"/>, then moves it into place.</summary>
    public void Save(string path)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        File.WriteAllBytes(temp, ToBytes());
        File.Move(temp, full, overwrite: true);
    }

    // ---- Storables ----------------------------------------------------------------------------

    private VamJsonObject Root => (VamJsonObject)_document.Root;

    private VamJsonArray? StorablesArray => Root.Find(StorablesKey)?.Value as VamJsonArray;

    /// <summary>The storable ids in file order.</summary>
    public IReadOnlyList<string> StorableIds =>
        StorablesArray?.Items.OfType<VamJsonObject>().Select(s => s.Text("id") ?? "").ToList() ?? [];

    /// <summary>The storable with <paramref name="id"/> (case-insensitive), or null.</summary>
    public VamJsonObject? Storable(string id) =>
        StorablesArray?.Items.OfType<VamJsonObject>().FirstOrDefault(s => string.Equals(s.Text("id"), id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The id of the skin material storable (see remarks), or null when there is none.</summary>
    public string? SkinStorableId => SkinStorableObject()?.Text("id");

    private VamJsonObject? SkinStorableObject() =>
        Storable(SkinStorable)
        ?? StorablesArray?.Items.OfType<VamJsonObject>().FirstOrDefault(s => s.Find(SkinColor) is not null);

    /// <summary>A field's text (a string's value or a bare token as written), or null when absent or not a plain value.</summary>
    public string? GetField(string storableId, string field) => Storable(storableId)?.Text(field);

    /// <summary>Sets a field to a string, adding the field (and the storable) when missing.</summary>
    public void SetField(string storableId, string field, string value) => SetValue(storableId, field, value);

    /// <summary>Removes a field; nothing happens when it isn't there.</summary>
    public void RemoveField(string storableId, string field)
    {
        if (Storable(storableId) is { } storable)
            _document = _document.Remove(storable, field);
    }

    private void SetValue(string storableId, string field, object value)
    {
        var storable = Storable(storableId) ?? AddStorable(storableId);
        _document = _document.Set(storable, field, value);
    }

    private VamJsonObject AddStorable(string id)
    {
        var storables = StorablesArray;
        if (storables is null)
        {
            _document = _document.Set(Root, StorablesKey, new List<object?>());
            storables = StorablesArray!;
        }
        _document = _document.Append(storables, new List<KeyValuePair<string, object?>> { new("id", id) });
        return Storable(id)!;
    }

    // ---- Typed fields -------------------------------------------------------------------------

    /// <summary><c>setUnlistedParamsToDefault</c>: loading the preset resets everything it doesn't list. Null when absent.</summary>
    public bool? SetUnlistedParamsToDefault
    {
        get => ParseBool((Root.Find(SetUnlistedParamsToDefaultKey)?.Value as VamJsonValue)?.Text);
        set
        {
            if (value is null)
                _document = _document.Remove(Root, SetUnlistedParamsToDefaultKey);
            else
                _document = _document.Set(Root, SetUnlistedParamsToDefaultKey, value.Value ? "true" : "false");
        }
    }

    /// <summary><c>geometry.character</c>: the VaM character, which also selects the UV set. Null when absent.</summary>
    public string? Character
    {
        get => GetField(GeometryStorable, CharacterKey);
        set
        {
            if (value is null)
                RemoveField(GeometryStorable, CharacterKey);
            else
                SetField(GeometryStorable, CharacterKey, value);
        }
    }

    /// <summary>A skin storable field's text (see <see cref="SkinStorableId"/>), or null.</summary>
    public string? GetSkin(string field) => SkinStorableObject()?.Text(field);

    /// <summary>Sets a skin storable field, adding a <c>skin</c> storable when the preset has none.</summary>
    public void SetSkin(string field, string value) => SetValue(SkinStorableId ?? SkinStorable, field, value);

    /// <summary>A numeric skin field (<see cref="NumberFields"/>), or null when absent or not a number.</summary>
    public float? GetSkinNumber(string field) => ParseFloat(GetSkin(field));

    /// <summary>Sets a numeric skin field, written as a string the way VaM writes floats.</summary>
    public void SetSkinNumber(string field, float value) => SetSkin(field, FormatFloat(value));

    /// <summary>A colour field (<see cref="ColorFields"/>) as h/s/v, or null when absent or incomplete.</summary>
    public HsvColor? GetSkinColor(string field)
    {
        if (SkinStorableObject()?.Find(field)?.Value is not VamJsonObject color)
            return null;
        var h = ParseFloat(color.Text("h"));
        var s = ParseFloat(color.Text("s"));
        var v = ParseFloat(color.Text("v"));
        return h is null || s is null || v is null ? null : new HsvColor(h.Value, s.Value, v.Value);
    }

    /// <summary>
    /// Sets a colour field. An existing colour object keeps its layout: only the h, s and v values change.
    /// </summary>
    public void SetSkinColor(string field, HsvColor color)
    {
        var id = SkinStorableId ?? SkinStorable;
        if (Storable(id)?.Find(field)?.Value is VamJsonObject)
        {
            foreach (var (key, value) in new[] { ("h", color.H), ("s", color.S), ("v", color.V) })
            {
                var colorObject = (VamJsonObject)Storable(id)!.Find(field)!.Value;
                _document = _document.Set(colorObject, key, FormatFloat(value));
            }
            return;
        }
        SetValue(id, field, new List<KeyValuePair<string, object?>>
        {
            new("h", FormatFloat(color.H)), new("s", FormatFloat(color.S)), new("v", FormatFloat(color.V)),
        });
    }

    /// <summary>The <c>Face</c> choice (makeup, "No Makeup"), or null.</summary>
    public string? Face
    {
        get => GetSkin(FaceChoice);
        set => SetOrRemoveSkin(FaceChoice, value);
    }

    /// <summary>The <c>Nails</c> choice, or null.</summary>
    public string? Nails
    {
        get => GetSkin(NailsChoice);
        set => SetOrRemoveSkin(NailsChoice, value);
    }

    private void SetOrRemoveSkin(string field, string? value)
    {
        if (value is not null)
            SetSkin(field, value);
        else if (SkinStorableId is { } id)
            RemoveField(id, field);
    }

    /// <summary>The <c>textures</c> field for a slot: <c>faceDiffuseUrl</c>, <c>genitalsDecalUrl</c>, ….</summary>
    public static string TextureKey(SkinRegion region, SkinMap map) =>
        region.ToString().ToLowerInvariant() + map + "Url";

    /// <summary>A slot's URL ("" for an empty slot, as VaM writes it), or null when the preset doesn't list it.</summary>
    public string? GetTextureUrl(SkinRegion region, SkinMap map) => GetField(TexturesStorable, TextureKey(region, map));

    /// <summary>Sets a slot's URL; "" empties the slot.</summary>
    public void SetTextureUrl(SkinRegion region, SkinMap map, string url) => SetField(TexturesStorable, TextureKey(region, map), url);

    public bool? AutoBlendGenitalTextures
    {
        get => ParseBool(GetField(TexturesStorable, AutoBlendGenitalTexturesKey));
        set => SetOrRemove(TexturesStorable, AutoBlendGenitalTexturesKey, value is null ? null : value.Value ? "true" : "false");
    }

    public bool? AutoBlendGenitalSpecGlossNormalTextures
    {
        get => ParseBool(GetField(TexturesStorable, AutoBlendGenitalSpecGlossNormalTexturesKey));
        set => SetOrRemove(TexturesStorable, AutoBlendGenitalSpecGlossNormalTexturesKey, value is null ? null : value.Value ? "true" : "false");
    }

    public float? AutoBlendGenitalLightenDarken
    {
        get => ParseFloat(GetField(TexturesStorable, AutoBlendGenitalLightenDarkenKey));
        set => SetOrRemove(TexturesStorable, AutoBlendGenitalLightenDarkenKey, value is null ? null : FormatFloat(value.Value));
    }

    public float? AutoBlendGenitalHueOffset
    {
        get => ParseFloat(GetField(TexturesStorable, AutoBlendGenitalHueOffsetKey));
        set => SetOrRemove(TexturesStorable, AutoBlendGenitalHueOffsetKey, value is null ? null : FormatFloat(value.Value));
    }

    public float? AutoBlendGenitalSaturationOffset
    {
        get => ParseFloat(GetField(TexturesStorable, AutoBlendGenitalSaturationOffsetKey));
        set => SetOrRemove(TexturesStorable, AutoBlendGenitalSaturationOffsetKey, value is null ? null : FormatFloat(value.Value));
    }

    private void SetOrRemove(string storableId, string field, string? value)
    {
        if (value is null)
            RemoveField(storableId, field);
        else
            SetField(storableId, field, value);
    }

    // ---- Value text ---------------------------------------------------------------------------

    /// <summary>A float as VaM writes it: invariant culture, shortest text that reads back the same.</summary>
    public static string FormatFloat(float value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads a number written as a string or bare token; null when it isn't one.</summary>
    public static float? ParseFloat(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static bool? ParseBool(string? text) =>
        bool.TryParse(text?.Trim(), out var value) ? value : null;
}
