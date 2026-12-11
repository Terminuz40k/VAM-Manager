using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Layers;
using VarManager.Textures.Review;
using VarManager.Textures.Tests.Converter;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Layers;

/// <summary>
/// T11-16 review sheet (VM_REVIEW set, samples needed): the V4 sample's set converted at 4096 with a
/// make-up face (T11-14 writes its detail map), a lip-like layer made here on the converted face's lips
/// (T11-15's lip maps aren't merged yet), and the two merged in both orders by the merge-layers job,
/// into out/review/T11-16/ (or VM_REVIEW_OUT/T11-16).
/// </summary>
[Collection(LargeImages.Name)]
public class LayerMergeReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<LayerMergeReview>>
{
    /// <summary>The lips on the G2F face tile, in UV fractions (centre, half width, half height): measured on the converted V4 face.</summary>
    private const double LipU = 0.5, LipV = 0.765, LipHalfU = 0.08, LipHalfV = 0.035;

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheet()
    {
        var root = ReviewFolder();
        var input = Path.Combine(root, "v4-input");
        if (!Directory.Exists(input))
            MakeupDetailRealFileTests.V4Set(input);
        var converted = JobRunner.Run(MakeupDetailRealFileTests.Job(input, Path.Combine(root, "v4"), 4096), root);
        string Find(string suffix) => converted.Files.Select(f => f.Path).Single(p =>
        {
            var n = Path.GetFileNameWithoutExtension(p);
            return n[..n.LastIndexOf('_')].EndsWith(suffix, StringComparison.Ordinal) && p.EndsWith(".png", StringComparison.Ordinal);
        });
        var plainPath = Find("v4set_face_D");
        var makeupPath = Find("FACE_MU1_face_detail");
        var plain = ImageIO.Load(plainPath).Image;

        var lipsPath = Path.Combine(root, "lips-input", "lips_synthetic.png");
        ImageIO.SavePng(Lips(plain), lipsPath);
        File.WriteAllText(Path.Combine(root, "inputs.txt"),
            "v4-input: the V4 sample's face, torso and limbs plus two make-up faces made from its face (the T11-14 review input).\n"
            + "v4: that set converted at 4096; the make-up layer is the FACE_MU1 face detail map.\n"
            + "lips-input: a lip-like layer made by the test on the converted face's lips (red tint, soft edge, alpha up to 0.85).\n");

        var merges = new List<(string Label, JobResult Result)>();
        foreach (var (label, layers) in new[]
        {
            ("lips-on-top", new[] { makeupPath, lipsPath }),
            ("makeup-on-top", new[] { lipsPath, makeupPath }),
        })
        {
            var job = new JobFile
            {
                Type = MergeLayersJob.TypeName,
                Inputs = [.. layers],
                Output = Path.Combine(root, "merge-" + label),
                Parameters = new JsonObject { ["name"] = "v4set" },
            };
            var result = JobRunner.Run(job, root);
            foreach (var f in result.Files)
                output.WriteLine(f.Path);
            merges.Add((label, result));
        }

        var makeup = ImageIO.Load(makeupPath).Image;
        var lips = ImageIO.Load(lipsPath).Image;
        var merged = ImageIO.Load(merges[0].Result.Files[0].Path).Image;
        var reversed = ImageIO.Load(merges[1].Result.Files[0].Path).Image;
        var stacked = LayerMerge.Over(lips, LayerMerge.Over(makeup, plain));
        var over = LayerMerge.Over(merged, plain);
        var heat = Heatmap.DeltaE(stacked, over);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"merged over the plain face vs stacked: mean dE {heat.Average():0.0000}, max {heat.Max():0.000}"));

        int w = plain.Width, h = plain.Height;
        var sheet = new ReviewSheet("T11-16 merge layers: V4 sample face at 4096, make-up detail map (bottom) + lip layer (top)", 4, 512);
        sheet.Add("plain face (converted)", plain);
        sheet.Add("make-up layer over the plain face", LayerMerge.Over(makeup, plain));
        sheet.Add("lip layer over the plain face", LayerMerge.Over(lips, plain));
        sheet.Add("merged alpha", PlanarImage.FromPlanes(w, h, merged[3]));
        sheet.Add("stacked: make-up then lips over the face", stacked);
        sheet.Add("merged map over the face", over);
        sheet.Add("dE stacked vs merged (0 to 2)", Heatmap.Colorize(heat, w, h, 2f));
        sheet.Add("other order: make-up on top, over the face", LayerMerge.Over(reversed, plain));

        // 4x close-ups at the lips (where both layers overlap) and at a make-up edge.
        var size = 128;
        var points = new List<(int X, int Y)> { ((int)((LipU + LipHalfU) * w), (int)(LipV * h)) };
        points.AddRange(MakeupDetailSheet.EdgePoints(makeup[3], w, h).Take(1));
        foreach (var (x, y) in points)
        {
            int x0 = Math.Clamp(x - size / 2, 0, w - size), y0 = Math.Clamp(y - size / 2, 0, h - size);
            var at = $"({x0},{y0}) 4x";
            sheet.Add($"stacked {at}", SheetImages.Enlarge(SheetImages.Crop(stacked, x0, y0, size, size), 4));
            sheet.Add($"merged over the face {at}", SheetImages.Enlarge(SheetImages.Crop(over, x0, y0, size, size), 4));
            sheet.Add($"merged colour, no alpha {at}", SheetImages.Enlarge(SheetImages.Crop(PlanarImage.FromPlanes(w, h, merged[0], merged[1], merged[2]), x0, y0, size, size), 4));
            sheet.Add($"merged alpha {at}", SheetImages.Enlarge(SheetImages.Crop(PlanarImage.FromPlanes(w, h, merged[3]), x0, y0, size, size), 4));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(root, "merge-layers-v4.png"));
    }

    /// <summary>
    /// A lip-like layer on the face tile: the face's own colour tinted red, alpha 0.85 inside an ellipse
    /// with a soft 24-texel (at 4096) edge, the tinted colour everywhere so no fringe comes in.
    /// </summary>
    private static PlanarImage Lips(PlanarImage face)
    {
        int w = face.Width, h = face.Height;
        var layer = new PlanarImage(w, h, 4);
        var feather = 24.0 * w / 4096;
        double cx = LipU * w, cy = LipV * h, rx = LipHalfU * w, ry = LipHalfV * h;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                layer[0][i] = Math.Clamp(face[0][i] * 1.05f, 0f, 1f);
                layer[1][i] = face[1][i] * 0.55f;
                layer[2][i] = face[2][i] * 0.65f;
                double dx = (x + 0.5 - cx) / rx, dy = (y + 0.5 - cy) / ry;
                var d = (Math.Sqrt(dx * dx + dy * dy) - 1) * Math.Min(rx, ry); // texels outside the ellipse, roughly
                var t = Math.Clamp(1 - d / feather, 0, 1);
                layer[3][i] = (float)(0.85 * t * t * (3 - 2 * t));
            }
        }
        return layer;
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-16")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-16")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-16")).FullName;
    }
}
