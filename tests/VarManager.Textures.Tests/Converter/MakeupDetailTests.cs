using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-14 make-up detail maps on procedural faces: the alpha where the make-up is, the layer over the
/// plain face giving back the make-up face, no fringe when the map is filtered (mipmaps), the colour
/// under alpha 0, the map's region, JPEG-like noise ignored, the same bytes every run; and in the set job.
/// </summary>
public class MakeupDetailTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private const int Size = 256;

    /// <summary>A smooth skin-coloured gradient with a little deterministic noise (±<paramref name="noise"/>).</summary>
    private static PlanarImage Skin(int size, float noise = 0f, int seed = 1)
    {
        var image = new PlanarImage(size, size, 3);
        var random = new Random(seed);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = y * size + x;
                var t = 0.85f - 0.2f * y / size + 0.05f * MathF.Sin(x * 0.05f);
                image[0][i] = t;
                image[1][i] = t * 0.75f;
                image[2][i] = t * 0.62f;
                for (var c = 0; c < 3; c++)
                    image[c][i] += noise * (2f * (float)random.NextDouble() - 1f);
            }
        }
        return image;
    }

    private static readonly (float R, float G, float B) Pigment = (0.45f, 0.12f, 0.4f);

    /// <summary>
    /// The skin with make-up: a soft round eyeshadow (pigment blended by a Gaussian) at the upper left
    /// and a hard-edged lip shape (pigment at 0.8) at the bottom.
    /// </summary>
    private static PlanarImage Makeup(PlanarImage skin)
    {
        var image = skin.Clone();
        int w = skin.Width;
        for (var y = 0; y < skin.Height; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                double dx = x - 0.3 * w, dy = y - 0.3 * w;
                var a = (float)(0.9 * Math.Exp(-(dx * dx + dy * dy) / (2 * Math.Pow(0.08 * w, 2))));
                double lx = (x - 0.5 * w) / (0.2 * w), ly = (y - 0.75 * w) / (0.07 * w);
                if (lx * lx + ly * ly < 1)
                    a = Math.Max(a, 0.8f);
                if (a < 0.003f)
                    continue;
                image[0][i] = image[0][i] * (1 - a) + Pigment.R * a;
                image[1][i] = image[1][i] * (1 - a) + Pigment.G * a;
                image[2][i] = image[2][i] * (1 - a) + Pigment.B * a;
            }
        }
        return image;
    }

    private static bool[] All(int n, bool value = true) => Enumerable.Repeat(value, n).ToArray();

    [Fact]
    public void The_detail_map_over_the_plain_face_gives_back_the_makeup_face()
    {
        var plain = Skin(Size);
        var makeup = Makeup(plain);

        var result = MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions());

        Assert.Equal(4, result.Detail.Channels);
        var alpha = result.Detail[3];
        Assert.Equal(1f, alpha[(int)(0.3 * Size) * Size + (int)(0.3 * Size)]);   // eyeshadow centre
        Assert.Equal(1f, alpha[(int)(0.75 * Size) * Size + (int)(0.5 * Size)]);  // lips
        Assert.Equal(0f, alpha[(int)(0.9 * Size) * Size + (int)(0.1 * Size)]);   // plain skin
        Assert.Equal(0f, alpha[(int)(0.1 * Size) * Size + (int)(0.9 * Size)]);
        Assert.InRange(result.AlphaPercent, 3, 40);
        var (mean, max, texels) = MakeupDetail.Fidelity(result.Detail, plain, makeup, null);
        Assert.Equal(result.AlphaTexels, texels);
        Assert.True(mean < 1.0, $"mean dE {mean}");
        Assert.True(max < 6, $"max dE {max}");
    }

    [Fact]
    public void Under_alpha_zero_the_colour_is_the_makeups_carried_outwards_so_filtering_leaves_no_fringe()
    {
        var plain = Skin(Size);
        var makeup = Makeup(plain);
        var result = MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions());
        var detail = result.Detail;

        // Just outside the lips' alpha (straight right of the lips' edge), the colour is near the pigment, not skin or black.
        var row = (int)(0.75 * Size);
        var edge = Enumerable.Range(0, Size).Last(x => detail[3][row * Size + x] > 0f);
        var outside = row * Size + Math.Min(Size - 1, edge + 3);
        Assert.Equal(0f, detail[3][outside]);
        double toPigment = Distance(detail, outside, Pigment), toSkin = Distance(detail, outside, (plain[0][outside], plain[1][outside], plain[2][outside]));
        Assert.True(toPigment < toSkin, $"colour under alpha 0 is {toPigment:0.000} from the pigment and {toSkin:0.000} from the skin");

        // Mipmaps, straight alpha (each channel averaged on its own, as a GPU does): the layer over the
        // plain face's mip stays as close to the make-up face's mip as at full size. The same layer with
        // the plain skin under alpha 0 (the usual mistake) shows a light fringe.
        var naive = detail.Clone();
        for (var i = 0; i < naive.PixelCount; i++)
        {
            if (naive[3][i] == 0f)
            {
                for (var c = 0; c < 3; c++)
                    naive[c][i] = plain[c][i];
            }
        }
        foreach (var n in new[] { 4, 8 })
        {
            var good = Mip(detail, plain, makeup, n);
            var bad = Mip(naive, plain, makeup, n);
            Assert.True(good < 1.5, $"mip 1/{n}: mean dE {good:0.00}");
            Assert.True(bad > good * 1.3, $"mip 1/{n}: the naive layer {bad:0.00} vs {good:0.00}");
        }
    }

    private static double Distance(PlanarImage image, int i, (float R, float G, float B) c) =>
        Math.Sqrt(Math.Pow(image[0][i] - c.R, 2) + Math.Pow(image[1][i] - c.G, 2) + Math.Pow(image[2][i] - c.B, 2));

    /// <summary>Mean ΔE inside the mip's alpha between the layer's mip over the plain face's mip and the make-up face's mip.</summary>
    private static double Mip(PlanarImage detail, PlanarImage plain, PlanarImage makeup, int n)
    {
        var d = Review.SheetImages.Shrink(detail, n);
        var p = Review.SheetImages.Shrink(plain, n);
        var m = Review.SheetImages.Shrink(makeup, n);
        var over = MakeupDetail.Composite(d, p);
        var mask = d[3].Select(a => a > 0.02f ? 1f : 0f).ToArray();
        return ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(over), ColorSpace.SrgbToLab(m), mask);
    }

    [Fact]
    public void Only_texels_that_read_the_makeups_map_get_alpha_and_the_gutter_is_padded()
    {
        var plain = Skin(Size);
        var makeup = Makeup(plain);
        // The left half reads the make-up's map; the right half another map; a gutter column at x = 200..209.
        var region = new bool[plain.PixelCount];
        var known = new bool[plain.PixelCount];
        for (var i = 0; i < region.Length; i++)
        {
            var x = i % Size;
            region[i] = x < Size / 2;
            known[i] = x is < 200 or >= 210;
        }

        var result = MakeupDetail.Build(plain, makeup, region, known, new MakeupDetailOptions());

        var row = (int)(0.75 * Size);
        Assert.Equal(1f, result.Detail[3][row * Size + Size / 2 - 1]);
        Assert.Equal(0f, result.Detail[3][row * Size + Size / 2 + 2]);
        Assert.All(Enumerable.Range(0, result.Detail.PixelCount).Where(i => known[i] && !region[i]), i => Assert.Equal(0f, result.Detail[3][i]));
        Assert.All(result.Detail.Planes.SelectMany(p => p), v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void Noise_below_the_threshold_gives_no_alpha_and_an_unchanged_face_a_transparent_map()
    {
        // Two noisy copies of one skin, as two JPEGs of one face differ: below the threshold.
        var plain = Skin(Size, noise: 0.012f, seed: 1);
        var other = Skin(Size, noise: 0.012f, seed: 2);
        var result = MakeupDetail.Build(plain, other, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions());
        Assert.Equal(0, result.AlphaTexels);
        Assert.All(result.Detail[3], a => Assert.Equal(0f, a));

        // The make-up on the noisy face is still found.
        var withMakeup = MakeupDetail.Build(plain, Makeup(other), All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions());
        Assert.Equal(1f, withMakeup.Detail[3][(int)(0.3 * Size) * Size + (int)(0.3 * Size)]);
        Assert.True(MakeupDetail.Fidelity(withMakeup.Detail, plain, Makeup(other), null).Mean < 3);
    }

    [Fact]
    public void Same_faces_give_the_same_map_and_the_settings_change_it()
    {
        var plain = Skin(Size, noise: 0.01f);
        var makeup = Makeup(plain);
        var a = ImageIO.EncodePng(MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions()).Detail);
        var b = ImageIO.EncodePng(MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions()).Detail);
        Assert.Equal(a, b);

        var high = MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions { Threshold = 20 });
        var low = MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions { Threshold = 3 });
        Assert.True(high.CoreTexels < low.CoreTexels);
        var hard = MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions { FeatherPx = 0 });
        // At 256 px the default feather is under a texel; the widest one reaches 8 texels.
        var soft = MakeupDetail.Build(plain, makeup, All(plain.PixelCount), All(plain.PixelCount), new MakeupDetailOptions { FeatherPx = MakeupDetailOptions.MaxFeatherPx });
        Assert.True(hard.AlphaTexels < soft.AlphaTexels, $"{hard.AlphaTexels} without a feather, {soft.AlphaTexels} with");
    }

    [Theory]
    [InlineData(0, 6, 12, "makeupThreshold")]
    [InlineData(double.NaN, 6, 12, "makeupThreshold")]
    [InlineData(5, -1, 12, "makeupClose")]
    [InlineData(5, 6, 1000, "makeupFeather")]
    public void Bad_settings_name_their_parameter(double threshold, double close, double feather, string parameter)
    {
        var options = new MakeupDetailOptions { Threshold = threshold, ClosePx = close, FeatherPx = feather };
        Assert.Contains(parameter, options.Problem());
        Assert.Null(new MakeupDetailOptions().Problem());
    }

    // ---- in the set job ----

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> inputs, string output, Action<JsonObject>? edit = null)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = output,
            Parameters = new JsonObject { ["route"] = "v4", ["daz"] = library.Root, ["resolution"] = 256, ["cache"] = "cache", ["classes"] = new string(',', inputs.Count - 1) },
        };
        edit?.Invoke(job.Parameters);
        return job;
    }

    private (SyntheticSkinLibrary Library, List<string> Set) SetWithMakeup()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"));
        var skin = SyntheticSkinLibrary.WriteSkin(_temp.File("set")).ToList();
        var face = ImageIO.Load(skin[0]).Image;
        var path = _temp.File(Path.Combine("set", "skin_FACE_MU1.png"));
        ImageIO.SavePng(SetSyntheticExtras.Makeup(face, 0), path, 16);
        skin.Add(path);
        return (library, skin);
    }

    private static Dictionary<string, string> ByStem(JobResult result) =>
        result.Files.ToDictionary(f => { var n = Path.GetFileNameWithoutExtension(f.Path); return n[..n.LastIndexOf('_')]; }, f => f.Path);

    [Fact]
    public void A_set_job_writes_each_makeup_faces_detail_map_and_its_review_sheet()
    {
        var (library, set) = SetWithMakeup();
        var job = Job(library, set, _temp.File("out"));

        var files = ByStem(JobRunner.Run(job, _temp.Path));

        Assert.True(files.ContainsKey("skin_FACE_MU1_face_D"), string.Join(", ", files.Keys));
        Assert.True(files.ContainsKey("skin_FACE_MU1_face_detail"), string.Join(", ", files.Keys));
        Assert.True(files.ContainsKey("skin_FACE_MU1_face_detail_review"));
        var detail = ImageIO.Load(files["skin_FACE_MU1_face_detail"]);
        Assert.True(detail.HasAlpha);
        Assert.Equal(256, detail.Image.Width);
        var plain = ImageIO.Load(files["skin_face_D"]).Image;
        var makeup = ImageIO.Load(files["skin_FACE_MU1_face_D"]).Image;
        Assert.Contains(detail.Image[3], a => a == 1f);
        Assert.Contains(detail.Image[3], a => a == 0f);
        var (mean, _, _) = MakeupDetail.Fidelity(detail.Image, plain, makeup, null);
        Assert.True(mean < 3, $"mean dE {mean}");

        var log = File.ReadAllText(files["skin_set"], Encoding.UTF8);
        Assert.Contains("make-up detail map skin_FACE_MU1_face_detail (256 px RGBA)", log);
        Assert.Contains("within mean dE", log);

        // Same job, same bytes.
        var again = ByStem(JobRunner.Run(Job(library, set, _temp.File("again")), _temp.Path));
        Assert.Equal(File.ReadAllBytes(files["skin_FACE_MU1_face_detail"]), File.ReadAllBytes(again["skin_FACE_MU1_face_detail"]));
        Assert.Equal(File.ReadAllBytes(files["skin_FACE_MU1_face_detail_review"]), File.ReadAllBytes(again["skin_FACE_MU1_face_detail_review"]));

        // A different threshold is a different map; makeupDetail false writes none and leaves the rest as it was.
        var other = ByStem(JobRunner.Run(Job(library, set, _temp.File("other"), p => p["makeupThreshold"] = 30), _temp.Path));
        Assert.NotEqual(File.ReadAllBytes(files["skin_FACE_MU1_face_detail"]), File.ReadAllBytes(other["skin_FACE_MU1_face_detail"]));
        var off = ByStem(JobRunner.Run(Job(library, set, _temp.File("off"), p => p["makeupDetail"] = false), _temp.Path));
        Assert.DoesNotContain(off.Keys, k => k.Contains("detail", StringComparison.Ordinal));
        Assert.Equal(File.ReadAllBytes(files["skin_FACE_MU1_face_D"]), File.ReadAllBytes(off["skin_FACE_MU1_face_D"]));
        Assert.Equal(File.ReadAllBytes(files["skin_face_D"]), File.ReadAllBytes(off["skin_face_D"]));
    }

    [Fact]
    public void Without_a_plain_face_the_makeup_converts_but_its_detail_map_is_skipped_with_a_message()
    {
        var (library, set) = SetWithMakeup();
        // The plain face is skipped: the make-up face still converts (on the plain torso and limbs), with no detail map.
        var classes = set.Select(f => Path.GetFileNameWithoutExtension(f).EndsWith("FACE", StringComparison.OrdinalIgnoreCase) ? "skip" : "");
        var files = ByStem(JobRunner.Run(Job(library, set, _temp.File("out"), p => p["classes"] = string.Join(",", classes)), _temp.Path));

        Assert.True(files.ContainsKey("skin_FACE_MU1_face_D"), string.Join(", ", files.Keys));
        Assert.DoesNotContain(files.Keys, k => k.Contains("detail", StringComparison.Ordinal));
        var log = File.ReadAllText(files.Single(f => f.Key.EndsWith("_set", StringComparison.Ordinal)).Value, Encoding.UTF8);
        Assert.Contains("no make-up detail map: the set has no plain face image", log);
    }

    [Fact]
    public void A_bad_makeup_setting_is_refused_before_anything_is_written()
    {
        var (library, set) = SetWithMakeup();
        var job = Job(library, set, _temp.File("out"), p => p["makeupFeather"] = -2);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains("makeupFeather", e.Message);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out")).Any());
    }
}
