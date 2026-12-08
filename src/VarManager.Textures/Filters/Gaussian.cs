using System.Numerics;

namespace VarManager.Textures.Filters;

/// <summary>
/// Exact separable Gaussian blur on one float32 plane (row-major, width × height). The kernel is
/// cut at <see cref="RadiusPerSigma"/> σ and normalized, and edges are clamped (the border texel
/// repeats outward). Both passes run in parallel over rows and are vectorized along rows; every
/// output value is computed in the same order whatever the thread timing or vector width, so the
/// result is deterministic.
/// </summary>
public static class Gaussian
{
    /// <summary>Kernel radius in σ. At 3 σ the cut-off tail holds 0.3% of the weight, invisible in 8-bit output.</summary>
    public const float RadiusPerSigma = 3f;

    // Vertical pass tiling: a band of rows per parallel work item, and a chunk of columns inside it,
    // so the 2r+1 source rows a band reads stay in the core's cache instead of streaming from memory.
    private const int BandRows = 32;
    private const int ChunkColumns = 1024;

    /// <summary>The kernel radius in texels for <paramref name="sigma"/>; 0 means no blur.</summary>
    public static int Radius(float sigma) =>
        sigma <= 0 ? 0 : Math.Max(1, (int)MathF.Ceiling(RadiusPerSigma * CheckSigma(sigma)));

    /// <summary>The largest sigma accepted: a kernel radius of about 12,000 texels, wider than any texture.</summary>
    public const float MaxSigma = 4096f;

    /// <summary>
    /// Sigma comes from job.json, so a bad value must fail clearly: NaN would blur everything to NaN,
    /// and +Inf would overflow the kernel size.
    /// </summary>
    internal static float CheckSigma(float sigma, string name = "sigma") =>
        float.IsFinite(sigma) && sigma <= MaxSigma
            ? sigma
            : throw new ArgumentOutOfRangeException(name, sigma, $"{name} must be a finite number up to {MaxSigma}.");

    /// <summary>
    /// Half of the normalized 1D kernel: entry j is the weight at offset ±j, so the full kernel
    /// sums to k[0] + 2·(k[1] + … + k[r]) = 1. Computed in double, then rounded once.
    /// </summary>
    public static float[] HalfKernel(float sigma)
    {
        var r = Radius(sigma);
        if (r == 0)
            return [1f];
        var k = new double[r + 1];
        var sum = 0.0;
        for (var j = 0; j <= r; j++)
        {
            k[j] = Math.Exp(-(double)j * j / (2.0 * sigma * sigma));
            sum += j == 0 ? k[j] : 2 * k[j];
        }
        return k.Select(v => (float)(v / sum)).ToArray();
    }

    /// <summary>A blurred copy of <paramref name="source"/>.</summary>
    public static float[] Blur(float[] source, int width, int height, float sigma)
    {
        var destination = new float[source.Length];
        Blur(source, destination, width, height, sigma);
        return destination;
    }

    /// <summary>
    /// Blurs <paramref name="source"/> into <paramref name="destination"/>, which may be the same
    /// array. <paramref name="scratch"/> (one plane) is optional, to save an allocation when
    /// blurring many planes.
    /// </summary>
    public static void Blur(float[] source, float[] destination, int width, int height, float sigma, float[]? scratch = null)
    {
        CheckPlane(source, width, height, nameof(source));
        CheckPlane(destination, width, height, nameof(destination));
        var k = HalfKernel(sigma);
        var r = k.Length - 1;
        if (r == 0)
        {
            if (!ReferenceEquals(source, destination))
                Array.Copy(source, destination, source.Length);
            return;
        }
        var temp = scratch ?? new float[source.Length];
        CheckPlane(temp, width, height, nameof(scratch));
        if (ReferenceEquals(temp, source) || ReferenceEquals(temp, destination))
            throw new ArgumentException("The scratch plane must be a separate array.", nameof(scratch));

        HorizontalPass(source, temp, width, height, k);
        VerticalPass(temp, destination, width, height, k);
    }

    private static void HorizontalPass(float[] source, float[] destination, int width, int height, float[] k)
    {
        var r = k.Length - 1;
        Parallel.For(0, height, () => new float[width + 2 * r], (y, _, padded) =>
        {
            var row = source.AsSpan(y * width, width);
            padded.AsSpan(0, r).Fill(row[0]);
            row.CopyTo(padded.AsSpan(r));
            padded.AsSpan(r + width).Fill(row[width - 1]);
            ConvolveRow(padded, destination.AsSpan(y * width, width), k);
            return padded;
        }, _ => { });
    }

    /// <summary>output[x] = k0·p[x+r] + Σj kj·(p[x+r−j] + p[x+r+j]), where p is the clamp-padded row.</summary>
    private static void ConvolveRow(ReadOnlySpan<float> padded, Span<float> output, float[] k)
    {
        var r = k.Length - 1;
        var n = output.Length;
        var lanes = Vector<float>.Count;
        var x = 0;
        for (; x <= n - lanes; x += lanes)
        {
            var acc = new Vector<float>(padded[(x + r)..]) * k[0];
            for (var j = 1; j <= r; j++)
                acc += (new Vector<float>(padded[(x + r - j)..]) + new Vector<float>(padded[(x + r + j)..])) * k[j];
            acc.CopyTo(output[x..]);
        }
        for (; x < n; x++)
        {
            var acc = padded[x + r] * k[0];
            for (var j = 1; j <= r; j++)
                acc += (padded[x + r - j] + padded[x + r + j]) * k[j];
            output[x] = acc;
        }
    }

    private static void VerticalPass(float[] source, float[] destination, int width, int height, float[] k)
    {
        var r = k.Length - 1;
        var bands = (height + BandRows - 1) / BandRows;
        Parallel.For(0, bands, band =>
        {
            var y0 = band * BandRows;
            var y1 = Math.Min(height, y0 + BandRows);
            for (var cx = 0; cx < width; cx += ChunkColumns)
            {
                var cw = Math.Min(ChunkColumns, width - cx);
                for (var y = y0; y < y1; y++)
                {
                    var output = destination.AsSpan(y * width + cx, cw);
                    Scale(source.AsSpan(y * width + cx, cw), k[0], output);
                    for (var j = 1; j <= r; j++)
                    {
                        var above = Math.Max(0, y - j);
                        var below = Math.Min(height - 1, y + j);
                        AddPairScaled(source.AsSpan(above * width + cx, cw), source.AsSpan(below * width + cx, cw), k[j], output);
                    }
                }
            }
        });
    }

    private static void Scale(ReadOnlySpan<float> a, float s, Span<float> output)
    {
        var lanes = Vector<float>.Count;
        var x = 0;
        for (; x <= a.Length - lanes; x += lanes)
            (new Vector<float>(a[x..]) * s).CopyTo(output[x..]);
        for (; x < a.Length; x++)
            output[x] = a[x] * s;
    }

    /// <summary>output += (a + b)·s, in the same operation order as <see cref="ConvolveRow"/>.</summary>
    private static void AddPairScaled(ReadOnlySpan<float> a, ReadOnlySpan<float> b, float s, Span<float> output)
    {
        var lanes = Vector<float>.Count;
        var x = 0;
        for (; x <= a.Length - lanes; x += lanes)
            (new Vector<float>(output[x..]) + (new Vector<float>(a[x..]) + new Vector<float>(b[x..])) * s).CopyTo(output[x..]);
        for (; x < a.Length; x++)
            output[x] += (a[x] + b[x]) * s;
    }

    internal static void CheckPlane(float[] plane, int width, int height, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (plane.Length != width * height)
            throw new ArgumentException($"The plane holds {plane.Length} values; {width}×{height} needs {width * height}.", name);
    }
}
