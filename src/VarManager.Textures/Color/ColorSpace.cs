using VarManager.Textures.Imaging;

namespace VarManager.Textures.Color;

/// <summary>A CIELAB colour: L in 0..100, a and b roughly −128..127.</summary>
public readonly record struct Lab(double L, double A, double B);

/// <summary>
/// Colour conversions for diffuse maps (docs/phase2/SPEC.md section 3): sRGB ↔ linear RGB ↔ XYZ
/// (D65) ↔ CIELAB. sRGB values are 0..1. Scalar functions work in double; the plane functions
/// convert whole images in float, in parallel.
/// </summary>
public static class ColorSpace
{
    /// <summary>D65 reference white (2° observer), the white point of sRGB.</summary>
    public const double WhiteX = 0.95047, WhiteY = 1.0, WhiteZ = 1.08883;

    // CIE constants as exact fractions (Lindbloom): ε = 216/24389, κ = 24389/27.
    private const double Epsilon = 216.0 / 24389.0;
    private const double Kappa = 24389.0 / 27.0;

    public static double SrgbToLinear(double c) =>
        c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    /// <summary>The linear value at the sRGB knee (0.04045 / 12.92), so the two directions invert each other exactly.</summary>
    private const double LinearKnee = 0.04045 / 12.92;

    public static double LinearToSrgb(double c) =>
        c <= LinearKnee ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    public static (double X, double Y, double Z) LinearToXyz(double r, double g, double b) => (
        0.4124564 * r + 0.3575761 * g + 0.1804375 * b,
        0.2126729 * r + 0.7151522 * g + 0.0721750 * b,
        0.0193339 * r + 0.1191920 * g + 0.9503041 * b);

    /// <summary>The exact inverse of the RGB to XYZ matrix (the published 7-digit inverse is slightly off, which shows in round trips).</summary>
    private static readonly double[] ToLinear = Invert(
    [
        0.4124564, 0.3575761, 0.1804375,
        0.2126729, 0.7151522, 0.0721750,
        0.0193339, 0.1191920, 0.9503041,
    ]);

    public static (double R, double G, double B) XyzToLinear(double x, double y, double z)
    {
        var m = ToLinear;
        return (m[0] * x + m[1] * y + m[2] * z, m[3] * x + m[4] * y + m[5] * z, m[6] * x + m[7] * y + m[8] * z);
    }

    private static double[] Invert(double[] m)
    {
        double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
        var det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        return
        [
            (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det,
            (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det,
            (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det,
        ];
    }

    public static Lab XyzToLab(double x, double y, double z)
    {
        var fx = F(x / WhiteX);
        var fy = F(y / WhiteY);
        var fz = F(z / WhiteZ);
        return new Lab(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));

        static double F(double t) => t > Epsilon ? Math.Cbrt(t) : (Kappa * t + 16) / 116;
    }

    public static (double X, double Y, double Z) LabToXyz(Lab lab)
    {
        var fy = (lab.L + 16) / 116;
        var fx = fy + lab.A / 500;
        var fz = fy - lab.B / 200;
        var fx3 = fx * fx * fx;
        var fz3 = fz * fz * fz;
        var xr = fx3 > Epsilon ? fx3 : (116 * fx - 16) / Kappa;
        var yr = lab.L > Kappa * Epsilon ? fy * fy * fy : lab.L / Kappa;
        var zr = fz3 > Epsilon ? fz3 : (116 * fz - 16) / Kappa;
        return (xr * WhiteX, yr * WhiteY, zr * WhiteZ);
    }

    /// <summary>sRGB 0..1 to Lab.</summary>
    public static Lab SrgbToLab(double r, double g, double b)
    {
        var (x, y, z) = LinearToXyz(SrgbToLinear(r), SrgbToLinear(g), SrgbToLinear(b));
        return XyzToLab(x, y, z);
    }

    /// <summary>Lab to sRGB 0..1, not clamped (out-of-gamut colours fall outside 0..1).</summary>
    public static (double R, double G, double B) LabToSrgb(Lab lab)
    {
        var (x, y, z) = LabToXyz(lab);
        var (r, g, b) = XyzToLinear(x, y, z);
        return (LinearToSrgb(r), LinearToSrgb(g), LinearToSrgb(b));
    }

    /// <summary>CIE76 colour difference: Euclidean distance in Lab. The ΔE the spec's checks use.</summary>
    public static double DeltaE76(Lab p, Lab q)
    {
        double dl = p.L - q.L, da = p.A - q.A, db = p.B - q.B;
        return Math.Sqrt(dl * dl + da * da + db * db);
    }

    /// <summary>A 3-plane Lab image (L, a, b) from the first three planes of an sRGB image. Alpha is dropped.</summary>
    public static PlanarImage SrgbToLab(PlanarImage srgb)
    {
        RequireColour(srgb);
        var lab = new PlanarImage(srgb.Width, srgb.Height, 3);
        float[] r = srgb[0], g = srgb[1], b = srgb[2], l = lab[0], a = lab[1], bb = lab[2];
        Parallel.For(0, srgb.Height, y =>
        {
            var end = (y + 1) * srgb.Width;
            for (var i = y * srgb.Width; i < end; i++)
            {
                var v = SrgbToLab(r[i], g[i], b[i]);
                l[i] = (float)v.L;
                a[i] = (float)v.A;
                bb[i] = (float)v.B;
            }
        });
        return lab;
    }

    /// <summary>A 3-plane sRGB image from a Lab image, clamped to 0..1.</summary>
    public static PlanarImage LabToSrgb(PlanarImage lab)
    {
        RequireColour(lab);
        var srgb = new PlanarImage(lab.Width, lab.Height, 3);
        float[] l = lab[0], a = lab[1], bb = lab[2], r = srgb[0], g = srgb[1], b = srgb[2];
        Parallel.For(0, lab.Height, y =>
        {
            var end = (y + 1) * lab.Width;
            for (var i = y * lab.Width; i < end; i++)
            {
                var (cr, cg, cb) = LabToSrgb(new Lab(l[i], a[i], bb[i]));
                r[i] = (float)Math.Clamp(cr, 0, 1);
                g[i] = (float)Math.Clamp(cg, 0, 1);
                b[i] = (float)Math.Clamp(cb, 0, 1);
            }
        });
        return srgb;
    }

    /// <summary>Mean CIE76 ΔE between two Lab images, over the texels where <paramref name="mask"/> is above zero (all texels when null).</summary>
    public static double MeanDeltaE(PlanarImage labA, PlanarImage labB, float[]? mask = null)
    {
        if (!labA.SameSize(labB))
            throw new ArgumentException("The images differ in size.", nameof(labB));
        if (labA.Channels < 3 || labB.Channels < 3)
            throw new ArgumentException("Delta E needs Lab images with 3 channels.", labA.Channels < 3 ? nameof(labA) : nameof(labB));
        if (mask is not null && mask.Length != labA.PixelCount)
            throw new ArgumentException($"The mask has {mask.Length} values; the images have {labA.PixelCount} pixels.", nameof(mask));
        double sum = 0;
        long count = 0;
        for (var i = 0; i < labA.PixelCount; i++)
        {
            if (mask is not null && !(mask[i] > 0f))
                continue;
            sum += DeltaE76(new Lab(labA[0][i], labA[1][i], labA[2][i]), new Lab(labB[0][i], labB[1][i], labB[2][i]));
            count++;
        }
        return count == 0 ? 0 : sum / count;
    }

    private static void RequireColour(PlanarImage image)
    {
        if (image.Channels < 3)
            throw new ArgumentException($"A colour image needs 3 channels; this one has {image.Channels}.", nameof(image));
    }
}
