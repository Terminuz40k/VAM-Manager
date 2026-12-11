using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Swatch;

/// <summary>
/// The part of the face tile a swatch shows (T13-6): the eyes, nose and mouth, found at run time on the
/// face tile's UV layout from the figure and UV set .dsf files (never from values in source, texture rule 7).
/// </summary>
/// <remarks>
/// The features are the <c>face_features</c> region mask (region-masks.json: lips, nostrils, the eye
/// openings and the brow search areas), generated on the face tile. Their extent is taken between the
/// <see cref="TrimFraction"/> and 1 − <see cref="TrimFraction"/> quantiles of the mask's texels along each
/// axis, so a small feature island the UV set puts elsewhere on the tile doesn't stretch it. The extent is
/// then grown by <c>margin</c> (a fraction of its larger side) on every side and made square around its
/// centre, shifted to stay on the tile.
/// </remarks>
public static class SwatchRegion
{
    /// <summary>The region mask the features are taken from.</summary>
    public const string FeatureMask = "face_features";

    /// <summary>The resolution the mask is generated at: the extent needs no more.</summary>
    public const int MaskResolution = 512;

    /// <summary>Default margin around the features, as a fraction of their larger side.</summary>
    public const double DefaultMargin = 0.04;

    /// <summary>Share of the mask's texels left out at each end of each axis.</summary>
    public const double TrimFraction = 0.005;

    /// <summary>The face tile.</summary>
    public static VamTile FaceTile => VamTileTable.Default["face"];

    /// <summary>The swatch region from the figure and UV set; <paramref name="cacheFolder"/> (app data) caches the UV map and mask.</summary>
    public static PreviewRect FromUvLayout(UvMapSource source, string? cacheFolder, double margin = DefaultMargin, MaskRuleSet? rules = null)
    {
        var tile = FaceTile;
        var maps = cacheFolder is null
            ? UvTileMapBuilder.Build(source.Geometry, source.UvSet, tile, MaskResolution)
            : new UvMapCache(cacheFolder).GetOrBuild(source, tile, MaskResolution);
        var mask = cacheFolder is null
            ? new RegionMaskGenerator(source.Geometry, rules).Generate(maps, FeatureMask)
            : new RegionMaskCache(cacheFolder).GetOrGenerate(source, tile, maps, FeatureMask, rules);
        return FromMask(mask[0], maps.Resolution, margin);
    }

    /// <summary>The swatch region from a feature mask (one plane, <paramref name="resolution"/> square).</summary>
    public static PreviewRect FromMask(float[] mask, int resolution, double margin = DefaultMargin)
    {
        if (mask.Length != resolution * resolution)
            throw new ArgumentException("The mask isn't resolution × resolution.", nameof(mask));
        if (margin is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(margin), margin, "The margin is a fraction of the features' size, 0 to 1.");
        var columns = new long[resolution];
        var rows = new long[resolution];
        long total = 0;
        for (var y = 0; y < resolution; y++)
        {
            for (var x = 0; x < resolution; x++)
            {
                if (mask[y * resolution + x] < 0.5f)
                    continue;
                columns[x]++;
                rows[y]++;
                total++;
            }
        }
        if (total == 0)
            throw new InvalidOperationException($"The {FeatureMask} mask is empty on the face tile, so the swatch has no eyes, nose or mouth to show.");
        var (x0, x1) = Extent(columns, total);
        var (y0, y1) = Extent(rows, total);
        return Square(x0 / (double)resolution, y0 / (double)resolution, (x1 + 1) / (double)resolution, (y1 + 1) / (double)resolution, margin);
    }

    /// <summary>A square region holding the box (fractions) grown by <paramref name="margin"/> of its larger side, kept on the tile.</summary>
    public static PreviewRect Square(double left, double top, double right, double bottom, double margin)
    {
        var side = Math.Max(right - left, bottom - top);
        side = Math.Min(1, side * (1 + 2 * margin));
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        var x = Math.Clamp(cx - side / 2, 0, 1 - side);
        var y = Math.Clamp(cy - side / 2, 0, 1 - side);
        return new PreviewRect(x, y, side, side);
    }

    /// <summary>"x,y,w,h" (fractions of the tile, invariant culture), as job.json's <c>region</c> holds it.</summary>
    public static PreviewRect Parse(string text)
    {
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        var values = new double[4];
        if (parts.Length != 4 || parts.Where((p, i) => !double.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i])).Any())
            throw new FormatException($"region \"{text}\" should be x,y,width,height as fractions of the tile, for example 0.3,0.2,0.4,0.4.");
        var (x, y, w, h) = (values[0], values[1], values[2], values[3]);
        if (w <= 0 || h <= 0 || x < 0 || y < 0 || x + w > 1 + 1e-9 || y + h > 1 + 1e-9)
            throw new FormatException($"region \"{text}\" isn't inside the tile (each value 0 to 1, x + width and y + height at most 1).");
        return new PreviewRect(x, y, w, h);
    }

    /// <summary>The rectangle as <see cref="Parse"/> reads it.</summary>
    public static string Format(PreviewRect rect) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{rect.X:0.######},{rect.Y:0.######},{rect.Width:0.######},{rect.Height:0.######}");

    /// <summary>The first and last index between the trim quantiles of a histogram.</summary>
    private static (int First, int Last) Extent(long[] histogram, long total)
    {
        var cut = (long)Math.Floor(total * TrimFraction);
        long sum = 0;
        int first = 0, last = histogram.Length - 1;
        for (var i = 0; i < histogram.Length; i++)
        {
            sum += histogram[i];
            if (sum > cut)
            {
                first = i;
                break;
            }
        }
        sum = 0;
        for (var i = histogram.Length - 1; i >= 0; i--)
        {
            sum += histogram[i];
            if (sum > cut)
            {
                last = i;
                break;
            }
        }
        return (first, Math.Max(first, last));
    }
}
