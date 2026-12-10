using System.Numerics;
using VarManager.Textures.Brows;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Brow detection (T4-1) on the user's sample faces in samples/ (git-ignored): the G2F reference
/// face and the converter's G2F outputs, all on VaM's Base Female UV set. Skipped when samples/ is
/// absent. Checks are relations on the mesh (the brow is above the eye and clear of it, the medial
/// end is nearer the midline), never DAZ-derived numbers. With VM_REVIEW set,
/// <see cref="WriteReviewSheets"/> writes the overlay sheets to out/review/T4-1/ (or VM_REVIEW_OUT/T4-1).
/// </summary>
[Collection(LargeImages.Name)]
public class BrowDetectionRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowDetectionRealFileTests>>
{
    private const int Resolution = 4096;

    private sealed class Setup
    {
        public required UvMapSource Source { get; init; }
        public required RegionMaskGenerator Generator { get; init; }
        public required UvTileMaps Maps { get; init; }
        public required float[] SearchLeft { get; init; }
        public required float[] SearchRight { get; init; }
        public required float[] Exclude { get; init; }
    }

    private static readonly ClassCache<Setup> Shared = new(() =>
    {
        var source = new UvMapSource(
            FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
            FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));
        var generator = new RegionMaskGenerator(source.Geometry);
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["face"], Resolution);
        var left = generator.Generate(maps, "brow_search_L")[0];
        var right = generator.Generate(maps, "brow_search_R")[0];
        return new Setup
        {
            Exclude = Exclusion(generator, maps, left, right),
            Source = source,
            Generator = generator,
            Maps = maps,
            SearchLeft = left,
            SearchRight = right,
        };
    });

    private static float[] Exclusion(RegionMaskGenerator generator, UvTileMaps maps, float[] left, float[] right)
    {
        var union = left.Zip(right, Math.Max).ToArray();
        return BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1), BrowDetectionOptions.Default.EyeMarginCm, union);
    }

    private static readonly ClassCache<(UvTileMaps Maps, float[] Left, float[] Right, float[] Exclude)> Mirrored = new(() =>
    {
        // VaM's base layout mirrored left to right (u → 1 − u): the left brow lands where the right
        // one was in the image. A layout no real UV set has, so "nearer the image centre" or "left
        // in the image" can't pass by luck; only the 3D rule gets the medial end right.
        var setup = Shared.Value;
        var uvSet = VarManager.Textures.Daz.DsfReader.LoadUvSet(setup.Source.UvSetPath);
        for (var i = 0; i < uvSet.UvCount; i++)
            uvSet.Uvs[2 * i] = 1f - uvSet.Uvs[2 * i];
        var maps = UvTileMapBuilder.Build(setup.Source.Geometry, uvSet, VamTileTable.Default["face"], Resolution);
        var left = setup.Generator.Generate(maps, "brow_search_L")[0];
        var right = setup.Generator.Generate(maps, "brow_search_R")[0];
        return (maps, left, right, Exclusion(setup.Generator, maps, left, right));
    });

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>Every sample face in the G2F base layout: (label, path). Labels are neutral, not file names.</summary>
    public static IEnumerable<object[]> Faces()
    {
        yield return ["g2f-reference", "Genesis2female/Diffuse"];
        yield return ["converted-g3", "converted/G3_*"];
        yield return ["converted-g8", "converted/G8_*"];
        yield return ["converted-g9", "converted/G9_*"];
        yield return ["converted-v4", "converted/V4_*"];
    }

    private static string FacePath(string where)
    {
        var root = Samples.Root ?? throw new Xunit.Sdk.XunitException("samples/ not found.");
        var parts = where.Split('/');
        var folder = Path.Combine(root, parts[0]);
        IEnumerable<string> dirs = parts[1].Contains('*')
            ? Directory.EnumerateDirectories(folder, parts[1])
            : [Path.Combine(folder, parts[1])];
        var file = dirs.SelectMany(d => Directory.EnumerateFiles(d))
            .Where(f => Path.GetFileName(f).Contains("face", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return file ?? throw new Xunit.Sdk.XunitException($"No face diffuse under samples/{where}.");
    }

    /// <summary>
    /// Detections per face, kept for the class. VM-250: the 4096 diffuses are not kept with them (five
    /// of them were 1 GB); a cache hit loads the diffuse again.
    /// </summary>
    private static readonly CacheDictionary<string, BrowDetection> Detections = [];

    private static (PlanarImage Diffuse, BrowDetection Detection) Detect(string where)
    {
        var diffuse = ImageIO.Load(FacePath(where)).Image;
        Assert.Equal(Resolution, diffuse.Width);
        lock (Detections)
        {
            if (!Detections.TryGetValue(where, out var detection))
            {
                var setup = Shared.Value;
                Detections[where] = detection = BrowDetector.Detect(diffuse, setup.Maps, setup.SearchLeft, setup.SearchRight, null, setup.Exclude);
            }
            return (diffuse, detection);
        }
    }

    private static Vector3 Position(UvTileMaps maps, int i)
    {
        Assert.True(BrowDetector.TexelPosition(maps, i % maps.Resolution, i / maps.Resolution, out var p));
        return p;
    }

    [SamplesTheory]
    [MemberData(nameof(Faces))]
    public void Brows_AreFoundAboveTheEyes_WithTheMedialEndNearTheMidline(string label, string where)
    {
        var setup = Shared.Value;
        var (_, detection) = Detect(where);
        foreach (var brow in detection.Brows)
        {
            Assert.True(brow.Found, $"{label} {brow.SideName}: {brow.NotFound}");
            var spine = brow.Spine!;
            var eye = setup.Generator.Landmarks.Get("eye", brow.Side);

            // On its own side of the face, above the eye and clear of the eye opening (no lashes),
            // and no higher than a brow goes (no hairline).
            double minEye = double.MaxValue, minUp = double.MaxValue, maxUp = double.MinValue, sumX = 0;
            var count = 0;
            for (var i = 0; i < brow.Mask.Length; i++)
            {
                if (brow.Mask[i] == 0)
                    continue;
                var p = Position(setup.Maps, i);
                minEye = Math.Min(minEye, eye.DistanceTo(p));
                minUp = Math.Min(minUp, p.Y - eye.Center.Y);
                maxUp = Math.Max(maxUp, p.Y - eye.Center.Y);
                sumX += p.X;
                count++;
            }
            output.WriteLine($"{label} {brow.SideName}: {brow.AreaMm2:0} mm², spine {spine.LengthMm:0.0} mm, " +
                $"{minUp:0.00} to {maxUp:0.00} cm above the eye centre, {minEye:0.00} cm from the eye opening, " +
                $"medial |x| {MathF.Abs(spine.Medial.Position.X):0.00}, lateral |x| {MathF.Abs(spine.Lateral.Position.X):0.00} cm");
            Assert.True(Math.Sign(sumX) == brow.Side, $"{label} {brow.SideName}: the brow is on the wrong side of the face.");
            Assert.True(minUp > 0.3, $"{label} {brow.SideName}: the mask reaches down to {minUp:0.00} cm above the eye centre (lashes?).");
            Assert.True(maxUp < 3.5, $"{label} {brow.SideName}: the mask reaches up to {maxUp:0.00} cm above the eye centre (hairline?).");
            Assert.True(minEye > 0.2, $"{label} {brow.SideName}: the mask comes within {minEye:0.00} cm of the eye opening.");
            Assert.InRange(spine.LengthMm, 25f, 80f);
            Assert.InRange(brow.AreaMm2, 60f, 1500f);

            // The medial end is nearer the midline, on the brow's own side.
            Assert.True(MathF.Abs(spine.Medial.Position.X) + 1f < MathF.Abs(spine.Lateral.Position.X),
                $"{label} {brow.SideName}: medial end at |x| {MathF.Abs(spine.Medial.Position.X):0.00}, lateral at {MathF.Abs(spine.Lateral.Position.X):0.00}.");
            Assert.Equal(brow.Side, Math.Sign(spine.Lateral.Position.X));
            Assert.Equal(0f, spine.Medial.T);
            Assert.Equal(1f, spine.Lateral.T);

            // The spine runs through the brow: most of its samples lie on the mask.
            var on = 0;
            for (var j = 0; j < BrowSpine.SampleCount; j++)
            {
                int x = (int)MathF.Round(spine.SampleX[j]), y = (int)MathF.Round(spine.SampleY[j]);
                if (brow.Mask[y * Resolution + x] > 0)
                    on++;
            }
            Assert.True(on >= 0.9 * BrowSpine.SampleCount, $"{label} {brow.SideName}: only {on} of {BrowSpine.SampleCount} spine samples are on the brow.");

            // "Up" is up on the body: a step along the up normal from the spine's middle goes up in 3D.
            var (mx, my) = spine.Evaluate(0.5f);
            var (_, _, ux, uy) = spine.FrameAt(0.5f);
            var step = 20f;
            Assert.True(BrowDetector.TexelPosition(setup.Maps, (int)MathF.Round(mx), (int)MathF.Round(my), out var a));
            Assert.True(BrowDetector.TexelPosition(setup.Maps, (int)MathF.Round(mx + step * ux), (int)MathF.Round(my + step * uy), out var b));
            Assert.True(b.Y > a.Y, $"{label} {brow.SideName}: the up normal points down on the body.");
        }
    }

    [SamplesFact]
    public void MirroredLayout_GivesTheMirroredMasks_AndTheSameMedialEnds()
    {
        var (diffuse, detection) = Detect("Genesis2female/Diffuse");
        var flipped = FlipHorizontally(diffuse);
        var (maps, left, right, exclude) = Mirrored.Value;
        var mirrored = BrowDetector.Detect(flipped, maps, left, right, null, exclude);

        foreach (var (brow, other) in new[] { (detection.Left, mirrored.Left), (detection.Right, mirrored.Right) })
        {
            Assert.True(other.Found, other.NotFound);
            // The same brow (by side of the body), at the mirrored texels.
            int same = 0, union = 0;
            for (var y = 0; y < Resolution; y++)
            {
                for (var x = 0; x < Resolution; x++)
                {
                    var p = brow.Mask[y * Resolution + x] > 0;
                    var q = other.Mask[y * Resolution + Resolution - 1 - x] > 0;
                    same += p && q ? 1 : 0;
                    union += p || q ? 1 : 0;
                }
            }
            var iou = same / (double)union;
            output.WriteLine($"{brow.SideName}: mask overlap with the mirrored run {iou:0.0000}");
            Assert.True(iou > 0.98, $"{brow.SideName}: masks overlap only {iou:0.000} after mirroring.");

            // The medial end is the same place on the body, at the mirrored texel.
            var a = brow.Spine!;
            var b = other.Spine!;
            Assert.True(Vector3.Distance(a.Medial.Position, b.Medial.Position) < 0.1f,
                $"{brow.SideName}: medial ends {a.Medial.Position} and {b.Medial.Position}.");
            Assert.True(Vector3.Distance(a.Lateral.Position, b.Lateral.Position) < 0.1f);
            Assert.True(MathF.Abs(a.Medial.X - (Resolution - 1 - b.Medial.X)) < 2f && MathF.Abs(a.Medial.Y - b.Medial.Y) < 2f);
            Assert.True(MathF.Abs(b.Medial.Position.X) < MathF.Abs(b.Lateral.Position.X));
        }
    }

    [SamplesFact]
    public void Detection_IsDeterministic()
    {
        var setup = Shared.Value;
        var (diffuse, first) = Detect("converted/G8_*");
        var second = BrowDetector.Detect(diffuse, setup.Maps, setup.SearchLeft, setup.SearchRight, null, setup.Exclude);
        Assert.Equal(first.Density, second.Density);
        Assert.Equal(first.Left.Mask, second.Left.Mask);
        Assert.Equal(first.Right.Spine!.SampleX, second.Right.Spine!.SampleX);
        Assert.Equal(first.Right.Spine!.SampleY, second.Right.Spine!.SampleY);
    }

    [SamplesFact]
    public void Job_RunsOnTheReferenceFace()
    {
        using var temp = new TempDir();
        var setup = Shared.Value;
        var job = new Jobs.JobFile
        {
            Type = BrowDetectJob.TypeName,
            Output = temp.File("out"),
            Inputs = [setup.Source.GeometryPath, setup.Source.UvSetPath, FacePath("Genesis2female/Diffuse")],
        };
        var result = Jobs.JobRunner.Run(job, temp.Path);
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(result.Files.Single(f =>
            Path.GetFileName(f.Path).StartsWith("face_brow_", StringComparison.Ordinal) && f.Path.EndsWith(".json", StringComparison.Ordinal)).Path))!;
        foreach (var brow in record["brows"]!.AsArray())
        {
            Assert.True(brow!["found"]!.GetValue<bool>());
            Assert.True(Math.Abs(brow["medial"]!["position"]![0]!.GetValue<double>()) < Math.Abs(brow["lateral"]!["position"]![0]!.GetValue<double>()));
        }
        var (_, direct) = Detect("Genesis2female/Diffuse");
        var mask = ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_brow_L_", StringComparison.Ordinal)).Path).Image;
        for (var i = 0; i < mask.PixelCount; i++)
            Assert.Equal(direct.Left.Mask[i], mask[0][i]);
    }

    private static PlanarImage FlipHorizontally(PlanarImage image)
    {
        var result = image.CreateLike();
        for (var c = 0; c < image.Channels; c++)
        {
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                    result[c][y * image.Width + x] = image[c][y * image.Width + image.Width - 1 - x];
            }
        }
        return result;
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T4-1")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T4-1")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T4-1")).FullName;
    }

    /// <summary>
    /// One sheet per face: the overlay of both brows, D over the same area, and a close-up of each
    /// brow. Plus the mirrored-layout run of the reference face.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void WriteReviewSheets()
    {
        var folder = ReviewFolder();
        foreach (var face in Faces())
        {
            var (label, where) = ((string)face[0], (string)face[1]);
            var (diffuse, detection) = Detect(where);
            var path = Path.Combine(folder, $"brows-{label}.png");
            ImageIO.SavePng(Sheet($"T4-1 brow detection: {label}", diffuse, detection), path);
            output.WriteLine(path);
        }

        var (reference, _) = Detect("Genesis2female/Diffuse");
        var flipped = FlipHorizontally(reference);
        var (maps, left, right, exclude) = Mirrored.Value;
        var mirrored = BrowDetector.Detect(flipped, maps, left, right, null, exclude);
        var mirroredPath = Path.Combine(folder, "brows-g2f-reference-mirrored-layout.png");
        ImageIO.SavePng(Sheet("T4-1 brow detection: reference face on a mirrored UV layout (u -> 1 - u)", flipped, mirrored), mirroredPath);
        output.WriteLine(mirroredPath);
    }

    private static PlanarImage Sheet(string title, PlanarImage diffuse, BrowDetection detection)
    {
        var overlay = BrowOverlay.Render(diffuse, detection);
        var (fx, fy, w, h) = BrowOverlay.Frame(detection);
        var density = SheetImages.Crop(PlanarImage.FromPlanes(Resolution, Resolution, detection.Density), fx, fy, w, h);
        var sheet = new ReviewSheet(title, 2, 1280)
            .Add("overlay: search blue, brow L green / R orange, spine yellow, medial cyan, lateral magenta", overlay)
            .Add("density D (white = 1)", density);
        foreach (var brow in detection.Brows)
        {
            if (brow.Spine is not { } spine)
            {
                sheet.AddEmpty($"{brow.SideName}: not found ({brow.NotFound})");
                continue;
            }
            int bx0 = int.MaxValue, by0 = int.MaxValue, bx1 = -1, by1 = -1;
            for (var i = 0; i < brow.Mask.Length; i++)
            {
                if (brow.Mask[i] == 0)
                    continue;
                int x = i % Resolution, y = i / Resolution;
                (bx0, bx1, by0, by1) = (Math.Min(bx0, x), Math.Max(bx1, x), Math.Min(by0, y), Math.Max(by1, y));
            }
            const int margin = 80;
            sheet.Add($"{brow.SideName} close-up: {brow.AreaMm2:0} mm2, spine {spine.LengthMm:0.0} mm",
                SheetImages.Crop(overlay, bx0 - margin - fx, by0 - margin - fy, bx1 - bx0 + 2 * margin, by1 - by0 + 2 * margin));
        }
        return sheet.Render();
    }
}
