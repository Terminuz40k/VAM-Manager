using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Brows;

/// <summary>
/// The two optional layers on top of the strand renderer (docs/phase2/SPEC.md 9.4 steps 6–7), both
/// off by default:
/// <list type="bullet">
/// <item><b>Diffuse-driven detail</b> (<see cref="MixDiffuseDetail(BrowStrandResult, PlanarImage, BrowFlowField, float[], BrowStrandOptions, UvTileMaps?)"/>):
/// height from the high-passed diffuse L (dark = raised) mixed into the strand height by the mix
/// times the flow's blend weight w, so the relief lines up with the painted hairs where the flow read
/// them, and keeps the drawn strands where it didn't.</item>
/// <item><b>Diffuse strand layer</b> (<see cref="Darken"/>): the diffuse L lowered by k × the
/// coverage, so the colour matches the new relief (with the detail mixed in, the coverage is mixed
/// the same way as the height).</item>
/// </list>
/// Both write only inside the allowed area (the brow mask grown by 12 px × s, inside the fill's
/// footprint); every other texel keeps its value. Pure and deterministic.
/// </summary>
public static class BrowStrandLayers
{
    /// <summary>Step 6 with the flow field's w (<see cref="BrowFlowField.Weight"/>) and the UV maps' islands (null: every texel is skin).</summary>
    public static BrowStrandResult MixDiffuseDetail(BrowStrandResult strands, PlanarImage diffuse, BrowFlowField field, float[] allowed,
        BrowStrandOptions options, UvTileMaps? maps = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        Func<int, int, bool>? island = maps is null ? null : (x, y) => maps.Triangle[y * maps.Resolution + x] >= 0;
        return MixDiffuseDetail(strands, diffuse, field.Weight, (field.X, field.Y, field.Width, field.Height), allowed, options, island);
    }

    /// <summary>
    /// Step 6: inside <paramref name="allowed"/>, height = (1 − m·w) · strand height + m·w · h_diffuse,
    /// with m = <see cref="BrowStrandOptions.DiffuseDetail"/>, w from <paramref name="weight"/> and
    /// h_diffuse = clamp(−HP(L) / <see cref="BrowStrandOptions.DiffuseDetailRefL"/>, 0, 1) × r0 × mean h0
    /// (HP: L* minus its masked Gaussian of <see cref="BrowStrandOptions.DiffuseDetailSigmaPx"/> × s over
    /// the islands). The mix stays the hairs' clearance away from the allowed area's edge, so its
    /// gradient never reaches past it (no relief may end in a cliff at the edge: the encode keeps every
    /// texel outside the area, so a gradient across the edge would be cut in half). The coverage is
    /// mixed alike, (1 − m·w) · coverage + m·w · clamp(−HP(L) / refL, 0, 1), so
    /// <see cref="Darken"/> follows the mixed relief. Returns <paramref name="strands"/> itself when the mix is 0.
    /// </summary>
    /// <param name="weight">w over <paramref name="weightRegion"/> (row-major); 0 outside it.</param>
    /// <param name="island">Skin texels (tile x, y); null means every texel.</param>
    public static BrowStrandResult MixDiffuseDetail(BrowStrandResult strands, PlanarImage diffuse, float[] weight,
        (int X, int Y, int Width, int Height) weightRegion, float[] allowed, BrowStrandOptions options, Func<int, int, bool>? island = null)
    {
        ArgumentNullException.ThrowIfNull(strands);
        ArgumentNullException.ThrowIfNull(diffuse);
        ArgumentNullException.ThrowIfNull(weight);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var mix = options.DiffuseDetail;
        if (mix <= 0)
            return strands;
        var n = strands.Resolution;
        if (diffuse.Width != n || diffuse.Height != n)
            throw new ArgumentException($"The diffuse is {diffuse.Width}x{diffuse.Height}; the strands are at {n} px.", nameof(diffuse));
        Gaussian.CheckPlane(allowed, n, n, nameof(allowed));
        if (weight.Length != weightRegion.Width * weightRegion.Height)
            throw new ArgumentException($"The weight plane holds {weight.Length} values; its region is {weightRegion.Width}x{weightRegion.Height}.", nameof(weight));

        var widthPx = Math.Max(options.WidthMm / strands.TexelMm, options.MinWidthPx);
        var r0 = widthPx / 2;
        var top = r0 * (options.HeightMin + options.HeightMax) / 2;
        var clear = BrowStrands.ClearanceField.Compute(allowed, n);
        var clearance = BrowStrands.EdgeClearancePx;

        // w where the mix may go: inside the allowed area, clear of its edge, on skin.
        float W(int x, int y)
        {
            int wx = x - weightRegion.X, wy = y - weightRegion.Y;
            if (wx < 0 || wy < 0 || wx >= weightRegion.Width || wy >= weightRegion.Height)
                return 0f;
            var v = weight[wy * weightRegion.Width + wx];
            if (!(v > 0) || !float.IsFinite(v) || !(allowed[y * n + x] > 0.5f) || clear.At(x, y) < clearance || island is not null && !island(x, y))
                return 0f;
            return Math.Min(v, 1f);
        }

        // The new region: the strands' plus every texel the mix reaches, grown for the gradient.
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        if (strands.Region.Width > 0 && strands.Region.Height > 0)
            (x0, y0, x1, y1) = (strands.Region.X, strands.Region.Y, strands.Region.X + strands.Region.Width - 1, strands.Region.Y + strands.Region.Height - 1);
        int fx0 = Math.Max(0, weightRegion.X), fy0 = Math.Max(0, weightRegion.Y);
        int fx1 = Math.Min(n - 1, weightRegion.X + weightRegion.Width - 1), fy1 = Math.Min(n - 1, weightRegion.Y + weightRegion.Height - 1);
        var any = false;
        for (var y = fy0; y <= fy1; y++)
        {
            for (var x = fx0; x <= fx1; x++)
            {
                if (W(x, y) <= 0)
                    continue;
                any = true;
                (x0, y0, x1, y1) = (Math.Min(x0, x - 3), Math.Min(y0, y - 3), Math.Max(x1, x + 3), Math.Max(y1, y + 3));
            }
        }
        if (!any)
            return strands;
        x0 = Math.Max(0, x0);
        y0 = Math.Max(0, y0);
        x1 = Math.Min(n - 1, x1);
        y1 = Math.Min(n - 1, y1);
        int w = x1 - x0 + 1, h = y1 - y0 + 1;

        // The high-passed L over the region, padded by the blur's reach so the border sees its whole neighbourhood.
        var scale = n / (float)BrowDetectionOptions.ReferenceResolution;
        var sigma = Math.Max(0.25f, options.DiffuseDetailSigmaPx * scale);
        var pad = (int)MathF.Ceiling(Gaussian.RadiusPerSigma * sigma) + 1;
        int px0 = Math.Max(0, x0 - pad), py0 = Math.Max(0, y0 - pad), px1 = Math.Min(n - 1, x1 + pad), py1 = Math.Min(n - 1, y1 + pad);
        int pw = px1 - px0 + 1, ph = py1 - py0 + 1;
        var light = new float[pw * ph];
        var skin = new float[pw * ph];
        var grey = diffuse.Channels < 3;
        Parallel.For(0, ph, row =>
        {
            for (var col = 0; col < pw; col++)
            {
                int i = row * pw + col, tx = px0 + col, ty = py0 + row, j = ty * n + tx;
                skin[i] = island is null || island(tx, ty) ? 1f : 0f;
                light[i] = grey
                    ? BrowDetector.Lightness(diffuse[0][j], diffuse[0][j], diffuse[0][j])
                    : BrowDetector.Lightness(diffuse[0][j], diffuse[1][j], diffuse[2][j]);
            }
        });
        var low = MaskedGaussian.Blur(light, skin, pw, ph, sigma);

        var height = new float[w * h];
        var coverage = new float[w * h];
        var ref_ = options.DiffuseDetailRefL;
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                int tx = x0 + col, ty = y0 + row, k = row * w + col;
                var strand = strands.HeightAt(tx, ty);
                var cover = CoverageAt(strands, tx, ty);
                var m = mix * W(tx, ty);
                if (m <= 0)
                {
                    height[k] = strand;
                    coverage[k] = cover;
                    continue;
                }
                var p = (ty - py0) * pw + tx - px0;
                var paint = Math.Clamp((low[p] - light[p]) / ref_, 0f, 1f);
                height[k] = (1 - m) * strand + m * paint * top;
                // The coverage is mixed the same way, so the diffuse strand layer (step 7) darkens
                // where the relief now stands: the painted hairs where they were mixed in.
                coverage[k] = (1 - m) * cover + m * paint;
            }
        }
        return new BrowStrandResult(n, strands.TexelMm, height, coverage, strands.Strands, (x0, y0, w, h), strands.Requested);
    }

    /// <summary>
    /// Step 7: the diffuse with L* lowered by <paramref name="amount"/> × the strand coverage, inside
    /// <paramref name="allowed"/> where the coverage is above 0. The linear RGB is scaled by the
    /// luminance ratio, so the chromaticity stays and the new L* is exactly the target. Every other
    /// texel (and the alpha channel) is copied unchanged.
    /// </summary>
    public static PlanarImage Darken(PlanarImage diffuse, BrowStrandResult strands, float amount, float[] allowed)
    {
        ArgumentNullException.ThrowIfNull(diffuse);
        ArgumentNullException.ThrowIfNull(strands);
        var n = strands.Resolution;
        if (diffuse.Width != n || diffuse.Height != n)
            throw new ArgumentException($"The diffuse is {diffuse.Width}x{diffuse.Height}; the strands are at {n} px.", nameof(diffuse));
        Gaussian.CheckPlane(allowed, n, n, nameof(allowed));
        if (!float.IsFinite(amount) || amount < 0)
            throw new ArgumentException($"The darkening is {amount}; it must be 0 or more.", nameof(amount));
        var result = diffuse.Clone();
        var (x0, y0, w, h) = strands.Region;
        if (amount <= 0 || w <= 0 || h <= 0)
            return result;
        var grey = diffuse.Channels < 3;
        var colour = grey ? 1 : 3; // a grey map's second channel is its alpha
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                var c = strands.Coverage[row * w + col];
                var i = (y0 + row) * n + x0 + col;
                if (!(c > 0) || !(allowed[i] > 0.5f))
                    continue;
                var l = grey
                    ? BrowDetector.Lightness(diffuse[0][i], diffuse[0][i], diffuse[0][i])
                    : BrowDetector.Lightness(diffuse[0][i], diffuse[1][i], diffuse[2][i]);
                var y = LabY(l);
                if (y <= 0)
                    continue;
                var ratio = LabY(Math.Max(0f, l - amount * Math.Min(c, 1f))) / y;
                for (var ch = 0; ch < colour; ch++)
                {
                    var linear = ColorSpace.SrgbToLinear(Math.Clamp(diffuse[ch][i], 0f, 1f));
                    result[ch][i] = (float)ColorSpace.LinearToSrgb(linear * ratio);
                }
            }
        });
        return result;
    }

    /// <summary>Relative luminance Y (0 .. 1) of CIELAB L*.</summary>
    private static double LabY(double l)
    {
        var f = (l + 16) / 116;
        return f > 6.0 / 29 ? f * f * f : (l / (24389.0 / 27));
    }

    private static float CoverageAt(BrowStrandResult strands, int x, int y)
    {
        x -= strands.Region.X;
        y -= strands.Region.Y;
        return x < 0 || y < 0 || x >= strands.Region.Width || y >= strands.Region.Height ? 0f : strands.Coverage[y * strands.Region.Width + x];
    }
}
