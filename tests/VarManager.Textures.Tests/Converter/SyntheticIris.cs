using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// Procedural eye images for T11-12 (no real eye maps in tests): irises with radial fibres and a
/// darker limbus ring, near-black pupils (each with its own centre), on a plain background; and the
/// decoy a DAZ-style layout has, a white sclera disc with a dark hole in the middle.
/// </summary>
internal static class SyntheticIris
{
    public sealed record Iris(SourceEye Eye, (float R, float G, float B) Color, double PupilSoftness = 1);

    /// <summary>A sclera disc: white with faint veins and a dark hole of <paramref name="hole"/> × the radius.</summary>
    public sealed record ScleraDisc(double X, double Y, double R, double Hole = 0.2);

    /// <summary>A plain painted ring round an iris (drawn under it): a disc of one colour, as some eye maps paint a grey limbal ring round the fibrous iris.</summary>
    public sealed record Ring(double X, double Y, double R, (float R, float G, float B) Color);

    public static PlanarImage Paint(int width, int height, (float R, float G, float B) background, IEnumerable<Iris> irises, IEnumerable<ScleraDisc>? sclera = null, IEnumerable<Ring>? rings = null)
    {
        var image = new PlanarImage(width, height, 3);
        for (var i = 0; i < image.PixelCount; i++)
            (image[0][i], image[1][i], image[2][i]) = background;
        foreach (var ring in rings ?? [])
            Disc(image, ring.X, ring.Y, ring.R, 1, (_, _, _, _) => ring.Color);
        foreach (var s in sclera ?? [])
        {
            Disc(image, s.X, s.Y, s.R, 1, (x, y, r, a) =>
            {
                var vein = 0.06 * Math.Max(0, Math.Sin(a * 13 + r * 0.11) * Math.Sin(a * 7 - r * 0.05));
                return ((float)(0.88 - 0.02 * vein), (float)(0.84 - 0.6 * vein), (float)(0.82 - 0.6 * vein));
            });
            Disc(image, s.X, s.Y, s.R * s.Hole, 1, (_, _, _, _) => (0.06f, 0.07f, 0.07f));
        }
        foreach (var iris in irises)
        {
            var (p, q) = (iris.Eye.Pupil, iris.Eye.Iris);
            Disc(image, q.X, q.Y, q.R, 1, (x, y, r, a) =>
            {
                var t = r / q.R;
                // Radial fibres (angle only) and a few crypts; a darker limbus ring at the rim.
                var fibre = 0.18 * Math.Sin(a * 37) * Math.Sin(a * 11 + 1.3) + 0.08 * Math.Sin(a * 91 + r * 0.02);
                var limbus = t > 0.88 ? 1 - 0.55 * (t - 0.88) / 0.12 : 1;
                var k = (1 + fibre) * limbus;
                return ((float)Math.Clamp(iris.Color.R * k, 0, 1), (float)Math.Clamp(iris.Color.G * k, 0, 1), (float)Math.Clamp(iris.Color.B * k, 0, 1));
            });
            Disc(image, p.X, p.Y, p.R, iris.PupilSoftness, (_, _, _, _) => (0.02f, 0.02f, 0.025f));
        }
        return image;
    }

    /// <summary>Paints a disc (edge anti-aliased over <paramref name="softness"/> texels) with a colour per texel (x, y, r, angle).</summary>
    private static void Disc(PlanarImage image, double cx, double cy, double radius, double softness, Func<double, double, double, double, (float R, float G, float B)> color)
    {
        var reach = radius + softness + 2;
        for (var y = Math.Max(0, (int)(cy - reach)); y <= Math.Min(image.Height - 1, (int)(cy + reach)); y++)
        {
            for (var x = Math.Max(0, (int)(cx - reach)); x <= Math.Min(image.Width - 1, (int)(cx + reach)); x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                var r = Math.Sqrt(dx * dx + dy * dy);
                var cover = Math.Clamp((radius - r) / softness + 0.5, 0, 1);
                if (cover <= 0)
                    continue;
                var c = color(x + 0.5, y + 0.5, r, Math.Atan2(dy, dx));
                var i = y * image.Width + x;
                image[0][i] = (float)(image[0][i] * (1 - cover) + c.R * cover);
                image[1][i] = (float)(image[1][i] * (1 - cover) + c.G * cover);
                image[2][i] = (float)(image[2][i] * (1 - cover) + c.B * cover);
            }
        }
    }

    public static SourceEye Eye(double px, double py, double pr, double ix, double iy, double ir) =>
        new(new EyeCircle(px, py, pr), new EyeCircle(ix, iy, ir));
}
