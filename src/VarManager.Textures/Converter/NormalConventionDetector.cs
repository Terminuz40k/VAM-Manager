using System.Globalization;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Converter;

/// <summary>
/// Tells a tangent-space normal map's green convention from the map itself (docs/phase2/SPEC.md
/// O5, 15.7): the slopes of a real surface are a gradient, so their curl, ∂p/∂v − ∂q/∂u, is zero.
/// Read with the wrong green sign, q flips and the curl becomes ∂p/∂v + ∂q/∂u, which is not. Each
/// texel whose two curls differ clearly votes for the convention with the smaller one.
/// </summary>
/// <remarks>
/// Voting per texel, not summing, keeps seams and gutters (where neither reading is a gradient)
/// from deciding. A relief that is a sum of a function of u and one of v has no curl either way,
/// and a flat map has none at all: then there are too few votes, or no clear majority, and the
/// caller falls back to its default. Every texel is computed on its own and the votes are counted
/// per row, then summed in row order: the result never depends on thread timing.
/// </remarks>
public static class NormalConventionDetector
{
    /// <summary>The share of votes the winner needs.</summary>
    public const double MinShare = 0.65;

    /// <summary>The votes needed before any answer is given.</summary>
    public const int MinVotes = 1000;

    /// <summary>How much the two curls must differ, in slope per texel, for a texel to vote (above 8-bit noise).</summary>
    public const double MinDifference = 0.004;

    /// <summary>Slopes above this (gutters, broken texels) keep a texel out of the vote.</summary>
    public const float MaxSlope = 4f;

    /// <summary>Counts the votes over every given map; null images are skipped.</summary>
    public static NormalConventionVote Detect(IEnumerable<PlanarImage?> maps)
    {
        long openGl = 0, directX = 0;
        foreach (var image in maps)
        {
            if (image is null)
                continue;
            var (gl, dx) = Votes(image);
            openGl += gl;
            directX += dx;
        }
        return new NormalConventionVote(openGl, directX);
    }

    private static (long OpenGL, long DirectX) Votes(PlanarImage image)
    {
        var slopes = NormalSlopes.Decode(image, NormalConvention.OpenGL);
        int w = image.Width, h = image.Height;
        float[] p = slopes[0], q = slopes[1];
        var gl = new long[h];
        var dx = new long[h];
        Parallel.For(1, h - 1, y =>
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (!Usable(i) || !Usable(i - 1) || !Usable(i + 1) || !Usable(i - w) || !Usable(i + w))
                    continue;
                // +v is up the image (row y − 1), +u is right.
                var dpdv = (p[i - w] - p[i + w]) / 2.0;
                var dqdu = (q[i + 1] - q[i - 1]) / 2.0;
                var difference = Math.Abs(dpdv + dqdu) - Math.Abs(dpdv - dqdu);
                if (difference > MinDifference)
                    gl[y]++;
                else if (difference < -MinDifference)
                    dx[y]++;
            }
        });
        long totalGl = 0, totalDx = 0;
        for (var y = 0; y < h; y++)
        {
            totalGl += gl[y];
            totalDx += dx[y];
        }
        return (totalGl, totalDx);

        bool Usable(int i) => Math.Abs(p[i]) <= MaxSlope && Math.Abs(q[i]) <= MaxSlope;
    }
}

/// <summary>The votes of <see cref="NormalConventionDetector.Detect"/>.</summary>
/// <param name="OpenGL">Texels whose slopes are a gradient only with green = +V.</param>
/// <param name="DirectX">Texels whose slopes are a gradient only with green = −V.</param>
public sealed record NormalConventionVote(long OpenGL, long DirectX)
{
    public long Votes => OpenGL + DirectX;

    /// <summary>The winner's share of the votes (0 when there are none).</summary>
    public double Share => Votes == 0 ? 0 : (double)Math.Max(OpenGL, DirectX) / Votes;

    /// <summary>The convention the votes clearly pick, or null when they don't.</summary>
    public NormalConvention? Convention =>
        Votes < NormalConventionDetector.MinVotes || Share < NormalConventionDetector.MinShare ? null
        : OpenGL > DirectX ? NormalConvention.OpenGL : NormalConvention.DirectX;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Votes} texels voted, {OpenGL} for green = +V (opengl), {DirectX} for green = -V (directx), {100 * Share:0.0} % agree");
}
