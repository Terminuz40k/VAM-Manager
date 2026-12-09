using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// T6-2's acceptance measures, written independently of the leveler: they read the written maps
/// only, with their own sampling, high-pass, normal decode and lighting, and never look at the
/// leveler's band means, detail split, gains or frame solve.
/// </summary>
/// <remarks>
/// <para><b>Detail strength ratio.</b> For each side, the texels a straight walk inward from every seam
/// sample visits (rows 1 to <c>rows</c>, by default the leveling band, 6 × s; nearest texel, each texel counted once, so the coarser
/// torso tile isn't counted twice per texel) take a high-pass: value − the mean of the texels of the
/// same island in a 7 × 7 box. The ratio is face RMS / torso RMS. Values: L* for diffuse, the mean
/// of the channels for specular and gloss, the slopes (p, q) for normal maps, decoded here.</para>
/// <para><b>Relit line.</b> Each normal map texel next to the seam is lit in 3D: its slopes go through
/// its own triangle's +u and +v directions to a tilt g, the normal is normalize(N − g) with N one
/// surface normal per seam sample shared by both sides, and four lights stand 35° above the surface
/// around N. Per sample and light: the L* step between the mean of the first 6 rows on the face side
/// and on the torso side. The step is smoothed along the seam (Gaussian, σ 16 samples) so pore-level
/// texture averages out and only a step that runs along the seam, a line, stays. The line is the mean
/// |step|, worst light. The baseline is the same measure between two bands inside the face side
/// (rows 6–11 against 12–17), where there is no seam.</para>
/// </remarks>
internal static class NeckSeamMeasures
{
    /// <summary>Rows measured for the detail ratio "at the seam": the leveling band, 6 texels × s, at least 2.</summary>
    public static int DetailRows(int width) => Math.Max(2, (int)Math.Round(6 * width / 4096.0));
    public const int LineRows = 6;
    public const double LineSmoothSamples = 16;
    private const int BoxRadius = 3;
    private static readonly double[] LineAzimuths = [0, 90, 180, 270];
    private const double Elevation = 35 * Math.PI / 180;

    /// <summary>The texel a walk inward from sample k reaches after r + 0.5 texels, or −1 off the tile or off the sample's island.</summary>
    public static int Texel(SeamPlacement side, int k, int r)
    {
        var w = side.Width;
        int x = (int)MathF.Floor(side.X[k] + side.InwardX[k] * (r + 0.5f)), y = (int)MathF.Floor(side.Y[k] + side.InwardY[k] * (r + 0.5f));
        if ((uint)x >= (uint)w || (uint)y >= (uint)w)
            return -1;
        var i = y * w + x;
        return side.Maps.Island[i] == side.Island[k] ? i : -1;
    }

    /// <summary>The values the detail is measured on, per texel: 1 or 2 components.</summary>
    private static int Components(string kind) => kind == SeamMapKind.Normal ? 2 : 1;

    private static void Value(PlanarImage image, string kind, int i, Span<double> v)
    {
        if (kind == SeamMapKind.Diffuse)
        {
            v[0] = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]).L;
        }
        else if (kind == SeamMapKind.Normal)
        {
            var (p, q) = Slopes(image, i);
            v[0] = p;
            v[1] = q;
        }
        else
        {
            double sum = 0;
            var channels = Math.Min(3, image.Channels);
            for (var c = 0; c < channels; c++)
                sum += image[c][i];
            v[0] = sum / channels;
        }
    }

    /// <summary>Slopes of a VaM (DirectX, green = −V) normal map texel, decoded here: p = −nx/nz, q = −ny/nz with ny = −(2g − 1).</summary>
    public static (double P, double Q) Slopes(PlanarImage normal, int i)
    {
        double nx = 2.0 * normal[0][i] - 1, ny = -(2.0 * normal[1][i] - 1), nz = Math.Max(0.05, 2.0 * normal[2][i] - 1);
        return (-nx / nz, -ny / nz);
    }

    /// <summary>Σ high-pass² and the texel count over the distinct texels the walks from <paramref name="samples"/> visit.</summary>
    private static (double Sum, int Count) DetailEnergy(PlanarImage image, string kind, SeamPlacement side, IEnumerable<int> samples, int rows)
    {
        var visited = new HashSet<int>();
        foreach (var k in samples)
        {
            for (var r = 1; r <= rows; r++)
            {
                var i = Texel(side, k, r);
                if (i >= 0)
                    visited.Add(i);
            }
        }
        var w = side.Width;
        var island = side.Maps.Island;
        var n = Components(kind);
        Span<double> v = stackalloc double[n];
        Span<double> mean = stackalloc double[n];
        double sum = 0;
        foreach (var i in visited.Order())
        {
            int x = i % w, y = i / w, id = island[i], count = 0;
            mean.Clear();
            for (var dy = -BoxRadius; dy <= BoxRadius; dy++)
            {
                for (var dx = -BoxRadius; dx <= BoxRadius; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if ((uint)xx >= (uint)w || (uint)yy >= (uint)w || island[yy * w + xx] != id)
                        continue;
                    Value(image, kind, yy * w + xx, v);
                    for (var c = 0; c < n; c++)
                        mean[c] += v[c];
                    count++;
                }
            }
            Value(image, kind, i, v);
            for (var c = 0; c < n; c++)
            {
                var hp = v[c] - mean[c] / count;
                sum += hp * hp;
            }
        }
        return (sum, visited.Count);
    }

    /// <summary>One side's detail RMS over <paramref name="samples"/>.</summary>
    public static double DetailRms(string kind, PlanarImage image, SeamPlacement side, IReadOnlyList<int> samples, int rows = 0)
    {
        var (sum, count) = DetailEnergy(image, kind, side, samples, rows > 0 ? rows : DetailRows(side.Width));
        return Math.Sqrt(sum / count);
    }

    /// <summary>Face detail RMS / torso detail RMS over <paramref name="samples"/> (indices into the placements).</summary>
    public static double DetailRatio(string kind, PlanarImage face, PlanarImage torso, SeamPlacement facePlacement, SeamPlacement torsoPlacement,
        IReadOnlyList<int> samples, int rows = 0)
    {
        if (rows <= 0)
            rows = DetailRows(facePlacement.Width);
        var (fs, fc) = DetailEnergy(face, kind, facePlacement, samples, rows);
        var (ts, tc) = DetailEnergy(torso, kind, torsoPlacement, samples, rows);
        return Math.Sqrt(fs / fc) / Math.Sqrt(ts / tc);
    }

    /// <summary>The ratio over consecutive windows of <paramref name="window"/> samples (the last one may be shorter).</summary>
    public static double[] DetailRatioWindows(string kind, PlanarImage face, PlanarImage torso, SeamPlacement facePlacement, SeamPlacement torsoPlacement,
        IReadOnlyList<int> samples, int window, int rows = 0)
    {
        var result = new List<double>();
        for (var start = 0; start < samples.Count; start += window)
        {
            var part = samples.Skip(start).Take(window).ToList();
            if (part.Count < window / 2)
                break;
            result.Add(DetailRatio(kind, face, torso, facePlacement, torsoPlacement, part, rows));
        }
        return result.ToArray();
    }

    private static (double X, double Y, double Z) Frame(float[] f, int t) => (f[3 * t], f[3 * t + 1], f[3 * t + 2]);

    private static (double X, double Y, double Z) Normalize((double X, double Y, double Z) a)
    {
        var l = Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
        return l > 0 ? (a.X / l, a.Y / l, a.Z / l) : (0, 0, 0);
    }

    /// <summary>L* of a normal map texel lit by <paramref name="light"/> over the shared surface normal <paramref name="n"/>; NaN in the gutter.</summary>
    private static double Lit(PlanarImage normal, UvTileMaps maps, int i, (double X, double Y, double Z) n, (double X, double Y, double Z) light)
    {
        var t = maps.Triangle[i];
        if (t < 0)
            return double.NaN;
        var (p, q) = Slopes(normal, i);
        var u = Frame(maps.FrameU, t);
        var v = Frame(maps.FrameV, t);
        var lit = Normalize((n.X - p * u.X - q * v.X, n.Y - p * u.Y - q * v.Y, n.Z - p * u.Z - q * v.Z));
        var lambert = Math.Max(0, lit.X * light.X + lit.Y * light.Y + lit.Z * light.Z);
        var y = 0.4 * (0.15 + 0.85 * lambert / Math.Sin(Elevation));
        return 116 * Math.Cbrt(Math.Min(1, y)) - 16;
    }

    /// <summary>
    /// The relit line across the seam and the no-seam baseline (see remarks), in L*. Only samples whose
    /// face side has a triangle count.
    /// </summary>
    public static (double Line, double Baseline, double[] PerLight) RelitLine(PlanarImage faceNormal, PlanarImage torsoNormal,
        SeamPlacement face, SeamPlacement torso, IReadOnlyList<int> samples)
    {
        var count = samples.Count;
        var perLight = new double[LineAzimuths.Length];
        var baselines = new double[LineAzimuths.Length];
        for (var a = 0; a < LineAzimuths.Length; a++)
        {
            var az = LineAzimuths[a] * Math.PI / 180;
            var step = new double[count];
            var inside = new double[count];
            for (var j = 0; j < count; j++)
            {
                var k = samples[j];
                step[j] = inside[j] = double.NaN;
                var first = Texel(face, k, 0);
                if (first < 0 || face.Maps.Triangle[first] < 0)
                    continue;
                var t = face.Maps.Triangle[first];
                var u = Frame(face.Maps.FrameU, t);
                var v = Frame(face.Maps.FrameV, t);
                var n = Normalize((u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X));
                // Lights around n: e1 = world up made tangent (world x when up is along n), e2 = n × e1.
                var up = (X: 0.0, Y: 1.0, Z: 0.0);
                var dot = n.Y;
                if (Math.Abs(dot) > 0.95)
                    (up, dot) = ((1.0, 0.0, 0.0), n.X);
                var e1 = Normalize((up.X - dot * n.X, up.Y - dot * n.Y, up.Z - dot * n.Z));
                var e2 = (X: n.Y * e1.Z - n.Z * e1.Y, Y: n.Z * e1.X - n.X * e1.Z, Z: n.X * e1.Y - n.Y * e1.X);
                double c = Math.Cos(Elevation) * Math.Cos(az), s = Math.Cos(Elevation) * Math.Sin(az), h = Math.Sin(Elevation);
                var light = (c * e1.X + s * e2.X + h * n.X, c * e1.Y + s * e2.Y + h * n.Y, c * e1.Z + s * e2.Z + h * n.Z);
                double Mean(PlanarImage image, SeamPlacement side, int from, int to)
                {
                    double sum = 0;
                    var m = 0;
                    for (var r = from; r < to; r++)
                    {
                        var i = Texel(side, k, r);
                        if (i < 0)
                            continue;
                        var value = Lit(image, side.Maps, i, n, light);
                        if (double.IsNaN(value))
                            continue;
                        sum += value;
                        m++;
                    }
                    return m == 0 ? double.NaN : sum / m;
                }
                step[j] = Mean(faceNormal, face, 0, LineRows) - Mean(torsoNormal, torso, 0, LineRows);
                inside[j] = Mean(faceNormal, face, LineRows, 2 * LineRows) - Mean(faceNormal, face, 2 * LineRows, 3 * LineRows);
            }
            perLight[a] = MeanAbsSmoothed(step);
            baselines[a] = MeanAbsSmoothed(inside);
        }
        return (perLight.Max(), baselines.Max(), perLight);
    }

    /// <summary>Mean |x| after a Gaussian along the list (σ = <see cref="LineSmoothSamples"/>, NaN entries skipped).</summary>
    private static double MeanAbsSmoothed(double[] x)
    {
        var radius = (int)Math.Ceiling(3 * LineSmoothSamples);
        double total = 0;
        var count = 0;
        for (var j = 0; j < x.Length; j++)
        {
            if (double.IsNaN(x[j]))
                continue;
            double sum = 0, weight = 0;
            for (var d = -radius; d <= radius; d++)
            {
                var o = j + d;
                if (o < 0 || o >= x.Length || double.IsNaN(x[o]))
                    continue;
                var g = Math.Exp(-d * d / (2 * LineSmoothSamples * LineSmoothSamples));
                sum += g * x[o];
                weight += g;
            }
            total += Math.Abs(sum / weight);
            count++;
        }
        return count == 0 ? double.NaN : total / count;
    }
}
