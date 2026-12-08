using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Normals;

/// <summary>Which way a normal map's green channel points.</summary>
public enum NormalConvention
{
    /// <summary>Green = +V (up in the image).</summary>
    OpenGL,

    /// <summary>
    /// Green = −V (down in the image). What VaM skins use (docs/phase2/SPEC.md O5) and the default,
    /// see <see cref="NormalDefaults.VaM"/>. Flipped on decode and encode, so slopes are always
    /// in +v-up form inside.
    /// </summary>
    DirectX,
}

/// <summary>The one place that says which convention VaM normal maps use.</summary>
public static class NormalDefaults
{
    /// <summary>
    /// VaM skin normal maps: green = −V. Measured on real VaM skins with an integrability test
    /// (docs/phase2/SPEC.md O5). Every decode and encode default points here.
    /// </summary>
    public const NormalConvention VaM = NormalConvention.DirectX;

    /// <summary>The job-file spelling of <see cref="VaM"/>.</summary>
    public const string VaMName = "directx";
}

/// <summary>
/// Tangent-space normal maps in slope space (docs/phase2/SPEC.md 5.2). A slope image has two
/// planes, p and q, the height gradient of the surface the normals imply:
/// <c>p = −nx/nz = ∂h/∂u</c>, <c>q = −ny/nz = ∂h/∂v</c>, with nz clamped at ≥ <see cref="MinNz"/>.
/// Slopes are additive, so blurs, frequency separation, blending and fills work on them directly;
/// encoding normalizes <c>(−p, −q, 1)</c>, so every encoded texel is a unit normal again.
/// <para>
/// Axes: u runs along +x (columns, left to right). v runs up the image: the top row of a texture
/// file is v = 1 in VaM (Unity) and DAZ, so +v is −y in row-major image coordinates. Every
/// function here that differentiates or rotates follows that, so a raised bump has
/// negative curvature and a rotation by +φ turns detail counterclockwise as the image is viewed.
/// </para>
/// </summary>
public static class NormalSlopes
{
    /// <summary>The smallest nz decode accepts: caps slopes at 20 (87°), so gutters and broken texels stay finite.</summary>
    public const float MinNz = 0.05f;

    /// <summary>σ_shape for a 4096 px tile (SPEC 5.2): base holds shape (brow ridge, mons), detail holds hair, pores and small moles.</summary>
    public const float ShapeSigmaAt4096 = 40f;

    /// <summary>σ_shape scaled to the tile: 40 px × s, with s = tileWidth / 4096.</summary>
    public static float ShapeSigma(int tileWidth) => ShapeSigmaAt4096 * tileWidth / 4096f;

    /// <summary>
    /// Decodes a 3- or 4-channel normal map (values 0..1) to slopes: n = 2·rgb − 1, green flipped
    /// for <see cref="NormalConvention.DirectX"/>. The vector is not normalized first: p and q are
    /// ratios, so its length cancels out.
    /// </summary>
    public static PlanarImage Decode(PlanarImage rgb, NormalConvention convention = NormalDefaults.VaM)
    {
        if (rgb.Channels < 3)
            throw new ArgumentException($"A normal map needs 3 or 4 channels; this one has {rgb.Channels}.", nameof(rgb));
        int width = rgb.Width, height = rgb.Height;
        var slopes = new PlanarImage(width, height, 2);
        float[] r = rgb[0], g = rgb[1], b = rgb[2], p = slopes[0], q = slopes[1];
        var greenSign = convention == NormalConvention.DirectX ? -1f : 1f;
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                var nz = Math.Max(MinNz, 2f * b[i] - 1f);
                p[i] = -(2f * r[i] - 1f) / nz;
                q[i] = -greenSign * (2f * g[i] - 1f) / nz;
            }
        });
        return slopes;
    }

    /// <summary>
    /// Encodes slopes as a fresh normal map: n = normalize(−p, −q, 1), rgb = (n + 1)/2, green
    /// flipped for <see cref="NormalConvention.DirectX"/>. With <paramref name="alpha"/> the
    /// result has a fourth plane holding a copy of it. To keep untouched texels bit-identical to a
    /// source map, use <see cref="NormalMap.Encode"/> instead.
    /// </summary>
    public static PlanarImage Encode(PlanarImage slopes, NormalConvention convention = NormalDefaults.VaM, float[]? alpha = null)
    {
        CheckSlopes(slopes);
        if (alpha is not null)
            Gaussian.CheckPlane(alpha, slopes.Width, slopes.Height, nameof(alpha));
        var rgb = new PlanarImage(slopes.Width, slopes.Height, alpha is null ? 3 : 4);
        if (alpha is not null)
            Array.Copy(alpha, rgb[3], alpha.Length);
        int width = slopes.Width;
        Parallel.For(0, slopes.Height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
                EncodeTexel(slopes, rgb, i, convention);
        });
        return rgb;
    }

    internal static void EncodeTexel(PlanarImage slopes, PlanarImage rgb, int i, NormalConvention convention)
    {
        var (nx, ny, nz) = ToVector(slopes[0][i], slopes[1][i]);
        if (convention == NormalConvention.DirectX)
            ny = -ny;
        rgb[0][i] = 0.5f * (nx + 1f);
        rgb[1][i] = 0.5f * (ny + 1f);
        rgb[2][i] = 0.5f * (nz + 1f);
    }

    /// <summary>
    /// Renormalizes a normal map whose vectors have drifted off unit length (after resampling,
    /// remapping or painting): decode, then encode fresh. Alpha, if any, is kept.
    /// For whole-map remaps only: it re-encodes every texel (gutter included), so after a masked
    /// edit it would break texture rule 3. <see cref="NormalMap.Encode"/> already writes unit
    /// vectors for edited texels and keeps the rest.
    /// </summary>
    public static PlanarImage Renormalize(PlanarImage rgb, NormalConvention convention = NormalDefaults.VaM) =>
        Encode(Decode(rgb, convention), convention, rgb.Channels == 4 ? rgb[3] : null);

    /// <summary>The unit normal for slopes (p, q): normalize(−p, −q, 1).</summary>
    public static (float X, float Y, float Z) ToVector(float p, float q)
    {
        var inv = 1f / MathF.Sqrt(p * p + q * q + 1f);
        return (-p * inv, -q * inv, inv);
    }

    /// <summary>Slopes for a normal vector (any length), with nz clamped like <see cref="Decode"/>.</summary>
    public static (float P, float Q) FromVector(float x, float y, float z)
    {
        var nz = Math.Max(MinNz, z);
        return (-x / nz, -y / nz);
    }

    /// <summary>The angle in degrees between the normals two slope pairs stand for.</summary>
    public static double AngleDegrees(float p1, float q1, float p2, float q2)
    {
        // atan2(|a × b|, a · b) stays accurate for tiny angles, where acos of the dot product doesn't.
        double ax = -p1, ay = -q1, bx = -p2, by = -q2;
        double cx = ay - by, cy = bx - ax, cz = ax * by - ay * bx; // a × b with az = bz = 1
        var dot = ax * bx + ay * by + 1.0;
        return Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), dot) * 180.0 / Math.PI;
    }

    /// <summary>Per-texel angle in degrees between the normals of two slope images.</summary>
    public static float[] AngleDegrees(PlanarImage a, PlanarImage b)
    {
        CheckSlopes(a);
        CheckSlopes(b);
        if (!a.SameSize(b))
            throw new ArgumentException("The slope images differ in size.", nameof(b));
        var result = new float[a.PixelCount];
        Parallel.For(0, a.Height, y =>
        {
            for (int i = y * a.Width, end = i + a.Width; i < end; i++)
                result[i] = (float)AngleDegrees(a[0][i], a[1][i], b[0][i], b[1][i]);
        });
        return result;
    }

    /// <summary>
    /// Splits slopes into shape (base) and detail (SPEC 5.2): base = maskedBlur((p, q), σ), detail
    /// = slopes − base. Pass <see cref="ShapeSigma"/> for the default σ_shape. Recombine with
    /// <see cref="FrequencySeparation.Recombine(FrequencyLayers)"/>, then encode.
    /// </summary>
    public static FrequencyLayers Split(PlanarImage slopes, float[]? weight, float sigma)
    {
        CheckSlopes(slopes);
        return FrequencySeparation.Split(slopes, weight, sigma);
    }

    /// <summary>
    /// Curvature κ = ∂p/∂u + ∂q/∂v, the Laplacian of the implied height (SPEC 5.2), by central
    /// differences (one-sided at the border). A raised bump (mole) is a negative blob, a pit a
    /// positive one. With <paramref name="sigma"/> &gt; 0 the slopes are smoothed first (masked
    /// when <paramref name="weight"/> is given), which picks the blob scale. With a
    /// <paramref name="weight"/>, κ is 0 at every texel whose stencil touches a weight-0 texel, so
    /// gutter slopes (black gutter decodes to steep slopes) never show as curvature along island edges.
    /// </summary>
    public static float[] Curvature(PlanarImage slopes, float sigma = 0f, float[]? weight = null)
    {
        CheckSlopes(slopes);
        int width = slopes.Width, height = slopes.Height;
        if (weight is not null)
            Gaussian.CheckPlane(weight, width, height, nameof(weight));
        float[] p = slopes[0], q = slopes[1];
        if (sigma > 0f)
        {
            var smooth = weight is null
                ? PlanarImage.FromPlanes(width, height, Gaussian.Blur(p, width, height, sigma), Gaussian.Blur(q, width, height, sigma))
                : MaskedGaussian.Blur(slopes, weight, sigma);
            (p, q) = (smooth[0], smooth[1]);
        }
        var kappa = new float[slopes.PixelCount];
        Parallel.For(0, height, y =>
        {
            int up = Math.Max(0, y - 1), down = Math.Min(height - 1, y + 1);
            var dyScale = 1f / (down - up == 0 ? 1 : down - up);
            for (var x = 0; x < width; x++)
            {
                int left = Math.Max(0, x - 1), right = Math.Min(width - 1, x + 1);
                var dpdu = (p[y * width + right] - p[y * width + left]) / (right - left == 0 ? 1 : right - left);
                // +v is up the image (−y): ∂q/∂v = −∂q/∂y.
                var dqdv = -(q[down * width + x] - q[up * width + x]) * dyScale;
                var i = y * width + x;
                kappa[i] = weight is not null
                    && (weight[i] <= 0f || weight[y * width + left] <= 0f || weight[y * width + right] <= 0f
                        || weight[up * width + x] <= 0f || weight[down * width + x] <= 0f)
                    ? 0f
                    : dpdu + dqdv;
            }
        });
        return kappa;
    }

    /// <summary>
    /// Rotates slope detail by <paramref name="angle"/> radians in the surface plane (SPEC 5.2):
    /// (p, q) turns counterclockwise in the (u, v) plane, which is counterclockwise as the image is
    /// viewed. Use it when a normal-detail patch moves between areas whose UV frames differ by that
    /// angle, or when a patch is turned by that angle in the image.
    /// </summary>
    public static PlanarImage Rotate(PlanarImage slopes, float angle)
    {
        CheckSlopes(slopes);
        var (sin, cos) = MathF.SinCos(angle);
        var result = slopes.CreateLike();
        RotateRows(slopes, result, _ => (sin, cos));
        return result;
    }

    /// <summary>Rotates each texel's slopes by its own angle (radians), for UV-frame maps that vary over the tile (SPEC 15.7).</summary>
    public static PlanarImage Rotate(PlanarImage slopes, float[] angles)
    {
        CheckSlopes(slopes);
        Gaussian.CheckPlane(angles, slopes.Width, slopes.Height, nameof(angles));
        var result = slopes.CreateLike();
        RotateRows(slopes, result, i => MathF.SinCos(angles[i]));
        return result;
    }

    private static void RotateRows(PlanarImage slopes, PlanarImage result, Func<int, (float Sin, float Cos)> angleAt)
    {
        int width = slopes.Width;
        float[] p = slopes[0], q = slopes[1], rp = result[0], rq = result[1];
        Parallel.For(0, slopes.Height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                var (sin, cos) = angleAt(i);
                rp[i] = p[i] * cos - q[i] * sin;
                rq[i] = p[i] * sin + q[i] * cos;
            }
        });
    }

    /// <summary>
    /// Slopes from a height (bump or displacement) plane: p = strength·∂h/∂u, q = strength·∂h/∂v,
    /// by central differences, with h in 0..1 and strength in height units per texel. Used to turn
    /// bump maps into normals (SPEC 15.7) and generated brow height into slopes (SPEC 9.4).
    /// </summary>
    public static PlanarImage FromHeight(float[] heightPlane, int width, int height, float strength)
    {
        Gaussian.CheckPlane(heightPlane, width, height, nameof(heightPlane));
        var slopes = new PlanarImage(width, height, 2);
        float[] p = slopes[0], q = slopes[1];
        Parallel.For(0, height, y =>
        {
            int up = Math.Max(0, y - 1), down = Math.Min(height - 1, y + 1);
            var dyScale = strength / (down - up == 0 ? 1 : down - up);
            for (var x = 0; x < width; x++)
            {
                int left = Math.Max(0, x - 1), right = Math.Min(width - 1, x + 1);
                p[y * width + x] = (heightPlane[y * width + right] - heightPlane[y * width + left]) * strength / (right - left == 0 ? 1 : right - left);
                q[y * width + x] = -(heightPlane[down * width + x] - heightPlane[up * width + x]) * dyScale;
            }
        });
        return slopes;
    }

    internal static void CheckSlopes(PlanarImage slopes)
    {
        if (slopes.Channels != 2)
            throw new ArgumentException($"Slopes have 2 planes (p, q); this image has {slopes.Channels}.", nameof(slopes));
    }
}
