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
}

/// <summary>
/// Applies a <see cref="ToneTransform"/> to an sRGB diffuse tile (docs/phase2/SPEC.md 6.1), in
/// float32 per texel: sRGB → Lab → transform → sRGB, clamped. Texels with keep weight 1 (the nails)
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

        var result = srgb.Clone();
        if (transform.IsIdentity)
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
                var lab = transform.Apply(ColorSpace.SrgbToLab(r[i], g[i], b[i]));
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
