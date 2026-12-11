using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Swatch;

/// <summary>How the pack counts are drawn, in pixels of a 512 swatch (scaled with the swatch's size).</summary>
public sealed record SwatchTextStyle
{
    /// <summary>The swatch size the pixel values below are for.</summary>
    public const int ReferenceSize = 512;

    /// <summary>
    /// Font size. 50 px at 512 is 12.5 px when VaM shows the thumbnail at 128. Sized so the counts' block
    /// fits beside the mouth on the face tile's crop (Base Female layout) instead of over its corner.
    /// </summary>
    public double FontSize { get; init; } = 50;

    /// <summary>Distance between the lines' baselines, as a share of the font's line height (ascent to descent).</summary>
    public double LineSpacing { get; init; } = 0.80;

    /// <summary>Outline width around each letter.</summary>
    public double Outline { get; init; } = 5;

    /// <summary>Gap between the text and the swatch's right and bottom edges.</summary>
    public double Margin { get; init; } = 10;

    public (float R, float G, float B) TextColor { get; init; } = Uv.UvWire.ParseColor(SwatchColors.DefaultTextColor)!.Value;

    public (float R, float G, float B) OutlineColor { get; init; } = Uv.UvWire.ParseColor(SwatchColors.DefaultOutlineColor)!.Value;
}

/// <summary>
/// Draws the pack counts into a swatch's bottom-right corner (T13-6): one right-aligned line per
/// non-zero count, the last count at the bottom. Bold Segoe UI (ships with every Windows since Vista)
/// through <see cref="TextRaster"/>, in the text colour over a dark outline, so it reads on light and
/// dark skin alike. The outline is a disc dilation of the text's coverage, computed here, so the same
/// text gives the same pixels on the same machine.
/// </summary>
public static class SwatchOverlay
{
    public static void Draw(PlanarImage image, IReadOnlyList<SwatchPackCount> counts, SwatchTextStyle? style = null)
    {
        if (counts.Count == 0)
            return;
        style ??= new SwatchTextStyle();
        var scale = image.Width / (double)SwatchTextStyle.ReferenceSize;
        var fontSize = Math.Max(6, style.FontSize * scale);
        var outline = Math.Max(1, style.Outline * scale);
        var margin = (int)Math.Round(style.Margin * scale);
        var radius = (int)Math.Ceiling(outline);

        // Full line height (ascent to descent, the same for every line) so the lines share baselines' spacing;
        // the width is cut to the ink, so the lines line up on their right edges.
        var lines = counts.Select(c => TrimRight(TextRaster.Render(c.Text, fontSize, bold: true))).ToList();
        var pitch = (int)Math.Round(lines[0].Height * style.LineSpacing);
        var right = image.Width - margin - radius;
        var bottom = image.Height - margin - radius;
        for (var n = 0; n < lines.Count; n++)
        {
            var text = lines[n];
            var y0 = bottom - text.Height - (lines.Count - 1 - n) * pitch;
            Composite(image, text, right - text.Width, y0, radius, outline, style);
        }
    }

    /// <summary>The bitmap cut after its last inked column.</summary>
    private static TextBitmap TrimRight(TextBitmap text)
    {
        var last = -1;
        for (var y = 0; y < text.Height; y++)
        {
            for (var x = text.Width - 1; x > last; x--)
            {
                if (text.Coverage[y * text.Width + x] > 0)
                {
                    last = x;
                    break;
                }
            }
        }
        if (last < 0 || last == text.Width - 1)
            return text;
        var w = last + 1;
        var coverage = new float[w * text.Height];
        for (var y = 0; y < text.Height; y++)
            Array.Copy(text.Coverage, y * text.Width, coverage, y * w, w);
        return new TextBitmap(coverage, w, text.Height);
    }

    private static void Composite(PlanarImage image, TextBitmap text, int x0, int y0, int radius, double outline, SwatchTextStyle style)
    {
        // Outline coverage: the text's coverage dilated by a disc of the outline width, soft at its edge.
        int ow = text.Width + 2 * radius, oh = text.Height + 2 * radius;
        var halo = new float[ow * oh];
        var offsets = new List<(int Dx, int Dy, float Weight)>();
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                var weight = (float)Math.Clamp(outline + 0.5 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
                if (weight > 0)
                    offsets.Add((dx, dy, weight));
            }
        }
        for (var y = 0; y < oh; y++)
        {
            for (var x = 0; x < ow; x++)
            {
                float best = 0;
                foreach (var (dx, dy, weight) in offsets)
                {
                    int tx = x - radius + dx, ty = y - radius + dy;
                    if ((uint)tx >= (uint)text.Width || (uint)ty >= (uint)text.Height)
                        continue;
                    var v = text.Coverage[ty * text.Width + tx] * weight;
                    if (v > best)
                        best = v;
                }
                halo[y * ow + x] = best;
            }
        }

        var text3 = new[] { style.TextColor.R, style.TextColor.G, style.TextColor.B };
        var outline3 = new[] { style.OutlineColor.R, style.OutlineColor.G, style.OutlineColor.B };
        for (var y = 0; y < oh; y++)
        {
            var iy = y0 - radius + y;
            if ((uint)iy >= (uint)image.Height)
                continue;
            for (var x = 0; x < ow; x++)
            {
                var ix = x0 - radius + x;
                if ((uint)ix >= (uint)image.Width)
                    continue;
                var a = halo[y * ow + x];
                int tx = x - radius, ty = y - radius;
                var t = (uint)tx < (uint)text.Width && (uint)ty < (uint)text.Height ? text.Coverage[ty * text.Width + tx] : 0f;
                if (a <= 0 && t <= 0)
                    continue;
                var i = iy * image.Width + ix;
                for (var c = 0; c < 3; c++)
                {
                    var v = image[c][i] * (1 - a) + outline3[c] * a;
                    image[c][i] = v * (1 - t) + text3[c] * t;
                }
            }
        }
    }
}
