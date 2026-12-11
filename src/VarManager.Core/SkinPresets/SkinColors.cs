using System.Globalization;

namespace VarManager.Core.SkinPresets;

/// <summary>
/// Colours for the Skin Builder's pickers (T13-4): between VaM's h/s/v and the 8-bit RGB its menu shows. A preset
/// always gets h/s/v; RGB is only for showing a colour and for a typed hex code, because 8 bits lose precision.
/// </summary>
public static class SkinColors
{
    /// <summary>The colour as VaM's menu shows it (Unity's <c>Color.HSVToRGB</c>, rounded to 8 bits). Values outside 0..1 are shown as the nearest limit.</summary>
    public static (byte R, byte G, byte B) ToRgb(HsvColor color)
    {
        var s = Math.Clamp(color.S, 0f, 1f);
        var v = Math.Clamp(color.V, 0f, 1f);
        var h = Math.Clamp(color.H, 0f, 1f) * 6f;
        var sector = (int)Math.Floor(h);
        var f = h - sector;
        var p = v * (1 - s);
        var q = v * (1 - s * f);
        var t = v * (1 - s * (1 - f));
        var (r, g, b) = (sector % 6) switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        static byte Byte(float x) => (byte)Math.Round(x * 255, MidpointRounding.AwayFromZero);
        return (Byte(r), Byte(g), Byte(b));
    }

    /// <summary>An RGB colour as h/s/v. A grey has no hue, and black no saturation either: those are taken from <paramref name="previous"/>, so a picker doesn't jump.</summary>
    public static HsvColor FromRgb(byte r, byte g, byte b, HsvColor previous = default)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var v = max / 255f;
        if (max == 0)
            return new HsvColor(previous.H, previous.S, 0);
        if (max == min)
            return new HsvColor(previous.H, 0, v);
        float range = max - min;
        var h = max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
        return new HsvColor((h < 0 ? h + 6 : h) / 6f, range / max, v);
    }

    /// <summary>"FFE3E3": six hex digits, without a leading #.</summary>
    public static string ToHex(HsvColor color)
    {
        var (r, g, b) = ToRgb(color);
        return $"{r:X2}{g:X2}{b:X2}";
    }

    /// <summary>
    /// The colour for a typed hex code: three or six digits, with or without #. <paramref name="current"/> comes back
    /// unchanged when the code is the one it shows, so leaving the field never rounds a colour. Null when it isn't a code.
    /// </summary>
    public static HsvColor? FromHex(string? text, HsvColor current)
    {
        var hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length != 6 || !hex.All(char.IsAsciiHexDigit))
            return null;
        if (string.Equals(hex, ToHex(current), StringComparison.OrdinalIgnoreCase))
            return current;
        var rgb = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, current);
    }
}
