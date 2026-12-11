using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Genitals;

/// <summary>
/// The mask review sheet (docs/phase2/T11-8-genitals-tile.md 3.1): the template's wire lines over
/// VaM's genitalsD with the ring (blue), the inner islands (green) and the opening zone (red, its
/// strength as opacity, its outer edge outlined in yellow); then close-ups of the vulva and anus area
/// with and without the overlay, and of the inner islands.
/// </summary>
public static class GenitalMaskSheet
{
    private static readonly float[] RingColour = [0.15f, 0.45f, 1f];
    private static readonly float[] InnerColour = [0.1f, 0.9f, 0.3f];
    private static readonly float[] OpeningColour = [1f, 0.1f, 0.1f];
    private static readonly float[] EdgeColour = [1f, 0.95f, 0.1f];

    /// <summary>Renders the sheet; all inputs at the masks' resolution (the maps are resampled when not).</summary>
    public static PlanarImage Render(PlanarImage template, PlanarImage genitals, GenitalMaskSet masks, int cellSize = 1024)
    {
        var n = masks.Resolution;
        var overlay = Overlay(template, genitals, masks);
        var plain = Rgb(genitals, n);
        var sheet = new ReviewSheet("T11-8a genital masks: ring blue, inner green, opening zone red (edge yellow)", 2, cellSize);
        sheet.Add("template + masks over FemaleBase genitalsD", overlay);
        sheet.Add("masks only", MasksOnly(masks));

        var margin = Math.Max(8, n / 64);
        if (Bounds(masks.Opening, n, margin) is { } zone)
        {
            sheet.Add("vulva and anus area, masks", SheetImages.Crop(overlay, zone.X, zone.Y, zone.W, zone.H));
            sheet.Add("vulva and anus area, genitalsD", SheetImages.Crop(plain, zone.X, zone.Y, zone.W, zone.H));
        }
        // The ring's opening (where the inner islands attach on the mesh) and its inner border, enlarged.
        var filled = Filters.Morphology.FillHoles(masks.Ring, n, n);
        var opening = new float[n * n];
        for (var i = 0; i < opening.Length; i++)
            opening[i] = filled[i] > 0.5f && masks.Graft[i] <= 0.5f ? 1f : 0f;
        if (Bounds(opening, n, Math.Max(8, n / 64)) is { } hole)
        {
            sheet.Add("vulva opening and the ring's inner border, masks", SheetImages.Crop(overlay, hole.X, hole.Y, hole.W, hole.H));
            sheet.Add("vulva opening, genitalsD", SheetImages.Crop(plain, hole.X, hole.Y, hole.W, hole.H));
        }
        if (Bounds(masks.Inner, n, margin) is { } inner)
        {
            sheet.Add("inner islands, masks", SheetImages.Crop(overlay, inner.X, inner.Y, inner.W, inner.H));
            sheet.Add("inner islands, genitalsD", SheetImages.Crop(plain, inner.X, inner.Y, inner.W, inner.H));
        }
        return sheet.Render();
    }

    private static PlanarImage Rgb(PlanarImage image, int n)
    {
        var planes = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            var source = image[Math.Min(c, image.Channels - 1)];
            planes[c] = image.Width == n && image.Height == n
                ? (float[])source.Clone()
                : MaskResampler.Resample(source, image.Width, image.Height, n, n);
        }
        return PlanarImage.FromPlanes(n, n, planes);
    }

    private static PlanarImage Overlay(PlanarImage template, PlanarImage genitals, GenitalMaskSet masks)
    {
        var n = masks.Resolution;
        var image = Rgb(genitals, n);
        var lines = Rgb(template, n);
        var alpha = template.Channels is 2 or 4 && template.Width == n
            ? template[template.Channels - 1]
            : null;
        var edge = Edge(masks.Opening, n);
        Parallel.For(0, n, y =>
        {
            for (var i = y * n; i < (y + 1) * n; i++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var v = image[c][i];
                    v = Mix(v, RingColour[c], 0.3f * masks.Ring[i]);
                    v = Mix(v, InnerColour[c], 0.35f * masks.Inner[i]);
                    v = Mix(v, OpeningColour[c], 0.5f * masks.Opening[i]);
                    // The template's lines darken the picture (multiply), so the mesh shows through.
                    var line = (lines[0][i] + lines[1][i] + lines[2][i]) / 3f;
                    if (alpha is not null)
                        line = 1f - alpha[i] * (1f - line);
                    v *= 0.35f + 0.65f * line;
                    if (edge[i])
                        v = EdgeColour[c];
                    image[c][i] = v;
                }
            }
        });
        return image;
    }

    private static PlanarImage MasksOnly(GenitalMaskSet masks)
    {
        var n = masks.Resolution;
        var image = new PlanarImage(n, n, 3);
        var edge = Edge(masks.Opening, n);
        for (var i = 0; i < n * n; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                var v = 0.1f;
                v = Mix(v, RingColour[c], masks.Ring[i]);
                v = Mix(v, InnerColour[c], masks.Inner[i]);
                v = Mix(v, OpeningColour[c], 0.8f * masks.Opening[i]);
                image[c][i] = edge[i] ? EdgeColour[c] : v;
            }
        }
        return image;
    }

    private static float Mix(float a, float b, float t) => a + (b - a) * t;

    /// <summary>The pixels of the mask's outer edge (inside, next to a pixel outside), thickened to stay visible when shrunk.</summary>
    private static bool[] Edge(float[] mask, int n)
    {
        var width = Math.Max(1, n / 1024);
        var edge = new bool[n * n];
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                if (!(mask[y * n + x] > 0))
                    continue;
                var onEdge = false;
                for (var dy = -width; dy <= width && !onEdge; dy++)
                {
                    for (var dx = -width; dx <= width; dx++)
                    {
                        int px = x + dx, py = y + dy;
                        if (px >= 0 && py >= 0 && px < n && py < n && !(mask[py * n + px] > 0))
                        {
                            onEdge = true;
                            break;
                        }
                    }
                }
                edge[y * n + x] = onEdge;
            }
        });
        return edge;
    }

    private static (int X, int Y, int W, int H)? Bounds(float[] mask, int n, int margin)
    {
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (!(mask[y * n + x] > 0))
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
