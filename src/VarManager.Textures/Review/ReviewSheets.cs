using System.Globalization;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Review;

/// <summary>A named rectangle of a tile, in texels (x, y from the top left), for comparison crops.</summary>
public sealed record ReviewRegion(string Name, int X, int Y, int Width, int Height);

/// <summary>
/// The two sides of a comparison. Give a diffuse pair, a normal pair (as slopes, see
/// <see cref="Normals.NormalMap.Slopes"/>) or both; every image must be the same size.
/// </summary>
public sealed record ComparePair
{
    public PlanarImage? BeforeDiffuse { get; init; }

    public PlanarImage? AfterDiffuse { get; init; }

    public PlanarImage? BeforeSlopes { get; init; }

    public PlanarImage? AfterSlopes { get; init; }
}

/// <summary>
/// The standard review sheets (docs/phase2/SPEC.md section 11): relit preview, before/after
/// comparison with difference heatmaps, and the UV wireframe overlay. The seam strip comes with
/// T6-1. Each returns one 3-plane sRGB image to save as a PNG.
/// </summary>
public static class ReviewSheets
{
    /// <summary>The spec's cap on regions per comparison sheet (each blemish candidate up to 40).</summary>
    public const int MaxRegions = 40;

    /// <summary>Heatmap scale defaults: ΔE 10 is a clearly visible colour change; 10° a clearly visible relief change.</summary>
    public const float DefaultMaxDeltaE = 10f, DefaultMaxAngle = 10f;

    /// <summary>
    /// The relit preview: the normal map lit from the four <see cref="Relight.SheetAzimuths"/> on a
    /// grey surface and, with <paramref name="albedo"/>, a second row lit over the diffuse. Each of
    /// <paramref name="regions"/> adds the same rows for its crop, shown 1:1 or larger, because a
    /// whole 4K tile shrunk to a cell averages pores and strands away.
    /// </summary>
    public static PlanarImage Relit(string title, PlanarImage slopes, PlanarImage? albedo = null, int cellSize = 512, RelightOptions? options = null,
        IReadOnlyList<ReviewRegion>? regions = null)
    {
        options ??= new RelightOptions();
        regions ??= [];
        CheckRegions(regions, slopes.Width, slopes.Height);
        var sheet = new ReviewSheet(title, columns: Relight.SheetAzimuths.Count, cellSize);
        void Rows(string prefix, PlanarImage s, PlanarImage? a)
        {
            foreach (var azimuth in Relight.SheetAzimuths)
                sheet.Add($"{prefix}grey, {Relight.Describe(azimuth)}", Relight.Render(s, azimuth, null, options));
            if (a is not null)
            {
                foreach (var azimuth in Relight.SheetAzimuths)
                    sheet.Add($"{prefix}diffuse, {Relight.Describe(azimuth)}", Relight.Render(s, azimuth, a, options));
            }
        }
        Rows("", slopes, albedo);
        foreach (var r in regions)
        {
            Rows($"{r.Name}: ", SheetImages.Crop(slopes, r.X, r.Y, r.Width, r.Height),
                albedo is null ? null : SheetImages.Crop(albedo, r.X, r.Y, r.Width, r.Height));
        }
        return sheet.Render();
    }

    /// <summary>Refuses more than <see cref="MaxRegions"/> regions, or one that is empty or off the tile.</summary>
    public static void CheckRegions(IReadOnlyList<ReviewRegion> regions, int width, int height)
    {
        if (regions.Count > MaxRegions)
            throw new ArgumentException($"A sheet holds up to {MaxRegions} regions, not {regions.Count}.", nameof(regions));
        foreach (var region in regions)
        {
            if (region.Width <= 0 || region.Height <= 0 || region.X >= width || region.Y >= height || region.X + region.Width <= 0 || region.Y + region.Height <= 0)
                throw new ArgumentException($"Region \"{region.Name}\" ({region.X}, {region.Y}, {region.Width}×{region.Height}) lies outside the {width}×{height} tile.", nameof(regions));
        }
    }

    /// <summary>
    /// The comparison sheet: one row per region (the whole tile when <paramref name="regions"/> is
    /// empty), with before, after and a ΔE heatmap for the diffuse, and before, after (relit from the
    /// top left on grey) and an angle heatmap for the normal map.
    /// </summary>
    public static PlanarImage Compare(string title, ComparePair pair, IReadOnlyList<ReviewRegion>? regions = null, int cellSize = 512,
        float maxDeltaE = DefaultMaxDeltaE, float maxAngle = DefaultMaxAngle, RelightOptions? options = null)
    {
        var hasDiffuse = pair.BeforeDiffuse is not null && pair.AfterDiffuse is not null;
        var hasNormal = pair.BeforeSlopes is not null && pair.AfterSlopes is not null;
        if (!hasDiffuse && !hasNormal)
            throw new ArgumentException("A comparison needs a before and after diffuse, a before and after normal map, or both.", nameof(pair));
        var size = (hasDiffuse ? pair.BeforeDiffuse : pair.BeforeSlopes)!;
        foreach (var image in new[] { pair.BeforeDiffuse, pair.AfterDiffuse, pair.BeforeSlopes, pair.AfterSlopes })
        {
            if (image is not null && !image.SameSize(size))
                throw new ArgumentException($"The compared images differ in size ({image.Width}×{image.Height} and {size.Width}×{size.Height}).", nameof(pair));
        }
        regions = regions is { Count: > 0 } ? regions : [new ReviewRegion("whole tile", 0, 0, size.Width, size.Height)];
        int w = size.Width, h = size.Height;
        CheckRegions(regions, w, h);
        var deltaE = hasDiffuse ? Heatmap.DeltaE(pair.BeforeDiffuse!, pair.AfterDiffuse!) : null;
        var angle = hasNormal ? Heatmap.AngleDegrees(pair.BeforeSlopes!, pair.AfterSlopes!) : null;
        var sheet = new ReviewSheet(title, columns: (hasDiffuse ? 3 : 0) + (hasNormal ? 3 : 0), cellSize);
        foreach (var region in regions)
        {
            var (x, y, rw, rh) = (region.X, region.Y, region.Width, region.Height);
            if (hasDiffuse)
            {
                var values = SheetImages.Crop(deltaE!, w, h, x, y, rw, rh);
                sheet.Add($"{region.Name}: diffuse before", SheetImages.Crop(pair.BeforeDiffuse!, x, y, rw, rh));
                sheet.Add("diffuse after", SheetImages.Crop(pair.AfterDiffuse!, x, y, rw, rh));
                sheet.Add(HeatLabel("ΔE", values, maxDeltaE, ""), Heatmap.Colorize(values, CropWidth(w, x, rw), values.Length / CropWidth(w, x, rw), maxDeltaE));
            }
            if (hasNormal)
            {
                var values = SheetImages.Crop(angle!, w, h, x, y, rw, rh);
                var label = hasDiffuse ? "normal before" : $"{region.Name}: normal before";
                sheet.Add($"{label} (relit)", Relight.Render(SheetImages.Crop(pair.BeforeSlopes!, x, y, rw, rh), Relight.CompareAzimuth, null, options));
                sheet.Add("normal after (relit)", Relight.Render(SheetImages.Crop(pair.AfterSlopes!, x, y, rw, rh), Relight.CompareAzimuth, null, options));
                sheet.Add(HeatLabel("angle", values, maxAngle, "°"), Heatmap.Colorize(values, CropWidth(w, x, rw), values.Length / CropWidth(w, x, rw), maxAngle));
            }
        }
        return sheet.Render();
    }

    /// <summary>
    /// The UV wireframe overlay: the tile, and the tile with <paramref name="segments"/> drawn over
    /// it in cyan. Lines are drawn at the size the tile is shown, so they stay one pixel wide and sharp.
    /// </summary>
    public static PlanarImage UvOverlay(string title, PlanarImage image, IReadOnlyList<UvSegment> segments, int cellSize = 512)
    {
        var shown = SheetImages.Fit(image, cellSize, cellSize);
        var sheet = new ReviewSheet(title, columns: 2, cellSize);
        sheet.Add("tile", shown);
        sheet.Add($"UV wireframe ({segments.Count} lines)", UvWireframe.Overlay(shown, segments, (0f, 1f, 1f), opacity: 0.9f));
        return sheet.Render();
    }

    private static int CropWidth(int width, int x, int cropWidth)
    {
        var x0 = Math.Clamp(x, 0, width - 1);
        return Math.Clamp(cropWidth - (x0 - x), 1, width - x0);
    }

    private static string HeatLabel(string what, float[] values, float max, string unit)
    {
        double sum = 0;
        var peak = 0f;
        foreach (var v in values)
        {
            sum += v;
            peak = Math.Max(peak, v);
        }
        return string.Create(CultureInfo.InvariantCulture,
            $"{what} 0→{max:0.#}{unit}: mean {sum / values.Length:0.00}{unit}, max {peak:0.0}{unit}");
    }
}
