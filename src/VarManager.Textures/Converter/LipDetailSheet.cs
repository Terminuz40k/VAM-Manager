using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Converter;

/// <summary>
/// The review sheet of a lip detail map (T11-15): the converted lip map (its rectangle edge shown), the
/// alpha, the layer over a checkerboard and over each face given, then 4× close-ups at the alpha's edge
/// (the lip corners, top and bottom) and where the rectangle's edge is nearest the lips, where a
/// rectangle or a hard edge would show.
/// </summary>
public static class LipDetailSheet
{
    private const int Cell = 512, Zoom = 4;

    /// <param name="lipTile">The converted lip map (black where the tile reads other maps).</param>
    /// <param name="detail">The lip detail map (RGBA, straight alpha).</param>
    /// <param name="region">The texels that read the lip map's map.</param>
    /// <param name="landed">Where the lip map's rectangle lands on the tile.</param>
    /// <param name="faces">Converted faces (3 channels, the tile's size) to show the layer over, with their labels.</param>
    public static PlanarImage Render(string title, PlanarImage lipTile, PlanarImage detail, bool[] region, bool[] landed, IReadOnlyList<(string Label, PlanarImage Face)> faces)
    {
        int w = detail.Width, h = detail.Height;
        var columns = Math.Max(4, 2 + faces.Count);
        var alpha = PlanarImage.FromPlanes(w, h, detail[3]);
        var checker = MakeupDetail.Composite(detail, MakeupDetailSheet.Checkerboard(w, h, Math.Max(4, w / 128)));
        var overs = faces.Select(f => (f.Label, Image: MakeupDetail.Composite(detail, f.Face))).ToList();

        // The lip map with the texels outside where its rectangle lands dimmed: the rectangle's edge.
        var rectangle = lipTile.Clone();
        foreach (var plane in rectangle.Planes.Take(3))
        {
            for (var i = 0; i < plane.Length; i++)
            {
                if (!landed[i])
                    plane[i] = 0.25f * plane[i] + 0.1f;
            }
        }

        var sheet = new ReviewSheet(title, columns, Cell);
        sheet.Add("lip map (converted)", lipTile);
        sheet.Add("where its rectangle lands (outside dimmed)", rectangle);
        sheet.Add("detail map alpha", alpha);
        sheet.Add("detail map over a checkerboard", checker);
        foreach (var (label, image) in overs)
            sheet.Add($"over {label}", image);
        while (sheet.Count % columns != 0)
            sheet.AddEmpty();

        var size = Cell / Zoom;
        foreach (var (name, x, y) in EdgePoints(detail[3], region, landed, w, h))
        {
            int x0 = Math.Clamp(x - size / 2, 0, Math.Max(0, w - size)), y0 = Math.Clamp(y - size / 2, 0, Math.Max(0, h - size));
            int cw = Math.Min(size, w), ch = Math.Min(size, h);
            var at = $"{name} ({x0},{y0}) {Zoom}x";
            sheet.Add($"lip map {at}", SheetImages.Enlarge(SheetImages.Crop(rectangle, x0, y0, cw, ch), Zoom));
            sheet.Add($"alpha {at}", SheetImages.Enlarge(SheetImages.Crop(alpha, x0, y0, cw, ch), Zoom));
            foreach (var (label, image) in overs)
                sheet.Add($"over {label} {at}", SheetImages.Enlarge(SheetImages.Crop(image, x0, y0, cw, ch), Zoom));
            while (sheet.Count % columns != 0)
                sheet.AddEmpty();
        }
        return sheet.Render();
    }

    /// <summary>
    /// The close-up points: the left-, right-, top- and bottom-most texels with alpha above 0.5 (the
    /// lips' corners and edges, where the alpha fades), and the texel where the rectangle stops that is
    /// nearest the alpha's centre.
    /// </summary>
    public static IReadOnlyList<(string Name, int X, int Y)> EdgePoints(float[] alpha, bool[] region, bool[] landed, int w, int h)
    {
        int left = -1, right = -1, top = -1, bottom = -1;
        double sx = 0, sy = 0;
        var count = 0;
        for (var i = 0; i < alpha.Length; i++)
        {
            if (!(alpha[i] > 0.5f))
                continue;
            int x = i % w, y = i / w;
            if (left < 0 || x < left % w)
                left = i;
            if (right < 0 || x > right % w)
                right = i;
            if (top < 0)
                top = i;
            bottom = i;
            sx += x;
            sy += y;
            count++;
        }
        var points = new List<(string, int, int)>();
        if (count == 0)
            return points;
        foreach (var (name, i) in new[] { ("left corner", left), ("right corner", right), ("top edge", top), ("bottom edge", bottom) })
            points.Add((name, i % w, i / w));

        // The rectangle's edge nearest the centre: a landed texel next to one that reads the same map
        // but isn't landed (not the island's own edge, which borders the gutter).
        bool Out(int j) => region[j] && !landed[j];
        double cx = sx / count, cy = sy / count, best = double.MaxValue;
        var edge = -1;
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (!landed[i] || !(Out(i - 1) || Out(i + 1) || Out(i - w) || Out(i + w)))
                    continue;
                var d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                if (d < best)
                {
                    best = d;
                    edge = i;
                }
            }
        }
        if (edge >= 0)
            points.Add(("rectangle edge", edge % w, edge / w));
        return points;
    }
}
