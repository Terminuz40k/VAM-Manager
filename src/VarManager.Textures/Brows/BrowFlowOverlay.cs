using VarManager.Textures.Imaging;

namespace VarManager.Textures.Brows;

/// <summary>
/// The flow overlay (docs/phase2/SPEC.md 9.3, 11): the face diffuse around the brows (the same
/// rectangle as <see cref="BrowOverlay.Frame"/>) with short streamlets traced through the flow on
/// a regular grid. Each streamlet starts at a dot (the hair's root end) and runs toward the tip.
/// Colour shows where the direction comes from: cyan is the template, yellow the measured strands,
/// mixed by the blend weight w. Streamlets outside the brow mask are drawn fainter; the spine is a
/// thin white line. No text, so it is a plain image output.
/// </summary>
public static class BrowFlowOverlay
{
    public static readonly (float R, float G, float B) TemplateColor = (0.1f, 0.9f, 1f);
    public static readonly (float R, float G, float B) MeasuredColor = (1f, 0.85f, 0.1f);

    /// <summary>Grid spacing of the streamlets, px at 4096.</summary>
    public const float SpacingPx = 14f;

    /// <param name="templateOnly">Draw the template direction instead of the blended flow (all cyan).</param>
    public static PlanarImage Render(PlanarImage diffuse, BrowDetection detection, BrowFlowField field, bool templateOnly = false)
    {
        var n = detection.Resolution;
        var (fx, fy, w, h) = BrowOverlay.Frame(detection);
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
        if (field.IsEmpty)
            return image;

        var scale = n / (float)BrowDetectionOptions.ReferenceResolution;
        var spacing = Math.Max(4f, SpacingPx * scale);
        var line = Math.Max(0.6f, 0.9f * scale);
        var dot = Math.Max(1f, 1.8f * scale);

        // The spine, thin and white, under the streamlets.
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
                    Disk(image, ax + a * (bx - ax) - fx, ay + a * (by - ay) - fy, line * 0.8f, (1f, 1f, 1f), 0.6f);
                }
            }
        }

        var length = 0.85f * spacing;
        for (var gy = fy + spacing / 2; gy < fy + h; gy += spacing)
        {
            for (var gx = fx + spacing / 2; gx < fx + w; gx += spacing)
            {
                int ix = (int)MathF.Round(gx), iy = (int)MathF.Round(gy);
                var i = field.IndexOf(ix, iy);
                if (i < 0 || field.Owner[i] == 0)
                    continue;
                var inside = ix < n && iy < n && detection.Brows.Any(b => b.Mask[iy * n + ix] > 0.5f);
                var alpha = inside ? 1f : 0.45f;
                var weight = templateOnly ? 0f : field.Weight[i];
                var color = (
                    TemplateColor.R + weight * (MeasuredColor.R - TemplateColor.R),
                    TemplateColor.G + weight * (MeasuredColor.G - TemplateColor.G),
                    TemplateColor.B + weight * (MeasuredColor.B - TemplateColor.B));

                // RK2 through the field, half a texel per step.
                float x = gx, y = gy;
                const float step = 0.5f;
                for (var travelled = 0f; travelled < length; travelled += step)
                {
                    Disk(image, x - fx, y - fy, line, color, alpha);
                    if (!Direction(field, templateOnly, x, y, out var dx, out var dy))
                        break;
                    if (!Direction(field, templateOnly, x + 0.5f * step * dx, y + 0.5f * step * dy, out var mx, out var my))
                        break;
                    x += step * mx;
                    y += step * my;
                }
                Disk(image, gx - fx, gy - fy, dot, color, alpha);
            }
        }
        return image;
    }

    private static bool Direction(BrowFlowField field, bool templateOnly, float x, float y, out float dx, out float dy)
    {
        if (!templateOnly)
            return field.TryGetDirection(x, y, out dx, out dy);
        var i = field.IndexOf((int)MathF.Round(x), (int)MathF.Round(y));
        if (i < 0 || field.Owner[i] == 0)
        {
            dx = dy = 0;
            return false;
        }
        dx = field.TemplateX[i];
        dy = field.TemplateY[i];
        return true;
    }

    private static void Disk(PlanarImage image, float cx, float cy, float radius, (float R, float G, float B) color, float alpha)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(cx - radius)), x1 = Math.Min(image.Width - 1, (int)MathF.Ceiling(cx + radius));
        int y0 = Math.Max(0, (int)MathF.Floor(cy - radius)), y1 = Math.Min(image.Height - 1, (int)MathF.Ceiling(cy + radius));
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) > radius * radius)
                    continue;
                var i = y * image.Width + x;
                image[0][i] += alpha * (color.R - image[0][i]);
                image[1][i] += alpha * (color.G - image[1][i]);
                image[2][i] += alpha * (color.B - image[2][i]);
            }
        }
    }
}
