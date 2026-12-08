using VarManager.Textures.Cli;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Tests;

/// <summary>
/// Review sheets for T1-5 (CLAUDE.md "Visual review"), made through vmtex sheet: a synthetic bump
/// and, when samples/ is present, a real diffuse with a normal map made from its luminance (the
/// samples hold no tangent-space normal map). Writes to out/review/T1-5/ only when VM_REVIEW is
/// set, so normal test runs never write files.
/// </summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class ReviewSheetReview
{
    [Fact]
    public void Write_review_sheets()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
            return;
        var root = RepoRoot();
        var outDir = Path.Combine(root, "out", "review", "T1-5");
        var inputs = Path.Combine(root, "out", "review", "T1-5-inputs");
        Directory.CreateDirectory(inputs);

        // Synthetic: a round bump, a dent and a ridge running up and to the right.
        var bump = Path.Combine(inputs, "synthetic_N.png");
        ImageIO.SavePng(NormalSlopes.Encode(NormalSlopes.FromHeight(SyntheticHeight(256), 256, 256, 24f)), bump);
        Assert.Equal(0, Program.Main(["sheet", "relit", bump, "--out", outDir, "--param", "cell=256"]));

        if (Samples.Find(Path.Combine("Genesis2female", "Diffuse"), "FaceD.jpg") is not { } face)
            return;
        var diffuse = ImageIO.Load(face).Image;
        int w = diffuse.Width, h = diffuse.Height;
        var luminance = Luminance(diffuse);
        var normal = Path.Combine(inputs, "face_N.png");
        ImageIO.SavePng(NormalSlopes.Encode(NormalSlopes.FromHeight(luminance, w, h, 3f)), normal);
        // Relit through a job file, with a 1:1 crop of the left brow, where the shrunk whole tile hides the strands.
        var relitJob = Path.Combine(inputs, "relit.json");
        File.WriteAllText(relitJob, $$"""
            {
              "type": "sheet",
              "inputs": [{{Q(normal)}}, {{Q(face)}}],
              "output": {{Q(outDir)}},
              "parameters": { "kind": "relit", "regions": [{ "name": "left brow", "x": {{w * 30 / 100}}, "y": {{h * 44 / 100}}, "width": 512, "height": 512 }] }
            }
            """);
        Assert.Equal(0, Program.Main(["run", relitJob]));

        // An "after" set: the left half blurred (a stand-in for a cleanup), so the heatmaps show the
        // change on one side and zero on the other.
        var blurredDiffuse = diffuse.Clone();
        for (var c = 0; c < 3; c++)
        {
            var blurred = Gaussian.Blur(diffuse[c], w, h, 3f);
            for (var y = 0; y < h; y++)
                Array.Copy(blurred, y * w, blurredDiffuse[c], y * w, w / 2);
        }
        var after = Path.Combine(inputs, "face_after_D.png");
        var afterNormal = Path.Combine(inputs, "face_after_N.png");
        ImageIO.SavePng(blurredDiffuse, after);
        ImageIO.SavePng(NormalSlopes.Encode(NormalSlopes.FromHeight(Luminance(blurredDiffuse), w, h, 3f)), afterNormal);
        var job = Path.Combine(inputs, "compare.json");
        File.WriteAllText(job, $$"""
            {
              "type": "sheet",
              "inputs": [{{Q(face)}}, {{Q(after)}}, {{Q(normal)}}, {{Q(afterNormal)}}],
              "output": {{Q(outDir)}},
              "parameters": {
                "kind": "compare", "cell": 384,
                "regions": [
                  { "name": "middle band", "x": {{w / 2 - 256}}, "y": {{h / 2 - 256}}, "width": 512, "height": 512 },
                  { "name": "whole tile", "x": 0, "y": 0, "width": {{w}}, "height": {{h}} }
                ]
              }
            }
            """);
        Assert.Equal(0, Program.Main(["run", job]));

        // UV overlay with a synthetic 8 × 8 grid of triangles (no DSF reader yet).
        var uv = Path.Combine(inputs, "grid_uv.json");
        var triangles = new List<string>();
        for (var j = 0; j < 8; j++)
        {
            for (var i = 0; i < 8; i++)
            {
                float u0 = i / 8f, v0 = j / 8f, u1 = (i + 1) / 8f, v1 = (j + 1) / 8f;
                triangles.Add(FormattableString.Invariant($"[{u0},{v0},{u1},{v0},{u1},{v1}]"));
                triangles.Add(FormattableString.Invariant($"[{u0},{v0},{u1},{v1},{u0},{v1}]"));
            }
        }
        File.WriteAllText(uv, "{ \"triangles\": [" + string.Join(",", triangles) + "] }");
        Assert.Equal(0, Program.Main(["sheet", "uv", face, uv, "--out", outDir]));
    }

    private static string Q(string path) => System.Text.Json.JsonSerializer.Serialize(path);

    private static float[] Luminance(PlanarImage rgb) =>
        Enumerable.Range(0, rgb.PixelCount).Select(i => 0.2126f * rgb[0][i] + 0.7152f * rgb[1][i] + 0.0722f * rgb[2][i]).ToArray();

    private static float[] SyntheticHeight(int size)
    {
        var height = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                float Blob(float cx, float cy, float s) => MathF.Exp(-((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (2 * s * s));
                var ridge = MathF.Exp(-MathF.Pow((x - (size - y)) / MathF.Sqrt(2) / 4f, 2) / 2f) * (x > size / 2 ? 1f : 0f);
                height[y * size + x] = Blob(size * 0.3f, size * 0.3f, 18f) - Blob(size * 0.3f, size * 0.72f, 14f) + 0.5f * ridge;
            }
        }
        return height;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repo root not found.");
    }
}
