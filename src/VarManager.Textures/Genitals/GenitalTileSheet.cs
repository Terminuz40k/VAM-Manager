using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Genitals;

/// <summary>
/// The genitals tile review sheet (T11-8c): the whole tile before (the torso map) and after, with the
/// donor; before/after crops of the vulva and anus area and of the inner islands with the mucosa
/// weight; and the graft edge enlarged at the mons and at the side, with the opening zone's outer edge
/// (where the feather reaches 0) in yellow and its full-strength edge in cyan.
/// </summary>
public static class GenitalTileSheet
{
    private static readonly float[] OuterEdge = [1f, 0.95f, 0.1f];
    private static readonly float[] InnerEdge = [0.1f, 0.9f, 1f];
    private static readonly float[] MucosaTint = [1f, 0.1f, 0.6f];

    /// <summary>Renders the sheet; every map at the masks' resolution, sRGB. Works on crops, so it holds no extra full-size copy.</summary>
    public static PlanarImage Render(string title, PlanarImage torso, PlanarImage donor, PlanarImage tile, GenitalMaskSet masks, float[] mucosa, int cellSize = 768)
    {
        var n = masks.Resolution;
        var sheet = new ReviewSheet(title, 3, cellSize);
        sheet.Add("before: the torso map", torso);
        sheet.Add("after: the genitals tile", tile);
        sheet.Add("donor, as given", donor);

        var margin = Math.Max(8, n / 64);
        if (GenitalDonorCheck.Bounds(masks.Opening, n, margin) is { } zone)
        {
            sheet.Add("vulva and anus, before (torso)", Crop(torso, zone, cellSize));
            sheet.Add("vulva and anus, after", Crop(tile, zone, cellSize));
            sheet.Add("vulva and anus, after, zone edges", Crop(tile, zone, cellSize, masks));
        }
        if (GenitalDonorCheck.Bounds(masks.Inner, n, margin) is { } inner)
        {
            sheet.Add("inner islands, donor", Crop(donor, inner, cellSize));
            sheet.Add("inner islands, after", Crop(tile, inner, cellSize));
            sheet.Add("inner islands, after, mucosa (magenta)", Crop(tile, inner, cellSize, tint: mucosa));
        }
        foreach (var (label, spot) in EdgeSpots(masks))
        {
            var size = Math.Max(32, n / 16);
            var box = (X: Math.Clamp(spot.X - size / 2, 0, n - size), Y: Math.Clamp(spot.Y - size / 2, 0, n - size), W: size, H: size);
            sheet.Add($"graft edge, {label}, before", Crop(torso, box, cellSize));
            sheet.Add($"graft edge, {label}, after", Crop(tile, box, cellSize));
            sheet.Add($"graft edge, {label}, after, zone edges", Crop(tile, box, cellSize, masks));
        }
        return sheet.Render();
    }

    /// <summary>
    /// A crop as RGB, with the zone's edges drawn (when <paramref name="edges"/> is given) or tinted by a
    /// weight, enlarged by a whole factor to fill the cell (small crops would show tiny).
    /// </summary>
    private static PlanarImage Crop(PlanarImage image, (int X, int Y, int W, int H) box, int cellSize, GenitalMaskSet? edges = null, float[]? tint = null)
    {
        var n = image.Width;
        var crop = new PlanarImage(box.W, box.H, 3);
        for (var y = 0; y < box.H; y++)
        {
            for (var x = 0; x < box.W; x++)
            {
                var i = (box.Y + y) * n + box.X + x;
                var j = y * box.W + x;
                for (var c = 0; c < 3; c++)
                    crop[c][j] = image[Math.Min(c, image.Channels - 1)][i];
                var colour = edges is null ? null : EdgeColour(edges, box.X + x, box.Y + y);
                if (colour is not null)
                {
                    for (var c = 0; c < 3; c++)
                        crop[c][j] = colour[c];
                }
                else if (tint is not null && tint[i] > 0f)
                {
                    var t = 0.6f * tint[i];
                    for (var c = 0; c < 3; c++)
                        crop[c][j] = crop[c][j] * (1f - t) + MucosaTint[c] * t;
                }
            }
        }
        var factor = Math.Min(cellSize / box.W, cellSize / box.H);
        return factor >= 2 ? SheetImages.Enlarge(crop, factor) : crop;
    }

    private static float[]? EdgeColour(GenitalMaskSet masks, int x, int y)
    {
        var n = masks.Resolution;
        if (x < 1 || y < 1 || x >= n - 1 || y >= n - 1)
            return null;
        var i = y * n + x;
        var o = masks.Opening;
        if (o[i] > 0f && (o[i - 1] <= 0f || o[i + 1] <= 0f || o[i - n] <= 0f || o[i + n] <= 0f))
            return OuterEdge;
        var inner = masks.Inner;
        if (o[i] >= 1f && (o[i - 1] < 1f || o[i + 1] < 1f || o[i - n] < 1f || o[i + n] < 1f)
            && inner[i] <= 0.5f && inner[i - 1] <= 0.5f && inner[i + 1] <= 0.5f && inner[i - n] <= 0.5f && inner[i + n] <= 0.5f)
            return InnerEdge;
        return null;
    }

    /// <summary>Two points on the opening zone's outer edge on the ring: at the top (mons side) and on the left side, at mid height.</summary>
    private static List<(string Label, (int X, int Y) Spot)> EdgeSpots(GenitalMaskSet masks)
    {
        var n = masks.Resolution;
        var spots = new List<(string, (int, int))>();
        if (GenitalDonorCheck.Bounds(masks.Opening, n, 0) is not { } zone)
            return spots;
        var cx = zone.X + zone.W / 2;
        for (var y = zone.Y; y < zone.Y + zone.H; y++)
        {
            if (masks.Opening[y * n + cx] > 0f && masks.Ring[y * n + cx] > 0.5f)
            {
                spots.Add(("mons side", (cx, y)));
                break;
            }
        }
        var cy = zone.Y + zone.H / 2;
        for (var x = zone.X; x < zone.X + zone.W; x++)
        {
            if (masks.Opening[cy * n + x] > 0f && masks.Ring[cy * n + x] > 0.5f)
            {
                spots.Add(("left side", (x, cy)));
                break;
            }
        }
        return spots;
    }
}
