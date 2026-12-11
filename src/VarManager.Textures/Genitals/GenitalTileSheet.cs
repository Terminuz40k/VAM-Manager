using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Genitals;

/// <summary>
/// The genitals tile review sheet (T11-8c): the whole tile before (the torso map) and after, with the
/// donor; before/after crops of the vulva and anus area and of the inner islands with the mucosa
/// weight; and the graft edge enlarged at the mons and at the side, with the opening zone's outer edge
/// (where the feather reaches 0) in yellow and its full-strength edge in cyan; and the whole ring fan
/// and the left hip-crease patch before and after, with the graft's outline in green (where a torso's
/// placeholder paint would show on the genitals mesh).
/// </summary>
public static class GenitalTileSheet
{
    private static readonly float[] OuterEdge = [1f, 0.95f, 0.1f];
    private static readonly float[] InnerEdge = [0.1f, 0.9f, 1f];
    private static readonly float[] MucosaTint = [1f, 0.1f, 0.6f];
    private static readonly float[] GraftEdge = [0.2f, 1f, 0.2f];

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
        foreach (var (label, box) in RingSpots(masks, margin))
        {
            sheet.Add($"{label}, before, graft outline", Crop(torso, box, cellSize, outline: masks));
            sheet.Add($"{label}, after", Crop(tile, box, cellSize));
            sheet.Add($"{label}, after, graft outline", Crop(tile, box, cellSize, outline: masks));
        }
        return sheet.Render();
    }

    /// <summary>The bounds of the largest ring island (the fan, mons to perineum) and of the leftmost other one (a hip-crease patch).</summary>
    private static List<(string Label, (int X, int Y, int W, int H) Box)> RingSpots(GenitalMaskSet masks, int margin)
    {
        var n = masks.Resolution;
        var ring = new float[n * n];
        for (var i = 0; i < ring.Length; i++)
            ring[i] = masks.Ring[i] > 0.5f && masks.Inner[i] <= 0.5f ? 1f : 0f;
        var islands = Morphology.Label(ring, n, n);
        var spots = new List<(string, (int, int, int, int))>();
        if (islands.Count == 0)
            return spots;
        int[] x0 = new int[islands.Count + 1], y0 = new int[islands.Count + 1], x1 = new int[islands.Count + 1], y1 = new int[islands.Count + 1];
        Array.Fill(x0, int.MaxValue);
        Array.Fill(y0, int.MaxValue);
        Array.Fill(x1, -1);
        Array.Fill(y1, -1);
        for (var i = 0; i < ring.Length; i++)
        {
            var label = islands.Labels[i];
            if (label == 0)
                continue;
            int x = i % n, y = i / n;
            x0[label] = Math.Min(x0[label], x);
            y0[label] = Math.Min(y0[label], y);
            x1[label] = Math.Max(x1[label], x);
            y1[label] = Math.Max(y1[label], y);
        }
        (int, int, int, int) Box(int label)
        {
            int bx = Math.Max(0, x0[label] - margin), by = Math.Max(0, y0[label] - margin);
            return (bx, by, Math.Min(n - 1, x1[label] + margin) - bx + 1, Math.Min(n - 1, y1[label] + margin) - by + 1);
        }
        var fan = islands.Largest();
        spots.Add(("ring fan", Box(fan)));
        var hip = 0;
        for (var label = 1; label <= islands.Count; label++)
        {
            if (label != fan && (hip == 0 || x0[label] + x1[label] < x0[hip] + x1[hip]))
                hip = label;
        }
        if (hip != 0)
            spots.Add(("hip-crease patch, left", Box(hip)));
        return spots;
    }

    /// <summary>
    /// A crop as RGB, with the zone's edges drawn (when <paramref name="edges"/> is given) or tinted by a
    /// weight, enlarged by a whole factor to fill the cell (small crops would show tiny).
    /// </summary>
    private static PlanarImage Crop(PlanarImage image, (int X, int Y, int W, int H) box, int cellSize, GenitalMaskSet? edges = null, float[]? tint = null, GenitalMaskSet? outline = null)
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
                if (outline is not null && IsGraftEdge(outline, box.X + x, box.Y + y))
                    colour = GraftEdge;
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

    private static bool IsGraftEdge(GenitalMaskSet masks, int x, int y)
    {
        var n = masks.Resolution;
        if (x < 1 || y < 1 || x >= n - 1 || y >= n - 1)
            return false;
        var g = masks.Graft;
        var i = y * n + x;
        return g[i] > 0.5f && (g[i - 1] <= 0.5f || g[i + 1] <= 0.5f || g[i - n] <= 0.5f || g[i + n] <= 0.5f);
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
