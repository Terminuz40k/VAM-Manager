using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>
/// The settings of a make-up detail map (T11-14). Distances are in texels at 4096 and scale with the
/// tile size, so a 1024 test tile and a 4096 tile find the same areas.
/// </summary>
public sealed record MakeupDetailOptions
{
    public const double DefaultThreshold = 5, DefaultClosePx = 6, DefaultFeatherPx = 12;
    public const double MaxThreshold = 100, MaxClosePx = 64, MaxFeatherPx = 128;

    /// <summary>CIE76 ΔE (after a light blur against JPEG noise) above which a texel is make-up.</summary>
    public double Threshold { get; init; } = DefaultThreshold;

    /// <summary>Closing radius: gaps and dents narrower than this between make-up areas are filled.</summary>
    public double ClosePx { get; init; } = DefaultClosePx;

    /// <summary>How far outside the make-up area the alpha fades to 0.</summary>
    public double FeatherPx { get; init; } = DefaultFeatherPx;

    /// <summary>The σ of the blur on the ΔE map before the threshold (texels at 4096).</summary>
    public const double NoiseSigmaPx = 1.5;

    /// <summary>The σ of the blur on the difference when following the make-up's faint fade-out (texels at 4096).</summary>
    public const double TailSigmaPx = 4;

    /// <summary>The fade-out goes on while the difference is above this share of the threshold (below it, it is the plain face).</summary>
    public const double TailFloor = 0.3;

    /// <summary>How far the fade-out may reach from the make-up area (texels at 4096).</summary>
    public const double TailPx = 96;

    /// <summary>Make-up areas smaller than this many texels at 4096 (after the threshold, before closing) are JPEG noise, not make-up.</summary>
    public const double MinAreaPx = 48;

    /// <summary>
    /// The lowest alpha whose colour is unmixed from the plain face (below it the colour is the
    /// unmixed colour around it, carried outwards): dividing by a smaller alpha only amplifies noise.
    /// </summary>
    public const float UnmixAlpha = 0.25f;

    /// <summary>What is wrong with the settings, naming the job parameter, or null when they are fine.</summary>
    public string? Problem()
    {
        if (!double.IsFinite(Threshold) || Threshold <= 0 || Threshold > MaxThreshold)
            return $"makeupThreshold is a ΔE above 0 and at most {MaxThreshold}, not {Threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
        if (!double.IsFinite(ClosePx) || ClosePx < 0 || ClosePx > MaxClosePx)
            return $"makeupClose is in texels at 4096, 0 to {MaxClosePx}, not {ClosePx.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
        if (!double.IsFinite(FeatherPx) || FeatherPx < 0 || FeatherPx > MaxFeatherPx)
            return $"makeupFeather is in texels at 4096, 0 to {MaxFeatherPx}, not {FeatherPx.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
        return null;
    }
}

/// <summary>
/// A make-up detail map and what it holds.
/// </summary>
/// <param name="Detail">RGBA, straight (not premultiplied) alpha, as PNG stores it.</param>
/// <param name="CoreTexels">Texels of the make-up area (alpha 1).</param>
/// <param name="AlphaTexels">Texels with alpha above 0 (the make-up area and its feather).</param>
/// <param name="RegionTexels">Texels of the tile that read the make-up's map.</param>
public sealed record MakeupDetailResult(PlanarImage Detail, int CoreTexels, int AlphaTexels, int RegionTexels)
{
    /// <summary>The share of the map's texels the alpha covers, in percent.</summary>
    public double AlphaPercent => RegionTexels == 0 ? 0 : 100.0 * AlphaTexels / RegionTexels;
}

/// <summary>
/// T11-14: the make-up of a converted make-up face as a layer over the set's converted plain face,
/// for VaM's face Detail (or Decal) slot. Both faces come from the same correspondence, so they line
/// up texel for texel.
/// </summary>
/// <remarks>
/// <para><b>Alpha.</b> The colour difference between the two faces as signed Lab planes, blurred
/// against JPEG noise before its length is taken (the CIE76 ΔE of local means: noise cancels, a real
/// shift stays). Above a threshold, specks smaller than <see cref="MakeupDetailOptions.MinAreaPx"/>
/// dropped, closed: that area has alpha 1. From it a fade-out grows outwards (hysteresis, at most
/// <see cref="MakeupDetailOptions.TailPx"/>) through texels whose more blurred difference is still above
/// <see cref="MakeupDetailOptions.TailFloor"/> of the threshold, alpha ramping from that floor to the
/// threshold, so a soft eyeshadow keeps its fade instead of being cut at the threshold (a cut shows as
/// a ring). A feather (a smoothstep of the distance to the area) softens edges that end hard. Inside
/// the area the alpha is 1: there the layer is the make-up face exactly.</para>
/// <para><b>Colour.</b> Straight alpha, composited as <c>a·rgb + (1 − a)·plain</c>. Where alpha is 1
/// the colour is the make-up face; where alpha is partial it is the make-up's own colour unmixed from
/// the plain face, <c>plain + (makeup − plain) / a</c>, so the layer over the plain face gives back the
/// make-up face; below <see cref="MakeupDetailOptions.UnmixAlpha"/> and under alpha 0 (and in the
/// gutter) it is that colour carried outwards (push-pull). So when VaM filters the map (bilinear,
/// mipmaps) the texels next to the edge bring the make-up's colour, not black or skin, and no light or
/// dark fringe appears at the edge.</para>
/// <para>Only texels that read the make-up's map can have alpha; the alpha is then padded into the
/// gutter from the islands (texture rule 4). Every step is a fixed per-texel formula or a deterministic
/// filter, so the same inputs give the same map.</para>
/// </remarks>
public static class MakeupDetail
{
    /// <summary>
    /// The detail map of <paramref name="makeup"/> over <paramref name="plain"/> (sRGB, 3 channels, same size).
    /// <paramref name="region"/>: the texels that read the make-up's map; <paramref name="known"/>: every
    /// island texel of the tile (the rest is gutter).
    /// </summary>
    public static MakeupDetailResult Build(PlanarImage plain, PlanarImage makeup, bool[] region, bool[] known, MakeupDetailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Problem() is { } problem)
            throw new ArgumentOutOfRangeException(nameof(options), problem);
        if (!plain.SameSize(makeup))
            throw new ArgumentException("The plain and make-up faces differ in size.", nameof(makeup));
        if (plain.Channels < 3 || makeup.Channels < 3)
            throw new ArgumentException("The faces need 3 colour channels.", plain.Channels < 3 ? nameof(plain) : nameof(makeup));
        if (region.Length != plain.PixelCount || known.Length != plain.PixelCount)
            throw new ArgumentException("The masks don't match the image size.", region.Length != plain.PixelCount ? nameof(region) : nameof(known));

        int w = plain.Width, h = plain.Height, n = w * h;
        var scale = w / 4096.0;
        var threshold = (float)options.Threshold;

        // The colour difference per texel of the map's region, as signed Lab planes, blurred against
        // JPEG noise before its length is taken (noise averages out, a real colour shift doesn't):
        // lightly for the make-up area, more for its faint fade-out.
        var dl = new float[n];
        var da = new float[n];
        var db = new float[n];
        Parallel.For(0, h, y =>
        {
            for (var i = y * w; i < (y + 1) * w; i++)
            {
                if (!region[i])
                    continue;
                var p = ColorSpace.SrgbToLab(plain[0][i], plain[1][i], plain[2][i]);
                var m = ColorSpace.SrgbToLab(makeup[0][i], makeup[1][i], makeup[2][i]);
                dl[i] = (float)(m.L - p.L);
                da[i] = (float)(m.A - p.A);
                db[i] = (float)(m.B - p.B);
            }
        });
        var fine = Length(dl, da, db, w, h, (float)(MakeupDetailOptions.NoiseSigmaPx * scale));
        var coarse = Length(dl, da, db, w, h, (float)(MakeupDetailOptions.TailSigmaPx * scale));

        // The make-up area: above the threshold, specks dropped, closed, inside the region.
        var area = new float[n];
        for (var i = 0; i < n; i++)
            area[i] = region[i] && fine[i] > threshold ? 1f : 0f;
        var minArea = Math.Max(4, (int)Math.Round(MakeupDetailOptions.MinAreaPx * scale * scale));
        var parts = Morphology.Label(area, w, h);
        for (var i = 0; i < n; i++)
        {
            if (parts.Labels[i] != 0 && parts.Sizes[parts.Labels[i]] < minArea)
                area[i] = 0f;
        }
        var close = (float)(options.ClosePx * scale);
        if (close >= 0.5f)
            area = Morphology.Close(area, w, h, close);
        var core = new bool[n];
        var coreCount = 0;
        for (var i = 0; i < n; i++)
        {
            core[i] = region[i] && area[i] > 0.5f;
            if (core[i])
                coreCount++;
        }

        // The fade-out: from the area outwards, through texels whose (more blurred) difference is
        // still above the floor, up to TailPx away (hysteresis: noise elsewhere never starts one).
        var floor = (float)(threshold * MakeupDetailOptions.TailFloor);
        var distance = coreCount > 0 ? DistanceTransform.Compute(core, w, h).Distance : null;
        var tail = new bool[n];
        if (distance is not null)
        {
            var reach = (float)(MakeupDetailOptions.TailPx * scale);
            var queue = new Queue<int>();
            for (var i = 0; i < n; i++)
            {
                if (core[i])
                    queue.Enqueue(i);
            }
            while (queue.Count > 0)
            {
                var i = queue.Dequeue();
                int x = i % w, y = i / w;
                for (var k = 0; k < 4; k++)
                {
                    int nx = x + (k == 0 ? -1 : k == 1 ? 1 : 0), ny = y + (k == 2 ? -1 : k == 3 ? 1 : 0);
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    var j = ny * w + nx;
                    if (core[j] || tail[j] || !region[j] || !(coarse[j] > floor) || !(distance[j] <= reach))
                        continue;
                    tail[j] = true;
                    queue.Enqueue(j);
                }
            }
        }

        // Alpha: 1 in the area; outside it the larger of the feather (a smoothstep of the distance to
        // the area) and, in the fade-out, the difference's ramp from the floor to the threshold.
        var feather = (float)(options.FeatherPx * scale);
        var alpha = new float[n];
        Parallel.For(0, h, y =>
        {
            for (var i = y * w; i < (y + 1) * w; i++)
            {
                if (!region[i])
                    continue;
                if (core[i])
                {
                    alpha[i] = 1f;
                    continue;
                }
                var a = 0f;
                if (distance is not null && feather > 0 && distance[i] < feather)
                {
                    var t = distance[i] / feather;
                    a = 1f - t * t * (3f - 2f * t);
                }
                if (tail[i])
                    a = Math.Max(a, Math.Clamp((coarse[i] - floor) / (threshold - floor), 0f, 1f));
                alpha[i] = a;
            }
        });

        // Colour: the make-up face at alpha 1, unmixed from the plain face at partial alpha, carried
        // outwards (under low and zero alpha, and into the gutter) by push-pull.
        var colour = new PlanarImage(w, h, 3);
        var unmixed = new bool[n];
        var alphaCount = 0;
        for (var i = 0; i < n; i++)
        {
            if (alpha[i] > 0f)
                alphaCount++;
            if (!(alpha[i] >= MakeupDetailOptions.UnmixAlpha))
                continue;
            unmixed[i] = true;
            for (var c = 0; c < 3; c++)
            {
                var p = plain[c][i];
                colour[c][i] = alpha[i] >= 1f ? makeup[c][i] : Math.Clamp(p + (makeup[c][i] - p) / alpha[i], 0f, 1f);
            }
        }
        if (Array.IndexOf(unmixed, true) >= 0)
            PushPull.Fill(colour, unmixed);
        else
        {
            // Nothing differs: the layer is fully transparent; its colour is the make-up face, padded.
            for (var c = 0; c < 3; c++)
                Array.Copy(makeup[c], colour[c], n);
            SkinConverter.PadOutput(colour, known);
        }

        // Texture rule 4: the alpha of the islands' edges carried into the gutter.
        var alphaImage = PlanarImage.FromPlanes(w, h, alpha);
        SkinConverter.PadOutput(alphaImage, known);

        var detail = PlanarImage.FromPlanes(w, h, colour[0], colour[1], colour[2], alphaImage[0]);
        return new MakeupDetailResult(detail, coreCount, alphaCount, region.Count(r => r));
    }

    /// <summary>The length of the (dl, da, db) difference after blurring each plane with σ <paramref name="sigma"/>.</summary>
    private static float[] Length(float[] dl, float[] da, float[] db, int w, int h, float sigma)
    {
        float[] l = Gaussian.Blur(dl, w, h, sigma), a = Gaussian.Blur(da, w, h, sigma), b = Gaussian.Blur(db, w, h, sigma);
        var result = new float[l.Length];
        for (var i = 0; i < result.Length; i++)
            result[i] = MathF.Sqrt(l[i] * l[i] + a[i] * a[i] + b[i] * b[i]);
        return result;
    }

    /// <summary>
    /// How closely the layer over the plain face gives back the make-up face: the mean and largest
    /// CIE76 ΔE inside the alpha area (alpha above 0) of the islands (<paramref name="known"/>, or every
    /// texel when null), with the images rounded to <paramref name="bitDepth"/> bits as the PNGs hold them.
    /// </summary>
    public static (double Mean, double Max, int Texels) Fidelity(PlanarImage detail, PlanarImage plain, PlanarImage makeup, bool[]? known, int bitDepth = 8)
    {
        if (detail.Channels != 4 || !detail.SameSize(plain) || !detail.SameSize(makeup))
            throw new ArgumentException("The detail map needs alpha and the size of the faces.", nameof(detail));
        var levels = bitDepth == 16 ? 65535f : 255f;
        float Q(float v) => MathF.Round(Math.Clamp(v, 0f, 1f) * levels) / levels;
        double sum = 0, max = 0;
        var count = 0;
        for (var i = 0; i < detail.PixelCount; i++)
        {
            if (known is not null && !known[i])
                continue;
            var a = Q(detail[3][i]);
            if (!(a > 0f))
                continue;
            var over = new double[3];
            for (var c = 0; c < 3; c++)
                over[c] = a * Q(detail[c][i]) + (1f - a) * Q(plain[c][i]);
            var e = ColorSpace.DeltaE76(ColorSpace.SrgbToLab(over[0], over[1], over[2]),
                ColorSpace.SrgbToLab(Q(makeup[0][i]), Q(makeup[1][i]), Q(makeup[2][i])));
            sum += e;
            max = Math.Max(max, e);
            count++;
        }
        return (count == 0 ? 0 : sum / count, max, count);
    }

    /// <summary>
    /// <paramref name="layer"/> (RGBA, straight alpha) over <paramref name="under"/> (RGB):
    /// <c>a·rgb + (1 − a)·under</c> per channel, as a 3-channel image.
    /// </summary>
    public static PlanarImage Composite(PlanarImage layer, PlanarImage under)
    {
        if (!layer.SameSize(under))
            throw new ArgumentException("The layer and the image under it differ in size.", nameof(under));
        if (layer.Channels != 4)
            throw new ArgumentException("The layer needs an alpha channel.", nameof(layer));
        var result = new PlanarImage(under.Width, under.Height, 3);
        var a = layer[3];
        for (var c = 0; c < 3; c++)
        {
            float[] top = layer[c], bottom = under[c], dst = result[c];
            for (var i = 0; i < dst.Length; i++)
                dst[i] = a[i] * top[i] + (1f - a[i]) * bottom[i];
        }
        return result;
    }
}
