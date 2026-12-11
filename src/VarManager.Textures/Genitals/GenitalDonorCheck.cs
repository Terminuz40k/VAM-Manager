using System.Globalization;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Genitals;

/// <summary>The tuning of <see cref="GenitalDonorCheck"/> (docs/phase2/T11-8-genitals-tile.md 3.2). Pixel sizes are at 4096 px and scaled.</summary>
public sealed record GenitalDonorCheckOptions
{
    public static readonly GenitalDonorCheckOptions Default = new();

    /// <summary>Donors are checked at this size (or their own, when smaller): enough for the hair detector's strands.</summary>
    public int WorkResolution { get; init; } = 2048;

    /// <summary>A diffuse map smaller than this is refused.</summary>
    public int MinResolution { get; init; } = 512;

    /// <summary>The band around the inner islands their colour is compared with: from this far out (px × s)…</summary>
    public double BandInner { get; init; } = 8;

    /// <summary>…to this far (px × s), outside the graft.</summary>
    public double BandOuter { get; init; } = 64;

    /// <summary>
    /// The inner islands' contrast (mean ΔE from the band's mean colour, less the band's own) must be
    /// above this: a torso map, or a map in another layout, has plain skin where the islands are.
    /// </summary>
    public double MinInnerContrast { get; init; } = 6;

    /// <summary>
    /// The band outside the graft is the contrast's reference only when at least this share of it looks
    /// like skin…
    /// </summary>
    public double MinBandSkinShare { get; init; } = 0.9;

    /// <summary>
    /// …and its lightness varies by at least this much (standard deviation of L*): flat paint round the
    /// graft isn't skin to compare with. Otherwise the donor's own ring skin is the reference.
    /// </summary>
    public double MinBandSpread { get; init; } = 0.2;

    /// <summary>
    /// The least contrast when the ring skin is the reference: the ring alone separates less well than the
    /// band (VaM's and six real torso maps, their surround painted black, score up to 10.1 against their
    /// ring; real genitals maps 14.3 and up), so a torso map with a black surround isn't taken for a donor.
    /// </summary>
    public double MinRingContrast { get; init; } = 12;

    /// <summary>At least this share of the ring outside the opening zone must look like skin.</summary>
    public double MinRingSkinShare { get; init; } = 0.6;

    /// <summary>
    /// The hair search leaves out mucosa (inner labia and canal): texels whose a* is more than this
    /// above the median a* of the donor's ring skin. Their folds are dark, busy and oriented, which the
    /// detector reads as strands.
    /// </summary>
    public double MucosaRedness { get; init; } = 8;

    /// <summary>The hair search leaves out texels this close (px × s) to an island's edge (the gutter's paint bleeds there).</summary>
    public double HairEdgeMargin { get; init; } = 12;

    /// <summary>Hair covering more than this share of the islands and opening zone gives the hair warning.</summary>
    public double HairWarnShare { get; init; } = 0;

    /// <summary>The thumbnail's height; each of its two crops is fitted to a square this size.</summary>
    public int ThumbnailSize { get; init; } = 192;

    public string Signature => string.Create(CultureInfo.InvariantCulture,
        $"work={WorkResolution};min={MinResolution};band={BandInner:R}-{BandOuter:R};bandskin={MinBandSkinShare:R};bandspread={MinBandSpread:R};contrast={MinInnerContrast:R};ringcontrast={MinRingContrast:R};skin={MinRingSkinShare:R};mucosa={MucosaRedness:R};edge={HairEdgeMargin:R};hair={HairWarnShare:R};thumb={ThumbnailSize}");
}

/// <summary>What <see cref="GenitalDonorCheck"/> found about one donor.</summary>
public sealed class GenitalDonorCheckResult
{
    /// <summary>True when the donor can be used: its layout matches VaM's genitals layout.</summary>
    public bool Valid => Problems.Count == 0;

    /// <summary>Why it can't be used, in plain words; empty when it can.</summary>
    public List<string> Problems { get; init; } = [];

    /// <summary>Things to know that don't stop it being used (hair, a map of another size).</summary>
    public List<string> Warnings { get; init; } = [];

    /// <summary>The diffuse map's size.</summary>
    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>The inner islands' contrast against the skin around them (ΔE); NaN when not measured.</summary>
    public double InnerContrast { get; init; } = double.NaN;

    /// <summary>
    /// True when the contrast was measured against the donor's own ring skin, because the band outside
    /// the graft isn't skin (black or flat paint).
    /// </summary>
    public bool ContrastAgainstRing { get; init; }

    /// <summary>The share of the band outside the graft that looks like skin; NaN when not measured.</summary>
    public double BandSkinShare { get; init; } = double.NaN;

    /// <summary>The band's lightness spread (standard deviation of L*); NaN when not measured.</summary>
    public double BandSpread { get; init; } = double.NaN;

    /// <summary>The share of the ring outside the opening zone that looks like skin; NaN when not measured.</summary>
    public double RingSkinShare { get; init; } = double.NaN;

    /// <summary>The share of the islands and opening zone the hair detector marked; NaN when not measured.</summary>
    public double HairShare { get; init; } = double.NaN;

    /// <summary>True when the hair detector fired inside the donor's islands or opening zone.</summary>
    public bool Hair { get; init; }

    /// <summary>The optional maps left out because their size differs from the diffuse's ("specular", …).</summary>
    public List<string> MismatchedMaps { get; init; } = [];

    /// <summary>A crop of the inner islands and the opening zone, side by side (sRGB, 3 planes); null when not made.</summary>
    public PlanarImage? Thumbnail { get; set; }

    /// <summary>One line per measurement, for reports.</summary>
    public string Report()
    {
        var lines = new List<string>
        {
            $"status: {(Valid ? "usable" : "rejected")}",
            $"diffuse: {Width}x{Height}",
            string.Create(CultureInfo.InvariantCulture, $"inner island contrast: {InnerContrast:0.0} (ΔE, against {(ContrastAgainstRing ? "the ring skin" : "the skin outside the graft")})"),
            string.Create(CultureInfo.InvariantCulture, $"band outside the graft: skin share {BandSkinShare:0.000}, L spread {BandSpread:0.0}"),
            string.Create(CultureInfo.InvariantCulture, $"ring skin share: {RingSkinShare:0.000}"),
            string.Create(CultureInfo.InvariantCulture, $"hair share: {HairShare:0.0000}"),
        };
        lines.AddRange(Problems.Select(p => "problem: " + p));
        lines.AddRange(Warnings.Select(w => "warning: " + w));
        return string.Join('\n', lines) + "\n";
    }
}

/// <summary>
/// Checks a genitals donor against the T11-8a masks (docs/phase2/T11-8-genitals-tile.md 3.2):
/// <list type="bullet">
/// <item>its inner islands must differ from its own skin around them (a torso map, or a map in another
/// layout, has plain skin there), measured as the islands' mean ΔE from the surrounding band's mean colour
/// less the band's own spread; when that band isn't skin (black or flat paint round the graft, as many
/// genitals maps have), the donor's own ring skin is the reference instead, with a higher bar;</item>
/// <item>its ring outside the opening zone must look like skin (lightness, chroma and hue in skin's
/// range for most texels);</item>
/// <item>the hair detector (T7-3) runs over the inner islands and the opening zone: hair there gives a
/// warning, never a clean (A5);</item>
/// <item>a specular, gloss or normal map of another size than the diffuse is left out, with a warning.</item>
/// </list>
/// Also makes the list's thumbnail: the inner islands and the opening zone, cropped by the masks, with
/// texels outside them dimmed. Deterministic; float32.
/// </summary>
public static class GenitalDonorCheck
{
    private const float Dim = 0.35f;

    private static readonly float[] HairTint = [1f, 0.75f, 0.1f];

    /// <param name="diffuse">The donor's diffuse map, sRGB 0..1.</param>
    /// <param name="masksAt">The genital masks at a resolution (<see cref="GenitalMaskCache.GetOrBuild"/>).</param>
    /// <param name="otherSizes">Sizes of the donor's other maps, by map type, when known.</param>
    public static GenitalDonorCheckResult Check(PlanarImage diffuse, Func<int, GenitalMaskSet> masksAt,
        IReadOnlyDictionary<string, (int Width, int Height)>? otherSizes = null, GenitalDonorCheckOptions? options = null)
    {
        options ??= GenitalDonorCheckOptions.Default;
        int w = diffuse.Width, h = diffuse.Height;
        var problems = new List<string>();
        var warnings = new List<string>();
        var mismatched = new List<string>();
        foreach (var (map, size) in otherSizes ?? new Dictionary<string, (int, int)>())
        {
            if (size.Width != w || size.Height != h)
            {
                mismatched.Add(map);
                warnings.Add($"The {map} map is {size.Width} x {size.Height} but the diffuse is {w} x {h}, so it is left out; the genitals tile uses another {map} map there.");
            }
        }

        if (w != h)
        {
            problems.Add($"The diffuse map is {w} x {h}. A genitals map in VaM's layout is square (for example 4096 x 4096), so this one is in another layout.");
            return new GenitalDonorCheckResult { Problems = problems, Warnings = warnings, Width = w, Height = h, MismatchedMaps = mismatched, Thumbnail = Whole(diffuse, options.ThumbnailSize) };
        }
        if (w < options.MinResolution)
        {
            problems.Add($"The diffuse map is only {w} x {h}; a donor needs at least {options.MinResolution} x {options.MinResolution}.");
            return new GenitalDonorCheckResult { Problems = problems, Warnings = warnings, Width = w, Height = h, MismatchedMaps = mismatched, Thumbnail = Whole(diffuse, options.ThumbnailSize) };
        }

        var n = Math.Min(w, options.WorkResolution);
        var masks = masksAt(n);
        var image = Resize(diffuse, n);
        var lab = ColorSpace.SrgbToLab(image);
        var s = n / (double)GenitalMaskBuilder.ReferenceResolution;

        var measure = InnerContrast(lab, masks, n, s, options);
        var contrast = measure.Contrast;
        var minContrast = measure.RingReference ? options.MinRingContrast : options.MinInnerContrast;
        if (double.IsNaN(contrast))
            problems.Add("The masks have no inner islands to compare, so the donor can't be checked. Rebuild the genital masks.");
        else if (contrast < minContrast)
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"Where VaM's layout has the labia and canal, this map shows the same skin as around them (contrast {contrast:0.0}, needs {minContrast:0}). It isn't a genitals map in VaM's layout; it may be a torso map or one made for another figure."));

        var skin = RingSkinShare(lab, masks, n);
        if (!(skin >= options.MinRingSkinShare))
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"Only {skin * 100:0}% of the area around the genitals looks like skin (needs {options.MinRingSkinShare * 100:0}%). The map isn't in VaM's genitals layout, or it is a specular, gloss or normal map."));

        // Hair only matters on a donor that can be used.
        var (hair, hairShare, hairMask) = problems.Count == 0 ? Hair(image, lab, masks, n, s, options) : (false, double.NaN, null);
        if (hair && hairShare > options.HairWarnShare)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"Hair found in the donor's labia or opening area (about {Math.Max(0.1, hairShare * 100):0.0}% of it). Donors should be hair-free; Var Manager won't clean it, so choose another donor or clean the map first."));

        return new GenitalDonorCheckResult
        {
            Problems = problems,
            Warnings = warnings,
            Width = w,
            Height = h,
            InnerContrast = contrast,
            ContrastAgainstRing = measure.RingReference,
            BandSkinShare = measure.BandSkinShare,
            BandSpread = measure.BandSpread,
            RingSkinShare = skin,
            HairShare = hairShare,
            Hair = hair && hairShare > options.HairWarnShare,
            MismatchedMaps = mismatched,
            Thumbnail = Thumbnail(image, masks, hair && hairShare > options.HairWarnShare ? hairMask : null, n, options.ThumbnailSize),
        };
    }

    /// <summary>The image as 3 sRGB planes at n x n (area-averaged or bilinear, as the masks are resampled).</summary>
    internal static PlanarImage Resize(PlanarImage image, int n)
    {
        var planes = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            var source = image[Math.Min(c, image.Channels - 1)];
            planes[c] = image.Width == n && image.Height == n ? (float[])source.Clone() : MaskResampler.Resample(source, image.Width, image.Height, n, n);
        }
        return PlanarImage.FromPlanes(n, n, planes);
    }

    /// <summary>How the inner islands' contrast was measured (<see cref="InnerContrast"/>).</summary>
    private readonly record struct ContrastMeasure(double Contrast, bool RingReference, double BandSkinShare, double BandSpread);

    /// <summary>
    /// Mean ΔE of the inner islands from a skin reference's mean colour, less the reference's own mean ΔE
    /// from it. The reference is the band 8 to 64 px × s outside the graft; when that band isn't skin
    /// (black or flat paint round the graft, as many genitals maps have: under
    /// <see cref="GenitalDonorCheckOptions.MinBandSkinShare"/> skin-coloured, or its lightness spread under
    /// <see cref="GenitalDonorCheckOptions.MinBandSpread"/>), it is the donor's own ring skin instead:
    /// ring texels outside the opening zone and away from the islands' edges.
    /// </summary>
    private static ContrastMeasure InnerContrast(PlanarImage lab, GenitalMaskSet masks, int n, double s, GenitalDonorCheckOptions options)
    {
        var inner = new bool[n * n];
        var any = false;
        for (var i = 0; i < inner.Length; i++)
        {
            inner[i] = masks.Inner[i] > 0.5f;
            any |= inner[i];
        }
        if (!any)
            return new ContrastMeasure(double.NaN, false, double.NaN, double.NaN);
        var distance = DistanceTransform.Compute(inner, n, n).Distance;
        double lo = options.BandInner * s, hi = options.BandOuter * s;
        var band = new bool[n * n];
        long bandCount = 0, bandSkin = 0;
        for (var i = 0; i < band.Length; i++)
        {
            if (distance[i] < lo || distance[i] > hi || masks.Graft[i] > 0f)
                continue;
            band[i] = true;
            bandCount++;
            if (IsSkin(lab[0][i], lab[1][i], lab[2][i]))
                bandSkin++;
        }
        var bandSkinShare = bandCount == 0 ? double.NaN : bandSkin / (double)bandCount;
        var bandSpread = bandCount == 0 ? double.NaN : LightnessSpread(lab, band);
        var useBand = bandCount > 0 && bandSkinShare >= options.MinBandSkinShare && bandSpread >= options.MinBandSpread;

        var reference = band;
        if (!useBand)
        {
            var gutter = new bool[n * n];
            for (var i = 0; i < gutter.Length; i++)
                gutter[i] = masks.Graft[i] <= 0.5f;
            var edge = DistanceTransform.Compute(gutter, n, n).Distance;
            var margin = options.HairEdgeMargin * s;
            reference = new bool[n * n];
            var count = 0;
            for (var i = 0; i < reference.Length; i++)
            {
                reference[i] = masks.Ring[i] > 0.5f && masks.Opening[i] <= 0f && edge[i] >= margin;
                if (reference[i])
                    count++;
            }
            if (count == 0)
                return new ContrastMeasure(double.NaN, true, bandSkinShare, bandSpread);
        }

        var mean = MeanLab(lab, reference);
        double MeanDe(bool[] where)
        {
            double sum = 0;
            var k = 0;
            for (var i = 0; i < where.Length; i++)
            {
                if (!where[i])
                    continue;
                sum += ColorSpace.DeltaE76(new Lab(lab[0][i], lab[1][i], lab[2][i]), mean);
                k++;
            }
            return k == 0 ? 0 : sum / k;
        }
        return new ContrastMeasure(MeanDe(inner) - MeanDe(reference), !useBand, bandSkinShare, bandSpread);
    }

    private static Lab MeanLab(PlanarImage lab, bool[] where)
    {
        double sl = 0, sa = 0, sb = 0;
        long count = 0;
        for (var i = 0; i < where.Length; i++)
        {
            if (!where[i])
                continue;
            count++;
            sl += lab[0][i];
            sa += lab[1][i];
            sb += lab[2][i];
        }
        return count == 0 ? default : new Lab(sl / count, sa / count, sb / count);
    }

    /// <summary>The standard deviation of L* over the texels (0 for flat paint or black).</summary>
    private static double LightnessSpread(PlanarImage lab, bool[] where)
    {
        double sum = 0, squares = 0;
        long count = 0;
        for (var i = 0; i < where.Length; i++)
        {
            if (!where[i])
                continue;
            double l = lab[0][i];
            sum += l;
            squares += l * l;
            count++;
        }
        if (count == 0)
            return double.NaN;
        var mean = sum / count;
        return Math.Sqrt(Math.Max(0, squares / count - mean * mean));
    }

    /// <summary>The share of ring texels outside the opening zone whose colour is in skin's range.</summary>
    private static double RingSkinShare(PlanarImage lab, GenitalMaskSet masks, int n)
    {
        long total = 0, skin = 0;
        for (var i = 0; i < n * n; i++)
        {
            if (masks.Ring[i] <= 0.5f || masks.Opening[i] > 0f)
                continue;
            total++;
            if (IsSkin(lab[0][i], lab[1][i], lab[2][i]))
                skin++;
        }
        return total == 0 ? double.NaN : skin / (double)total;
    }

    /// <summary>Skin's colour range, wide enough for very pale to very dark skin: warm hue, some chroma, not black or white.</summary>
    internal static bool IsSkin(float l, float a, float b)
    {
        if (l is < 12f or > 97f)
            return false;
        var chroma = MathF.Sqrt(a * a + b * b);
        if (chroma is < 3f or > 65f)
            return false;
        var hue = MathF.Atan2(b, a) * 180f / MathF.PI;
        return hue is >= 0f and <= 100f;
    }

    /// <summary>
    /// The T7-3 detector over the inner islands and the opening zone, leaving out mucosa (by redness, as
    /// T11-8c finds it) and a margin along the islands' edges.
    /// </summary>
    private static (bool Hair, double Share, float[]? Mask) Hair(PlanarImage image, PlanarImage lab, GenitalMaskSet masks, int n, double s, GenitalDonorCheckOptions options)
    {
        var ringA = new List<float>();
        for (var i = 0; i < n * n; i++)
        {
            if (masks.Ring[i] > 0.5f && masks.Opening[i] <= 0f)
                ringA.Add(lab[1][i]);
        }
        ringA.Sort();
        var mucosa = ringA.Count == 0 ? float.PositiveInfinity : ringA[ringA.Count / 2] + (float)options.MucosaRedness;
        var gutter = new bool[n * n];
        for (var i = 0; i < gutter.Length; i++)
            gutter[i] = masks.Graft[i] <= 0.5f;
        var edge = DistanceTransform.Compute(gutter, n, n).Distance;
        var margin = options.HairEdgeMargin * s;

        var island = new float[n * n];
        var search = new float[n * n];
        var exclude = new float[n * n];
        long searched = 0;
        for (var i = 0; i < island.Length; i++)
        {
            island[i] = masks.Graft[i] > 0.5f ? 1f : 0f;
            search[i] = masks.Inner[i] > 0.5f || masks.Opening[i] > 0f ? 1f : 0f;
            exclude[i] = lab[1][i] > mucosa || edge[i] < margin ? 1f : 0f;
            if (search[i] > 0f && island[i] > 0f && exclude[i] == 0f)
                searched++;
        }
        if (searched == 0)
            return (false, double.NaN, null);
        var detection = PubicHairDetector.Detect([new PubicHairTile { Name = "genitals", Diffuse = image, Island = island, Search = search, Exclude = exclude }]);
        var found = detection.Tiles[0].MaskTexels;
        return (found > 0, found / (double)searched, detection.Tiles[0].Mask);
    }

    /// <summary>
    /// The inner islands and the opening zone, each cropped by its mask's bounds and fitted to a square,
    /// side by side; texels outside them dimmed, and hair the detector found tinted amber.
    /// </summary>
    private static PlanarImage Thumbnail(PlanarImage image, GenitalMaskSet masks, float[]? hair, int n, int size)
    {
        var margin = Math.Max(4, n / 128);
        var parts = new List<PlanarImage>();
        foreach (var mask in new[] { masks.Inner, masks.Opening })
        {
            if (Bounds(mask, n, margin) is not { } box)
                continue;
            var crop = new PlanarImage(box.W, box.H, 3);
            for (var y = 0; y < box.H; y++)
            {
                for (var x = 0; x < box.W; x++)
                {
                    var i = (box.Y + y) * n + box.X + x;
                    var keep = masks.Inner[i] > 0f || masks.Opening[i] > 0f ? 1f : Dim;
                    var tint = hair is not null && hair[i] > 0f ? 0.55f : 0f;
                    for (var c = 0; c < 3; c++)
                        crop[c][y * box.W + x] = image[c][i] * keep * (1f - tint) + HairTint[c] * tint;
                }
            }
            parts.Add(Fit(crop, size));
        }
        const int gap = 6;
        var width = Math.Max(size, parts.Count * size + (parts.Count - 1) * gap);
        var thumb = new PlanarImage(width, size, 3);
        for (var c = 0; c < 3; c++)
            Array.Fill(thumb[c], 0.1f);
        var left = 0;
        foreach (var part in parts)
        {
            int ox = left + (size - part.Width) / 2, oy = (size - part.Height) / 2;
            for (var c = 0; c < 3; c++)
            {
                for (var y = 0; y < part.Height; y++)
                    Array.Copy(part[c], y * part.Width, thumb[c], (oy + y) * width + ox, part.Width);
            }
            left += size + gap;
        }
        return thumb;
    }

    /// <summary>The whole map fitted to the thumbnail's height, for a donor whose layout can't be cropped by the masks.</summary>
    private static PlanarImage Whole(PlanarImage image, int size)
    {
        var rgb = PlanarImage.FromPlanes(image.Width, image.Height, Enumerable.Range(0, 3).Select(c => image[Math.Min(c, image.Channels - 1)]).ToArray());
        return Fit(rgb, size);
    }

    private static PlanarImage Fit(PlanarImage crop, int size)
    {
        var scale = Math.Min(size / (double)crop.Width, size / (double)crop.Height);
        int tw = Math.Clamp((int)Math.Round(crop.Width * scale), 1, size), th = Math.Clamp((int)Math.Round(crop.Height * scale), 1, size);
        var planes = new float[3][];
        for (var c = 0; c < 3; c++)
            planes[c] = MaskResampler.Resample(crop[c], crop.Width, crop.Height, tw, th);
        return PlanarImage.FromPlanes(tw, th, planes);
    }

    internal static (int X, int Y, int W, int H)? Bounds(float[] mask, int n, int margin)
    {
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (!(mask[y * n + x] > 0f))
                    continue;
                x0 = Math.Min(x0, x);
                y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x);
                y1 = Math.Max(y1, y);
            }
        }
        if (x1 < 0)
            return null;
        x0 = Math.Max(0, x0 - margin);
        y0 = Math.Max(0, y0 - margin);
        x1 = Math.Min(n - 1, x1 + margin);
        y1 = Math.Min(n - 1, y1 + margin);
        return (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }
}
