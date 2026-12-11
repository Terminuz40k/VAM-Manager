using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using VarManager.Textures.Color;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-14 on the user's samples (git-ignored). The V4 sample has no make-up faces of its own, so two are
/// made here from its real face, as a set ships them: soft patches (<see cref="SetSyntheticExtras.Makeup"/>),
/// one with thin liner strokes too, saved as JPEG (so, as with a real set, the whole face differs a little
/// from the plain one, not only the make-up). With VM_REVIEW set, <see cref="Write_review_sheets"/> runs the
/// set at 4096 into out/review/T11-14/ (or VM_REVIEW_OUT/T11-14).
/// </summary>
[Collection(LargeImages.Name)]
public class MakeupDetailRealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<MakeupDetailRealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-4");

    /// <summary>The V4 sample's face, torso and limbs copied into <paramref name="folder"/>, plus two make-up faces as JPEG.</summary>
    internal static void V4Set(string folder)
    {
        Directory.CreateDirectory(folder);
        var real = Directory.GetFiles(Path.Combine(Samples.Root!, "Victoria4"), "*.jpg", SearchOption.AllDirectories)
            .Where(f => Path.GetFileNameWithoutExtension(f) is var n && (n.EndsWith("FACE", StringComparison.OrdinalIgnoreCase)
                || n.EndsWith("TORSO", StringComparison.OrdinalIgnoreCase) || n.EndsWith("LIMBS", StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var file in real)
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
        var faceFile = real.Single(f => Path.GetFileNameWithoutExtension(f).EndsWith("FACE", StringComparison.OrdinalIgnoreCase));
        var stem = Path.GetFileNameWithoutExtension(faceFile)[..^"FACE".Length];
        var face = ImageIO.Load(faceFile).Image;
        SaveJpeg(SetSyntheticExtras.Makeup(face, 0), Path.Combine(folder, stem + "FACE_MU1.jpg"));
        SaveJpeg(Liner(SetSyntheticExtras.Makeup(face, 2)), Path.Combine(folder, stem + "FACE_MU2.jpg"));
    }

    /// <summary>Two thin dark arcs (2 to 3 texels wide at 4096) above the make-up patches, where liner would be.</summary>
    private static PlanarImage Liner(PlanarImage image)
    {
        int w = image.Width, h = image.Height;
        var width = Math.Max(1.0, 1.2 * w / 4096.0);
        foreach (var cu in new[] { 0.34, 0.66 })
        {
            for (var x = (int)((cu - 0.07) * w); x < (int)((cu + 0.07) * w); x++)
            {
                var t = (x - cu * w) / (0.07 * w);
                var cy = (0.385 - 0.02 * (1 - t * t)) * h;
                for (var y = (int)(cy - 3 * width); y <= (int)(cy + 3 * width); y++)
                {
                    var a = (float)Math.Clamp(1.5 - Math.Abs(y + 0.5 - cy) / width, 0, 1) * 0.85f;
                    var i = y * w + x;
                    for (var c = 0; c < 3; c++)
                        image[c][i] = image[c][i] * (1 - a) + 0.06f * a;
                }
            }
        }
        return image;
    }

    private static void SaveJpeg(PlanarImage image, string path)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(ImageIO.ToBitmap(image)));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    internal static JobFile Job(string folder, string outFolder, int resolution)
    {
        var inputs = SetSources.Collect([folder]);
        return new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = outFolder,
            Parameters = new JsonObject
            {
                ["route"] = "v4",
                ["classes"] = new string(',', inputs.Count - 1),
                ["daz"] = string.Join(";", ConvertRealFileTests.DazRoots()),
                ["resolution"] = resolution,
                ["tiles"] = "face",
                ["cache"] = CacheFolder,
                ["name"] = "v4set",
            },
        };
    }

    [SamplesFact]
    public void The_detail_map_over_the_plain_face_gives_back_the_makeup_face_within_mean_dE_3()
    {
        V4Set(_temp.File("set"));
        var result = JobRunner.Run(Job(_temp.File("set"), _temp.File("out"), 2048), _temp.Path);
        var files = result.Files.ToDictionary(f => { var n = Path.GetFileNameWithoutExtension(f.Path); return n[..n.LastIndexOf('_')]; }, f => f.Path);
        output.WriteLine(File.ReadAllText(files["v4set_set"], Encoding.UTF8));

        var plain = ImageIO.Load(files["v4set_face_D"]).Image;
        foreach (var mu in new[] { "MU1", "MU2" })
        {
            var makeupName = files.Keys.Single(k => k.EndsWith($"FACE_{mu}_face_D", StringComparison.Ordinal));
            var detailName = makeupName[..^"_D".Length] + "_detail";
            var makeup = ImageIO.Load(files[makeupName]).Image;
            var detail = ImageIO.Load(files[detailName]);
            Assert.True(detail.HasAlpha);
            Assert.Equal(2048, detail.Image.Width);

            // Over the plain face, inside the alpha area (every texel with alpha above 0, the gutter too).
            var (mean, max, texels) = MakeupDetail.Fidelity(detail.Image, plain, makeup, null);
            var share = 100.0 * texels / detail.Image.PixelCount;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{mu}: alpha over {share:0.0} % of the tile, mean dE {mean:0.000}, max {max:0.0}"));
            Assert.True(mean < 3, $"{mu}: mean dE {mean}");
            Assert.InRange(share, 0.5, 40);

            // The same at the mipmap levels VaM samples from further away (straight alpha, each channel
            // averaged on its own): a fringe at the alpha edge would raise these.
            foreach (var n in new[] { 2, 4, 8 })
            {
                var d = SheetImages.Shrink(detail.Image, n);
                var over = MakeupDetail.Composite(d, SheetImages.Shrink(plain, n));
                var mask = d[3].Select(a => a > 0.02f ? 1f : 0f).ToArray();
                var mip = ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(over), ColorSpace.SrgbToLab(SheetImages.Shrink(makeup, n)), mask);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{mu}: mip 1/{n}: mean dE {mip:0.000}"));
                Assert.True(mip < 3, $"{mu}: mip 1/{n}: mean dE {mip}");
            }
        }
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var root = ReviewFolder();
        var input = Path.Combine(root, "v4-input");
        V4Set(input);
        File.WriteAllText(Path.Combine(root, "v4-input.txt"),
            "The V4 sample's own face, torso and limbs, plus two make-up faces made by the test from its face (soft patches; the second with thin liner strokes), saved as JPEG.\n");
        var result = JobRunner.Run(Job(input, Path.Combine(root, "v4"), 4096), root);
        foreach (var f in result.Files)
            output.WriteLine(f.Path);
        output.WriteLine(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("v4set_set_", StringComparison.Ordinal) && f.Path.EndsWith(".txt", StringComparison.Ordinal)).Path));
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-14")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-14")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-14")).FullName;
    }
}
