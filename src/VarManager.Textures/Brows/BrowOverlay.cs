using VarManager.Textures.Imaging;

namespace VarManager.Textures.Brows;

/// <summary>
/// The brow detection overlay (docs/phase2/SPEC.md 9.1, 11): the face diffuse around the brows with
/// the search areas outlined in blue, each brow mask tinted (left green, right orange) and outlined,
/// the spine in yellow with its control points in white, the medial end (t = 0) as a cyan dot and
/// the lateral end (t = 1) as a magenta dot. No text, so it is a plain image output.
/// </summary>
public static class BrowOverlay
{
    public static readonly (float R, float G, float B) SearchColor = (0.2f, 0.55f, 1f);
    public static readonly (float R, float G, float B) LeftColor = (0.2f, 0.95f, 0.3f);
    public static readonly (float R, float G, float B) RightColor = (1f, 0.55f, 0.1f);
    public static readonly (float R, float G, float B) SpineColor = (1f, 0.95f, 0.1f);
    public static readonly (float R, float G, float B) MedialColor = (0.1f, 0.95f, 1f);
    public static readonly (float R, float G, float B) LateralColor = (1f, 0.2f, 0.9f);

    /// <summary>The overlay's rectangle in the tile: the search areas plus a margin of 32 px × s.</summary>
    public static (int X, int Y, int Width, int Height) Frame(BrowDetection detection)
    {
        var n = detection.Resolution;
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (detection.Search[y * n + x] <= 0)
                    continue;
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
        }
        var margin = Math.Max(4, (int)MathF.Round(32f * n / BrowDetectionOptions.ReferenceResolution));
        x0 = Math.Max(0, x0 - margin);
        y0 = Math.Max(0, y0 - margin);
        x1 = Math.Min(n - 1, x1 + margin);
        y1 = Math.Min(n - 1, y1 + margin);
        return (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>The overlay over the brow area of the tile (see <see cref="Frame"/>): 3 planes, sRGB.</summary>
    public static PlanarImage Render(PlanarImage diffuse, BrowDetection detection)
    {
        var n = detection.Resolution;
        var (fx, fy, w, h) = Frame(detection);
        var image = new PlanarImage(w, h, 3);
        var grey = diffuse.Channels < 3;
        for (var c = 0; c < 3; c++)
        {
            var source = diffuse[grey ? 0 : c];
            for (var row = 0; row < h; row++)
                Array.Copy(source, (fy + row) * n + fx, image[c], row * w, w);
        }
        for (var i = 0; i < image.PixelCount; i++)
        {
            for (var c = 0; c < 3; c++)
                image[c][i] = float.IsFinite(image[c][i]) ? Math.Clamp(image[c][i], 0f, 1f) : 0f;
        }

        var scale = n / (float)BrowDetectionOptions.ReferenceResolution;
        foreach (var brow in detection.Brows)
        {
            var color = brow.Side > 0 ? LeftColor : RightColor;
            for (var row = 0; row < h; row++)
            {
                for (var col = 0; col < w; col++)
                {
                    var j = (fy + row) * n + fx + col;
                    if (brow.Mask[j] > 0.5f)
                    {
                        var edge = IsEdge(brow.Mask, n, fx + col, fy + row);
                        Blend(image, row * w + col, color, edge ? 1f : 0.35f);
                    }
                }
            }
        }
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                if (detection.Search[(fy + row) * n + fx + col] > 0.5f && IsEdge(detection.Search, n, fx + col, fy + row))
                    Blend(image, row * w + col, SearchColor, 1f);
            }
        }

        var line = Math.Max(0.8f, 1.5f * scale);
        var dot = Math.Max(1.5f, 4f * scale);
        var end = Math.Max(3f, 10f * scale);
        foreach (var brow in detection.Brows)
        {
            if (brow.Spine is not { } spine)
                continue;
            for (var j = 0; j < BrowSpine.SampleCount - 1; j++)
            {
                float ax = spine.SampleX[j], ay = spine.SampleY[j], bx = spine.SampleX[j + 1], by = spine.SampleY[j + 1];
                var steps = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)) * 2));
                for (var k = 0; k <= steps; k++)
                {
                    var a = k / (float)steps;
                    Disk(image, ax + a * (bx - ax) - fx, ay + a * (by - ay) - fy, line, SpineColor);
                }
            }
            foreach (var point in spine.ControlPoints.Skip(1).SkipLast(1))
                Disk(image, point.X - fx, point.Y - fy, dot, (1f, 1f, 1f));
            Disk(image, spine.Medial.X - fx, spine.Medial.Y - fy, end, MedialColor);
            Disk(image, spine.Lateral.X - fx, spine.Lateral.Y - fy, end, LateralColor);
        }
        return image;
    }

    private static bool IsEdge(float[] plane, int n, int x, int y) =>
        x == 0 || y == 0 || x == n - 1 || y == n - 1
        || plane[y * n + x - 1] <= 0.5f || plane[y * n + x + 1] <= 0.5f || plane[(y - 1) * n + x] <= 0.5f || plane[(y + 1) * n + x] <= 0.5f;

    private static void Blend(PlanarImage image, int i, (float R, float G, float B) color, float alpha)
    {
        image[0][i] += alpha * (color.R - image[0][i]);
        image[1][i] += alpha * (color.G - image[1][i]);
        image[2][i] += alpha * (color.B - image[2][i]);
    }

    private static void Disk(PlanarImage image, float cx, float cy, float radius, (float R, float G, float B) color)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(cx - radius)), x1 = Math.Min(image.Width - 1, (int)MathF.Ceiling(cx + radius));
        int y0 = Math.Max(0, (int)MathF.Floor(cy - radius)), y1 = Math.Min(image.Height - 1, (int)MathF.Ceiling(cy + radius));
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius)
                {
                    var i = y * image.Width + x;
                    image[0][i] = color.R;
                    image[1][i] = color.G;
                    image[2][i] = color.B;
                }
            }
        }
    }
}
