using System.Globalization;
using VarManager.Textures.Converter;
using VarManager.Textures.Filters;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-12: the circle fit on procedural eye images with known circles: a loose iris off-centre on a
/// dark or a light background, several sizes and pupil shares, a soft pupil, two irises side by side
/// of slightly different sizes, a DAZ-style layout whose sclera discs (white, with a dark hole) must
/// not pass for irises, and an image with no eye.
/// </summary>
public class EyeCircleFitTests(ITestOutputHelper output)
{
    /// <summary>Iris centre and radius: within this share of the iris radius.</summary>
    private const double IrisLimit = 0.01;

    /// <summary>Pupil centre and radius: within this share of the iris radius.</summary>
    private const double PupilLimit = 0.015;

    private static readonly (float, float, float) Black = (0.01f, 0.01f, 0.01f);
    private static readonly (float, float, float) White = (0.92f, 0.92f, 0.9f);
    private static readonly (float, float, float) Blue = (0.30f, 0.42f, 0.55f);
    private static readonly (float, float, float) Brown = (0.30f, 0.18f, 0.10f);
    private static readonly (float, float, float) Green = (0.40f, 0.45f, 0.22f);

    private void AssertFits(SourceEye expected, SourceEye found, string label)
    {
        var r = expected.Iris.R;
        double Off(EyeCircle a, EyeCircle b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) / r;
        var errors = (IrisCentre: Off(expected.Iris, found.Iris), IrisRadius: Math.Abs(expected.Iris.R - found.Iris.R) / r,
            PupilCentre: Off(expected.Pupil, found.Pupil), PupilRadius: Math.Abs(expected.Pupil.R - found.Pupil.R) / r);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}: iris centre {100 * errors.IrisCentre:0.00} %, radius {100 * errors.IrisRadius:0.00} %; pupil centre {100 * errors.PupilCentre:0.00} %, radius {100 * errors.PupilRadius:0.00} % of the iris radius ({found})"));
        Assert.True(errors.IrisCentre <= IrisLimit && errors.IrisRadius <= IrisLimit, $"{label}: iris {found.Iris} vs {expected.Iris}");
        Assert.True(errors.PupilCentre <= PupilLimit && errors.PupilRadius <= PupilLimit, $"{label}: pupil {found.Pupil} vs {expected.Pupil}");
    }

    public static TheoryData<string, double, double, double, double, double, double, string, double> LooseIrises => new()
    {
        // label, pupil x, y, r, iris x, y, r, background, pupil softness
        { "centred blue on black", 256, 256, 70, 256, 256, 200, "black", 1 },
        { "off-centre brown on white", 230, 285, 52, 241, 272, 150, "white", 1 },
        { "small, large pupil", 300, 200, 55, 296, 204, 95, "black", 1 },
        { "large, small pupil, off-centre pupil", 250, 262, 58, 262, 256, 215, "white", 1 },
        { "soft pupil", 256, 256, 80, 256, 256, 190, "black", 8 },
    };

    [Theory]
    [MemberData(nameof(LooseIrises))]
    public void A_loose_iris_is_found_within_1_percent_of_its_radius(string label, double px, double py, double pr, double ix, double iy, double ir, string background, double softness)
    {
        var eye = SyntheticIris.Eye(px, py, pr, ix, iy, ir);
        var color = label.Contains("brown") ? Brown : Blue;
        var image = SyntheticIris.Paint(512, 512, background == "black" ? Black : White, [new SyntheticIris.Iris(eye, color, softness)]);

        var fit = EyeCircleFit.Fit(image);

        var found = Assert.Single(fit.Eyes);
        AssertFits(eye, found, label);
    }

    [Fact]
    public void Two_irises_side_by_side_are_found_left_to_right()
    {
        var left = SyntheticIris.Eye(262, 250, 60, 256, 256, 180);
        var right = SyntheticIris.Eye(760, 262, 66, 768, 258, 186);
        var image = SyntheticIris.Paint(1024, 512, Black, [new SyntheticIris.Iris(right, Green), new SyntheticIris.Iris(left, Green)]);

        var fit = EyeCircleFit.Fit(image);

        Assert.Equal(2, fit.Eyes.Count);
        AssertFits(left, fit.Eyes[0], "left");
        AssertFits(right, fit.Eyes[1], "right");
    }

    [Fact]
    public void In_a_daz_style_layout_the_irises_are_found_and_not_the_sclera_discs()
    {
        // Sclera discs (white, a dark hole in the middle) in the top half, irises in the bottom half.
        var left = SyntheticIris.Eye(256, 768, 60, 256, 768, 170);
        var right = SyntheticIris.Eye(768, 768, 60, 768, 768, 170);
        var image = SyntheticIris.Paint(1024, 1024, Black, [new SyntheticIris.Iris(left, Blue), new SyntheticIris.Iris(right, Blue)],
            [new SyntheticIris.ScleraDisc(256, 256, 230), new SyntheticIris.ScleraDisc(768, 256, 230)]);

        var fit = EyeCircleFit.Fit(image);

        Assert.Equal(2, fit.Eyes.Count);
        AssertFits(left, fit.Eyes[0], "left");
        AssertFits(right, fit.Eyes[1], "right");
    }

    [Fact]
    public void An_iris_inside_a_sclera_disc_is_found_not_the_disc()
    {
        // One disc per eye (a G9-like layout): the iris sits in a sclera disc on a coloured ground.
        var eye = SyntheticIris.Eye(512, 300, 70, 512, 300, 200);
        var image = SyntheticIris.Paint(1024, 600, (0.38f, 0.17f, 0.15f), [new SyntheticIris.Iris(eye, Brown)], [new SyntheticIris.ScleraDisc(512, 300, 290, Hole: 0)]);

        var fit = EyeCircleFit.Fit(image);

        AssertFits(eye, Assert.Single(fit.Eyes), "iris in a sclera disc");
    }

    [Fact]
    public void An_iris_painted_inside_a_plain_darker_ring_ends_at_the_rings_outer_edge()
    {
        // Fibres, then a smooth grey ring, then the black of the map (as some DAZ eye maps paint the
        // limbus): the painted iris is the ring's outer edge, not the fibres' edge inside it.
        var fibres = SyntheticIris.Eye(256, 256, 70, 256, 256, 160);
        var image = SyntheticIris.Paint(512, 512, Black, [new SyntheticIris.Iris(fibres, Green)],
            rings: [new SyntheticIris.Ring(256, 256, 215, (0.22f, 0.21f, 0.19f))]);

        var fit = EyeCircleFit.Fit(image);

        AssertFits(SyntheticIris.Eye(256, 256, 70, 256, 256, 215), Assert.Single(fit.Eyes), "iris in a grey ring");
    }

    [Fact]
    public void An_iris_on_a_white_sclera_disc_is_not_widened_to_the_discs_edge()
    {
        // Iris to sclera gets brighter, sclera to ground darker: the sclera is no painted ring.
        var eye = SyntheticIris.Eye(256, 256, 60, 256, 256, 160);
        var image = SyntheticIris.Paint(512, 512, Black, [new SyntheticIris.Iris(eye, Blue)], [new SyntheticIris.ScleraDisc(256, 256, 215, Hole: 0)]);

        var fit = EyeCircleFit.Fit(image);

        AssertFits(eye, Assert.Single(fit.Eyes), "iris on a sclera disc");
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(3, 2, 3)]
    [InlineData(64, 64, 3)]
    [InlineData(40, 900, 4)]
    public void A_degenerate_image_gives_no_circles_without_failing(int width, int height, int channels)
    {
        var image = new VarManager.Textures.Imaging.PlanarImage(width, height, channels);
        for (var c = 0; c < channels; c++)
            Array.Fill(image[c], 0.4f);

        var fit = EyeCircleFit.Fit(image);

        Assert.Empty(fit.Eyes);
        Assert.NotEmpty(fit.Notes);
    }

    [Fact]
    public void The_circle_notes_depend_on_the_circles_alone()
    {
        var even = new[] { SyntheticIris.Eye(100, 100, 40, 100, 100, 120), SyntheticIris.Eye(400, 100, 40, 400, 100, 124) };
        Assert.Empty(EyeCircleFit.Check(even));

        var uneven = new[] { SyntheticIris.Eye(100, 100, 40, 100, 100, 120), SyntheticIris.Eye(400, 100, 15, 400, 100, 150) };
        var notes = EyeCircleFit.Check(uneven);
        Assert.Contains(notes, n => n.Contains("differ in size", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Contains("0.10 of its iris", StringComparison.Ordinal));
    }

    [Fact]
    public void An_image_without_an_eye_gives_no_circles_and_says_so()
    {
        var image = SyntheticIris.Paint(256, 256, (0.5f, 0.4f, 0.3f), []);
        for (var i = 0; i < image.PixelCount; i++)
            image[1][i] = (float)(0.3 + 0.3 * Math.Sin(i * 0.37) * Math.Sin(i / 256 * 0.21));
        Array.Copy(Gaussian.Blur(image[1], 256, 256, 2f), image[1], image.PixelCount);

        var fit = EyeCircleFit.Fit(image);

        Assert.Empty(fit.Eyes);
        Assert.Contains(fit.Notes, n => n.Contains("No iris", StringComparison.Ordinal));
    }

    [Fact]
    public void The_fit_is_deterministic_and_rounded_to_a_hundredth()
    {
        var eye = SyntheticIris.Eye(250, 262, 60, 256, 256, 170);
        var image = SyntheticIris.Paint(512, 512, Black, [new SyntheticIris.Iris(eye, Blue)]);

        var a = EyeCircleFit.Fit(image);
        var b = EyeCircleFit.Fit(image);

        Assert.Equal(a.Eyes, b.Eyes);
        foreach (var e in a.Eyes)
        {
            foreach (var v in new[] { e.Pupil.X, e.Pupil.Y, e.Pupil.R, e.Iris.X, e.Iris.Y, e.Iris.R })
                Assert.Equal(Math.Round(v, 2), v);
        }
    }

    [Fact]
    public void Kasa_fits_points_on_a_circle_and_the_robust_fit_drops_outliers()
    {
        var points = Enumerable.Range(0, 90).Select(k => (X: 40 + 25 * Math.Cos(k * Math.PI / 45), Y: -7 + 25 * Math.Sin(k * Math.PI / 45))).ToList();
        var exact = EyeCircleFit.Kasa(points)!;
        Assert.Equal(40, exact.X, 6);
        Assert.Equal(-7, exact.Y, 6);
        Assert.Equal(25, exact.R, 6);

        // A tenth of the points far off (a catchlight, text): the robust fit ignores them.
        var noisy = points.Select((p, k) => k % 10 == 0 ? (p.X + 9, p.Y + 4) : p).ToList();
        var robust = EyeCircleFit.RobustCircle(noisy)!;
        Assert.Equal(40, robust.X, 1);
        Assert.Equal(-7, robust.Y, 1);
        Assert.Equal(25, robust.R, 1);
    }
}
