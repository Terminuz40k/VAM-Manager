namespace VarManager.Textures.Filters;

/// <summary>Per-texel output of <see cref="StructureTensor"/>.</summary>
public sealed class StructureTensorField(float[] orientation, float[] coherence, float[] energy)
{
    /// <summary>
    /// Direction of the local lines (strands, ridges), in radians in (−π/2, π/2], measured from +x
    /// toward +y in image coordinates (x right, y down). Lines have no sign: θ and θ + π are the
    /// same line. Across a line the intensity changes most; along it, least.
    /// </summary>
    public float[] Orientation { get; } = orientation;

    /// <summary>(λ1 − λ2) / (λ1 + λ2) in 0..1: 1 for one clear direction, 0 for none (flat, or isotropic texture such as pores).</summary>
    public float[] Coherence { get; } = coherence;

    /// <summary>λ1 + λ2, the smoothed squared gradient magnitude: how busy the texture is.</summary>
    public float[] Energy { get; } = energy;
}

/// <summary>
/// The structure tensor (docs/phase2/SPEC.md 8.4, 9.3): pre-smooth with σ_gradient, take central
/// differences, then smooth Ix², IxIy and Iy² with σ_integration. Its eigenvectors give the
/// dominant gradient direction; the line direction is perpendicular to it. With a weight plane both
/// smoothings are masked, so texels outside the region don't leak into the measurement.
/// </summary>
public static class StructureTensor
{
    /// <summary>Below this trace a texel is treated as flat: coherence 0, orientation 0.</summary>
    public const float MinEnergy = 1e-12f;

    public static StructureTensorField Compute(float[] plane, int width, int height, float gradientSigma, float integrationSigma, float[]? weight = null)
    {
        Gaussian.CheckPlane(plane, width, height, nameof(plane));
        var smooth = Smooth(plane, weight, width, height, gradientSigma);

        var jxx = new float[plane.Length];
        var jxy = new float[plane.Length];
        var jyy = new float[plane.Length];
        Parallel.For(0, height, y =>
        {
            var up = Math.Max(0, y - 1) * width;
            var down = Math.Min(height - 1, y + 1) * width;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var gx = 0.5f * (smooth[row + Math.Min(width - 1, x + 1)] - smooth[row + Math.Max(0, x - 1)]);
                var gy = 0.5f * (smooth[down + x] - smooth[up + x]);
                jxx[row + x] = gx * gx;
                jxy[row + x] = gx * gy;
                jyy[row + x] = gy * gy;
            }
        });
        jxx = Smooth(jxx, weight, width, height, integrationSigma);
        jxy = Smooth(jxy, weight, width, height, integrationSigma);
        jyy = Smooth(jyy, weight, width, height, integrationSigma);

        var orientation = new float[plane.Length];
        var coherence = new float[plane.Length];
        var energy = new float[plane.Length];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                double a = jxx[i], b = jxy[i], c = jyy[i];
                var trace = a + c;
                energy[i] = (float)trace;
                if (trace <= MinEnergy)
                    continue;
                coherence[i] = (float)Math.Min(1.0, Math.Sqrt((a - c) * (a - c) + 4 * b * b) / trace);
                // Gradient direction, then turn 90 degrees to the line direction and wrap into (−π/2, π/2].
                var line = 0.5 * Math.Atan2(2 * b, a - c) + Math.PI / 2;
                if (line > Math.PI / 2)
                    line -= Math.PI;
                orientation[i] = (float)line;
            }
        });
        return new StructureTensorField(orientation, coherence, energy);
    }

    private static float[] Smooth(float[] plane, float[]? weight, int width, int height, float sigma) =>
        sigma <= 0 ? plane
        : weight is null ? Gaussian.Blur(plane, width, height, sigma)
        : MaskedGaussian.Blur(plane, weight, width, height, sigma);
}
