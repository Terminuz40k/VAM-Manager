using VarManager.Textures.Color;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

public class ColorSpaceTests
{
    // Reference Lab values for 8-bit sRGB colours, D65 white, 2° observer (published tables, e.g. EasyRGB / Lindbloom).
    [Theory]
    [InlineData(255, 255, 255, 100.0, 0.0, 0.0)]
    [InlineData(0, 0, 0, 0.0, 0.0, 0.0)]
    [InlineData(255, 0, 0, 53.2408, 80.0925, 67.2032)]
    [InlineData(0, 255, 0, 87.7347, -86.1827, 83.1793)]
    [InlineData(0, 0, 255, 32.2970, 79.1875, -107.8602)]
    [InlineData(128, 128, 128, 53.5850, 0.0, 0.0)]
    [InlineData(255, 255, 0, 97.1393, -21.5537, 94.4780)]
    public void Srgb_to_lab_matches_reference_values(int r, int g, int b, double l, double a, double bb)
    {
        var lab = ColorSpace.SrgbToLab(r / 255.0, g / 255.0, b / 255.0);
        Assert.Equal(l, lab.L, 0.01);
        Assert.Equal(a, lab.A, 0.01);
        Assert.Equal(bb, lab.B, 0.01);
    }

    [Fact]
    public void Lab_round_trips_to_srgb()
    {
        var random = new Random(2);
        for (var i = 0; i < 1000; i++)
        {
            double r = random.NextDouble(), g = random.NextDouble(), b = random.NextDouble();
            var (r2, g2, b2) = ColorSpace.LabToSrgb(ColorSpace.SrgbToLab(r, g, b));
            Assert.Equal(r, r2, 1e-6);
            Assert.Equal(g, g2, 1e-6);
            Assert.Equal(b, b2, 1e-6);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.02)]
    [InlineData(0.04045)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void Linear_round_trips(double c) =>
        Assert.Equal(c, ColorSpace.LinearToSrgb(ColorSpace.SrgbToLinear(c)), 1e-9);

    [Fact]
    public void Image_conversion_matches_scalar_and_round_trips_8_bit()
    {
        var image = ImageIOTests.Synthetic(50, 40, 3, seed: 9);
        var lab = ColorSpace.SrgbToLab(image);
        var scalar = ColorSpace.SrgbToLab(image[0][123], image[1][123], image[2][123]);
        Assert.Equal(scalar.L, lab[0][123], 1e-3);
        Assert.Equal(scalar.A, lab[1][123], 1e-3);

        var back = ColorSpace.LabToSrgb(lab);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < image.PixelCount; i++)
                Assert.Equal(ImageIO.Quantize8(image[c][i]), ImageIO.Quantize8(back[c][i]));
        }
    }

    [Fact]
    public void Delta_e_is_euclidean_and_mean_respects_the_mask()
    {
        Assert.Equal(5.0, ColorSpace.DeltaE76(new Lab(50, 0, 0), new Lab(53, 4, 0)), 1e-12);

        var a = new PlanarImage(2, 1, 3);
        var b = new PlanarImage(2, 1, 3);
        b[0][1] = 10f;
        Assert.Equal(5.0, ColorSpace.MeanDeltaE(a, b), 1e-6);
        Assert.Equal(0.0, ColorSpace.MeanDeltaE(a, b, mask: [1f, 0f]), 1e-6);
    }
}
