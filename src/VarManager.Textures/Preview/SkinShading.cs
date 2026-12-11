using System.Numerics;
using VarManager.Core.SkinPresets;

namespace VarManager.Textures.Preview;

/// <summary>
/// The skin material values the desktop preview shades with (T13-5): VaM's skin sliders and colours, by
/// VaM's field names (<see cref="SkinPreset"/>). Values are used as given, never clamped to a slider's
/// range (ranges are soft, SPEC 16.2).
/// </summary>
public sealed record SkinShading
{
    public HsvColor SkinColor { get; init; } = new(0, 0, 1);

    public HsvColor SpecularColor { get; init; } = new(0, 0, 1);

    public HsvColor SubsurfaceColor { get; init; } = new(0, 0, 1);

    public float SpecularIntensity { get; init; } = 1;

    public float Gloss { get; init; } = 6;

    public float SpecularFresnel { get; init; } = 0.8f;

    public float SpecularTextureOffset { get; init; }

    public float GlossTextureOffset { get; init; } = 0.5f;

    public float DiffuseTextureOffset { get; init; }

    public float DiffuseBumpiness { get; init; } = 0.2f;

    public float SpecularBumpiness { get; init; } = 0.2f;

    /// <summary>Read and kept, but not shaded: what it does in VaM isn't known well enough to imitate (SPEC 16.5).</summary>
    public float GlobalIlluminationFilter { get; init; }

    /// <summary>
    /// The values a preset sets, each missing one from <paramref name="defaults"/> (else VaM's default skin,
    /// "Lexi (VaM default)", what <c>setUnlistedParamsToDefault</c> resets to).
    /// </summary>
    public static SkinShading FromPreset(SkinPreset preset, SkinProfile? defaults = null)
    {
        var shading = FromProfile(defaults ?? SkinProfiles.VamDefault);
        float Number(string field, float fallback) => preset.GetSkinNumber(field) ?? fallback;
        HsvColor Color(string field, HsvColor fallback) => preset.GetSkinColor(field) ?? fallback;
        return shading with
        {
            SkinColor = Color(SkinPreset.SkinColor, shading.SkinColor),
            SpecularColor = Color(SkinPreset.SpecularColor, shading.SpecularColor),
            SubsurfaceColor = Color(SkinPreset.SubsurfaceColor, shading.SubsurfaceColor),
            SpecularIntensity = Number(SkinPreset.SpecularIntensity, shading.SpecularIntensity),
            Gloss = Number(SkinPreset.Gloss, shading.Gloss),
            SpecularFresnel = Number(SkinPreset.SpecularFresnel, shading.SpecularFresnel),
            SpecularTextureOffset = Number(SkinPreset.SpecularTextureOffset, shading.SpecularTextureOffset),
            GlossTextureOffset = Number(SkinPreset.GlossTextureOffset, shading.GlossTextureOffset),
            DiffuseTextureOffset = Number(SkinPreset.DiffuseTextureOffset, shading.DiffuseTextureOffset),
            DiffuseBumpiness = Number(SkinPreset.DiffuseBumpiness, shading.DiffuseBumpiness),
            SpecularBumpiness = Number(SkinPreset.SpecularBumpiness, shading.SpecularBumpiness),
            GlobalIlluminationFilter = Number(SkinPreset.GlobalIlluminationFilter, shading.GlobalIlluminationFilter),
        };
    }

    /// <summary>A profile's values over the built-in defaults of this record.</summary>
    public static SkinShading FromProfile(SkinProfile profile)
    {
        var shading = new SkinShading();
        float Number(string field, float fallback) => profile.Sliders.TryGetValue(field, out var v) ? v : fallback;
        HsvColor Color(string field, HsvColor fallback) => profile.Colors.TryGetValue(field, out var c) ? c : fallback;
        return shading with
        {
            SkinColor = Color(SkinPreset.SkinColor, shading.SkinColor),
            SpecularColor = Color(SkinPreset.SpecularColor, shading.SpecularColor),
            SubsurfaceColor = Color(SkinPreset.SubsurfaceColor, shading.SubsurfaceColor),
            SpecularIntensity = Number(SkinPreset.SpecularIntensity, shading.SpecularIntensity),
            Gloss = Number(SkinPreset.Gloss, shading.Gloss),
            SpecularFresnel = Number(SkinPreset.SpecularFresnel, shading.SpecularFresnel),
            SpecularTextureOffset = Number(SkinPreset.SpecularTextureOffset, shading.SpecularTextureOffset),
            GlossTextureOffset = Number(SkinPreset.GlossTextureOffset, shading.GlossTextureOffset),
            DiffuseTextureOffset = Number(SkinPreset.DiffuseTextureOffset, shading.DiffuseTextureOffset),
            DiffuseBumpiness = Number(SkinPreset.DiffuseBumpiness, shading.DiffuseBumpiness),
            SpecularBumpiness = Number(SkinPreset.SpecularBumpiness, shading.SpecularBumpiness),
            GlobalIlluminationFilter = Number(SkinPreset.GlobalIlluminationFilter, shading.GlobalIlluminationFilter),
        };
    }

    /// <summary>The value of a numeric slider by VaM's field name; null for a name that isn't one.</summary>
    public float? Get(string field) => field switch
    {
        SkinPreset.SpecularIntensity => SpecularIntensity,
        SkinPreset.Gloss => Gloss,
        SkinPreset.SpecularFresnel => SpecularFresnel,
        SkinPreset.SpecularTextureOffset => SpecularTextureOffset,
        SkinPreset.GlossTextureOffset => GlossTextureOffset,
        SkinPreset.DiffuseTextureOffset => DiffuseTextureOffset,
        SkinPreset.DiffuseBumpiness => DiffuseBumpiness,
        SkinPreset.SpecularBumpiness => SpecularBumpiness,
        SkinPreset.GlobalIlluminationFilter => GlobalIlluminationFilter,
        _ => null,
    };

    /// <summary>A copy with one numeric slider (VaM's field name) set.</summary>
    public SkinShading With(string field, float value) => field switch
    {
        SkinPreset.SpecularIntensity => this with { SpecularIntensity = value },
        SkinPreset.Gloss => this with { Gloss = value },
        SkinPreset.SpecularFresnel => this with { SpecularFresnel = value },
        SkinPreset.SpecularTextureOffset => this with { SpecularTextureOffset = value },
        SkinPreset.GlossTextureOffset => this with { GlossTextureOffset = value },
        SkinPreset.DiffuseTextureOffset => this with { DiffuseTextureOffset = value },
        SkinPreset.DiffuseBumpiness => this with { DiffuseBumpiness = value },
        SkinPreset.SpecularBumpiness => this with { SpecularBumpiness = value },
        SkinPreset.GlobalIlluminationFilter => this with { GlobalIlluminationFilter = value },
        _ => throw new ArgumentException($"\"{field}\" isn't a skin slider.", nameof(field)),
    };

    /// <summary>A copy with one colour (VaM's field name) set.</summary>
    public SkinShading WithColor(string field, HsvColor value) => field switch
    {
        SkinPreset.SkinColor => this with { SkinColor = value },
        SkinPreset.SpecularColor => this with { SpecularColor = value },
        SkinPreset.SubsurfaceColor => this with { SubsurfaceColor = value },
        _ => throw new ArgumentException($"\"{field}\" isn't a skin colour.", nameof(field)),
    };

    /// <summary>h/s/v (each 0..1, as VaM stores them) to sRGB 0..1, the way Unity's HSVToRGB does it.</summary>
    public static Vector3 HsvToRgb(HsvColor color)
    {
        var h = color.H - MathF.Floor(color.H);
        var s = Math.Clamp(color.S, 0f, 1f);
        var v = Math.Max(color.V, 0f);
        if (s <= 0)
            return new Vector3(v);
        var sector = h * 6f;
        var i = (int)MathF.Floor(sector) % 6;
        var f = sector - MathF.Floor(sector);
        var p = v * (1 - s);
        var q = v * (1 - s * f);
        var t = v * (1 - s * (1 - f));
        return i switch
        {
            0 => new Vector3(v, t, p),
            1 => new Vector3(q, v, p),
            2 => new Vector3(p, v, t),
            3 => new Vector3(p, q, v),
            4 => new Vector3(t, p, v),
            _ => new Vector3(v, p, q),
        };
    }
}
