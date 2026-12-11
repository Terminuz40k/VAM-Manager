using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-15 on the user's samples (git-ignored): the G8 sample's real lip map (a 4096 face-layout image,
/// black but for a rectangle round the mouth), converted with its head and body maps in a set job on the g3 route.
/// The lip detail map goes over the set's own converted face and over the G3 and V4 samples' converted
/// faces (samples/converted, from the prototype). With VM_REVIEW set, <see cref="Write_review_sheets"/>
/// runs it at 4096 into out/review/T11-15/ (or VM_REVIEW_OUT/T11-15).
/// </summary>
[Collection(LargeImages.Name)]
public class LipDetailRealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<LipDetailRealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-4");

    /// <summary>The G8 sample's head, body (the face tile reads it at the neck) and lip maps copied into <paramref name="folder"/>.</summary>
    private static void G8Set(string folder)
    {
        Directory.CreateDirectory(folder);
        var files = Directory.GetFiles(Path.Combine(Samples.Root!, "Genesis8female"), "*.jpg")
            .Where(f => Path.GetFileNameWithoutExtension(f) is var n && (n.Contains("Head", StringComparison.OrdinalIgnoreCase) || n.Contains("Body", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Lips", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Assert.Equal(3, files.Count);
        foreach (var file in files)
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
    }

    private static JobFile Job(string folder, string outFolder, int resolution, string alpha = "lips")
    {
        var inputs = SetSources.Collect([folder]);
        return new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = outFolder,
            Parameters = new JsonObject
            {
                ["route"] = "g3",
                ["classes"] = new string(',', inputs.Count - 1),
                ["daz"] = string.Join(";", ConvertRealFileTests.DazRoots()),
                ["resolution"] = resolution,
                ["tiles"] = "face",
                ["cache"] = CacheFolder,
                ["name"] = "g8set",
                ["lipAlpha"] = alpha,
            },
        };
    }

    /// <summary>The job's files by name stem (the hash taken off) and extension.</summary>
    private static Dictionary<string, string> ByStem(JobResult result) =>
        result.Files.ToDictionary(f => { var n = Path.GetFileNameWithoutExtension(f.Path); return n[..n.LastIndexOf('_')] + Path.GetExtension(f.Path); }, f => f.Path);

    /// <summary>The converted faces of the other samples (the prototype's), at <paramref name="size"/>; the ones present.</summary>
    private static List<(string Label, PlanarImage Face)> OtherFaces(int size)
    {
        var faces = new List<(string, PlanarImage)>();
        foreach (var (folder, label) in new[] { ("G3_*", "the G3 sample's converted face"), ("V4_*", "the V4 sample's converted face") })
        {
            var dir = Directory.Exists(Path.Combine(Samples.Root!, "converted")) ? Directory.GetDirectories(Path.Combine(Samples.Root!, "converted"), folder).FirstOrDefault() : null;
            var file = dir is null ? null : Directory.GetFiles(dir, "*_face_D.png").FirstOrDefault();
            if (file is null)
                continue;
            var face = SheetImages.ToRgb(ImageIO.Load(file).Image);
            if (face.Width != size)
                face = SheetImages.Shrink(face, face.Width / size);
            faces.Add((label, face));
        }
        return faces;
    }

    [SamplesFact]
    public void The_lip_map_over_two_different_converted_faces_shows_no_rectangle_edge()
    {
        G8Set(_temp.File("set"));
        var files = ByStem(JobRunner.Run(Job(_temp.File("set"), _temp.File("out"), 2048), _temp.Path));
        var log = File.ReadAllText(files["g8set_set.txt"], Encoding.UTF8);
        output.WriteLine(log);

        var lipName = files.Keys.Single(k => k.EndsWith("_face_detail.png", StringComparison.Ordinal));
        var lipTile = ImageIO.Load(files[lipName.Replace("_face_detail.png", "_face_D.png", StringComparison.Ordinal)]).Image;
        var loaded = ImageIO.Load(files[lipName]);
        Assert.True(loaded.HasAlpha);
        var detail = loaded.Image;
        Assert.Equal(2048, detail.Width);
        Assert.Contains("alpha from the Lips surface", log);

        // The rectangle's outside: the converted lip map's black ground. There, and on the island texels
        // next to it, the alpha is 0, so over any face the rectangle's edge can't show.
        int w = detail.Width, h = detail.Height;
        // The face tile's islands, from the G2F UV data (the gutter is padded, not shown on the figure).
        var target = ConvertRealFileTests.Source("g3").Target;
        var island = Uv.UvTileMapBuilder.Build(target.Geometry, target.UvSet, Uv.VamTileTable.Default["face"], w).Island;
        var black = new bool[w * h];
        for (var i = 0; i < black.Length; i++)
            black[i] = Math.Max(lipTile[0][i], Math.Max(lipTile[1][i], lipTile[2][i])) <= LipDetailOptions.BlackLevel;
        var nearBlack = 0;
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (island[i] < 0 || !(black[i] || black[i - 1] || black[i + 1] || black[i - w] || black[i + w]))
                    continue;
                nearBlack++;
                Assert.True(detail[3][i] == 0f, $"alpha {detail[3][i]} at ({x},{y}), on or next to the lip map's black ground");
            }
        }
        Assert.True(nearBlack > w * h / 4, $"{nearBlack}");

        // Over two (or three) different converted faces: on the islands, exactly the face wherever the alpha is 0.
        var faces = new List<(string Label, PlanarImage Face)> { ("the set's own converted face", ImageIO.Load(files["g8set_face_D.png"]).Image) };
        faces.AddRange(OtherFaces(w));
        Assert.True(faces.Count >= 2, "samples/converted holds no other converted face");
        var opaque = detail[3].Count(a => a >= 1f);
        Assert.True(opaque > 2000, $"{opaque} opaque texels");
        foreach (var (label, face) in faces)
        {
            var over = MakeupDetail.Composite(detail, face);
            var changed = 0;
            for (var i = 0; i < over.PixelCount; i++)
            {
                if (island[i] < 0)
                    continue;
                if (detail[3][i] == 0f)
                {
                    for (var c = 0; c < 3; c++)
                        Assert.Equal(face[c][i], over[c][i]);
                }
                else
                {
                    changed++;
                }
            }
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"over {label}: {changed} island texels changed ({100.0 * changed / over.PixelCount:0.00} % of the tile)"));
        }
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var root = ReviewFolder();
        var input = Path.Combine(root, "g8-input");
        G8Set(input);
        File.WriteAllText(Path.Combine(root, "g8-input.txt"),
            "The G8 sample's head and body maps and its real lip map, converted as a set job on the g3 route (face tile, 4096).\n");
        foreach (var alpha in new[] { "lips", "rectangle" })
        {
            var result = JobRunner.Run(Job(input, Path.Combine(root, "g8-" + alpha), 4096, alpha), root);
            var files = ByStem(result);
            output.WriteLine(File.ReadAllText(files["g8set_set.txt"], Encoding.UTF8));

            // The layer over the set's own face and over the G3 and V4 samples' converted faces, with 4x close-ups.
            var lipName = files.Keys.Single(k => k.EndsWith("_face_detail.png", StringComparison.Ordinal));
            var lipTile = ImageIO.Load(files[lipName.Replace("_face_detail.png", "_face_D.png", StringComparison.Ordinal)]).Image;
            var detail = ImageIO.Load(files[lipName]).Image;
            var faces = new List<(string Label, PlanarImage Face)> { ("the set's own converted face", ImageIO.Load(files["g8set_face_D.png"]).Image) };
            faces.AddRange(OtherFaces(detail.Width));
            // Where the rectangle lands, read back from the converted lip map (its black ground is outside).
            var landed = new bool[detail.PixelCount];
            var region = new bool[detail.PixelCount];
            for (var i = 0; i < landed.Length; i++)
            {
                region[i] = true;
                landed[i] = Math.Max(lipTile[0][i], Math.Max(lipTile[1][i], lipTile[2][i])) > LipDetailOptions.BlackLevel;
            }
            var sheet = LipDetailSheet.Render($"T11-15 lip detail map ({alpha} alpha) over three different converted faces; the rectangle read back from the converted lip map's black ground",
                lipTile, detail, region, landed, faces);
            ImageIO.SavePng(sheet, Path.Combine(root, $"lips-{alpha}-over-three-faces.png"));
            foreach (var f in result.Files)
                output.WriteLine(f.Path);
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-15")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-15")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-15")).FullName;
    }
}
