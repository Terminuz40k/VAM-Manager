using System.Globalization;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Converter;

/// <summary>
/// Tells a tangent-space normal map's green convention from the map itself (docs/phase2/SPEC.md
/// O5, 15.7): the slopes of a real surface are a gradient, so their curl, ∂p/∂v − ∂q/∂u, is zero.
/// Read with the wrong green sign, q flips and the curl becomes ∂p/∂v + ∂q/∂u, which is not. Two
/// measures, which must agree: a <b>vote</b> (each texel whose two curls differ clearly votes for
/// the convention with the smaller one) and the <b>curl-energy ratio</b> of O5 (per convention,
/// the curl's energy over the divergence's, ∂p/∂u ± ∂q/∂v; the right one is clearly lower).
/// </summary>
/// <remarks>
/// Voting per texel keeps seams and gutters (where neither reading is a gradient) from deciding;
/// the energy ratio weighs strong relief more and is what O5 measured on real VaM maps. A relief
/// that is a sum of a function of u and one of v has no curl either way, and a flat map has none
/// at all: then the votes are too few or split, the ratio is near 1, and the caller falls back
/// to its default, reporting the answer as uncertain. Every texel is computed on its own and the
/// sums are taken per row, then in row order: the result never depends on thread timing.
/// </remarks>
public static class NormalConventionDetector
{
    /// <summary>The share of votes the winner needs.</summary>
    public const double MinShare = 0.65;

    /// <summary>The votes needed before any answer is given.</summary>
    public const int MinVotes = 1000;

    /// <summary>How much the two curls must differ, in slope per texel, for a texel to vote (above 8-bit noise).</summary>
    public const double MinDifference = 0.004;

    /// <summary>
    /// How many times lower the winner's curl-energy ratio must be than the other convention's.
    /// O5 measured 1.5× to 180× on real VaM skin maps, over 10⁴ on synthetic ones.
    /// </summary>
    public const double MinEnergyRatio = 1.3;

    /// <summary>Slopes above this (gutters, broken texels) keep a texel out of both measures.</summary>
    public const float MaxSlope = 4f;

    /// <summary>Both measures over every given map, pooled; null images are skipped.</summary>
    public static NormalConventionVote Detect(IEnumerable<PlanarImage?> maps) =>
        DetectEach(maps.Select((image, k) => (k.ToString(CultureInfo.InvariantCulture), image))).Pooled;

    /// <summary>Both measures for each named map, and pooled over all of them; null images are skipped.</summary>
    public static NormalConventionDetection DetectEach(IEnumerable<(string Name, PlanarImage? Image)> maps)
    {
        var each = new List<(string, NormalConventionVote)>();
        foreach (var (name, image) in maps)
        {
            if (image is not null)
                each.Add((name, Measure(image)));
        }
        var pooled = new NormalConventionVote(each.Sum(e => e.Item2.OpenGL), each.Sum(e => e.Item2.DirectX),
            each.Sum(e => e.Item2.CurlOpenGL), each.Sum(e => e.Item2.CurlDirectX),
            each.Sum(e => e.Item2.DivergenceOpenGL), each.Sum(e => e.Item2.DivergenceDirectX));
        return new NormalConventionDetection(each, pooled);
    }

    private static NormalConventionVote Measure(PlanarImage image)
    {
        var slopes = NormalSlopes.Decode(image, NormalConvention.OpenGL);
        int w = image.Width, h = image.Height;
        float[] p = slopes[0], q = slopes[1];
        var gl = new long[h];
        var dx = new long[h];
        // Per row: curl and divergence energy read as OpenGL (q as decoded) and as DirectX (q flipped).
        var energy = new double[h, 4];
        Parallel.For(1, Math.Max(1, h - 1), y =>
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (!Usable(i) || !Usable(i - 1) || !Usable(i + 1) || !Usable(i - w) || !Usable(i + w))
                    continue;
                // +v is up the image (row y − 1), +u is right.
                var dpdv = (p[i - w] - p[i + w]) / 2.0;
                var dqdu = (q[i + 1] - q[i - 1]) / 2.0;
                var dpdu = (p[i + 1] - p[i - 1]) / 2.0;
                var dqdv = (q[i - w] - q[i + w]) / 2.0;
                double curlGl = dpdv - dqdu, curlDx = dpdv + dqdu, divGl = dpdu + dqdv, divDx = dpdu - dqdv;
                energy[y, 0] += curlGl * curlGl;
                energy[y, 1] += curlDx * curlDx;
                energy[y, 2] += divGl * divGl;
                energy[y, 3] += divDx * divDx;
                var difference = Math.Abs(curlDx) - Math.Abs(curlGl);
                if (difference > MinDifference)
                    gl[y]++;
                else if (difference < -MinDifference)
                    dx[y]++;
            }
        });
        long totalGl = 0, totalDx = 0;
        double cGl = 0, cDx = 0, dGl = 0, dDx = 0;
        for (var y = 0; y < h; y++)
        {
            totalGl += gl[y];
            totalDx += dx[y];
            cGl += energy[y, 0];
            cDx += energy[y, 1];
            dGl += energy[y, 2];
            dDx += energy[y, 3];
        }
        return new NormalConventionVote(totalGl, totalDx, cGl, cDx, dGl, dDx);

        bool Usable(int i) => Math.Abs(p[i]) <= MaxSlope && Math.Abs(q[i]) <= MaxSlope;
    }
}

/// <summary>What <see cref="NormalConventionDetector.DetectEach"/> found: per map and pooled (the pooled answer is the one used).</summary>
public sealed record NormalConventionDetection(IReadOnlyList<(string Name, NormalConventionVote Vote)> Maps, NormalConventionVote Pooled);

/// <summary>The two measures of <see cref="NormalConventionDetector"/>.</summary>
/// <param name="OpenGL">Texels whose slopes are a gradient only with green = +V.</param>
/// <param name="DirectX">Texels whose slopes are a gradient only with green = −V.</param>
/// <param name="CurlOpenGL">Curl energy read with green = +V.</param>
/// <param name="CurlDirectX">Curl energy read with green = −V.</param>
/// <param name="DivergenceOpenGL">Divergence energy read with green = +V.</param>
/// <param name="DivergenceDirectX">Divergence energy read with green = −V.</param>
public sealed record NormalConventionVote(long OpenGL, long DirectX,
    double CurlOpenGL = 0, double CurlDirectX = 0, double DivergenceOpenGL = 0, double DivergenceDirectX = 0)
{
    public long Votes => OpenGL + DirectX;

    /// <summary>The winner's share of the votes (0 when there are none).</summary>
    public double Share => Votes == 0 ? 0 : (double)Math.Max(OpenGL, DirectX) / Votes;

    /// <summary>The convention the votes clearly pick, or null when they don't.</summary>
    public NormalConvention? VoteConvention =>
        Votes < NormalConventionDetector.MinVotes || Share < NormalConventionDetector.MinShare ? null
        : OpenGL > DirectX ? NormalConvention.OpenGL : NormalConvention.DirectX;

    /// <summary>Curl energy over divergence energy read as OpenGL (∞ with no divergence).</summary>
    public double RatioOpenGL => DivergenceOpenGL > 0 ? CurlOpenGL / DivergenceOpenGL : double.PositiveInfinity;

    /// <summary>Curl energy over divergence energy read as DirectX (∞ with no divergence).</summary>
    public double RatioDirectX => DivergenceDirectX > 0 ? CurlDirectX / DivergenceDirectX : double.PositiveInfinity;

    /// <summary>How many times lower the better convention's ratio is than the other's (1 when they tie or can't be told).</summary>
    public double EnergyRatio
    {
        get
        {
            double lo = Math.Min(RatioOpenGL, RatioDirectX), hi = Math.Max(RatioOpenGL, RatioDirectX);
            if (!double.IsFinite(hi))
                return 1;
            return lo > 0 ? hi / lo : hi > 0 ? double.PositiveInfinity : 1;
        }
    }

    /// <summary>The convention the curl-energy ratio clearly picks, or null when it doesn't.</summary>
    public NormalConvention? EnergyConvention =>
        EnergyRatio < NormalConventionDetector.MinEnergyRatio ? null
        : RatioOpenGL < RatioDirectX ? NormalConvention.OpenGL : NormalConvention.DirectX;

    /// <summary>The convention both measures clearly pick, or null when either is weak or they disagree.</summary>
    public NormalConvention? Convention => VoteConvention is { } v && EnergyConvention == v ? v : null;

    /// <summary>Why there is no answer, or null when there is one.</summary>
    public string? Doubt =>
        Convention is not null ? null
        : VoteConvention is { } v && EnergyConvention is { } e && v != e ? "the vote and the curl-energy ratio disagree"
        : VoteConvention is null && EnergyConvention is null ? "both measures are weak"
        : VoteConvention is null ? "the vote is weak" : "the curl-energy ratio is weak";

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Votes} texels voted, {OpenGL} for green = +V (opengl), {DirectX} for green = -V (directx), {100 * Share:0.0} % agree; "
        + $"curl/divergence energy {RatioOpenGL:0.####} read as opengl, {RatioDirectX:0.####} as directx, {Format(EnergyRatio)}x apart");

    private static string Format(double ratio) => double.IsFinite(ratio) ? ratio.ToString("0.0", CultureInfo.InvariantCulture) : "inf";
}
