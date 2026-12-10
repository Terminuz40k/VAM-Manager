using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-1 on the user's real G2F reference skin in samples/ (git-ignored): a synthetic check next to
/// the acceptance on two different real skins (<see cref="ToneMatchTwoSkins"/>). The "tanned set" is
/// made here from the reference skin by a non-linear per-channel tan in linear RGB, written to a temp
/// folder, never into samples/ or git. The job then brings it back onto the reference skin, so
/// per-texel ΔE is meaningful here.
/// <see cref="Write_review_sheets"/> writes sheets to out/review/T5-1/ (or VM_REVIEW_OUT/T5-1).
/// </summary>
[Collection(LargeImages.Name)]
public class ToneMatchReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneMatchReview>>
{
    internal static readonly string[] Tiles = ["torso", "limbs", "genitals"];
    private static readonly string[] Files = ["TorsoD.jpg", "LimbsD.jpg", "GenitalsD.jpg"];

    /// <summary>
    /// A tan in linear RGB: per channel a gain and a gamma, darker and warmer (blue loses most), so in
    /// Lab it is not the affine map the tone match fits.
    /// </summary>
    internal static PlanarImage SyntheticTan(PlanarImage srgb)
    {
        var gain = new[] { 0.80, 0.66, 0.52 };
        var gamma = new[] { 1.06, 1.12, 1.20 };
        var result = new PlanarImage(srgb.Width, srgb.Height, 3);
        for (var c = 0; c < 3; c++)
        {
            float[] src = srgb[c], dst = result[c];
            var lut = new float[256];
            for (var v = 0; v < 256; v++)
            {
                var linear = ColorSpace.SrgbToLinear(v / 255.0);
                lut[v] = ImageIO.Quantize8((float)ColorSpace.LinearToSrgb(gain[c] * Math.Pow(linear, gamma[c]))) / 255f;
            }
            for (var i = 0; i < src.Length; i++)
                dst[i] = lut[ImageIO.Quantize8(src[i])];
        }
        return result;
    }

    internal static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    internal static (string Figure, string UvSet) Dsf() =>
        (FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
         FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));

    internal static PlanarImage LoadTile(int k, int shrink)
    {
        var path = Samples.Find(Path.Combine("Genesis2female", "Diffuse"), Files[k])
            ?? throw new Xunit.Sdk.XunitException($"{Files[k]} not found under samples/Genesis2female/Diffuse.");
        var image = ImageIO.Load(path).Image;
        image = PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[1], image[2]);
        return shrink > 1 ? Quantized(SheetImages.Shrink(image, shrink)) : image;
    }

    private static PlanarImage Quantized(PlanarImage image)
    {
        foreach (var plane in image.Planes)
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        return image;
    }

    /// <summary>The prepared case: original and tanned tiles as PNGs in a temp folder, plus their images.</summary>
    internal sealed class Case : IDisposable
    {
        public TempDir Temp { get; } = new();
        public PlanarImage[] Original { get; } = new PlanarImage[3];
        public PlanarImage[] Tanned { get; } = new PlanarImage[3];
        public List<string> Inputs { get; } = [];
        public required string Figure { get; init; }
        public required string UvSet { get; init; }

        public void Dispose() => Temp.Dispose();
    }

    internal static Case Prepare(int shrink, Func<PlanarImage, int, PlanarImage>? tan = null)
    {
        var (figure, uvSet) = Dsf();
        var c = new Case { Figure = figure, UvSet = uvSet };
        Directory.CreateDirectory(c.Temp.File("original"));
        Directory.CreateDirectory(c.Temp.File("tanned"));
        var tanned = new List<string>();
        for (var k = 0; k < 3; k++)
        {
            c.Original[k] = LoadTile(k, shrink);
            c.Tanned[k] = tan is null ? SyntheticTan(c.Original[k]) : tan(c.Original[k], k);
            var o = c.Temp.File(Path.Combine("original", Tiles[k] + "D.png"));
            var n = c.Temp.File(Path.Combine("tanned", Tiles[k] + "D.png"));
            ImageIO.SavePng(c.Original[k], o);
            ImageIO.SavePng(c.Tanned[k], n);
            c.Inputs.Add(o);
            tanned.Add(n);
        }
        c.Inputs.AddRange(tanned);
        c.Inputs.Add(figure);
        c.Inputs.Add(uvSet);
        return c;
    }

    internal static JobResult Run(Case c, string name, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = ToneMatchJob.TypeName, Output = c.Temp.File(name), Inputs = [.. c.Inputs], Seed = 1 };
        foreach (var (key, value) in parameters)
            job.Parameters[key] = value;
        return JobRunner.Run(job, c.Temp.Path);
    }

    internal static PlanarImage[] Outputs(JobResult result) =>
        result.Files.Where(f => f.Path.EndsWith(".png")).Select(f => ImageIO.Load(f.Path).Image).ToArray();

    /// <summary>Per tile the skin mask the acceptance measures over (SPEC 6: islands minus nails, feather and areola) and the nail mask.</summary>
    internal static (float[] Skin, float[]? Nails, float[]? Keep)[] SkinMasks(Case c, int size)
    {
        var source = new UvMapSource(c.Figure, c.UvSet);
        var result = new (float[], float[]?, float[]?)[3];
        for (var k = 0; k < 3; k++)
        {
            if (Tiles[k] == "genitals")
            {
                // No UV data (O7): the skin is what isn't flat background, minus outliers (SPEC 6).
                var background = ToneMasks.FlatBackground(c.Original[k]);
                result[k] = (WithoutOutliers(c.Original[k], ToneMasks.StatsMask(size, size, null, background, null, 0)), null, null);
                continue;
            }
            var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[Tiles[k]], size);
            var nails = ToneMasks.KeptSurfaceMask(maps);
            var keep = ToneMasks.KeepWeight(nails, size, size, ToneMasks.Scaled(ToneMasks.DefaultFeather, size));
            var exclusions = Tiles[k] == "torso" ? new[] { new RegionMaskGenerator(source.Geometry).Generate(maps, "areola")[0] } : [];
            result[k] = (ToneMasks.StatsMask(size, size, maps.Island, keep, exclusions, ToneMasks.Scaled(ToneMasks.StatsErosion, size)), nails.Any(v => v > 0) ? nails : null, keep);
        }
        return result;
    }

    /// <summary>The mask minus texels more than 2.5 robust standard deviations from the median in L or chroma (SPEC 6).</summary>
    private static float[] WithoutOutliers(PlanarImage srgb, float[] mask)
    {
        var lab = ColorSpace.SrgbToLab(srgb);
        var chroma = new float[mask.Length];
        for (var i = 0; i < mask.Length; i++)
            chroma[i] = MathF.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
        (double Median, double Sigma) Robust(float[] values)
        {
            var inside = values.Where((_, i) => mask[i] > 0.5f).ToArray();
            Array.Sort(inside);
            var median = inside[inside.Length / 2];
            var deviations = inside.Select(v => Math.Abs(v - median)).ToArray();
            Array.Sort(deviations);
            return (median, ToneSampler.MadToSigma * deviations[deviations.Length / 2]);
        }
        var (ml, sl) = Robust(lab[0]);
        var (mc, sc) = Robust(chroma);
        var result = (float[])mask.Clone();
        for (var i = 0; i < mask.Length; i++)
        {
            if (Math.Abs(lab[0][i] - ml) > 2.5 * sl || Math.Abs(chroma[i] - mc) > 2.5 * sc)
                result[i] = 0;
        }
        return result;
    }

    internal static double MeanOver(float[] values, float[] mask)
    {
        double sum = 0;
        long n = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (mask[i] > 0.5f)
            {
                sum += values[i];
                n++;
            }
        }
        return sum / n;
    }

    /// <summary>
    /// Acceptance at 2048 (the samples shrunk by 2, to keep the run short): the synthetic tan comes
    /// back to within mean ΔE 2 of the original over the skin mask, on all three tiles together, and
    /// every nail texel is bit-identical to the tanned input. Run with each a/b transfer: separate (the
    /// T5-1 transfer, whose acceptance this was) and chroma (the default since T5-5).
    /// </summary>
    [SamplesTheory]
    [InlineData("separate")]
    [InlineData("chroma")]
    public void Synthetic_tan_of_the_reference_skin_comes_back_within_dE_2_and_nails_stay(string abTransfer)
    {
        using var c = Prepare(shrink: 2);
        var result = Run(c, "out", ("abTransfer", abTransfer));
        var outputs = Outputs(result);
        var masks = SkinMasks(c, outputs[0].Width);
        double before = 0, after = 0;
        long texels = 0;
        for (var k = 0; k < 3; k++)
        {
            var skin = masks[k].Skin;
            var count = skin.Count(v => v > 0.5f);
            var dBefore = MeanOver(Heatmap.DeltaE(c.Original[k], c.Tanned[k]), skin);
            var dAfter = MeanOver(Heatmap.DeltaE(c.Original[k], outputs[k]), skin);
            output.WriteLine($"{Tiles[k]}: mean dE tanned {dBefore:0.00}, output {dAfter:0.00} over {count} skin texels");
            before += dBefore * count;
            after += dAfter * count;
            texels += count;
            if (masks[k].Nails is { } nails)
            {
                var changed = Enumerable.Range(0, nails.Length).Count(i => nails[i] > 0.5f &&
                    (outputs[k][0][i] != c.Tanned[k][0][i] || outputs[k][1][i] != c.Tanned[k][1][i] || outputs[k][2][i] != c.Tanned[k][2][i]));
                output.WriteLine($"{Tiles[k]}: {nails.Count(v => v > 0.5f)} nail texels, {changed} changed");
                Assert.Equal(0, changed);
            }
        }
        before /= texels;
        after /= texels;
        output.WriteLine($"all tiles: mean dE tanned {before:0.00}, output {after:0.00}");
        Assert.True(before > 8, $"the synthetic tan should be clearly visible (mean dE {before:0.00})");
        Assert.True(after < 2, $"mean dE after the tone match is {after:0.00}");
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T5-1")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-1")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-1")).FullName;
    }

    /// <summary>Full-resolution run with sheets: whole tiles, close-ups, nails, masks, strength and joint a/b.</summary>
    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var folder = ReviewFolder();
        using var c = Prepare(shrink: 1);
        var size = c.Original[0].Width;
        // T5-1's sheets: the separate transfer (the default until T5-5), given explicitly.
        var full = Run(c, "full", ("abTransfer", "separate"));
        var joint = Run(c, "joint", ("abTransfer", "joint"));
        var half = Run(c, "half", ("abTransfer", "separate"), ("strength", 0.5));
        var outputs = Outputs(full);
        var jointOut = Outputs(joint);
        var halfOut = Outputs(half);
        var masks = SkinMasks(c, size);
        var notes = new List<string> { "T5-1 tone match on a synthetic tan of the samples' G2F reference skin (no real tanned/pale set in samples/ yet).", "" };

        // 1. Whole tiles.
        var tiles = new ReviewSheet("T5-1 global tone match: original | synthetic tan (new set) | output | dE(output, original) 0..5 | dE(tan, original) 0..20", 5, 400);
        for (var k = 0; k < 3; k++)
        {
            var dOut = Heatmap.DeltaE(c.Original[k], outputs[k]);
            var dTan = Heatmap.DeltaE(c.Original[k], c.Tanned[k]);
            tiles.Add($"{Tiles[k]} original", c.Original[k])
                .Add($"{Tiles[k]} tanned", c.Tanned[k])
                .Add($"{Tiles[k]} output", outputs[k])
                .Add($"dE out {MeanOver(dOut, masks[k].Skin):0.00}", Heatmap.Colorize(dOut, size, size, 5))
                .Add($"dE tan {MeanOver(dTan, masks[k].Skin):0.00}", Heatmap.Colorize(dTan, size, size, 20));
            notes.Add($"{Tiles[k]}: mean dE over skin mask: tanned {MeanOver(dTan, masks[k].Skin):0.00}, output {MeanOver(dOut, masks[k].Skin):0.00}, joint a/b {MeanOver(Heatmap.DeltaE(c.Original[k], jointOut[k]), masks[k].Skin):0.00}");
        }
        ImageIO.SavePng(tiles.Render(), Path.Combine(folder, "tiles.png"));

        // 2. Close-ups at full resolution (512 crops): belly, a hand with nails, a foot with toenails.
        var crop = 512 * size / 4096;
        var regions = new (string Name, int Tile, float X, float Y)[]
        {
            ("torso centre", 0, 0.5f, 0.55f),
            ("torso nipple area", 0, 0.0f, 0.0f), // placed on the areola mask below
            ("limbs hand", 1, 0.0f, 0.0f),        // placed on the fingernails below
            ("genitals centre", 2, 0.5f, 0.5f),
        };
        var close = new ReviewSheet("T5-1 close-ups (512 px at 4096): original | tanned | output | output, joint a/b | output, strength 0.5 | dE(output, original) 0..5", 6, 384);
        var source = new UvMapSource(c.Figure, c.UvSet);
        foreach (var (name, k, fx, fy) in regions)
        {
            int cx = (int)(fx * size), cy = (int)(fy * size);
            if (name.Contains("nipple"))
            {
                var torsoMaps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["torso"], size);
                var mask = new RegionMaskGenerator(source.Geometry).Generate(torsoMaps, "areola")[0];
                (cx, cy) = Centroid(mask, size, half: true);
            }
            else if (name.Contains("hand") && masks[1].Nails is { } nails)
            {
                (cx, cy) = Centroid(nails, size, half: true);
            }
            int x0 = Math.Clamp(cx - crop / 2, 0, size - crop), y0 = Math.Clamp(cy - crop / 2, 0, size - crop);
            PlanarImage Crop(PlanarImage image) => SheetImages.Crop(image, x0, y0, crop, crop);
            var dOut = Heatmap.DeltaE(Crop(c.Original[k]), Crop(outputs[k]));
            close.Add($"{name} original", Crop(c.Original[k]))
                .Add("tanned", Crop(c.Tanned[k]))
                .Add("output", Crop(outputs[k]))
                .Add("joint a/b", Crop(jointOut[k]))
                .Add("strength 0.5", Crop(halfOut[k]))
                .Add("dE out", Heatmap.Colorize(dOut, crop, crop, 5));
        }
        ImageIO.SavePng(close.Render(), Path.Combine(folder, "closeups.png"));

        // 3. Masks: the statistics' skin mask and the nail keep weight per tile.
        var maskSheet = new ReviewSheet("T5-1 masks: skin mask for statistics (white) over the original | nail keep weight (red, 1 = unchanged) | nails close-up: tanned | output | changed texels (red)", 5, 400);
        for (var k = 0; k < 2; k++)
        {
            maskSheet.Add($"{Tiles[k]} stats mask", Overlay(c.Original[k], masks[k].Skin, (1f, 1f, 1f)));
            maskSheet.Add($"{Tiles[k]} keep", masks[k].Keep is { } keep ? Overlay(c.Original[k], keep, (1f, 0.1f, 0.1f)) : c.Original[k]);
            if (masks[k].Nails is { } nails)
            {
                var (cx, cy) = Centroid(nails, size, half: true);
                var small = 128 * size / 4096;
                int x0 = Math.Clamp(cx - small / 2, 0, size - small), y0 = Math.Clamp(cy - small / 2, 0, size - small);
                var changed = new float[size * size];
                for (var i = 0; i < changed.Length; i++)
                    changed[i] = outputs[k][0][i] != c.Tanned[k][0][i] || outputs[k][1][i] != c.Tanned[k][1][i] || outputs[k][2][i] != c.Tanned[k][2][i] ? 1 : 0;
                maskSheet.Add("nail tanned", SheetImages.Crop(c.Tanned[k], x0, y0, small, small))
                    .Add("nail output", SheetImages.Crop(outputs[k], x0, y0, small, small))
                    .Add("changed (red)", SheetImages.Crop(Overlay(outputs[k], changed, (1f, 0f, 0f), 0.6f), x0, y0, small, small));
                var nailChanged = Enumerable.Range(0, nails.Length).Count(i => nails[i] > 0.5f && changed[i] > 0);
                notes.Add($"{Tiles[k]}: {nails.Count(v => v > 0.5f)} nail texels, {nailChanged} changed");
            }
            else
            {
                maskSheet.AddEmpty().AddEmpty().AddEmpty();
            }
        }
        ImageIO.SavePng(maskSheet.Render(), Path.Combine(folder, "masks.png"));

        foreach (var (name, result) in new[] { ("separate", full), ("joint", joint), ("strength 0.5", half) })
        {
            var report = File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path);
            var json = JsonNode.Parse(report)!;
            notes.Add($"{name}: mean colour dE new->original {json["meanDeltaE"]!["newToOriginal"]}, result->original {json["meanDeltaE"]!["resultToOriginal"]}; " +
                $"raw scales {json["transform"]!["rawScales"]!.ToJsonString()}, clamped {json["transform"]!["clamped"]!.ToJsonString()}; notes {json["notes"]!.ToJsonString()}");
        }
        File.WriteAllText(Path.Combine(folder, "notes.txt"), string.Join(Environment.NewLine, notes));
        foreach (var line in notes)
            output.WriteLine(line);
    }

    /// <summary>
    /// A masked texel near the centre of the mask's texels (above 0.5); with <paramref name="half"/>, of
    /// those in the half of the image that holds more of them (one hand, one nipple).
    /// </summary>
    internal static (int X, int Y) Centroid(float[] mask, int size, bool half)
    {
        long left = 0, right = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] > 0.5f)
            {
                if (i % size < size / 2) left++;
                else right++;
            }
        }
        if (left + right == 0)
            return (size / 2, size / 2);
        var useLeft = left >= right;
        bool On(int i) => mask[i] > 0.5f && (!half || (i % size < size / 2) == useLeft);
        long sx = 0, sy = 0, n = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (On(i))
            {
                sx += i % size;
                sy += i / size;
                n++;
            }
        }
        int mx = (int)(sx / n), my = (int)(sy / n);
        // Snap to the nearest masked texel, so a ring of nails still lands on one.
        var best = (mx, my);
        var bestD = long.MaxValue;
        for (var i = 0; i < mask.Length; i++)
        {
            if (!On(i))
                continue;
            long dx = i % size - mx, dy = i / size - my;
            if (dx * dx + dy * dy < bestD)
            {
                bestD = dx * dx + dy * dy;
                best = (i % size, i / size);
            }
        }
        return best;
    }

    internal static PlanarImage Overlay(PlanarImage image, float[] mask, (float R, float G, float B) colour, float opacity = 0.5f)
    {
        var result = new PlanarImage(image.Width, image.Height, 3);
        var c = new[] { colour.R, colour.G, colour.B };
        for (var ch = 0; ch < 3; ch++)
        {
            float[] src = image[ch], dst = result[ch];
            for (var i = 0; i < src.Length; i++)
            {
                var a = opacity * Math.Clamp(mask[i], 0f, 1f);
                dst[i] = src[i] * (1 - a) + c[ch] * a;
            }
        }
        return result;
    }
}
