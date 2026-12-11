using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// The procedural genitals layout of the T11-8 tests (<c>GenitalMaskTests</c>): a 512 px wire-line
/// template with two inner islands, a ring with a mesh hole (the vulva opening) and an anus patch below
/// it, and a hip patch; a smooth torso map and a genitals map that is the torso with the inner islands,
/// the opening area and a stray spot on the hip patch repainted. A plain class (no tests), so the app
/// tests can link it too (T11-8d).
/// </summary>
internal static class GenitalLayout
{
    internal const int N = 512;
    private const int Cell = 8;

    // Layout, in pixels of the 512 template. Each island is a grid of 8 px cells on its rectangle.
    internal static readonly (int X0, int Y0, int X1, int Y1) InnerA = (200, 40, 312, 104);
    internal static readonly (int X0, int Y0, int X1, int Y1) InnerB = (216, 128, 296, 200);
    internal static readonly (int X0, int Y0, int X1, int Y1) Ring = (160, 240, 352, 456);
    internal static readonly (int X0, int Y0, int X1, int Y1) Hole = (232, 296, 280, 360);
    internal static readonly (int X0, int Y0, int X1, int Y1) Hip = (16, 320, 96, 384);
    internal static readonly (int X, int Y, int R) Anus = (256, 420, 12);
    internal static readonly (int X, int Y, int R) HipSpot = (56, 352, 10);

    /// <summary>White with 1 px dark grid lines over each island; the hole's inner lines are left out, so it's one large cell.</summary>
    internal static PlanarImage Template()
    {
        var image = new PlanarImage(N, N, 3);
        foreach (var plane in image.Planes)
            Array.Fill(plane, 1f);
        void Line(int x, int y)
        {
            for (var c = 0; c < 3; c++)
                image[c][y * N + x] = 0.3f;
        }
        foreach (var (x0, y0, x1, y1) in new[] { InnerA, InnerB, Ring, Hip })
        {
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var onGrid = (x - x0) % Cell == 0 || (y - y0) % Cell == 0;
                    var inHole = x > Hole.X0 && x < Hole.X1 && y > Hole.Y0 && y < Hole.Y1;
                    if (onGrid && !((x0, y0) == (Ring.X0, Ring.Y0) && inHole))
                        Line(x, y);
                }
            }
        }
        return image;
    }

    internal static PlanarImage Torso()
    {
        var image = new PlanarImage(N, N, 3);
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                image[0][i] = 0.80f + 0.05f * x / N;
                image[1][i] = 0.62f + 0.04f * y / N;
                image[2][i] = 0.52f;
            }
        }
        return image;
    }

    /// <summary>The torso, with the inner islands pink, the ring painted within 8 px of the hole and on the anus, and a stray spot on the hip patch.</summary>
    internal static PlanarImage Genitals()
    {
        var image = Torso();
        void Paint(int i, float r, float g, float b)
        {
            image[0][i] = r;
            image[1][i] = g;
            image[2][i] = b;
        }
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                if (Inside(InnerA, x, y) || Inside(InnerB, x, y))
                    Paint(i, 0.85f, 0.45f, 0.55f);
                else if (Inside(Ring, x, y) && x >= Hole.X0 - 8 && x <= Hole.X1 + 8 && y >= Hole.Y0 - 8 && y <= Hole.Y1 + 8)
                    Paint(i, 0.75f, 0.45f, 0.45f);
                else if (Square(x - Anus.X) + Square(y - Anus.Y) <= Anus.R * Anus.R)
                    Paint(i, 0.45f, 0.35f, 0.35f);
                else if (Square(x - HipSpot.X) + Square(y - HipSpot.Y) <= HipSpot.R * HipSpot.R)
                    Paint(i, 0.6f, 0.4f, 0.3f);
            }
        }
        return image;
    }

    internal static int Square(int v) => v * v;

    internal static bool Inside((int X0, int Y0, int X1, int Y1) box, int x, int y) => x >= box.X0 && x <= box.X1 && y >= box.Y0 && y <= box.Y1;
}
