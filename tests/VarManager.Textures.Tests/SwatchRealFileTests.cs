using System.Text.Json.Nodes;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Swatch;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T13-6 on the user's samples (git-ignored): the face region from the Genesis 2 Female figure and its Base
/// Female UV set, and swatches of VaM's reference face and the converted V4 face. Checks only relations (the
/// features inside the region, the region a square crop of the tile), no DAZ-derived numbers. With VM_REVIEW
/// set, <see cref="Write_review_images"/> writes each swatch at 512 and downscaled to 200, 160, 128 and 96 px
/// (VaM's preset thumbnail size is estimated in that range) into out/review/T13-6/ (or VM_REVIEW_OUT/T13-6).
/// </summary>
[Collection(LargeImages.Name)]
public class SwatchRealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<SwatchRealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string? Find(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static string Figure => Find("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/.");

    private static string UvSet => Find("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/.");

    private static string ReferenceFace => Find("Genesis2female/Diffuse/FaceD.jpg") ?? throw new Xunit.Sdk.XunitException("Genesis2female/Diffuse/FaceD.jpg not found under samples/.");

    private static string? V4Face => Find("converted/V4_vykkelpie/V4_vykkelpie_face_D.png");

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T13-6");

    [SamplesFact]
    public void The_region_holds_the_eyes_nose_and_mouth_and_is_a_square_crop_of_the_face_tile()
    {
        var source = new UvMapSource(Figure, UvSet);
        var region = SwatchRegion.FromUvLayout(source, CacheFolder);
        output.WriteLine($"region {SwatchRegion.Format(region)}");

        Assert.Equal(region.Width, region.Height, 9);
        Assert.InRange(region.X, 0, 1 - region.Width);
        Assert.InRange(region.Y, 0, 1 - region.Height);
        Assert.InRange(region.Width, 0.2, 0.8);

        var maps = new UvMapCache(CacheFolder).GetOrBuild(source, SwatchRegion.FaceTile, SwatchRegion.MaskResolution);
        var cache = new RegionMaskCache(CacheFolder);
        var n = maps.Resolution;
        var (rx, ry, rw, rh) = region.Texels(n, n);
        foreach (var name in new[] { "lips", SwatchRegion.FeatureMask })
        {
            var mask = cache.GetOrGenerate(source, SwatchRegion.FaceTile, maps, name)[0];
            long inside = 0, total = 0;
            for (var y = 0; y < n; y++)
            {
                for (var x = 0; x < n; x++)
                {
                    if (mask[y * n + x] < 0.5f)
                        continue;
                    total++;
                    if (x >= rx && x < rx + rw && y >= ry && y < ry + rh)
                        inside++;
                }
            }
            output.WriteLine($"{name}: {inside} of {total} texels inside");
            Assert.True(total > 0);
            Assert.True(inside >= 0.99 * total, $"{name}: only {inside} of {total} texels are inside the region");
        }
    }

    private JobFile Job(string face, string outFolder, JsonArray contents, string? skinColor) => new()
    {
        Type = SwatchJob.TypeName,
        Inputs = [face, Figure, UvSet],
        Output = outFolder,
        Parameters = new JsonObject
        {
            ["cache"] = CacheFolder,
            ["contents"] = contents,
            ["skinColor"] = skinColor,
        },
    };

    private static JsonArray Contents(int lips, int makeup, int eyes) => SwatchPackCounts.ToJson(
        Enumerable.Range(1, lips).Select(i => new SwatchPackItem(SwatchPackKinds.Lips, "Lip " + i))
        .Concat(Enumerable.Range(1, makeup).Select(i => new SwatchPackItem(SwatchPackKinds.Makeup, "Makeup " + i)))
        .Concat(Enumerable.Range(1, eyes).Select(i => new SwatchPackItem(SwatchPackKinds.Eyes, "Eyes " + i))));

    [SamplesFact]
    public void A_swatch_of_the_reference_face_has_the_counts_given()
    {
        var result = JobRunner.Run(Job(ReferenceFace, _temp.File("out"), Contents(10, 14, 8), null), _temp.Path);
        var record = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("swatch_") && f.Path.EndsWith(".json")).Path))!;
        Assert.Equal(["10 Lips", "14 MU", "8 Eyes"], record["counts"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()));
        var image = ImageIO.Load(result.Files.Single(f => f.Path.EndsWith(".jpg")).Path).Image;
        Assert.Equal((512, 512), (image.Width, image.Height));
    }

    [SamplesFact]
    public void Write_review_images()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
        {
            output.WriteLine("VM_REVIEW not set: no review images written.");
            return;
        }
        var review = ReviewFolder();
        var cases = new List<(string Name, string Face, JsonArray Contents, string? Skin)>
        {
            ("reference_10-14-8", ReferenceFace, Contents(10, 14, 8), null),
            ("reference_tinted_lips-only", ReferenceFace, Contents(3, 0, 0), "0.06,0.35,0.85"),
        };
        if (V4Face is { } v4)
        {
            cases.Add(("v4_15-1-10", v4, Contents(15, 1, 10), null));
            cases.Add(("v4_no-extras", v4, Contents(0, 0, 0), "0.05,0.15,1"));
        }
        foreach (var (name, face, contents, skin) in cases)
        {
            var job = Job(face, _temp.File("out-" + name), contents, skin);
            job.Parameters["name"] = name;
            var result = JobRunner.Run(job, _temp.Path);
            var jpeg = result.Files.Single(f => f.Path.EndsWith(".jpg"));
            File.Copy(jpeg.Path, Path.Combine(review, name + "_512.jpg"), overwrite: true);
            var image = ImageIO.Load(jpeg.Path).Image;
            var sizes = new[] { 200, 160, 128, 96 };
            var sheet = new PlanarImage(512 + sizes.Sum() + 16 * (sizes.Length + 2), 512 + 32, 3);
            for (var c = 0; c < 3; c++)
                Array.Fill(sheet[c], 0.12f);
            var x = 16;
            Paste(sheet, image, x, 16);
            x += 512 + 16;
            foreach (var size in sizes)
            {
                var small = PreviewCrop.Sample(image, PreviewRect.Whole, size, size);
                ImageIO.SavePng(small, Path.Combine(review, $"{name}_{size}.png"));
                Paste(sheet, small, x, 16 + 512 - size);
                x += size + 16;
            }
            ImageIO.SavePng(sheet, Path.Combine(review, name + "_sheet.png"));
            output.WriteLine($"{name}: {Path.Combine(review, name + "_sheet.png")}");
        }
    }

    private static void Paste(PlanarImage target, PlanarImage image, int x0, int y0)
    {
        for (var c = 0; c < 3; c++)
        {
            for (var y = 0; y < image.Height; y++)
                Array.Copy(image[c], y * image.Width, target[c], (y0 + y) * target.Width + x0, image.Width);
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T13-6")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T13-6")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T13-6")).FullName;
    }
}
