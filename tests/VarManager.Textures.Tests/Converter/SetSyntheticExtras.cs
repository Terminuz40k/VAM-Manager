using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// Procedural extras for the bulk set job's tests (T11-13): make-up faces, lip maps and eye maps
/// made from a plain face image or from nothing. The positions are arbitrary fractions of the image,
/// not taken from any DAZ layout (texture rule 7); they only have to be the same every time.
/// </summary>
internal static class SetSyntheticExtras
{
    private static readonly (float R, float G, float B)[] Colours =
        [(0.55f, 0.15f, 0.45f), (0.15f, 0.35f, 0.6f), (0.7f, 0.25f, 0.1f), (0.2f, 0.5f, 0.25f)];

    /// <summary>
    /// The face with soft make-up painted on: two coloured patches at mid height and a red patch
    /// lower down, in colour <paramref name="variant"/>.
    /// </summary>
    public static PlanarImage Makeup(PlanarImage face, int variant)
    {
        var image = Rgb(face);
        var colour = Colours[variant % Colours.Length];
        Paint(image, 0.34, 0.42, 0.08, colour, 0.75f);
        Paint(image, 0.66, 0.42, 0.08, colour, 0.75f);
        Paint(image, 0.5, 0.72, 0.07, (0.75f, 0.12f, 0.18f), 0.6f + 0.1f * (variant % 3));
        return image;
    }

    /// <summary>A lip map: black, except a small rectangle of the face tinted towards <paramref name="variant"/>'s red.</summary>
    public static PlanarImage Lips(PlanarImage face, int variant)
    {
        var source = Rgb(face);
        var image = new PlanarImage(source.Width, source.Height, 3);
        int x0 = (int)(0.4 * source.Width), x1 = (int)(0.6 * source.Width), y0 = (int)(0.68 * source.Height), y1 = (int)(0.78 * source.Height);
        var tint = variant % 2 == 0 ? (R: 0.85f, G: 0.2f, B: 0.25f) : (R: 0.6f, G: 0.2f, B: 0.45f);
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = y * image.Width + x;
                var l = 0.3f + 0.7f * (0.2126f * source[0][i] + 0.7152f * source[1][i] + 0.0722f * source[2][i]);
                image[0][i] = tint.R * l;
                image[1][i] = tint.G * l;
                image[2][i] = tint.B * l;
            }
        }
        return image;
    }

    /// <summary>An eye map: dark ground, two near-white sclera discs in the top half, two coloured iris discs with black pupils below.</summary>
    public static PlanarImage Eyes(int size, int variant)
    {
        var image = new PlanarImage(size, size, 3);
        var iris = Colours[variant % Colours.Length];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double u = (x + 0.5) / size, v = (y + 0.5) / size;
                var i = y * size + x;
                (float R, float G, float B) c = (0.05f, 0.03f, 0.03f);
                foreach (var cx in new[] { 0.25, 0.75 })
                {
                    var top = Math.Sqrt((u - cx) * (u - cx) + (v - 0.25) * (v - 0.25));
                    var bottom = Math.Sqrt((u - cx) * (u - cx) + (v - 0.75) * (v - 0.75));
                    if (top < 0.22)
                        c = (0.92f, 0.9f, 0.88f);
                    if (bottom < 0.2)
                        c = bottom < 0.07 ? (0.02f, 0.02f, 0.02f) : (iris.R * (float)(1 - bottom), iris.G * (float)(1 - bottom), iris.B * (float)(1 - bottom));
                }
                image[0][i] = c.R;
                image[1][i] = c.G;
                image[2][i] = c.B;
            }
        }
        return image;
    }

    private static PlanarImage Rgb(PlanarImage image) =>
        image.Channels == 3 ? image.Clone() : Review.SheetImages.ToRgb(image);

    private static void Paint(PlanarImage image, double cu, double cv, double radius, (float R, float G, float B) colour, float strength)
    {
        int w = image.Width, h = image.Height;
        var r = radius * Math.Min(w, h);
        int x0 = Math.Max(0, (int)(cu * w - 2 * r)), x1 = Math.Min(w, (int)(cu * w + 2 * r));
        int y0 = Math.Max(0, (int)(cv * h - 2 * r)), y1 = Math.Min(h, (int)(cv * h + 2 * r));
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                double dx = x + 0.5 - cu * w, dy = (y + 0.5 - cv * h) * 1.8;
                var a = strength * (float)Math.Exp(-(dx * dx + dy * dy) / (2 * r * r / 2));
                if (a < 0.002f)
                    continue;
                var i = y * w + x;
                var l = 0.2126f * image[0][i] + 0.7152f * image[1][i] + 0.0722f * image[2][i];
                var shade = 0.4f + 0.9f * l;
                image[0][i] = image[0][i] * (1 - a) + colour.R * shade * a;
                image[1][i] = image[1][i] * (1 - a) + colour.G * shade * a;
                image[2][i] = image[2][i] * (1 - a) + colour.B * shade * a;
            }
        }
    }
}
