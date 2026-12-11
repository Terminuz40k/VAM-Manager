using VarManager.Textures.Color;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tone;

/// <summary>How <see cref="ToneApply"/> writes the transformed texels.</summary>
public sealed class ToneApplyOptions
{
    /// <summary>Light triangular dither on edited texels before quantizing (SPEC 3), against banding.</summary>
    public bool Dither { get; init; } = true;

    /// <summary>The output bit depth the dither is sized for: one quantization step, peak.</summary>
    public int BitDepth { get; init; } = 8;

    /// <summary>The job's seed; the dither is a pure function of seed, stream and texel.</summary>
    public int Seed { get; init; }

    /// <summary>A separate dither stream per tile, so tiles of the same size don't share a pattern.</summary>
    public int Stream { get; init; }

    /// <summary>
    /// The spatial mode's Lab shift <c>base(O) − base(N)</c> (3 planes, from <see cref="ToneSpatial.BaseShift"/>),
    /// or null for the global mode only. The spatial result is <c>x + strength·shift</c>.
    /// </summary>
    public float[][]? SpatialShift { get; init; }

    /// <summary>The mix between global (0) and spatial (1) output, in Lab. Used only with <see cref="SpatialShift"/>.</summary>
    public double Mix { get; init; }

    /// <summary>The strength for the spatial part (the global part has it inside its transform).</summary>
    public double SpatialStrength { get; init; } = 1;

    /// <summary>
    /// T5-6: the local ordinary skin level (L, chroma and edge fade planes, from <see cref="ToneFeatureKeep.LocalLevel"/>)
    /// for the transform's feature keep, or null (only its global knees apply).
    /// </summary>
    public float[][]? FeatureLevel { get; init; }
}

/// <summary>
/// Applies a <see cref="ToneTransform"/> to an sRGB diffuse tile (docs/phase2/SPEC.md 6.1), in
/// float32 per texel: sRGB → Lab → transform → sRGB, clamped. With a spatial shift (SPEC 6.2) the
/// Lab result is mixed with <c>x + strength·shift</c> before going back to sRGB. Texels with keep weight 1 (the nails)
/// are copied bit-identical; texels in the feather blend the two in sRGB. Alpha and any further
/// planes are copied. Every texel is computed on its own, so the result doesn't depend on thread
/// order.
/// </summary>
public static class ToneApply
{
    public static PlanarImage Apply(PlanarImage srgb, ToneTransform transform, float[]? keep, ToneApplyOptions? options = null)
    {
        options ??= new ToneApplyOptions();
        if (srgb.Channels < 3)
            throw new ArgumentException($"The tone match needs a colour diffuse; this one has {srgb.Channels} channel(s).", nameof(srgb));
        if (keep is not null && keep.Length != srgb.PixelCount)
            throw new ArgumentException($"The keep weight holds {keep.Length} values; the image has {srgb.PixelCount} texels.", nameof(keep));
        if (options.BitDepth is not (8 or 16))
            throw new ArgumentException($"The bit depth is 8 or 16, not {options.BitDepth}.", nameof(options));

        var shift = options.SpatialShift;
        if (shift is not null)
        {
            if (shift.Length != 3 || shift.Any(p => p.Length != srgb.PixelCount))
                throw new ArgumentException("The spatial shift is three planes the size of the image.", nameof(options));
            if (!(options.Mix is >= 0 and <= 1) || !(options.SpatialStrength is >= 0 and <= 1))
                throw new ArgumentException($"mix and strength are 0 to 1, not {options.Mix} and {options.SpatialStrength}.", nameof(options));
        }
        var level = options.FeatureLevel;
        if (level is not null && (level.Length != 3 || level.Any(p => p.Length != srgb.PixelCount)))
            throw new ArgumentException("The feature level is three planes (L, chroma, edge fade) the size of the image.", nameof(options));
        var result = srgb.Clone();
        if (IsUnchanged(transform, options))
            return result; // strength 0: nothing edited, nothing re-quantized

        int w = srgb.Width, h = srgb.Height;
        float[] r = srgb[0], g = srgb[1], b = srgb[2], ro = result[0], go = result[1], bo = result[2];
        var step = options.Dither ? 1f / (options.BitDepth == 8 ? 255f : 65535f) : 0f;
        var seed = (uint)options.Seed;
        var stream = (uint)options.Stream;
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var k = keep is null ? 0f : keep[i];
                if (k >= 1f)
                    continue;
                var x = ColorSpace.SrgbToLab(r[i], g[i], b[i]);
                var lab = level is null ? transform.Apply(x) : transform.Apply(x, level[0][i], level[1][i], level[2][i]);
                if (shift is not null)
                {
                    // Lab blend of the global result and the spatial one, x + strength·(base(O) − base(N)).
                    // Mix 1 takes the spatial result as it is, so nothing of the global one is left in it.
                    double m = options.Mix, s = options.SpatialStrength;
                    var spatial = new Lab(x.L + s * shift[0][i], x.A + s * shift[1][i], x.B + s * shift[2][i]);
                    lab = m >= 1 ? spatial : new Lab(
                        lab.L + m * (spatial.L - lab.L),
                        lab.A + m * (spatial.A - lab.A),
                        lab.B + m * (spatial.B - lab.B));
                }
                var (cr, cg, cb) = ColorSpace.LabToSrgb(lab);
                var nr = (float)Math.Clamp(cr, 0, 1);
                var ng = (float)Math.Clamp(cg, 0, 1);
                var nb = (float)Math.Clamp(cb, 0, 1);
                if (k > 0f)
                {
                    nr = k * r[i] + (1f - k) * nr;
                    ng = k * g[i] + (1f - k) * ng;
                    nb = k * b[i] + (1f - k) * nb;
                }
                if (step > 0f)
                {
                    nr = Math.Clamp(nr + step * Triangular(seed, stream, (uint)i, 0), 0f, 1f);
                    ng = Math.Clamp(ng + step * Triangular(seed, stream, (uint)i, 1), 0f, 1f);
                    nb = Math.Clamp(nb + step * Triangular(seed, stream, (uint)i, 2), 0f, 1f);
                }
                ro[i] = nr;
                go[i] = ng;
                bo[i] = nb;
            }
        });
        return result;
    }

    /// <summary>
    /// True when <see cref="Apply"/> leaves every texel as it is: the global transform is the identity
    /// and there is no spatial part (or its mix or strength is 0, which leaves only the global part).
    /// </summary>
    public static bool IsUnchanged(ToneTransform transform, ToneApplyOptions options) =>
        transform.IsIdentity && (options.SpatialShift is null || options.SpatialStrength == 0 || options.Mix == 0);

    /// <summary>
    /// Triangular noise in −1..1 (the sum of two uniforms minus one), from a hash of seed, stream,
    /// texel and channel: no shared random state, so it is the same for any thread order.
    /// </summary>
    public static float Triangular(uint seed, uint stream, uint texel, uint channel)
    {
        var h1 = Hash(Hash(Hash(seed ^ 0x9E3779B9u) ^ stream) ^ texel * 4u + channel);
        var h2 = Hash(h1 ^ 0x85EBCA6Bu);
        const float scale = 1f / 16777216f;
        return (h1 >> 8) * scale + (h2 >> 8) * scale - 1f;
    }

    private static uint Hash(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }
}
