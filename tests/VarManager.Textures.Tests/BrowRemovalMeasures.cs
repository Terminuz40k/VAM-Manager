using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// The T4-2 acceptance measures, written here from scratch and independent of the fill engine's own
/// numbers (no <c>NormalBaseShiftDegrees</c>, no <c>NormalSlopes</c> split, no masked blur of the
/// engine). Both work on the normal map as it is written: quantized to 8 bits first.
/// </summary>
internal static class BrowRemovalMeasures
{
    /// <summary>Elevation of the measuring lights, as on the relit preview sheet (SPEC 11).</summary>
    public const double ElevationDegrees = 35;

    /// <summary>
    /// Strand relief: the normal map is lit from four azimuths (0, 90, 180, 270°) at 35° elevation,
    /// Lambert on grey, and the fine detail of each shading (shading minus its box blur of radius
    /// <paramref name="boxRadius"/>) is taken. Returns the RMS of that detail over
    /// <paramref name="area"/>, averaged over the four lights.
    /// </summary>
    public static double ReliefRms(PlanarImage normalMap, bool[] area, int boxRadius)
    {
        int w = normalMap.Width, h = normalMap.Height;
        var normals = UnitNormals(normalMap);
        double sum = 0;
        foreach (var azimuth in new[] { 0.0, 90, 180, 270 })
        {
            var el = ElevationDegrees * Math.PI / 180;
            var az = azimuth * Math.PI / 180;
            float lx = (float)(Math.Cos(el) * Math.Cos(az)), ly = (float)(Math.Cos(el) * Math.Sin(az)), lz = (float)Math.Sin(el);
            var shade = new float[w * h];
            for (var i = 0; i < shade.Length; i++)
                shade[i] = Math.Max(0f, normals[0][i] * lx + normals[1][i] * ly + normals[2][i] * lz);
            var blurred = BoxBlur(shade, w, h, boxRadius);
            double s2 = 0;
            var count = 0;
            for (var i = 0; i < shade.Length; i++)
            {
                if (!area[i])
                    continue;
                var d = shade[i] - blurred[i];
                s2 += d * d;
                count++;
            }
            sum += count == 0 ? 0 : Math.Sqrt(s2 / count);
        }
        return sum / 4;
    }

    /// <summary>
    /// The largest angle, in degrees, between the base layers of two normal maps at the texels of
    /// <paramref name="area"/>: each map's unit normals are Gaussian-blurred (σ =
    /// <paramref name="sigma"/>, weighted by <paramref name="valid"/>) and renormalized.
    /// </summary>
    public static double MaxBaseAngle(PlanarImage before, PlanarImage after, bool[] area, bool[]? valid, float sigma)
    {
        int w = before.Width, h = before.Height;
        var a = BlurredNormals(before, valid, sigma);
        var b = BlurredNormals(after, valid, sigma);
        var worst = 0.0;
        for (var i = 0; i < w * h; i++)
        {
            if (!area[i])
                continue;
            double dot = a[0][i] * b[0][i] + a[1][i] * b[1][i] + a[2][i] * b[2][i];
            worst = Math.Max(worst, Math.Acos(Math.Clamp(dot, -1, 1)) * 180 / Math.PI);
        }
        return worst;
    }

    /// <summary>8-bit quantization, as a PNG stores the map.</summary>
    public static PlanarImage Quantize(PlanarImage image)
    {
        var result = image.Clone();
        for (var c = 0; c < result.Channels; c++)
        {
            var plane = result[c];
            for (var i = 0; i < plane.Length; i++)
                plane[i] = MathF.Round(Math.Clamp(plane[i], 0f, 1f) * 255f) / 255f;
        }
        return result;
    }

    /// <summary>Unit normals n = normalize(2·rgb − 1). The green sign doesn't matter to these measures (symmetric lights, angles).</summary>
    private static float[][] UnitNormals(PlanarImage map)
    {
        var n = map.Width * map.Height;
        var result = new[] { new float[n], new float[n], new float[n] };
        for (var i = 0; i < n; i++)
        {
            float x = 2 * map[0][i] - 1, y = 2 * map[1][i] - 1, z = 2 * map[2][i] - 1;
            var len = MathF.Sqrt(x * x + y * y + z * z);
            if (len <= 0)
            {
                result[2][i] = 1;
                continue;
            }
            result[0][i] = x / len;
            result[1][i] = y / len;
            result[2][i] = z / len;
        }
        return result;
    }

    private static float[][] BlurredNormals(PlanarImage map, bool[]? valid, float sigma)
    {
        int w = map.Width, h = map.Height, n = w * h;
        var normals = UnitNormals(map);
        var weight = new float[n];
        for (var i = 0; i < n; i++)
            weight[i] = valid is null || valid[i] ? 1f : 0f;
        var wb = GaussianBlur(weight, w, h, sigma);
        var result = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            var weighted = new float[n];
            for (var i = 0; i < n; i++)
                weighted[i] = normals[c][i] * weight[i];
            var blurred = GaussianBlur(weighted, w, h, sigma);
            for (var i = 0; i < n; i++)
                blurred[i] = wb[i] > 1e-6f ? blurred[i] / wb[i] : 0f;
            result[c] = blurred;
        }
        for (var i = 0; i < n; i++)
        {
            var len = MathF.Sqrt(result[0][i] * result[0][i] + result[1][i] * result[1][i] + result[2][i] * result[2][i]);
            if (len > 0)
            {
                result[0][i] /= len;
                result[1][i] /= len;
                result[2][i] /= len;
            }
        }
        return result;
    }

    /// <summary>A plain separable Gaussian (zero outside the image), 3σ reach.</summary>
    public static float[] GaussianBlur(float[] source, int w, int h, float sigma)
    {
        var r = (int)Math.Ceiling(3 * sigma);
        var kernel = new float[2 * r + 1];
        for (var k = -r; k <= r; k++)
            kernel[k + r] = MathF.Exp(-k * k / (2 * sigma * sigma));
        var tmp = new float[w * h];
        var result = new float[w * h];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                float s = 0;
                for (var k = Math.Max(-r, -x); k <= Math.Min(r, w - 1 - x); k++)
                    s += kernel[k + r] * source[y * w + x + k];
                tmp[y * w + x] = s;
            }
        });
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                float s = 0;
                for (var k = Math.Max(-r, -y); k <= Math.Min(r, h - 1 - y); k++)
                    s += kernel[k + r] * tmp[(y + k) * w + x];
                result[y * w + x] = s;
            }
        });
        return result;
    }

    /// <summary>A box mean of radius <paramref name="r"/> (clamped at the edges).</summary>
    public static float[] BoxBlur(float[] source, int w, int h, int r)
    {
        var tmp = new float[w * h];
        var result = new float[w * h];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                float s = 0;
                int lo = Math.Max(0, x - r), hi = Math.Min(w - 1, x + r);
                for (var k = lo; k <= hi; k++)
                    s += source[y * w + k];
                tmp[y * w + x] = s / (hi - lo + 1);
            }
        });
        Parallel.For(0, h, y =>
        {
            int lo = Math.Max(0, y - r), hi = Math.Min(h - 1, y + r);
            for (var x = 0; x < w; x++)
            {
                float s = 0;
                for (var k = lo; k <= hi; k++)
                    s += tmp[k * w + x];
                result[y * w + x] = s / (hi - lo + 1);
            }
        });
        return result;
    }

    /// <summary>Texels whose distance from <paramref name="mask"/> (above 0.5) is in [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public static bool[] Ring(float[] mask, int w, int h, float from, float to, bool[]? allowed = null)
    {
        var distance = VarManager.Textures.Filters.DistanceTransform.Compute(mask, w, h).Distance;
        var result = new bool[mask.Length];
        for (var i = 0; i < mask.Length; i++)
            result[i] = mask[i] <= 0.5f && distance[i] >= from && distance[i] < to && (allowed is null || allowed[i]);
        return result;
    }
}
