using System.Globalization;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;

namespace VarManager.Textures.NeckSeam;

/// <summary>
/// The seam strip (docs/phase2/SPEC.md 7.4): the neck seam straightened. Each seam sample t is one
/// column; above the middle is the band from the face tile, below it the band from the torso tile,
/// both read along the sample's inward direction. A colour or detail step shows as a horizontal line
/// through the middle. The sheet stacks before and after per map with a step plot along t.
/// </summary>
/// <remarks>
/// <see cref="Extract"/> works on any planar image of the tile (diffuse, specular, gloss, or slopes
/// for a relit strip in T6-2).
/// </remarks>
public static class SeamStrip
{
    /// <summary>The lights the sheet relights normal strips with: from the face side, and along the seam.</summary>
    public static readonly double[] RelitAzimuths = [90, 0];

    /// <summary>Samples per sheet row: longer seams wrap into more rows.</summary>
    public const int SegmentLength = 1024;

    private const int Padding = 8;
    private const int LabelHeight = 20;
    private const int PlotHeight = 96;
    private const double LabelSize = 13;
    private const float Background = 0.12f;
    private const float TextGrey = 0.92f;

    /// <summary>
    /// The band of one side: column j is sample <paramref name="samples"/>[j], row r lies r + 0.5
    /// texels inward (or, with <paramref name="seamAtBottom"/>, the rows run the other way so the seam
    /// is the last row). Bilinear, clamped at the tile's edge.
    /// </summary>
    public static PlanarImage Extract(PlanarImage image, SeamPlacement side, IReadOnlyList<int> samples, int depth, bool seamAtBottom)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
        if (samples.Count == 0)
            throw new ArgumentException("No samples.", nameof(samples));
        if (image.Width != side.Width || image.Height != side.Height)
            throw new ArgumentException($"The image is {image.Width}x{image.Height}; the tile is {side.Width}x{side.Height}.", nameof(image));
        var strip = new PlanarImage(samples.Count, depth, image.Channels);
        Parallel.For(0, depth, row =>
        {
            var along = (seamAtBottom ? depth - 1 - row : row) + 0.5f;
            for (var j = 0; j < samples.Count; j++)
            {
                var k = samples[j];
                var px = side.X[k] + side.InwardX[k] * along - 0.5f;
                var py = side.Y[k] + side.InwardY[k] * along - 0.5f;
                for (var c = 0; c < image.Channels; c++)
                    strip[c][row * samples.Count + j] = Bilinear(image[c], image.Width, image.Height, px, py);
            }
        });
        return strip;
    }

    private static float Bilinear(float[] plane, int w, int h, float x, float y)
    {
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
        float fx = x - x0, fy = y - y0;
        var top = plane[y0 * w + x0] * (1 - fx) + plane[y0 * w + x1] * fx;
        var bottom = plane[y1 * w + x0] * (1 - fx) + plane[y1 * w + x1] * fx;
        return top * (1 - fy) + bottom * fy;
    }

    /// <summary>
    /// The face band above the torso band for one image pair: <paramref name="depth"/> rows each, the
    /// seam between rows depth − 1 and depth.
    /// </summary>
    public static PlanarImage Pair(PlanarImage face, PlanarImage torso, NeckSeamResult result, IReadOnlyList<int> samples, int depth)
    {
        var top = SheetImages.ToRgb(Extract(face, result.Face.Placement, samples, depth, seamAtBottom: true));
        var bottom = SheetImages.ToRgb(Extract(torso, result.Torso.Placement, samples, depth, seamAtBottom: false));
        var pair = new PlanarImage(samples.Count, 2 * depth, 3);
        for (var c = 0; c < 3; c++)
        {
            Array.Copy(top[c], 0, pair[c], 0, top.PixelCount);
            Array.Copy(bottom[c], 0, pair[c], top.PixelCount, bottom.PixelCount);
        }
        return pair;
    }

    /// <summary>
    /// The relit seam strip of a normal map pair (SPEC 7.4, T6-2): the face band above the torso band
    /// as in <see cref="Pair"/>, each texel's slopes taken into 3D through its tile's frame at the
    /// sample and then into the strip's own frame (x along the seam, y up towards the face), lit with
    /// <see cref="Relight"/> from <paramref name="azimuthDegrees"/> (90 = from the face side) over a grey albedo.
    /// A base slope step across the seam shows as a light or dark line through the middle.
    /// </summary>
    public static PlanarImage RelitPair(PlanarImage face, PlanarImage torso, NeckSeamResult result, IReadOnlyList<int> samples, int depth,
        double azimuthDegrees, NormalConvention convention = NormalDefaults.VaM)
    {
        var slopes = new PlanarImage(samples.Count, 2 * depth, 2);
        var (alongX, alongY, alongZ, upX, upY, upZ) = StripFrame(result, samples);
        foreach (var (image, side, top) in new[] { (face, result.Face.Placement, true), (torso, result.Torso.Placement, false) })
        {
            var strip = NormalSlopes.Decode(Extract(image, side, samples, depth, seamAtBottom: top), convention);
            var triangles = SeamDetail.SampleTriangles(side);
            for (var row = 0; row < depth; row++)
            {
                for (var j = 0; j < samples.Count; j++)
                {
                    var t = triangles[samples[j]];
                    var i = row * samples.Count + j;
                    var o = (top ? row : depth + row) * samples.Count + j;
                    if (t < 0)
                        continue;
                    var (gx, gy, gz) = SeamDetail.ToTilt(side.Maps, t, strip[0][i], strip[1][i]);
                    slopes[0][o] = gx * alongX[j] + gy * alongY[j] + gz * alongZ[j];
                    slopes[1][o] = gx * upX[j] + gy * upY[j] + gz * upZ[j];
                }
            }
        }
        return Relight.Render(slopes, azimuthDegrees);
    }

    /// <summary>
    /// Per strip column: the unit 3D direction along the seam (from the neighbouring samples' positions)
    /// and the unit direction across it towards the face (the face side's inward direction in 3D, made
    /// perpendicular to the first).
    /// </summary>
    private static (float[] AX, float[] AY, float[] AZ, float[] UX, float[] UY, float[] UZ) StripFrame(NeckSeamResult result, IReadOnlyList<int> samples)
    {
        var n = samples.Count;
        float[] ax = new float[n], ay = new float[n], az = new float[n], ux = new float[n], uy = new float[n], uz = new float[n];
        var pos = result.PositionsCm;
        var face = result.Face.Placement;
        var triangles = SeamDetail.SampleTriangles(face);
        for (var j = 0; j < n; j++)
        {
            int a = samples[Math.Max(0, j - 2)], b = samples[Math.Min(n - 1, j + 2)];
            float tx = pos[3 * b] - pos[3 * a], ty = pos[3 * b + 1] - pos[3 * a + 1], tz = pos[3 * b + 2] - pos[3 * a + 2];
            var tl = MathF.Sqrt(tx * tx + ty * ty + tz * tz);
            if (tl > 0)
                (tx, ty, tz) = (tx / tl, ty / tl, tz / tl);
            var k = samples[j];
            var t = triangles[k];
            float wx = 0, wy = 0, wz = 0;
            if (t >= 0)
            {
                // Inward in image coordinates (y down) is +u along x and −v along y.
                (wx, wy, wz) = SeamDetail.ToTilt(face.Maps, t, face.InwardX[k], -face.InwardY[k]);
                var along = wx * tx + wy * ty + wz * tz;
                (wx, wy, wz) = (wx - along * tx, wy - along * ty, wz - along * tz);
                var wl = MathF.Sqrt(wx * wx + wy * wy + wz * wz);
                if (wl > 0)
                    (wx, wy, wz) = (wx / wl, wy / wl, wz / wl);
            }
            (ax[j], ay[j], az[j], ux[j], uy[j], uz[j]) = (tx, ty, tz, wx, wy, wz);
        }
        return (ax, ay, az, ux, uy, uz);
    }

    /// <summary>
    /// The seam strip sheet: per segment of up to <see cref="SegmentLength"/> samples of the measured
    /// part, for each leveled map a before strip and an after strip, then a plot of the step along t
    /// (<see cref="SeamCheck"/> ΔE from the texels; before in red, after in green, the 1.5 mark in grey).
    /// </summary>
    /// <param name="sources">The maps as given (face, torso) per kind, in the result's map order.</param>
    /// <param name="depth">Rows per side; default 24 × s.</param>
    public static PlanarImage Render(string title, NeckSeamResult result, IReadOnlyList<SeamMapPair> sources, int depth = 0)
    {
        if (depth <= 0)
            depth = Math.Max(8, (int)MathF.Round(24 * NeckSeamOptions.Scale(result.Face.Width)));
        var measured = result.MeasuredSamples();
        if (measured.Length == 0)
            throw new ArgumentException("No samples to show.", nameof(result));
        var mapsShown = result.Maps.Select(m => (Leveled: m, Source: sources.First(p => p.Kind == m.Kind))).ToList();
        var diffuse = result.Map(SeamMapKind.Diffuse);
        var plotMap = diffuse ?? result.Maps[0];
        var stepBefore = plotMap.StepBefore;
        var stepAfter = plotMap.StepAfter;

        var segments = new List<int[]>();
        for (var start = 0; start < measured.Length; start += SegmentLength)
            segments.Add(measured[start..Math.Min(measured.Length, start + SegmentLength)]);
        var width = Padding * 2 + Math.Max(960, Math.Min(measured.Length, SegmentLength));
        var strips = mapsShown.Sum(m => m.Leveled.Kind == SeamMapKind.Normal ? 2 * RelitAzimuths.Length : 2);
        var blockHeight = strips * (LabelHeight + 2 * depth + Padding) + LabelHeight + PlotHeight + 2 * Padding;
        var height = 34 + segments.Count * blockHeight;
        var sheet = new PlanarImage(width, height, 3);
        foreach (var plane in sheet.Planes)
            Array.Fill(plane, Background);
        DrawText(sheet, title, Padding, 8, 16);

        var y = 34;
        foreach (var segment in segments)
        {
            var first = Array.IndexOf(measured, segment[0]);
            foreach (var (leveled, source) in mapsShown)
            {
                if (leveled.Kind == SeamMapKind.Normal)
                {
                    foreach (var azimuth in RelitAzimuths)
                    {
                        foreach (var (when, f, t) in new[] { ("before", source.Face, source.Torso), ("after", leveled.Face, leveled.Torso) })
                        {
                            DrawText(sheet, $"normal {when}, relit, {Relight.Describe(azimuth)} (up = towards the face), samples {first}-{first + segment.Length - 1}", Padding, y + 3, LabelSize);
                            y += LabelHeight;
                            Paste(sheet, RelitPair(f, t, result, segment, depth, azimuth, result.NormalConvention), Padding, y);
                            y += 2 * depth + Padding;
                        }
                    }
                    continue;
                }
                DrawText(sheet, $"{leveled.Kind} before, samples {first}-{first + segment.Length - 1} (face above, torso below)", Padding, y + 3, LabelSize);
                y += LabelHeight;
                Paste(sheet, Pair(source.Face, source.Torso, result, segment, depth), Padding, y);
                y += 2 * depth + Padding;
                DrawText(sheet, $"{leveled.Kind} after", Padding, y + 3, LabelSize);
                y += LabelHeight;
                Paste(sheet, Pair(leveled.Face, leveled.Torso, result, segment, depth), Padding, y);
                y += 2 * depth + Padding;
            }
            var before = segment.Select(k => stepBefore[k]).ToArray();
            var after = segment.Select(k => stepAfter[k]).ToArray();
            var scale = Math.Max(3f, MathF.Ceiling(before.Concat(after).Where(float.IsFinite).DefaultIfEmpty(0f).Max()));
            DrawText(sheet, string.Create(CultureInfo.InvariantCulture, $"{plotMap.Kind} step along t (dE from the texels, 0 to {scale:0}): red before, mean {MeanOf(before):0.00}; green after, mean {MeanOf(after):0.00}; grey line 1.5"),
                Padding, y + 3, LabelSize);
            y += LabelHeight;
            Plot(sheet, Padding, y, segment.Length, PlotHeight, before, after, scale);
            y += PlotHeight + 2 * Padding;
        }
        return sheet;
    }

    private static double MeanOf(float[] values)
    {
        var finite = values.Where(float.IsFinite).ToList();
        return finite.Count == 0 ? double.NaN : finite.Average();
    }

    private static void Plot(PlanarImage sheet, int x0, int y0, int width, int height, float[] before, float[] after, float scale)
    {
        for (var row = 0; row < height; row++)
        {
            for (var c = 0; c < 3; c++)
                Array.Fill(sheet[c], 0.06f, (y0 + row) * sheet.Width + x0, width);
        }
        var mark = y0 + height - 1 - (int)MathF.Round(1.5f / scale * (height - 1));
        for (var c = 0; c < 3; c++)
            Array.Fill(sheet[c], 0.45f, mark * sheet.Width + x0, width);
        Line(sheet, x0, y0, height, before, scale, (0.95f, 0.25f, 0.2f));
        Line(sheet, x0, y0, height, after, scale, (0.3f, 0.9f, 0.35f));
    }

    private static void Line(PlanarImage sheet, int x0, int y0, int height, float[] values, float scale, (float R, float G, float B) colour)
    {
        var previous = -1;
        for (var j = 0; j < values.Length; j++)
        {
            if (!float.IsFinite(values[j]))
                continue;
            var row = height - 1 - (int)MathF.Round(Math.Clamp(values[j] / scale, 0f, 1f) * (height - 1));
            int from = previous < 0 ? row : Math.Min(row, previous), to = previous < 0 ? row : Math.Max(row, previous);
            for (var r = from; r <= to; r++)
            {
                var i = (y0 + r) * sheet.Width + x0 + j;
                sheet[0][i] = colour.R;
                sheet[1][i] = colour.G;
                sheet[2][i] = colour.B;
            }
            previous = row;
        }
    }

    private static void Paste(PlanarImage sheet, PlanarImage tile, int x, int y)
    {
        for (var c = 0; c < 3; c++)
        {
            for (var row = 0; row < tile.Height; row++)
            {
                for (var col = 0; col < tile.Width; col++)
                    sheet[c][(y + row) * sheet.Width + x + col] = Math.Clamp(tile[c][row * tile.Width + col], 0f, 1f);
            }
        }
    }

    private static void DrawText(PlanarImage sheet, string text, int x, int y, double size)
    {
        var glyphs = TextRaster.Render(text, size);
        var w = Math.Min(glyphs.Width, sheet.Width - x);
        var h = Math.Min(glyphs.Height, sheet.Height - y);
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                var a = glyphs.Coverage[row * glyphs.Width + col];
                if (a <= 0f)
                    continue;
                var i = (y + row) * sheet.Width + x + col;
                for (var c = 0; c < 3; c++)
                    sheet[c][i] = sheet[c][i] * (1f - a) + TextGrey * a;
            }
        }
    }
}
