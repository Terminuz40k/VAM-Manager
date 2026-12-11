using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Swatch;

/// <summary>What a swatch shows: the face diffuse, the part of it to show, and the base skin preset's colour.</summary>
/// <param name="FaceDiffuse">The face tile's diffuse map, 3 or 4 planes sRGB (alpha is ignored).</param>
/// <param name="Region">The crop of the face tile (eyes, nose and mouth), as fractions of the tile.</param>
/// <param name="SkinColor">The preset's Skin Color as sRGB 0..1 (white leaves the map as it is).</param>
public sealed record SwatchScene(PlanarImage FaceDiffuse, PreviewRect Region, (float R, float G, float B) SkinColor);

/// <summary>
/// Draws a swatch's picture, before the counts go on top. Pluggable (T13-6): <see cref="FlatSwatchRenderer"/>
/// now; the desktop preview (T13-5) can render the base preset through its shader later.
/// </summary>
public interface ISwatchRenderer
{
    /// <summary>The name a job picks the renderer by (<c>renderer</c> parameter).</summary>
    string Name { get; }

    /// <summary>A <paramref name="size"/> × <paramref name="size"/> 3-plane sRGB picture of <paramref name="scene"/>.</summary>
    PlanarImage Render(SwatchScene scene, int size);
}

/// <summary>
/// The flat fallback: the crop resampled to the swatch size (a box filter, <see cref="PreviewCrop.Sample"/>),
/// multiplied by the Skin Color as VaM's skin material multiplies the diffuse map by it. The multiply is
/// done in linear light (sRGB decoded, multiplied, encoded again), as a linear-space renderer does; with
/// a white Skin Color the crop is unchanged. No lighting: the 3D preview (T13-5) adds that.
/// </summary>
public sealed class FlatSwatchRenderer : ISwatchRenderer
{
    public const string RendererName = "flat";

    public string Name => RendererName;

    public PlanarImage Render(SwatchScene scene, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        if (scene.FaceDiffuse.Channels < 3)
            throw new ArgumentException("The face diffuse needs colour (3 or 4 channels).", nameof(scene));
        var crop = PreviewCrop.Sample(scene.FaceDiffuse, scene.Region, size, size);
        var result = new PlanarImage(size, size, 3);
        var tint = new[] { scene.SkinColor.R, scene.SkinColor.G, scene.SkinColor.B };
        for (var c = 0; c < 3; c++)
        {
            if (tint[c] >= 1f)
            {
                Array.Copy(crop[c], result[c], crop.PixelCount);
                continue;
            }
            var k = ColorSpace.SrgbToLinear(Math.Clamp(tint[c], 0f, 1f));
            float[] src = crop[c], dst = result[c];
            for (var i = 0; i < src.Length; i++)
                dst[i] = (float)ColorSpace.LinearToSrgb(ColorSpace.SrgbToLinear(Math.Clamp(src[i], 0f, 1f)) * k);
        }
        return result;
    }
}

/// <summary>Colours as the swatch reads them.</summary>
public static class SwatchColors
{
    /// <summary>The counts' default colour (spec: #FFD400 with a dark outline), the Settings default.</summary>
    public const string DefaultTextColor = Core.Settings.SkinBuilderSettings.DefaultSwatchTextColor;

    /// <summary>The outline under the counts.</summary>
    public const string DefaultOutlineColor = "#141414";

    /// <summary>
    /// VaM's hue, saturation and value (each 0 to 1, as a preset stores them) as sRGB 0..1, the way
    /// Unity's <c>Color.HSVToRGB</c> converts them.
    /// </summary>
    public static (float R, float G, float B) HsvToRgb(float h, float s, float v)
    {
        h = h - MathF.Floor(h);
        s = Math.Clamp(s, 0f, 1f);
        v = Math.Clamp(v, 0f, 1f);
        if (s == 0f)
            return (v, v, v);
        var sector = h * 6f;
        var i = (int)MathF.Floor(sector) % 6;
        var f = sector - MathF.Floor(sector);
        float p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return i switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
    }

    /// <summary>
    /// A colour written <c>#rrggbb</c>, or <c>h,s,v</c> (VaM's 0..1 values, invariant culture). Null when
    /// it reads as neither.
    /// </summary>
    public static (float R, float G, float B)? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        text = text.Trim();
        if (text.StartsWith('#'))
            return Uv.UvWire.ParseColor(text);
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
            return null;
        var values = new float[3];
        for (var i = 0; i < 3; i++)
        {
            if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i])
                || !float.IsFinite(values[i]))
                return null;
        }
        return HsvToRgb(values[0], values[1], values[2]);
    }

    /// <summary>True when <paramref name="text"/> is a colour written <c>#rrggbb</c> (the Settings field).</summary>
    public static bool IsHex(string? text) => text is not null && text.Trim().StartsWith('#') && Uv.UvWire.ParseColor(text.Trim()) is not null;
}
