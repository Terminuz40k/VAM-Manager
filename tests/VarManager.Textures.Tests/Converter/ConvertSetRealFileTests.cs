using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-13 on the user's samples (git-ignored). The V4 sample holds a face, torso and limbs map, an eye
/// bump map and a teeth map; the make-up faces, lip maps and eye maps a full V4 set would have are
/// made here: three make-ups painted on the real face, two lip maps cut from it, two procedural eye
/// maps (<see cref="SetSyntheticExtras"/>). With VM_REVIEW set, <see cref="Write_review_sheets"/> writes
/// the V4 set and the G8 sample (a real lip map and eye map) at 4096 to out/review/T11-13/ (or VM_REVIEW_OUT/T11-13).
/// </summary>
[Collection(LargeImages.Name)]
public class ConvertSetRealFileTests(ITestOutputHelper output) : IDisposable, IClassFixture<ReleaseAfterClass<ConvertSetRealFileTests>>
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-4");

    /// <summary>The V4 sample's images copied into <paramref name="folder"/>, plus the made-up extras; returns what is synthetic.</summary>
    private static List<string> V4Set(string folder)
    {
        Directory.CreateDirectory(folder);
        var real = Directory.GetFiles(Path.Combine(Samples.Root!, "Victoria4"), "*.jpg", SearchOption.AllDirectories);
        foreach (var file in real)
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
        var faceFile = real.Single(f => Path.GetFileNameWithoutExtension(f).EndsWith("FACE", StringComparison.OrdinalIgnoreCase));
        var stem = Path.GetFileNameWithoutExtension(faceFile)[..^"FACE".Length];
        var face = ImageIO.Load(faceFile).Image;
        var made = new List<string>();
        void Save(string name, PlanarImage image)
        {
            var path = Path.Combine(folder, stem + name + ".png");
            ImageIO.SavePng(image, path);
            made.Add(Path.GetFileName(path));
        }
        for (var k = 0; k < 3; k++)
            Save($"FACE_MU{k + 1}", SetSyntheticExtras.Makeup(face, k));
        Save("Lips_Red", SetSyntheticExtras.Lips(face, 0));
        Save("Lips_Plum", SetSyntheticExtras.Lips(face, 1));
        Save("EYES_Blue", SetSyntheticExtras.Eyes(1024, 1));
        Save("EYES_Green", SetSyntheticExtras.Eyes(1024, 3));
        return made;
    }

    private static JobFile Job(string folder, string output, int resolution, string? name = null, string route = "v4")
    {
        var inputs = SetSources.Collect([folder]);
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = output,
            Parameters = new JsonObject
            {
                ["route"] = route,
                ["classes"] = new string(',', inputs.Count - 1),
                ["daz"] = string.Join(";", ConvertRealFileTests.DazRoots()),
                ["resolution"] = resolution,
                ["cache"] = CacheFolder,
            },
        };
        if (name is not null)
            job.Parameters["name"] = name;
        return job;
    }

    [SamplesFact]
    public void A_V4_set_with_several_makeups_lips_and_eyes_converts_in_one_run()
    {
        var made = V4Set(_temp.File("set"));
        var result = JobRunner.Run(Job(_temp.File("set"), _temp.File("out"), 1024, "v4set"), _temp.Path);

        var names = result.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        var log = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("v4set_set_", StringComparison.Ordinal) && f.Path.EndsWith(".txt", StringComparison.Ordinal)).Path, Encoding.UTF8);
        output.WriteLine(log);

        // Every file is in the log with its class and result: 5 real, 7 made here.
        Assert.Contains("12 file(s)", log);
        Assert.Equal(12, log.Split('\n').Count(l => l.TrimStart().StartsWith("class:", StringComparison.Ordinal)));
        Assert.Equal(12, log.Split('\n').Count(l => l.TrimStart().StartsWith("result:", StringComparison.Ordinal)));
        Assert.Contains("10 of 12 file(s) converted", log); // face, torso, limbs, 3 make-ups, 2 lip maps, 2 eye maps; the eye bump and teeth not
        foreach (var file in made.Where(f => f.Contains("MU", StringComparison.Ordinal) || f.Contains("Lips", StringComparison.Ordinal)))
            Assert.Contains(names, n => n.StartsWith(Path.GetFileNameWithoutExtension(file) + "_face_D_", StringComparison.Ordinal));
        // The two made-up eye maps convert into VaM's eye layout (T11-11); the eye bump is left out (eye maps convert diffuse only).
        Assert.Equal(2, log.Split('\n').Count(l => l.Contains("result: converted: ", StringComparison.Ordinal) && l.Contains("the eye map", StringComparison.Ordinal)));
        Assert.Contains("an eye bump map isn't converted", log);
        foreach (var file in made.Where(f => f.Contains("EYES", StringComparison.Ordinal)))
            Assert.Contains(names, n => n.StartsWith(Path.GetFileNameWithoutExtension(file) + "_eyes_D_", StringComparison.Ordinal));

        // A make-up output differs from the plain face where the make-up is, and only a little elsewhere.
        var plain = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("v4set_face_D_", StringComparison.Ordinal)).Path).Image;
        var mu = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).Contains("FACE_MU1_face_D_", StringComparison.Ordinal)).Path).Image;
        var changed = Enumerable.Range(0, plain.PixelCount).Count(i => Math.Abs(plain[0][i] - mu[0][i]) + Math.Abs(plain[2][i] - mu[2][i]) > 0.05);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"make-up 1 changes {100.0 * changed / plain.PixelCount:0.0} % of the face tile"));
        Assert.InRange(changed, plain.PixelCount / 200, plain.PixelCount / 3);
        // A lip output is black but for the mouth area.
        var lips = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).Contains("Lips_Red_face_D_", StringComparison.Ordinal)).Path).Image;
        Assert.True(SetImageStats.Measure(lips).BlackFraction > 0.8);
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var root = ReviewFolder();
        var input = Path.Combine(root, "v4-input");
        var made = V4Set(input);
        File.WriteAllText(Path.Combine(root, "v4-input.txt"),
            "The V4 sample's own images (face, torso, limbs, eye bump, teeth) plus these made by the test: " + string.Join(", ", made) + "\n");
        Run(Job(input, Path.Combine(root, "v4"), 4096));
        Run(Job(Path.Combine(Samples.Root!, "Genesis8female"), Path.Combine(root, "g8"), 4096, route: "g3"));

        void Run(JobFile job)
        {
            var result = JobRunner.Run(job, root);
            foreach (var f in result.Files)
                output.WriteLine(f.Path);
            var log = result.Files.Single(f => Path.GetFileName(f.Path).Contains("_set_", StringComparison.Ordinal) && f.Path.EndsWith(".txt", StringComparison.Ordinal));
            output.WriteLine(File.ReadAllText(log.Path));
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-13")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-13")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-13")).FullName;
    }
}
