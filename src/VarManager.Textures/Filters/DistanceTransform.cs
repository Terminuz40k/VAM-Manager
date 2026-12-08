namespace VarManager.Textures.Filters;

/// <summary>Per texel: the Euclidean distance in texels to the nearest source texel, and that texel's index (y·width + x).</summary>
public sealed class DistanceField(float[] distance, int[] nearest)
{
    /// <summary>Distance to the nearest source; +∞ when there are no sources at all.</summary>
    public float[] Distance { get; } = distance;

    /// <summary>Index of the nearest source texel; −1 when there are no sources at all.</summary>
    public int[] Nearest { get; } = nearest;
}

/// <summary>
/// Exact Euclidean distance transform with nearest-source index (Felzenszwalb and Huttenlocher
/// 2012, "Distance Transforms of Sampled Functions"): a 1D pass down each column, then the lower
/// envelope of parabolas along each row. O(width × height). Used for edge padding (copy the
/// nearest island texel into the gutter), disk morphology and distance-based feathering.
/// <para>
/// Ties between equally near sources are broken the same way every run (the upper one in the
/// column pass, the left-most parabola in the row pass), so the result is deterministic.
/// </para>
/// </summary>
public static class DistanceTransform
{
    private const int ColumnChunk = 256;

    /// <summary>The distance field to the texels marked true in <paramref name="sources"/>.</summary>
    public static DistanceField Compute(bool[] sources, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (sources.Length != width * height)
            throw new ArgumentException($"The mask holds {sources.Length} values; {width}×{height} needs {width * height}.", nameof(sources));

        // Column pass: the row of the nearest source in the same column, or −1. Row-major sweeps
        // over chunks of columns, so memory is read in order.
        var columnNearest = new int[sources.Length];
        Parallel.For(0, (width + ColumnChunk - 1) / ColumnChunk, chunk =>
        {
            var x0 = chunk * ColumnChunk;
            var x1 = Math.Min(width, x0 + ColumnChunk);
            for (var y = 0; y < height; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var i = y * width + x;
                    columnNearest[i] = sources[i] ? y : y > 0 ? columnNearest[i - width] : -1;
                }
            }
            var below = new int[x1 - x0];
            Array.Fill(below, -1);
            for (var y = height - 1; y >= 0; y--)
            {
                for (var x = x0; x < x1; x++)
                {
                    var i = y * width + x;
                    if (sources[i])
                        below[x - x0] = y;
                    var down = below[x - x0];
                    var up = columnNearest[i];
                    if (down >= 0 && (up < 0 || down - y < y - up))
                        columnNearest[i] = down;
                }
            }
        });

        // Row pass: lower envelope of parabolas (x − x')² + dy(x')².
        var distance = new float[sources.Length];
        var nearest = new int[sources.Length];
        Parallel.For(0, height, () => new RowBuffers(width), (y, _, buffers) =>
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var cy = columnNearest[row + x];
                buffers.F[x] = cy < 0 ? double.PositiveInfinity : (double)(y - cy) * (y - cy);
            }
            Envelope(buffers, width);
            for (var x = 0; x < width; x++)
            {
                var source = buffers.Arg[x];
                if (source < 0)
                {
                    distance[row + x] = float.PositiveInfinity;
                    nearest[row + x] = -1;
                }
                else
                {
                    distance[row + x] = (float)Math.Sqrt(buffers.D[x]);
                    nearest[row + x] = columnNearest[row + source] * width + source;
                }
            }
            return buffers;
        }, _ => { });
        return new DistanceField(distance, nearest);
    }

    /// <summary>The distance field to the texels of <paramref name="mask"/> above <paramref name="threshold"/>.</summary>
    public static DistanceField Compute(float[] mask, int width, int height, float threshold = 0.5f) =>
        Compute(mask.Select(v => v > threshold).ToArray(), width, height);

    private sealed class RowBuffers(int n)
    {
        public readonly double[] F = new double[n];
        public readonly double[] D = new double[n];
        public readonly int[] Arg = new int[n];
        public readonly int[] V = new int[n];
        public readonly double[] Z = new double[n + 1];
    }

    /// <summary>D[q] = min over p of (q − p)² + F[p], and Arg[q] = that p (−1 when every F is infinite).</summary>
    private static void Envelope(RowBuffers b, int n)
    {
        double[] f = b.F, z = b.Z;
        int[] v = b.V;
        var k = -1;
        for (var q = 0; q < n; q++)
        {
            if (double.IsPositiveInfinity(f[q]))
                continue;
            while (k >= 0)
            {
                var p = v[k];
                var s = (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2.0 * (q - p));
                if (s > z[k])
                {
                    k++;
                    v[k] = q;
                    z[k] = s;
                    z[k + 1] = double.PositiveInfinity;
                    break;
                }
                k--;
            }
            if (k < 0)
            {
                k = 0;
                v[0] = q;
                z[0] = double.NegativeInfinity;
                z[1] = double.PositiveInfinity;
            }
        }
        if (k < 0)
        {
            Array.Fill(b.Arg, -1, 0, n);
            return;
        }
        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            var p = v[k];
            b.D[q] = (double)(q - p) * (q - p) + f[p];
            b.Arg[q] = p;
        }
    }
}
