using System.Globalization;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Review;

/// <summary>Lighting for <see cref="Relight"/>. The defaults are the review sheet's (docs/phase2/SPEC.md section 11).</summary>
public sealed record RelightOptions
{
    /// <summary>Light elevation above the surface, in degrees. 35° grazes enough to show pores and strands.</summary>
    public double ElevationDegrees { get; init; } = 35;

    /// <summary>Light that reaches every texel, so faces turned away from the light stay readable.</summary>
    public float Ambient { get; init; } = 0.12f;

    /// <summary>Diffuse gain, scaled so a flat texel gets <c>Ambient + Diffuse</c> of its albedo.</summary>
    public float Diffuse { get; init; } = 0.6f;

    /// <summary>Blinn-Phong highlight strength (linear light).</summary>
    public float Specular { get; init; } = 0.12f;

    /// <summary>Blinn-Phong exponent: higher is a tighter, wetter highlight.</summary>
    public float Shininess { get; init; } = 40f;

    /// <summary>The albedo, in sRGB, used when no diffuse is given: a neutral mid grey.</summary>
    public float GreyAlbedo { get; init; } = 0.7f;
}

/// <summary>
/// The relit preview (docs/phase2/SPEC.md section 11): a tile rendered in UV space with Lambert
/// plus Blinn-Phong, viewed straight on, optionally over the diffuse as albedo. The tangent frame
/// is the UV frame, which is enough to judge local relief.
/// </summary>
/// <remarks>
/// Azimuth 0° is light from +u (the right of the image), 90° from +v (the top), 180° from the
/// left, 270° from the bottom: the same axes as <see cref="NormalSlopes"/>. Shading is done in
/// linear light and written back as sRGB.
/// </remarks>
public static class Relight
{
    /// <summary>The sheet's four lights: from the right, top, left and bottom of the tile.</summary>
    public static readonly IReadOnlyList<double> SheetAzimuths = [0, 90, 180, 270];

    /// <summary>The single light comparison sheets use: from the top left, the usual reading light.</summary>
    public const double CompareAzimuth = 135;

    /// <summary>"from right", "from top"… for labels.</summary>
    public static string Describe(double azimuthDegrees)
    {
        var a = ((azimuthDegrees % 360) + 360) % 360;
        return a switch
        {
            0 => "light from right",
            90 => "light from top",
            180 => "light from left",
            270 => "light from bottom",
            45 => "light from top right",
            135 => "light from top left",
            225 => "light from bottom left",
            315 => "light from bottom right",
            _ => string.Create(CultureInfo.InvariantCulture, $"light at {a:0.#}°"),
        };
    }

    /// <summary>
    /// Renders <paramref name="slopes"/> (2 planes, p and q) lit from <paramref name="azimuthDegrees"/>.
    /// <paramref name="albedo"/>, if given, is an sRGB image of the same size (its first 3 planes,
    /// or its one plane for grey). Returns a 3-plane sRGB image.
    /// </summary>
    public static PlanarImage Render(PlanarImage slopes, double azimuthDegrees, PlanarImage? albedo = null, RelightOptions? options = null)
    {
        NormalSlopes.CheckSlopes(slopes);
        if (albedo is not null && !albedo.SameSize(slopes))
            throw new ArgumentException($"The albedo is {albedo.Width}×{albedo.Height}; the normal map is {slopes.Width}×{slopes.Height}.", nameof(albedo));
        options ??= new RelightOptions();

        var azimuth = azimuthDegrees * Math.PI / 180;
        var elevation = options.ElevationDegrees * Math.PI / 180;
        float lx = (float)(Math.Cos(elevation) * Math.Cos(azimuth));
        float ly = (float)(Math.Cos(elevation) * Math.Sin(azimuth));
        float lz = (float)Math.Sin(elevation);
        // Half vector between the light and the viewer, who looks straight down (0, 0, 1).
        float hx = lx, hy = ly, hz = lz + 1f;
        var hLength = MathF.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hLength;
        hy /= hLength;
        hz /= hLength;
        var diffuseScale = options.Diffuse / lz; // a flat texel (n · l = sin elevation) gets exactly Diffuse.

        var grey = (float)ColorSpace.SrgbToLinear(options.GreyAlbedo);
        var lut = SrgbToLinearTable();
        int width = slopes.Width, height = slopes.Height;
        var result = new PlanarImage(width, height, 3);
        float[] p = slopes[0], q = slopes[1];
        float[]? ar = null, ag = null, ab = null;
        if (albedo is not null)
        {
            ar = albedo[0];
            ag = albedo.Channels >= 3 ? albedo[1] : ar;
            ab = albedo.Channels >= 3 ? albedo[2] : ar;
        }

        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                var (nx, ny, nz) = NormalSlopes.ToVector(p[i], q[i]);
                var lambert = Math.Max(0f, nx * lx + ny * ly + nz * lz);
                var nh = Math.Max(0f, nx * hx + ny * hy + nz * hz);
                var specular = lambert > 0f ? options.Specular * MathF.Pow(nh, options.Shininess) : 0f;
                var shade = options.Ambient + diffuseScale * lambert;
                float r = grey, g = grey, b = grey;
                if (ar is not null)
                {
                    r = ToLinear(lut, ar[i]);
                    g = ToLinear(lut, ag![i]);
                    b = ToLinear(lut, ab![i]);
                }
                result[0][i] = ToSrgb(r * shade + specular);
                result[1][i] = ToSrgb(g * shade + specular);
                result[2][i] = ToSrgb(b * shade + specular);
            }
        });
        return result;
    }

    /// <summary>The four sheet renders, in <see cref="SheetAzimuths"/> order.</summary>
    public static IReadOnlyList<PlanarImage> RenderSheetLights(PlanarImage slopes, PlanarImage? albedo = null, RelightOptions? options = null) =>
        SheetAzimuths.Select(a => Render(slopes, a, albedo, options)).ToList();

    // sRGB → linear through a 4096-step table (linear interpolation): the conversion is the slow part.
    private const int TableSize = 4096;

    private static float[] SrgbToLinearTable()
    {
        var table = new float[TableSize + 1];
        for (var i = 0; i <= TableSize; i++)
            table[i] = (float)ColorSpace.SrgbToLinear(i / (double)TableSize);
        return table;
    }

    private static float ToLinear(float[] table, float srgb)
    {
        var x = Math.Clamp(srgb, 0f, 1f) * TableSize;
        var i = Math.Min((int)x, TableSize - 1);
        return table[i] + (table[i + 1] - table[i]) * (x - i);
    }

    private static float ToSrgb(float linear) => (float)ColorSpace.LinearToSrgb(Math.Clamp(linear, 0f, 1f));
}
