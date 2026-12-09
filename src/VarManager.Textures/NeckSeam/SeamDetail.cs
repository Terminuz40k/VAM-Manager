using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.NeckSeam;

/// <summary>
/// The strength of one side's detail layer along the seam (docs/phase2/SPEC.md 7.2): per sample, the
/// sum of squared detail over the sample's band and the number of texels in it.
/// </summary>
public sealed class DetailStrength
{
    internal DetailStrength(double[] sum, int[] count)
    {
        if (sum.Length != count.Length)
            throw new ArgumentException("One sum per count.", nameof(sum));
        Sum = sum;
        Count = count;
    }

    /// <summary>Per sample: Σ detail² over the band (diffuse: L; specular and gloss: mean over the channels; normals: p² + q²).</summary>
    public double[] Sum { get; }

    /// <summary>Per sample: texels in the band.</summary>
    public int[] Count { get; }

    /// <summary>The strengths of several bands added up: the strength of their sum (the bands are nearly uncorrelated).</summary>
    internal static DetailStrength Total(IReadOnlyList<DetailStrength> bands)
    {
        var sum = new double[bands[0].Sum.Length];
        foreach (var band in bands)
        {
            for (var k = 0; k < sum.Length; k++)
                sum[k] += band.Sum[k];
        }
        return new DetailStrength(sum, (int[])bands[0].Count.Clone());
    }

    /// <summary>The RMS of the detail over the samples where <paramref name="include"/> is true (all when null); NaN when none.</summary>
    public double Rms(bool[]? include = null)
    {
        double sum = 0;
        long count = 0;
        for (var k = 0; k < Count.Length; k++)
        {
            if (include is not null && !include[k])
                continue;
            sum += Sum[k];
            count += Count[k];
        }
        return count == 0 ? double.NaN : Math.Sqrt(sum / count);
    }
}

/// <summary>
/// Building blocks of the detail and normal leveling (docs/phase2/SPEC.md 7.2): the per-island
/// base/detail split, detail strength per seam sample, and normal slopes carried through the
/// tiles' 3D frames so the two tiles' base slopes can be compared and leveled.
/// </summary>
/// <remarks>
/// Normal slopes (p, q) are in each tile's own UV frame, and the face and torso tiles are laid out
/// differently, so slopes from the two sides can't be subtracted as they are. Each texel's slopes
/// are turned into a 3D tilt g = p·U + q·V (U, V: the unit 3D directions of +u and +v on its
/// triangle, <see cref="UvTileMaps.FrameU"/>), which is the same quantity on both sides of the seam.
/// A correction in 3D goes back into a texel's slopes by least squares in its frame.
/// </remarks>
internal static class SeamDetail
{
    /// <summary>
    /// The detail bands of a region work image (SPEC 5.1, split per island): with masked Gaussians
    /// over the texel's own island at <paramref name="sigmas"/> (increasing), each applied to the
    /// previous blur (G₀ = blur(work), G_b = blur(G_(b−1))), band 0 is work − G₀ and band b is G_(b−1) − G_b. Their sum is work − the coarsest base: the detail layer.
    /// Only islands with texels within reach are split; gutter texels and other islands get 0.
    /// </summary>
    public static PlanarImage[] Split(PlanarImage work, SeamSide side, IReadOnlyList<float> sigmas)
    {
        var bands = sigmas.Select(_ => new PlanarImage(work.Width, work.Height, work.Channels)).ToArray();
        var region = side.Region;
        if (region.IsEmpty)
            return bands;
        int rw = region.Width, rh = region.Height, w = side.Width;
        var island = side.Maps.Island;

        // The bounding box (in the region) of every island that has texels within reach.
        var boxes = new Dictionary<int, (int X0, int Y0, int X1, int Y1)>();
        for (var row = 0; row < rh; row++)
        {
            for (var col = 0; col < rw; col++)
            {
                var i = (region.Y + row) * w + region.X + col;
                var id = island[i];
                if (id < 0 || side.NearestSample[i] < 0)
                    continue;
                boxes[id] = boxes.TryGetValue(id, out var b)
                    ? (Math.Min(b.X0, col), Math.Min(b.Y0, row), Math.Max(b.X1, col), Math.Max(b.Y1, row))
                    : (col, row, col, row);
            }
        }
        var margin = Gaussian.Radius(sigmas[^1]) + 1;
        foreach (var id in boxes.Keys.Order())
        {
            var (bx0, by0, bx1, by1) = boxes[id];
            bx0 = Math.Max(0, bx0 - margin);
            by0 = Math.Max(0, by0 - margin);
            bx1 = Math.Min(rw - 1, bx1 + margin);
            by1 = Math.Min(rh - 1, by1 + margin);
            int bw = bx1 - bx0 + 1, bh = by1 - by0 + 1;
            var finer = SheetImages.Crop(work, bx0, by0, bw, bh);
            var weight = new float[bw * bh];
            for (var row = 0; row < bh; row++)
            {
                for (var col = 0; col < bw; col++)
                    weight[row * bw + col] = island[(region.Y + by0 + row) * w + region.X + bx0 + col] == id ? 1f : 0f;
            }
            for (var band = 0; band < sigmas.Count; band++)
            {
                var coarser = MaskedGaussian.Blur(finer, weight, sigmas[band]);
                var target = bands[band];
                for (var row = 0; row < bh; row++)
                {
                    for (var col = 0; col < bw; col++)
                    {
                        var b = row * bw + col;
                        if (weight[b] == 0f)
                            continue;
                        var j = (by0 + row) * rw + bx0 + col;
                        for (var c = 0; c < work.Channels; c++)
                            target[c][j] = finer[c][b] - coarser[c][b];
                    }
                }
                finer = coarser;
            }
        }
        return bands;
    }

    /// <summary>Per region texel: the squared detail the strength is measured from.</summary>
    public static float[] Energy(PlanarImage detail, string kind)
    {
        var e = new float[detail.PixelCount];
        Parallel.For(0, detail.Height, row =>
        {
            for (int j = row * detail.Width, end = j + detail.Width; j < end; j++)
            {
                if (kind == SeamMapKind.Diffuse)
                {
                    e[j] = detail[0][j] * detail[0][j];
                }
                else if (kind == SeamMapKind.Normal)
                {
                    e[j] = detail[0][j] * detail[0][j] + detail[1][j] * detail[1][j];
                }
                else
                {
                    float sum = 0;
                    for (var c = 0; c < detail.Channels; c++)
                        sum += detail[c][j] * detail[c][j];
                    e[j] = sum / detail.Channels;
                }
            }
        });
        return e;
    }

    /// <summary>
    /// Per sample: Σ energy and count over its band (the texels of its own island within
    /// <paramref name="bandMm"/> whose nearest sample it is, as in <see cref="NeckSeamLeveler"/>'s band means).
    /// </summary>
    public static DetailStrength Band(float[] energy, SeamSide side, float bandMm)
    {
        var n = side.SampleCount;
        var sums = new double[n];
        var counts = new int[n];
        var region = side.Region;
        if (region.IsEmpty)
            return new DetailStrength(sums, counts);
        var island = side.Maps.Island;
        var sampleIsland = side.Placement.Island;
        for (var row = 0; row < region.Height; row++)
        {
            for (var col = 0; col < region.Width; col++)
            {
                var i = (region.Y + row) * side.Width + region.X + col;
                var k = side.NearestSample[i];
                if (k < 0 || island[i] < 0 || island[i] != sampleIsland[k] || !(side.DistanceMm[i] <= bandMm))
                    continue;
                sums[k] += energy[row * region.Width + col];
                counts[k]++;
            }
        }
        return new DetailStrength(sums, counts);
    }

    /// <summary>
    /// Per sample: the detail's RMS smoothed along the seam (Gaussian over 3D distance between samples,
    /// cut at 3σ; sums of squares and counts are smoothed, then divided). NaN where no band is in reach.
    /// </summary>
    public static float[] Smooth(float[] positionsCm, DetailStrength strength, float sigmaMm)
    {
        var n = positionsCm.Length / 3;
        var pos = positionsCm.Select(v => v * 10f).ToArray();
        var cut2 = 9.0 * sigmaMm * sigmaMm;
        var inv = 1.0 / (2.0 * sigmaMm * sigmaMm);
        var result = new float[n];
        Parallel.For(0, n, k =>
        {
            double sum = 0, count = 0;
            for (var j = 0; j < n; j++)
            {
                if (strength.Count[j] == 0)
                    continue;
                double dx = pos[3 * j] - pos[3 * k], dy = pos[3 * j + 1] - pos[3 * k + 1], dz = pos[3 * j + 2] - pos[3 * k + 2];
                var d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > cut2)
                    continue;
                var g = Math.Exp(-d2 * inv);
                sum += g * strength.Sum[j];
                count += g * strength.Count[j];
            }
            result[k] = count > 0 ? (float)Math.Sqrt(sum / count) : float.NaN;
        });
        return result;
    }

    /// <summary>The decoded slopes (p, q) of a normal map over a region.</summary>
    public static PlanarImage RegionSlopes(PlanarImage rgb, TexelRect region, NormalConvention convention)
    {
        if (region.IsEmpty)
            return new PlanarImage(1, 1, 2);
        return NormalSlopes.Decode(SheetImages.Crop(rgb, region.X, region.Y, region.Width, region.Height), convention);
    }

    /// <summary>
    /// The triangle whose frame a texel uses: its own, or for a gutter texel its nearest island texel's; −1 when none.
    /// </summary>
    public static int FrameTriangle(SeamSide side, int i)
    {
        var t = side.Maps.Triangle[i];
        if (t >= 0)
            return t;
        var j = side.NearestIslandTexel[i];
        return j >= 0 ? side.Maps.Triangle[j] : -1;
    }

    /// <summary>Per region texel: the 3D tilt g = p·U + q·V (3 planes, x y z); 0 in the gutter.</summary>
    public static PlanarImage Tilt(PlanarImage slopes, SeamSide side)
    {
        var region = side.Region;
        var tilt = new PlanarImage(slopes.Width, slopes.Height, 3);
        if (region.IsEmpty)
            return tilt;
        var maps = side.Maps;
        Parallel.For(0, region.Height, row =>
        {
            for (var col = 0; col < region.Width; col++)
            {
                var t = maps.Triangle[(region.Y + row) * side.Width + region.X + col];
                if (t < 0)
                    continue;
                var j = row * region.Width + col;
                var (x, y, z) = ToTilt(maps, t, slopes[0][j], slopes[1][j]);
                tilt[0][j] = x;
                tilt[1][j] = y;
                tilt[2][j] = z;
            }
        });
        return tilt;
    }

    /// <summary>The 3D tilt of slopes (p, q) on triangle <paramref name="t"/>: p·U + q·V.</summary>
    public static (float X, float Y, float Z) ToTilt(UvTileMaps maps, int t, float p, float q)
    {
        float[] u = maps.FrameU, v = maps.FrameV;
        return (p * u[3 * t] + q * v[3 * t], p * u[3 * t + 1] + q * v[3 * t + 1], p * u[3 * t + 2] + q * v[3 * t + 2]);
    }

    /// <summary>
    /// The slopes (dp, dq) on triangle <paramref name="t"/> whose tilt dp·U + dq·V is nearest to the
    /// 3D vector (x, y, z) (least squares; the part along the surface normal is dropped). (0, 0) for a degenerate frame.
    /// </summary>
    public static (float P, float Q) FromTilt(UvTileMaps maps, int t, float x, float y, float z)
    {
        float[] u = maps.FrameU, v = maps.FrameV;
        double ux = u[3 * t], uy = u[3 * t + 1], uz = u[3 * t + 2];
        double vx = v[3 * t], vy = v[3 * t + 1], vz = v[3 * t + 2];
        double g00 = ux * ux + uy * uy + uz * uz, g01 = ux * vx + uy * vy + uz * vz, g11 = vx * vx + vy * vy + vz * vz;
        var det = g00 * g11 - g01 * g01;
        if (!(det > 1e-8))
            return (0f, 0f);
        double bu = ux * x + uy * y + uz * z, bv = vx * x + vy * y + vz * z;
        return ((float)((g11 * bu - g01 * bv) / det), (float)((g00 * bv - g01 * bu) / det));
    }

    /// <summary>
    /// Per sample: the triangle of the sample's own side, from the texel 1.5 texels inward (or the
    /// sample's UV when that texel is gutter); −1 when none is found.
    /// </summary>
    public static int[] SampleTriangles(SeamPlacement placement)
    {
        var maps = placement.Maps;
        var w = placement.Width;
        var result = new int[placement.SampleCount];
        for (var k = 0; k < result.Length; k++)
        {
            int x = (int)MathF.Floor(placement.X[k] + 1.5f * placement.InwardX[k]), y = (int)MathF.Floor(placement.Y[k] + 1.5f * placement.InwardY[k]);
            var t = (uint)x < (uint)w && (uint)y < (uint)w ? maps.Triangle[y * w + x] : -1;
            if (t < 0 || maps.TriangleIsland[t] != placement.Island[k])
                t = maps.TryLocate(placement.X[k] / w, 1f - placement.Y[k] / w, out var found, out _, out _, out _, 1e-4f) ? found : -1;
            result[k] = t;
        }
        return result;
    }

    /// <summary>Samples (σ) the normal step's per-sample tilt difference is smoothed over along the list, so slope noise averages out.</summary>
    public const float NormalStepSmoothing = 8f;

    /// <summary>
    /// Per sample: the angle in degrees between the two sides' mean normals over the first
    /// <paramref name="depth"/> texels inward, each side's slopes taken into 3D through its own frame
    /// at the sample: atan |g_torso − g_face|, with the difference smoothed along the list over
    /// <see cref="NormalStepSmoothing"/> samples (a step that runs along the seam; pore-level slope
    /// noise would otherwise read as a step). NaN where a side has no frame.
    /// </summary>
    public static float[] NormalStep(SeamPlacement face, PlanarImage faceRgb, SeamPlacement torso, PlanarImage torsoRgb, int depth, NormalConvention convention)
    {
        var n = face.SampleCount;
        var all = Enumerable.Range(0, n).ToArray();
        var fs = NormalSlopes.Decode(SeamStrip.Extract(faceRgb, face, all, depth, seamAtBottom: false), convention);
        var ts = NormalSlopes.Decode(SeamStrip.Extract(torsoRgb, torso, all, depth, seamAtBottom: false), convention);
        var ft = SampleTriangles(face);
        var tt = SampleTriangles(torso);
        var diff = new double[3 * n];
        var valid = new bool[n];
        for (var k = 0; k < n; k++)
        {
            if (ft[k] < 0 || tt[k] < 0)
                continue;
            double fp = 0, fq = 0, tp = 0, tq = 0;
            for (var r = 0; r < depth; r++)
            {
                fp += fs[0][r * n + k];
                fq += fs[1][r * n + k];
                tp += ts[0][r * n + k];
                tq += ts[1][r * n + k];
            }
            var a2 = ToTilt(face.Maps, ft[k], (float)(fp / depth), (float)(fq / depth));
            var b2 = ToTilt(torso.Maps, tt[k], (float)(tp / depth), (float)(tq / depth));
            diff[3 * k] = b2.X - a2.X;
            diff[3 * k + 1] = b2.Y - a2.Y;
            diff[3 * k + 2] = b2.Z - a2.Z;
            valid[k] = true;
        }
        var radius = (int)MathF.Ceiling(3 * NormalStepSmoothing);
        var result = new float[n];
        for (var k = 0; k < n; k++)
        {
            if (!valid[k])
            {
                result[k] = float.NaN;
                continue;
            }
            double x = 0, y = 0, z = 0, weight = 0;
            for (var j = Math.Max(0, k - radius); j <= Math.Min(n - 1, k + radius); j++)
            {
                if (!valid[j])
                    continue;
                var g = Math.Exp(-(j - k) * (j - k) / (2.0 * NormalStepSmoothing * NormalStepSmoothing));
                x += g * diff[3 * j];
                y += g * diff[3 * j + 1];
                z += g * diff[3 * j + 2];
                weight += g;
            }
            result[k] = (float)(Math.Atan(Math.Sqrt(x * x + y * y + z * z) / weight) * 180 / Math.PI);
        }
        return result;
    }
}
