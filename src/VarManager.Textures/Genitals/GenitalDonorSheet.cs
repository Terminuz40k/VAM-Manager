using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Genitals;

/// <summary>
/// The donor list as one review image (T11-8b): a row per donor with its thumbnail (inner islands left,
/// opening zone right), name, where it is, whether it can be used, and its problems and warnings. Text
/// colours: green usable, red rejected, amber warnings.
/// </summary>
public static class GenitalDonorSheet
{
    private const int Padding = 10;
    private const int TitleHeight = 36;
    private const int TextWidth = 760;
    private const int LineHeight = 19;
    private const int WrapChars = 110;
    private const float Background = 0.12f;
    private static readonly float[] White = [0.93f, 0.93f, 0.93f];
    private static readonly float[] Grey = [0.65f, 0.65f, 0.65f];
    private static readonly float[] Green = [0.45f, 0.9f, 0.5f];
    private static readonly float[] Red = [1f, 0.45f, 0.4f];
    private static readonly float[] Amber = [1f, 0.8f, 0.3f];

    public static PlanarImage Render(IReadOnlyList<GenitalDonor> donors, string? defaultDonor = null, string title = "T11-8b genitals donors", int thumbHeight = 192)
    {
        var defaultKey = Core.TextureSets.GenitalDonorKeys.Resolve(null, null, defaultDonor);
        var thumbs = donors.Select(d => LoadThumb(d.ThumbnailPath)).ToList();
        var thumbWidth = Math.Max(2 * thumbHeight + 6, thumbs.Where(t => t is not null).Select(t => t!.Width).DefaultIfEmpty(0).Max());
        var rows = donors.Select(Lines).ToList();
        var rowHeights = rows.Select(r => Math.Max(thumbHeight, r.Count * LineHeight) + Padding).ToList();
        var width = Padding + thumbWidth + Padding + TextWidth + Padding;
        var height = TitleHeight + rowHeights.Sum() + Padding;
        var sheet = new PlanarImage(width, height, 3);
        for (var c = 0; c < 3; c++)
            Array.Fill(sheet[c], Background);
        Text(sheet, $"{title}: {donors.Count} donors, {donors.Count(d => d.Valid)} usable; default: {defaultKey}", Padding, 10, 17, width - 2 * Padding, White);

        var y = TitleHeight;
        for (var i = 0; i < donors.Count; i++)
        {
            if (thumbs[i] is { } thumb)
                Paste(sheet, thumb, Padding, y);
            else
                Text(sheet, "no thumbnail", Padding + 8, y + thumbHeight / 2 - 8, 13, thumbWidth, Grey);
            var ty = y;
            foreach (var (text, colour, size) in rows[i])
            {
                Text(sheet, text, Padding + thumbWidth + Padding, ty, size, TextWidth, colour);
                ty += LineHeight;
            }
            y += rowHeights[i];
        }

        List<(string Text, float[] Colour, double Size)> Lines(GenitalDonor donor)
        {
            var lines = new List<(string, float[], double)>();
            var tags = new List<string>();
            if (Core.TextureSets.GenitalDonorKeys.Same(donor.Key, defaultKey))
                tags.Add("default");
            if (donor.Source.IsFallback)
                tags.Add("fallback");
            lines.Add((donor.Name + (tags.Count > 0 ? $"  [{string.Join(", ", tags)}]" : ""), White, 15));
            lines.Add(($"{donor.Source.Origin}: {donor.Source.Location}", Grey, 12));
            var maps = string.Join(", ", new[] { ("D", donor.Source.Diffuse), ("S", donor.Source.Specular), ("G", donor.Source.Gloss), ("N", donor.Source.Normal) }
                .Where(m => m.Item2 is not null).Select(m => m.Item1));
            lines.Add((donor.Valid ? $"Usable. {donor.Resolution} px, maps {maps}" : "Rejected", donor.Valid ? Green : Red, 13));
            foreach (var problem in donor.Problems)
                lines.AddRange(Wrap(problem).Select(l => (l, Red, 12.0)));
            foreach (var warning in donor.Warnings)
                lines.AddRange(Wrap("Warning: " + warning).Select(l => (l, Amber, 12.0)));
            return lines;
        }
        return sheet;
    }

    private static IEnumerable<string> Wrap(string text)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > WrapChars)
            {
                yield return line;
                line = "   " + word;
            }
            else
            {
                line = line.Length == 0 ? word : line + " " + word;
            }
        }
        if (line.Length > 0)
            yield return line;
    }

    private static PlanarImage? LoadThumb(string? path)
    {
        if (path is null || !File.Exists(path))
            return null;
        try
        {
            return SheetImages.ToRgb(ImageIO.Load(path).Image);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    private static void Paste(PlanarImage sheet, PlanarImage tile, int x, int y)
    {
        var h = Math.Min(tile.Height, sheet.Height - y);
        var w = Math.Min(tile.Width, sheet.Width - x);
        for (var c = 0; c < 3; c++)
        {
            for (var row = 0; row < h; row++)
                Array.Copy(tile[c], row * tile.Width, sheet[c], (y + row) * sheet.Width + x, w);
        }
    }

    private static void Text(PlanarImage sheet, string text, int x, int y, double size, int maxWidth, float[] colour)
    {
        var glyphs = TextRaster.Render(text, size);
        var w = Math.Min(glyphs.Width, Math.Min(maxWidth, sheet.Width - x));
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
                    sheet[c][i] = sheet[c][i] * (1f - a) + colour[c] * a;
            }
        }
    }
}
