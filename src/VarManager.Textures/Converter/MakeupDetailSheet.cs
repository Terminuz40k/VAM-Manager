using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Converter;

/// <summary>
/// The review sheet of a make-up detail map (T11-14): the plain face, the make-up face, the alpha, the
/// layer over a checkerboard and over the plain face, the ΔE between that and the make-up face, then
/// 4× close-ups at the alpha edge of the largest make-up areas (make-up face, layer over the plain face,
/// alpha, layer over the checkerboard), where a halo would show.
/// </summary>
public static class MakeupDetailSheet
{
    private const int Columns = 4, Cell = 512, Zoom = 4, MaxCrops = 3;

    /// <summary>The ΔE the heat map shows as its brightest colour.</summary>
    public const float HeatMax = 10f;

    public static PlanarImage Render(string title, PlanarImage plain, PlanarImage makeup, PlanarImage detail, bool[] region)
    {
        int w = plain.Width, h = plain.Height;
        var alpha = PlanarImage.FromPlanes(w, h, detail[3]);
        var over = MakeupDetail.Composite(detail, plain);
        var checker = MakeupDetail.Composite(detail, Checkerboard(w, h, Math.Max(4, w / 128)));
        var heat = Heatmap.DeltaE(over, makeup);
        for (var i = 0; i < heat.Length; i++)
        {
            if (!region[i])
                heat[i] = 0f;
        }

        var sheet = new ReviewSheet(title, Columns, Cell);
        sheet.Add("plain face (converted)", plain);
        sheet.Add("make-up face (converted)", makeup);
        sheet.Add("detail map alpha", alpha);
        sheet.Add("detail map over a checkerboard", checker);
        sheet.Add("detail map over the plain face", over);
        sheet.Add($"dE: that vs the make-up face (0 to {HeatMax:0})", Heatmap.Colorize(heat, w, h, HeatMax));
        sheet.AddEmpty();
        sheet.AddEmpty();

        var size = Cell / Zoom;
        foreach (var (x, y) in EdgePoints(detail[3], w, h))
        {
            int x0 = Math.Clamp(x - size / 2, 0, Math.Max(0, w - size)), y0 = Math.Clamp(y - size / 2, 0, Math.Max(0, h - size));
            int cw = Math.Min(size, w), ch = Math.Min(size, h);
            var at = $"({x0},{y0}) {Zoom}x";
            sheet.Add($"make-up face {at}", SheetImages.Enlarge(SheetImages.Crop(makeup, x0, y0, cw, ch), Zoom));
            sheet.Add($"over the plain face {at}", SheetImages.Enlarge(SheetImages.Crop(over, x0, y0, cw, ch), Zoom));
            sheet.Add($"alpha {at}", SheetImages.Enlarge(SheetImages.Crop(alpha, x0, y0, cw, ch), Zoom));
            sheet.Add($"over a checkerboard {at}", SheetImages.Enlarge(SheetImages.Crop(checker, x0, y0, cw, ch), Zoom));
        }
        return sheet.Render();
    }

    /// <summary>
    /// A point on the alpha edge of each of the largest opaque areas (up to <see cref="MaxCrops"/>): the
    /// right-most texel of the area, where the alpha starts to fade.
    /// </summary>
    public static IReadOnlyList<(int X, int Y)> EdgePoints(float[] alpha, int w, int h)
    {
        var core = new float[alpha.Length];
        for (var i = 0; i < core.Length; i++)
            core[i] = alpha[i] >= 1f ? 1f : 0f;
        var parts = Morphology.Label(core, w, h);
        var best = new int[parts.Count + 1];
        Array.Fill(best, -1);
        for (var i = 0; i < core.Length; i++)
        {
            var label = parts.Labels[i];
            if (label != 0 && (best[label] < 0 || i % w > best[label] % w))
                best[label] = i;
        }
        return Enumerable.Range(1, parts.Count).OrderByDescending(l => parts.Sizes[l]).ThenBy(l => l).Take(MaxCrops)
            .Select(l => (best[l] % w, best[l] / w)).ToList();
    }

    internal static PlanarImage Checkerboard(int w, int h, int square)
    {
        var image = new PlanarImage(w, h, 3);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = ((x / square) + (y / square)) % 2 == 0 ? 0.35f : 0.65f;
                var i = y * w + x;
                image[0][i] = image[1][i] = image[2][i] = v;
            }
        }
        return image;
    }
}
