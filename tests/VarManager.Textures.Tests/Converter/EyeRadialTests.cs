using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests.Converter;

/// <summary>T11-12 radial remap and the eyes-radial job on procedural images (no DAZ files needed).</summary>
public class EyeRadialTests
{
    private static readonly (float R, float G, float B) Blue = (0.25f, 0.42f, 0.62f);

    private static SourceEye LooseEye => SyntheticIris.Eye(196, 206, 50, 200, 200, 150);

    private static PlanarImage LooseImage() =>
        SyntheticIris.Paint(400, 400, (0.95f, 0.95f, 0.95f), [new SyntheticIris.Iris(LooseEye, Blue)]);

    /// <summary>One disc at the middle of a 256 px map: pupil 30, limbus 80, iris 90; its iris half is r ≤ 90, the island the whole map.</summary>
    private static (EyeRings Disc, bool[] Iris, bool[] Island) OneDisc(int size = 256)
    {
        var disc = new EyeRings(128, 128, 30, 80, 90);
        var iris = new bool[size * size];
        var island = new bool[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var r = Math.Sqrt((x + 0.5 - 128) * (x + 0.5 - 128) + (y + 0.5 - 128) * (y + 0.5 - 128));
                iris[y * size + x] = r <= 90;
                island[y * size + x] = r <= 120;
            }
        }
        return (disc, iris, island);
    }

    [Fact]
    public void The_source_point_maps_pupil_to_pupil_and_limbus_to_the_iris_circle()
    {
        var eye = LooseEye;
        var disc = new EyeRings(128, 128, 30, 80, 90);

        Assert.Equal((eye.Pupil.X, eye.Pupil.Y), EyeRadialConverter.SourcePoint(eye, disc, 128, 128));
        var (px, py) = EyeRadialConverter.SourcePoint(eye, disc, 128 + 30, 128);
        Assert.Equal(eye.Pupil.X + eye.Pupil.R, px, 6);
        Assert.Equal(eye.Pupil.Y, py, 6);
        var (lx, ly) = EyeRadialConverter.SourcePoint(eye, disc, 128, 128 + 80);
        Assert.Equal(eye.Iris.X, lx, 6);
        Assert.Equal(eye.Iris.Y + eye.Iris.R, ly, 6);
        // Past the limbus: outwards from the iris circle at the band's scale ((150 − 50) / (80 − 30) = 2).
        var (ox, _) = EyeRadialConverter.SourcePoint(eye, disc, 128 - 90, 128);
        Assert.Equal(eye.Iris.X - eye.Iris.R - 2 * 10, ox, 6);
    }

    [Fact]
    public void The_remap_puts_a_dark_pupil_in_the_disc_the_iris_colour_in_the_band_and_a_neutral_sclera_round_it()
    {
        var (disc, iris, island) = OneDisc();
        var options = new RadialEyeOptions { Resolution = 256 };

        var result = EyeRadialConverter.Remap(LooseImage(), [LooseEye], [disc], iris, island, options);

        Assert.Equal(3, result.Image.Channels);
        Assert.Equal([0], result.EyeOfDisc);
        var image = result.Image;
        float Lum(int x, int y) => 0.2126f * image[0][y * 256 + x] + 0.7152f * image[1][y * 256 + x] + 0.0722f * image[2][y * 256 + x];
        Assert.True(Lum(128, 128) < 0.1f, $"pupil {Lum(128, 128)}");
        var band = (y: 128, x: 128 + 55);
        Assert.True(image[2][band.y * 256 + band.x] > image[0][band.y * 256 + band.x], "the band is the blue iris");
        // A sclera texel of the island (outside the iris half) is the neutral colour.
        var i = 128 * 256 + 128 + 110;
        Assert.Equal(options.ScleraColor, (image[0][i], image[1][i], image[2][i]));

        var again = EyeRadialConverter.Remap(LooseImage(), [LooseEye], [disc], iris, island, options);
        for (var c = 0; c < 3; c++)
            Assert.Equal(image[c], again.Image[c]);
    }

    [Fact]
    public void A_transparent_sclera_gives_an_alpha_channel_opaque_on_the_iris_half_only()
    {
        var (disc, iris, island) = OneDisc();

        var result = EyeRadialConverter.Remap(LooseImage(), [LooseEye], [disc], iris, island, new RadialEyeOptions { Resolution = 256, ScleraFill = ScleraFill.Transparent });

        Assert.Equal(4, result.Image.Channels);
        Assert.Equal(1f, result.Image[3][128 * 256 + 128]);
        Assert.Equal(0f, result.Image[3][128 * 256 + 128 + 120]);
    }

    [Fact]
    public void One_eye_serves_both_discs_and_says_so()
    {
        var size = 256;
        var discs = new[] { new EyeRings(64, 128, 15, 40, 45), new EyeRings(192, 128, 15, 40, 45) };
        var iris = new bool[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                iris[y * size + x] = discs.Any(d => Math.Sqrt((x + 0.5 - d.U) * (x + 0.5 - d.U) + (y + 0.5 - d.V) * (y + 0.5 - d.V)) <= d.Iris);
        }

        var result = EyeRadialConverter.Remap(LooseImage(), [LooseEye], discs, iris, iris, new RadialEyeOptions { Resolution = size });

        Assert.Equal([0, 0], result.EyeOfDisc);
        Assert.Contains(result.Notes, n => n.Contains("both of VaM's irises", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pupil_outside_its_iris_is_refused()
    {
        var (disc, iris, island) = OneDisc();
        var bad = new SourceEye(new EyeCircle(330, 200, 40), new EyeCircle(200, 200, 150));

        var e = Assert.Throws<ArgumentException>(() => EyeRadialConverter.Remap(LooseImage(), [bad], [disc], iris, island, new RadialEyeOptions { Resolution = 256 }));
        Assert.Contains("inside its iris", e.Message, StringComparison.Ordinal);
    }

    private static JobFile Job(TempDir temp, string[] inputs, JsonObject parameters) => new()
    {
        Type = EyeRadialJob.TypeName,
        Inputs = [.. inputs],
        Output = temp.File("out"),
        Parameters = parameters,
    };

    private static string SaveLoose(TempDir temp, string name, PlanarImage? image = null)
    {
        var path = temp.File(Path.Combine("in", name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ImageIO.SavePng(image ?? LooseImage(), path);
        return path;
    }

    [Fact]
    public void Fit_only_writes_the_circle_picture_and_report_and_keeps_the_fitted_circles_in_the_job_copy()
    {
        using var temp = new TempDir();
        var input = SaveLoose(temp, "loose_iris.png");

        var result = JobRunner.Run(Job(temp, [input], new JsonObject { ["fitOnly"] = true }), temp.Path);

        var names = result.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("loose_iris_eyes_circles_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("loose_iris_eyes_report_", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.StartsWith("loose_iris_eyes_D_", StringComparison.Ordinal));
        var copy = JobFile.Load(result.Files.Last().Path);
        var circles = EyeCircleSet.Parse(copy.Parameters!["circles"]);
        Assert.Equal((400, 400), (circles.Width, circles.Height));
        var eye = Assert.Single(circles.Eyes);
        Assert.InRange(eye.Iris.R, 148.5, 151.5);
        Assert.InRange(eye.Pupil.R, 49, 51);
    }

    [Fact]
    public void Given_circles_scale_to_a_same_shaped_image_and_refuse_another_shape()
    {
        var set = new EyeCircleSet(400, 400, [LooseEye]);

        var scaled = Assert.Single(set.For(800, 800));
        Assert.Equal(300, scaled.Iris.R, 6);
        Assert.Equal(400, scaled.Iris.X, 6);
        Assert.Throws<JobException>(() => set.For(800, 400));
    }

    [Fact]
    public void The_circles_round_trip_through_the_job_and_text_forms()
    {
        var set = new EyeCircleSet(400, 400, [LooseEye]);

        var parsed = EyeCircleSet.Parse(set.ToJson());
        Assert.Equal(set.Eyes, parsed.Eyes);
        Assert.Equal(set.Eyes, EyeCircleSet.ParseText(set.ToText()));
    }

    [Theory]
    [InlineData("""{"width":400,"height":400,"eyes":[]}""", "one or two eyes")]
    [InlineData("""{"width":400,"height":400,"eyes":[{"pupil":{"x":200,"y":200,"r":160},"iris":{"x":200,"y":200,"r":150}}]}""", "smaller than its iris")]
    [InlineData("""{"width":400,"height":400,"eyes":[{"pupil":{"x":320,"y":200,"r":50},"iris":{"x":200,"y":200,"r":150}}]}""", "inside its iris")]
    [InlineData("""{"width":400,"height":400,"eyes":[{"pupil":{"x":200,"y":200,"r":50}}]}""", "a pupil and an iris")]
    public void Bad_circles_are_refused_saying_what_is_wrong(string json, string message)
    {
        var e = Assert.Throws<JobException>(() => EyeCircleSet.Parse(JsonNode.Parse(json)));
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Converting_without_daz_folders_says_to_set_them()
    {
        using var temp = new TempDir();
        var input = SaveLoose(temp, "loose_iris.png");

        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(temp, [input], []), temp.Path));
        Assert.Contains("\"daz\"", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_image_without_an_eye_asks_for_the_circles()
    {
        using var temp = new TempDir();
        var blank = new PlanarImage(128, 128, 3);
        for (var c = 0; c < 3; c++)
            Array.Fill(blank[c], 0.5f);
        var input = SaveLoose(temp, "blank.png", blank);

        var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(temp, [input], new JsonObject { ["fitOnly"] = true }), temp.Path));
        Assert.Contains("circles", e.Message, StringComparison.Ordinal);
    }
}
