using System.Globalization;
using System.Text;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Genitals;

/// <summary>
/// The tuning of <see cref="GenitalMaskBuilder"/> (docs/phase2/T11-8-genitals-tile.md 3.1). Pixel
/// sizes marked "× s" are given at 4096 px and scaled by the template's size / 4096; the others are
/// in template pixels (they follow the template's line drawing, not the tile).
/// </summary>
public sealed record GenitalMaskOptions
{
    public static readonly GenitalMaskOptions Default = new();

    /// <summary>A template pixel darker than this (0..1 luminance, opaque) is a wire line.</summary>
    public double WireThreshold { get; init; } = 0.75;

    /// <summary>Wire lines are thickened by this radius (template px) to close small gaps before the fill.</summary>
    public double GapRadius { get; init; } = 1.5;

    /// <summary>
    /// An enclosed cell is a hole in the mesh (the vulva opening of the outer ring), not a face, when it
    /// touches at least this many other cells…
    /// </summary>
    public int HoleMinNeighbours { get; init; } = 10;

    /// <summary>…and is at least this many times larger than the median of those cells…</summary>
    public double HoleAreaRatio { get; init; } = 6;

    /// <summary>…and at least this large (px² × s²). Long thin faces at a pole are smaller.</summary>
    public double HoleMinArea { get; init; } = 2000;

    /// <summary>Islands smaller than this (px² × s²) are dropped as specks.</summary>
    public double MinIslandArea { get; init; } = 400;

    /// <summary>An island whose mean ΔE (genitalsD vs torsoD) is above this is an inner island.</summary>
    public double InnerDeltaE { get; init; } = 10;

    /// <summary>A ring pixel whose ΔE (genitalsD vs torsoD) is above this belongs to the opening zone.</summary>
    public double OpeningDeltaE { get; init; } = 6;

    /// <summary>Changed specks smaller than this (px² × s²) are dropped before the zone is closed (JPEG noise).</summary>
    public double OpeningMinSpeck { get; init; } = 64;

    /// <summary>The changed pixels are closed with this radius (px × s).</summary>
    public double OpeningClose { get; init; } = 8;

    /// <summary>Ring pixels this close (px × s) to the ring's inner border (its holes) join the zone.</summary>
    public double InnerBorder { get; init; } = 24;

    /// <summary>The zone is dilated by this (px × s).</summary>
    public double OpeningDilate { get; init; } = 24;

    /// <summary>The zone's outer edge ramps from 0 to 1 over this (px × s), inside the dilated zone.</summary>
    public double OpeningFeather { get; init; } = 12;

    /// <summary>The options as one stable line (cache keys, reports).</summary>
    public string Signature => string.Create(CultureInfo.InvariantCulture,
        $"wire={WireThreshold:R};gap={GapRadius:R};holeN={HoleMinNeighbours};holeR={HoleAreaRatio:R};holeA={HoleMinArea:R};minIsland={MinIslandArea:R};" +
        $"inner={InnerDeltaE:R};opening={OpeningDeltaE:R};speck={OpeningMinSpeck:R};close={OpeningClose:R};border={InnerBorder:R};" +
        $"dilate={OpeningDilate:R};feather={OpeningFeather:R}");

    public void Validate()
    {
        static void Check(bool ok, string message)
        {
            if (!ok)
                throw new ArgumentException(message);
        }
        Check(WireThreshold is > 0 and < 1, $"wireThreshold {WireThreshold} must be between 0 and 1.");
        Check(GapRadius is >= 0 and <= 8, $"gapRadius {GapRadius} must be 0 to 8.");
        Check(HoleMinNeighbours >= 3, $"holeMinNeighbours {HoleMinNeighbours} must be 3 or more.");
        Check(HoleAreaRatio >= 1, $"holeAreaRatio {HoleAreaRatio} must be 1 or more.");
        Check(HoleMinArea >= 0, $"holeMinArea {HoleMinArea} can't be negative.");
        Check(MinIslandArea >= 0, $"minIslandArea {MinIslandArea} can't be negative.");
        Check(InnerDeltaE > 0, $"innerDeltaE {InnerDeltaE} must be above 0.");
        Check(OpeningDeltaE > 0, $"openingDeltaE {OpeningDeltaE} must be above 0.");
        Check(OpeningMinSpeck >= 0, $"openingMinSpeck {OpeningMinSpeck} can't be negative.");
        Check(OpeningClose is >= 0 and <= 128, $"openingClose {OpeningClose} must be 0 to 128.");
        Check(InnerBorder is >= 0 and <= 256, $"innerBorder {InnerBorder} must be 0 to 256.");
        Check(OpeningDilate is >= 0 and <= 256, $"openingDilate {OpeningDilate} must be 0 to 256.");
        Check(OpeningFeather is >= 0 and <= 256, $"openingFeather {OpeningFeather} must be 0 to 256.");
    }
}

/// <summary>One graft island of the template: its texel count, bounds, mean ΔE and kind.</summary>
public sealed record GenitalIsland(int Area, int X0, int Y0, int X1, int Y1, double MeanDeltaE, bool Inner);

/// <summary>
/// The genitals tile's three masks (docs/phase2/T11-8-genitals-tile.md 3.1) at one resolution, each a
/// plane of 0..1 values, row-major:
/// <list type="bullet">
/// <item><see cref="Graft"/>: every graft island.</item>
/// <item><see cref="Inner"/>: the inner islands (labia, clitoral hood, canal), painted over the torso layout.</item>
/// <item><see cref="Ring"/>: the outer ring, the graft islands that lie on the torso layout.</item>
/// <item><see cref="Opening"/>: the opening zone around the vulva and anus, feathered on its outer edge.
/// Above 0 is the dilated zone; outside it the genitals tile is the torso.</item>
/// </list>
/// Built at the template's own size (4096 for VaM's) and resampled for other resolutions by area
/// averaging, so a resampled mask's edge texels hold fractions.
/// </summary>
public sealed class GenitalMaskSet
{
    public GenitalMaskSet(int resolution, float[] graft, float[] inner, float[] ring, float[] opening, IReadOnlyList<GenitalIsland> islands, int holes)
    {
        var n = checked(resolution * resolution);
        if (graft.Length != n || inner.Length != n || ring.Length != n || opening.Length != n)
            throw new ArgumentException($"Each mask must hold {resolution}x{resolution} values.");
        Resolution = resolution;
        Graft = graft;
        Inner = inner;
        Ring = ring;
        Opening = opening;
        Islands = islands;
        Holes = holes;
    }

    public int Resolution { get; }

    public float[] Graft { get; }

    public float[] Inner { get; }

    public float[] Ring { get; }

    public float[] Opening { get; }

    /// <summary>The islands, in scan order, with bounds in the build resolution's pixels (the template's).</summary>
    public IReadOnlyList<GenitalIsland> Islands { get; }

    /// <summary>The mesh holes found inside the islands (the vulva opening of the ring).</summary>
    public int Holes { get; }

    public int InnerIslandCount => Islands.Count(i => i.Inner);

    /// <summary>The masks at another resolution: area-averaged down (or sampled bilinearly up).</summary>
    public GenitalMaskSet Resample(int resolution)
    {
        if (resolution == Resolution)
            return this;
        return new GenitalMaskSet(resolution,
            MaskResampler.Resample(Graft, Resolution, resolution),
            MaskResampler.Resample(Inner, Resolution, resolution),
            MaskResampler.Resample(Ring, Resolution, resolution),
            MaskResampler.Resample(Opening, Resolution, resolution),
            Islands, Holes);
    }

    /// <summary>A plain-text summary: islands, kinds and mean ΔE, and the zone's size.</summary>
    public string Report(GenitalMaskOptions options)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"genital masks at {Resolution} px");
        text.AppendLine(CultureInfo.InvariantCulture, $"islands: {Islands.Count} ({InnerIslandCount} inner, {Islands.Count - InnerIslandCount} ring); mesh holes: {Holes}");
        for (var i = 0; i < Islands.Count; i++)
        {
            var island = Islands[i];
            text.AppendLine(CultureInfo.InvariantCulture,
                $"  island {i + 1}: {(island.Inner ? "inner" : "ring ")} area {island.Area} px, box {island.X0},{island.Y0}-{island.X1},{island.Y1}, mean dE {island.MeanDeltaE:0.00}");
        }
        double zone = 0, full = 0;
        foreach (var v in Opening)
        {
            zone += v > 0 ? 1 : 0;
            full += v >= 1 ? 1 : 0;
        }
        text.AppendLine(CultureInfo.InvariantCulture, $"opening zone: {zone:0} px ({full:0} at full strength)");
        text.AppendLine("options: " + options.Signature);
        return text.ToString();
    }
}

/// <summary>
/// Builds the genitals tile's masks (docs/phase2/T11-8-genitals-tile.md 3.1) from VaM's genitals UV
/// template (<c>G2F GENS (defaultmat).png</c>) and VaM's <c>FemaleBase</c> torso and genitals diffuse maps.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><b>Graft islands.</b> Wire lines are the template's dark opaque pixels, thickened by
/// <see cref="GenitalMaskOptions.GapRadius"/>. The cells between them are labelled; cells reached from
/// the border are outside. An enclosed cell much larger than the cells around it is a hole in the
/// mesh (the ring's vulva opening), not a face, and stays outside too. Everything else, eroded back
/// by the thickening, is graft, split into 8-connected islands.</item>
/// <item><b>Inner vs ring.</b> An island whose mean CIE76 ΔE between genitalsD and torsoD is above
/// <see cref="GenitalMaskOptions.InnerDeltaE"/> is inner (painted over the torso layout), the rest is ring.</item>
/// <item><b>Opening zone.</b> Ring pixels with ΔE above <see cref="GenitalMaskOptions.OpeningDeltaE"/>
/// (specks dropped), plus the ring's band along its holes (the inner border, where the ring meets the
/// inner islands on the mesh), plus those holes; closed, hole-filled, dilated, kept off the inner
/// islands, and feathered inward from its outer edge.</item>
/// </list>
/// Deterministic: no randomness, parallel loops only write their own texels, ties go the same way.
/// </remarks>
public static class GenitalMaskBuilder
{
    /// <summary>The resolution the radii are given at.</summary>
    public const int ReferenceResolution = 4096;

    /// <summary>
    /// Builds the masks at the template's size. The maps are resampled to it when their size differs.
    /// </summary>
    public static GenitalMaskSet Build(PlanarImage template, PlanarImage torso, PlanarImage genitals, GenitalMaskOptions? options = null)
    {
        options ??= GenitalMaskOptions.Default;
        options.Validate();
        if (template.Width != template.Height)
            throw new ArgumentException($"The template is {template.Width}x{template.Height}; it must be square.");
        if (torso.Channels < 3 || genitals.Channels < 3)
            throw new ArgumentException("torsoD and genitalsD must be colour images.");
        var n = template.Width;
        var s = n / (double)ReferenceResolution;

        var (graft, holeMask, holes) = GraftFromTemplate(template, options, s);
        var islands = Morphology.Label(graft, n, n);

        var torsoLab = ColorSpace.SrgbToLab(Fit(torso, n));
        var genitalsLab = ColorSpace.SrgbToLab(Fit(genitals, n));
        var deltaE = new float[n * n];
        Parallel.For(0, n, y =>
        {
            for (var i = y * n; i < (y + 1) * n; i++)
            {
                float dl = torsoLab[0][i] - genitalsLab[0][i], da = torsoLab[1][i] - genitalsLab[1][i], db = torsoLab[2][i] - genitalsLab[2][i];
                deltaE[i] = MathF.Sqrt(dl * dl + da * da + db * db);
            }
        });

        // Per island: area, bounds, mean ΔE (in scan order, so the list is the same every run).
        var count = islands.Count;
        var sum = new double[count + 1];
        int[] x0 = Enumerable.Repeat(int.MaxValue, count + 1).ToArray(), y0 = (int[])x0.Clone();
        int[] x1 = new int[count + 1], y1 = new int[count + 1];
        for (var i = 0; i < n * n; i++)
        {
            var label = islands.Labels[i];
            if (label == 0)
                continue;
            sum[label] += deltaE[i];
            int x = i % n, y = i / n;
            x0[label] = Math.Min(x0[label], x);
            y0[label] = Math.Min(y0[label], y);
            x1[label] = Math.Max(x1[label], x);
            y1[label] = Math.Max(y1[label], y);
        }
        var list = new List<GenitalIsland>();
        var inner = new bool[count + 1];
        for (var label = 1; label <= count; label++)
        {
            var mean = sum[label] / islands.Sizes[label];
            inner[label] = mean > options.InnerDeltaE;
            list.Add(new GenitalIsland(islands.Sizes[label], x0[label], y0[label], x1[label], y1[label], mean, inner[label]));
        }

        var innerMask = new float[n * n];
        var ringMask = new float[n * n];
        for (var i = 0; i < n * n; i++)
        {
            var label = islands.Labels[i];
            if (label == 0)
                continue;
            if (inner[label])
                innerMask[i] = 1f;
            else
                ringMask[i] = 1f;
        }

        var opening = OpeningZone(ringMask, innerMask, holeMask, deltaE, n, s, options);
        var graftMask = new float[n * n];
        for (var i = 0; i < graftMask.Length; i++)
            graftMask[i] = islands.Labels[i] != 0 ? 1f : 0f;
        return new GenitalMaskSet(n, graftMask, innerMask, ringMask, opening, list, holes);
    }

    /// <summary>
    /// The graft (0/1, specks dropped), the mesh holes inside it (0/1), and how many holes were found.
    /// </summary>
    internal static (float[] Graft, bool[] Holes, int HoleCount) GraftFromTemplate(PlanarImage template, GenitalMaskOptions options, double s)
    {
        var n = template.Width;
        var wire = new float[n * n];
        var alpha = template.Channels is 2 or 4 ? template[template.Channels - 1] : null;
        Parallel.For(0, n, y =>
        {
            for (var i = y * n; i < (y + 1) * n; i++)
            {
                if (alpha is not null && alpha[i] < 0.5f)
                    continue;
                var lum = template.Channels >= 3
                    ? 0.2126f * template[0][i] + 0.7152f * template[1][i] + 0.0722f * template[2][i]
                    : template[0][i];
                if (lum < options.WireThreshold)
                    wire[i] = 1f;
            }
        });
        var thick = options.GapRadius > 0 ? Morphology.Dilate(wire, n, n, (float)options.GapRadius) : wire;

        // Cells: the 4-connected regions between the (thickened) lines.
        var open = new float[n * n];
        for (var i = 0; i < open.Length; i++)
            open[i] = 1f - thick[i];
        var cells = Morphology.Label(open, n, n, eightConnected: false);
        var outside = new bool[cells.Count + 1];
        for (var x = 0; x < n; x++)
        {
            outside[cells.Labels[x]] = true;
            outside[cells.Labels[(n - 1) * n + x]] = true;
        }
        for (var y = 0; y < n; y++)
        {
            outside[cells.Labels[y * n]] = true;
            outside[cells.Labels[y * n + n - 1]] = true;
        }
        outside[0] = false;

        var hole = FindHoles(cells, outside, thick, n, options, options.HoleMinArea * s * s);
        var holeCount = hole.Count(h => h);

        var graft = new float[n * n];
        var holes = new bool[n * n];
        for (var i = 0; i < graft.Length; i++)
        {
            var label = cells.Labels[i];
            if (label == 0)
                graft[i] = 1f; // a line
            else if (hole[label])
                holes[i] = true;
            else if (!outside[label])
                graft[i] = 1f;
        }
        // Lines next to the outside or a hole were thickened outward; take that back.
        if (options.GapRadius > 0)
            graft = Morphology.Erode(graft, n, n, (float)options.GapRadius);

        // Drop specks (stray marks on the template).
        var minArea = options.MinIslandArea * s * s;
        var islands = Morphology.Label(graft, n, n);
        for (var i = 0; i < graft.Length; i++)
        {
            var label = islands.Labels[i];
            if (label != 0 && islands.Sizes[label] < minArea)
                graft[i] = 0f;
        }
        return (graft, holes, holeCount);
    }

    /// <summary>
    /// Marks the enclosed cells that are holes in the mesh: a cell touching many others across the
    /// lines and far larger than their median. A face is a quad or triangle; the opening of the ring
    /// is one large cell lined by the many small faces around the vulva.
    /// </summary>
    private static bool[] FindHoles(Components cells, bool[] outside, float[] lines, int n, GenitalMaskOptions options, double minArea)
    {
        var count = cells.Count;
        var reach = (int)Math.Ceiling(options.GapRadius) + 2;
        var pairs = new HashSet<long>();
        int[] dxs = [1, -1, 0, 0, 1, 1, -1, -1], dys = [0, 0, 1, -1, 1, -1, 1, -1];
        var found = new int[8];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (lines[y * n + x] < 0.5f)
                    continue;
                var k = 0;
                for (var d = 0; d < 8; d++)
                {
                    for (var step = 1; step <= reach; step++)
                    {
                        int px = x + dxs[d] * step, py = y + dys[d] * step;
                        if (px < 0 || py < 0 || px >= n || py >= n)
                            break;
                        var label = cells.Labels[py * n + px];
                        if (label == 0)
                            continue;
                        if (!outside[label])
                            found[k++] = label;
                        break;
                    }
                }
                for (var a = 0; a < k; a++)
                {
                    for (var b = 0; b < k; b++)
                    {
                        if (found[a] < found[b])
                            pairs.Add(((long)found[a] << 32) | (uint)found[b]);
                    }
                }
            }
        }

        var neighbours = new List<int>[count + 1];
        foreach (var pair in pairs)
        {
            int a = (int)(pair >> 32), b = (int)(pair & 0xffffffff);
            (neighbours[a] ??= []).Add(b);
            (neighbours[b] ??= []).Add(a);
        }
        var hole = new bool[count + 1];
        for (var label = 1; label <= count; label++)
        {
            if (outside[label] || cells.Sizes[label] < minArea || neighbours[label] is not { } around || around.Count < options.HoleMinNeighbours)
                continue;
            var areas = around.Select(l => cells.Sizes[l]).Order().ToList();
            var median = areas.Count % 2 == 1 ? areas[areas.Count / 2] : (areas[areas.Count / 2 - 1] + areas[areas.Count / 2]) / 2.0;
            if (cells.Sizes[label] >= options.HoleAreaRatio * Math.Max(median, 1))
                hole[label] = true;
        }
        return hole;
    }

    /// <summary>The opening zone (3.1 step 3): changed ring pixels plus the ring's inner border, closed, filled, dilated, feathered.</summary>
    private static float[] OpeningZone(float[] ring, float[] inner, bool[] holes, float[] deltaE, int n, double s, GenitalMaskOptions options)
    {
        var changed = new float[n * n];
        for (var i = 0; i < changed.Length; i++)
        {
            if (ring[i] > 0.5f && deltaE[i] > options.OpeningDeltaE)
                changed[i] = 1f;
        }
        var minSpeck = options.OpeningMinSpeck * s * s;
        if (minSpeck > 0)
        {
            var specks = Morphology.Label(changed, n, n);
            for (var i = 0; i < changed.Length; i++)
            {
                var label = specks.Labels[i];
                if (label != 0 && specks.Sizes[label] < minSpeck)
                    changed[i] = 0f;
            }
        }

        // The ring's inner border: its pixels near a hole it encloses, and the hole itself.
        var ringFilled = Morphology.FillHoles(ring, n, n);
        var ringHoles = new bool[n * n];
        var anyHole = false;
        for (var i = 0; i < ringHoles.Length; i++)
        {
            if (holes[i] && ringFilled[i] > 0.5f && ring[i] <= 0.5f)
            {
                ringHoles[i] = true;
                anyHole = true;
            }
        }
        var zone = changed;
        if (anyHole)
        {
            // The zone lives on the ring island(s) around the vulva opening (with the anus, the fan from
            // mons to perineum); a stray difference on another ring island (the hip-crease patches) isn't
            // an opening.
            var pieces = Morphology.Label(ringFilled, n, n);
            var withHole = new bool[pieces.Count + 1];
            for (var i = 0; i < ringHoles.Length; i++)
            {
                if (ringHoles[i])
                    withHole[pieces.Labels[i]] = true;
            }
            for (var i = 0; i < zone.Length; i++)
            {
                if (!withHole[pieces.Labels[i]])
                    zone[i] = 0f;
            }

            var border = options.InnerBorder * s;
            var distance = DistanceTransform.Compute(ringHoles, n, n).Distance;
            for (var i = 0; i < zone.Length; i++)
            {
                if (ringHoles[i] || (ring[i] > 0.5f && distance[i] <= border))
                    zone[i] = 1f;
            }
        }

        var close = (float)(options.OpeningClose * s);
        if (close > 0)
            zone = Morphology.Close(zone, n, n, close);
        zone = Morphology.FillHoles(zone, n, n);
        var dilate = (float)(options.OpeningDilate * s);
        if (dilate > 0)
            zone = Morphology.Dilate(zone, n, n, dilate);
        for (var i = 0; i < zone.Length; i++)
        {
            if (inner[i] > 0.5f)
                zone[i] = 0f;
        }

        var feather = options.OpeningFeather * s;
        if (feather <= 1)
            return zone;
        // Distance (in px) from each zone pixel to the nearest pixel outside it: 1 on the edge.
        var outsideZone = new bool[n * n];
        for (var i = 0; i < outsideZone.Length; i++)
            outsideZone[i] = zone[i] <= 0.5f;
        var inward = DistanceTransform.Compute(outsideZone, n, n).Distance;
        var result = new float[n * n];
        for (var i = 0; i < result.Length; i++)
        {
            if (!outsideZone[i])
                result[i] = (float)Math.Min(1.0, inward[i] / feather);
        }
        return result;
    }

    /// <summary>The image at n x n: itself, area-averaged down, or sampled bilinearly.</summary>
    private static PlanarImage Fit(PlanarImage image, int n)
    {
        if (image.Width == n && image.Height == n)
            return image;
        var planes = new float[Math.Min(3, image.Channels)][];
        for (var c = 0; c < planes.Length; c++)
            planes[c] = MaskResampler.Resample(image[c], image.Width, image.Height, n, n);
        return PlanarImage.FromPlanes(n, n, planes);
    }
}

/// <summary>Resampling of mask planes between resolutions: whole-factor area averages, else bilinear.</summary>
public static class MaskResampler
{
    public static float[] Resample(float[] plane, int from, int to) => Resample(plane, from, from, to, to);

    public static float[] Resample(float[] plane, int fromWidth, int fromHeight, int toWidth, int toHeight)
    {
        if (fromWidth == toWidth && fromHeight == toHeight)
            return (float[])plane.Clone();
        if (fromWidth % toWidth == 0 && fromHeight % toHeight == 0 && fromWidth / toWidth == fromHeight / toHeight)
            return SheetImages.Shrink(PlanarImage.FromPlanes(fromWidth, fromHeight, plane), fromWidth / toWidth)[0];

        var result = new float[toWidth * toHeight];
        double sx = fromWidth / (double)toWidth, sy = fromHeight / (double)toHeight;
        Parallel.For(0, toHeight, y =>
        {
            var fy = Math.Clamp((y + 0.5) * sy - 0.5, 0, fromHeight - 1);
            var y0 = (int)fy;
            var y1 = Math.Min(y0 + 1, fromHeight - 1);
            var wy = fy - y0;
            for (var x = 0; x < toWidth; x++)
            {
                var fx = Math.Clamp((x + 0.5) * sx - 0.5, 0, fromWidth - 1);
                var x0 = (int)fx;
                var x1 = Math.Min(x0 + 1, fromWidth - 1);
                var wx = fx - x0;
                var top = plane[y0 * fromWidth + x0] * (1 - wx) + plane[y0 * fromWidth + x1] * wx;
                var bottom = plane[y1 * fromWidth + x0] * (1 - wx) + plane[y1 * fromWidth + x1] * wx;
                result[y * toWidth + x] = (float)(top * (1 - wy) + bottom * wy);
            }
        });
        return result;
    }
}
