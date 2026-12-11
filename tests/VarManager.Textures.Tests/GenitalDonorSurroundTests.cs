using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8b fix on the procedural layout of <see cref="GenitalMaskTests"/>: many real genitals maps are
/// black or flat colour outside the graft, so the band there isn't skin to compare the inner islands
/// with. The check then compares them with the donor's own ring skin: such maps pass, and a torso map,
/// a plain skin map or a blank map with the same surround is still refused.
/// </summary>
public class GenitalDonorSurroundTests
{
    private const int N = GenitalMaskTests.N;

    private static GenitalMaskSet Masks(int n)
    {
        var masks = GenitalMaskBuilder.Build(GenitalMaskTests.Template(), GenitalMaskTests.Torso(), GenitalMaskTests.Genitals());
        return n == masks.Resolution ? masks : masks.Resample(n);
    }

    /// <summary>The image with every texel off the graft painted one colour.</summary>
    private static PlanarImage Surround(PlanarImage image, float r, float g, float b)
    {
        var masks = Masks(N);
        for (var i = 0; i < N * N; i++)
        {
            if (masks.Graft[i] > 0f)
                continue;
            image[0][i] = r;
            image[1][i] = g;
            image[2][i] = b;
        }
        return image;
    }

    /// <summary>The image with the left half of the gutter black: a band that is partly skin, partly not.</summary>
    private static PlanarImage HalfBlack(PlanarImage image)
    {
        var masks = Masks(N);
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N / 2; x++)
            {
                var i = y * N + x;
                if (masks.Graft[i] > 0f)
                    continue;
                image[0][i] = image[1][i] = image[2][i] = 0f;
            }
        }
        return image;
    }

    public static TheoryData<string> Surrounds => ["black", "grey", "skin-coloured paint", "half black"];

    private static PlanarImage WithSurround(PlanarImage image, string surround) => surround switch
    {
        "black" => Surround(image, 0f, 0f, 0f),
        "grey" => Surround(image, 0.5f, 0.5f, 0.5f),
        "skin-coloured paint" => Surround(image, 0.82f, 0.64f, 0.52f),
        "half black" => HalfBlack(image),
        _ => throw new ArgumentOutOfRangeException(nameof(surround)),
    };

    [Theory]
    [MemberData(nameof(Surrounds))]
    public void A_genitals_map_with_a_surround_that_isnt_skin_is_usable(string surround)
    {
        var result = GenitalDonorCheck.Check(WithSurround(GenitalMaskTests.Genitals(), surround), Masks);

        Assert.True(result.Valid, string.Join("; ", result.Problems));
        Assert.True(result.ContrastAgainstRing, $"band skin {result.BandSkinShare}, spread {result.BandSpread}");
        Assert.True(result.InnerContrast > 6, $"contrast {result.InnerContrast}");
        Assert.Contains("against the ring skin", result.Report());
    }

    [Theory]
    [MemberData(nameof(Surrounds))]
    public void A_torso_map_with_the_same_surround_is_still_refused(string surround)
    {
        var result = GenitalDonorCheck.Check(WithSurround(GenitalMaskTests.Torso(), surround), Masks);

        Assert.False(result.Valid);
        Assert.True(result.ContrastAgainstRing);
        Assert.Contains(result.Problems, p => p.Contains("same skin as around them"));
        Assert.True(result.InnerContrast < GenitalDonorCheckOptions.Default.MinInnerContrast / 2, $"contrast {result.InnerContrast}");
    }

    [Fact]
    public void A_plain_skin_map_with_a_black_surround_is_refused()
    {
        var plain = new PlanarImage(N, N, 3);
        Array.Fill(plain[0], 0.8f);
        Array.Fill(plain[1], 0.62f);
        Array.Fill(plain[2], 0.52f);

        var result = GenitalDonorCheck.Check(Surround(plain, 0f, 0f, 0f), Masks);

        Assert.False(result.Valid);
        Assert.Contains(result.Problems, p => p.Contains("same skin as around them"));
    }

    [Fact]
    public void A_blank_black_map_is_refused()
    {
        var result = GenitalDonorCheck.Check(new PlanarImage(N, N, 3), Masks);

        Assert.False(result.Valid);
        Assert.Contains(result.Problems, p => p.Contains("same skin as around them"));
        Assert.Contains(result.Problems, p => p.Contains("looks like skin"));
    }

    [Fact]
    public void A_genitals_map_whose_surround_is_skin_still_uses_the_band()
    {
        // Grain like real skin round the graft: the band is skin, so it stays the reference.
        var image = GenitalMaskTests.Genitals();
        var random = new Random(5);
        for (var i = 0; i < N * N; i++)
        {
            var grain = (float)(random.NextDouble() - 0.5) * 0.04f;
            for (var c = 0; c < 3; c++)
                image[c][i] = Math.Clamp(image[c][i] + grain, 0f, 1f);
        }

        var result = GenitalDonorCheck.Check(image, Masks);

        Assert.True(result.Valid, string.Join("; ", result.Problems));
        Assert.False(result.ContrastAgainstRing, $"band skin {result.BandSkinShare}, spread {result.BandSpread}");
        Assert.Contains("against the skin outside the graft", result.Report());
    }
}
