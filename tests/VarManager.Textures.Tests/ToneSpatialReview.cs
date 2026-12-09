using System.Diagnostics;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;
using Xunit.Abstractions;
using R = VarManager.Textures.Tests.ToneMatchReview;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-2 on the user's real G2F reference skin in samples/ (git-ignored), with the synthetic tan of
/// T5-1 plus a tan line: on the torso a soft band stays paler, as under swimwear. The global mode
/// can't remove a tan line (one transform for every texel); the spatial mode carries the original's
/// tone map, so the band goes. Images are made in a temp folder, never in samples/ or git.
/// <see cref="Write_review_sheets"/> writes sheets to out/review/T5-2/ (or VM_REVIEW_OUT/T5-2).
/// </summary>
[Collection(LargeImages.Name)]
public class ToneSpatialReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<ToneSpatialReview>>
{
    /// <summary>The band's weight at row fraction <paramref name="v"/>: 1 inside 0.45..0.70, soft edges.</summary>
    private static double Band(double v)
    {
        static double Step(double x) => 1 / (1 + Math.Exp(-x / 0.015));
        return Step(v - 0.45) * Step(0.70 - v);
    }

    /// <summary>The T5-1 synthetic tan, with a paler band (a tan line) across the torso tile.</summary>
    private static PlanarImage TanWithLine(PlanarImage original, int k)
    {
        var tanned = R.SyntheticTan(original);
        if (R.Tiles[k] != "torso")
            return tanned;
        int w = original.Width, h = original.Height;
        for (var y = 0; y < h; y++)
        {
            var t = (float)(0.6 * Band((y + 0.5) / h));
            for (int i = y * w, end = i + w; i < end; i++)
                for (var c = 0; c < 3; c++)
                    tanned[c][i] = ImageIO.Quantize8(tanned[c][i] + t * (original[c][i] - tanned[c][i])) / 255f;
        }
        return tanned;
    }

    /// <summary>Low-pass (masked Gaussian over the skin mask, σ_tone) and high-pass (Lab − low-pass) in Lab.</summary>
    private static (PlanarImage Low, PlanarImage High) Split(PlanarImage srgb, float[] skin, float sigma)
    {
        var lab = ColorSpace.SrgbToLab(srgb);
        var low = MaskedGaussian.Blur(lab, skin, sigma);
        var high = lab.CreateLike();
        for (var c = 0; c < 3; c++)
            for (var i = 0; i < lab.PixelCount; i++)
                high[c][i] = lab[c][i] - low[c][i];
        return (low, high);
    }

    private sealed record Measure(double DeltaE, double Low, double High, long Texels);

    /// <summary>Per tile, against the original: mean ΔE, low-pass ΔE to O and high-pass ΔE to N, over the skin mask.</summary>
    private static Measure[] Measures(R.Case c, PlanarImage[] outputs, (float[] Skin, float[]? Nails, float[]? Keep)[] masks)
    {
        var size = outputs[0].Width;
        var sigma = ToneMasks.Scaled(ToneSpatial.DefaultSigma, size);
        var result = new Measure[3];
        for (var k = 0; k < 3; k++)
        {
            var skin = masks[k].Skin;
            var (lowO, _) = Split(c.Original[k], skin, sigma);
            var (_, highN) = Split(c.Tanned[k], skin, sigma);
            var (lowOut, highOut) = Split(outputs[k], skin, sigma);
            result[k] = new Measure(
                ColorSpace.MeanDeltaE(ColorSpace.SrgbToLab(c.Original[k]), ColorSpace.SrgbToLab(outputs[k]), skin),
                ColorSpace.MeanDeltaE(lowO, lowOut, skin),
                ColorSpace.MeanDeltaE(highN, highOut, skin),
                skin.LongCount(v => v > 0.5f));
        }
        return result;
    }

    private static Measure Overall(Measure[] m)
    {
        double n = m.Sum(x => x.Texels);
        return new Measure(m.Sum(x => x.DeltaE * x.Texels) / n, m.Sum(x => x.Low * x.Texels) / n, m.Sum(x => x.High * x.Texels) / n, (long)n);
    }

    private static int NailsChanged(R.Case c, PlanarImage[] outputs, (float[] Skin, float[]? Nails, float[]? Keep)[] masks)
    {
        var changed = 0;
        for (var k = 0; k < 3; k++)
        {
            if (masks[k].Nails is not { } nails)
                continue;
            changed += Enumerable.Range(0, nails.Length).Count(i => nails[i] > 0.5f &&
                (outputs[k][0][i] != c.Tanned[k][0][i] || outputs[k][1][i] != c.Tanned[k][1][i] || outputs[k][2][i] != c.Tanned[k][2][i]));
        }
        return changed;
    }

    /// <summary>
    /// Acceptance at 2048 (the samples shrunk by 2): mix 0 is byte-identical to the global mode; mix 1
    /// carries the original's tone map (low-pass ΔE to O small, the tan line gone) and keeps the new
    /// set's detail (high-pass ΔE to N small); nails bit-identical; a loud gutter in O and N changes
    /// no island texel.
    /// </summary>
    [SamplesFact]
    public void Spatial_mode_on_the_reference_skin_carries_the_tone_map_and_does_not_bleed()
    {
        using var c = R.Prepare(shrink: 2, TanWithLine);
        var global = R.Run(c, "global");
        var mix0 = R.Run(c, "mix0", ("mix", 0));
        // Every output but the job.json copy, which records the parameters.
        static IEnumerable<JobOutputFile> Made(JobResult r) => r.Files.Where(f => !Path.GetFileName(f.Path).StartsWith("job_"));
        static IEnumerable<string> Names(JobResult r) => Made(r).Select(f => Path.GetFileName(f.Path));
        output.WriteLine($"global: {string.Join(", ", Names(global))}; mix 0: {string.Join(", ", Names(mix0))}");
        Assert.Equal(Names(global), Names(mix0)); // names carry a content hash: same names, same bytes
        Assert.Equal(Made(global).Select(f => File.ReadAllBytes(f.Path)), Made(mix0).Select(f => File.ReadAllBytes(f.Path)));
        var watch = Stopwatch.StartNew();
        var spatial = R.Run(c, "spatial", ("mode", "spatial"));
        output.WriteLine($"spatial run at 2048: {watch.Elapsed.TotalSeconds:0.0} s");
        var globalOut = R.Outputs(global);
        var spatialOut = R.Outputs(spatial);
        var masks = R.SkinMasks(c, spatialOut[0].Width);
        var mg = Measures(c, globalOut, masks);
        var ms = Measures(c, spatialOut, masks);
        for (var k = 0; k < 3; k++)
            output.WriteLine($"{R.Tiles[k]}: global dE {mg[k].DeltaE:0.00} low {mg[k].Low:0.00} high {mg[k].High:0.00} | spatial dE {ms[k].DeltaE:0.00} low {ms[k].Low:0.00} high {ms[k].High:0.00}");
        var g = Overall(mg);
        var s = Overall(ms);
        output.WriteLine($"all tiles: global dE {g.DeltaE:0.00} low {g.Low:0.00} high {g.High:0.00} | spatial dE {s.DeltaE:0.00} low {s.Low:0.00} high {s.High:0.00}");
        Assert.True(mg[0].Low > 1.5, $"the tan line should survive the global mode (torso low-pass dE {mg[0].Low:0.00})");
        Assert.True(s.Low < 1.0, $"spatial low-pass dE to the original {s.Low:0.00}");
        Assert.True(ms[0].Low < 1.0, $"spatial torso low-pass dE to the original {ms[0].Low:0.00}");
        Assert.True(s.High < 1.0, $"spatial high-pass dE to the new set {s.High:0.00}");
        Assert.True(s.DeltaE < 2, $"spatial mean dE to the original {s.DeltaE:0.00}");
        Assert.Equal(0, NailsChanged(c, spatialOut, masks));

        // Padding check on the real islands: a loud gutter in both sets changes no island texel.
        using var loud = R.Prepare(shrink: 2, (o, k) =>
        {
            var n = TanWithLine(o, k);
            if (R.Tiles[k] == "genitals")
                return n; // no UV data: its background is handled as a flat background (T5-1)
            var source = new UvMapSource(c.Figure, c.UvSet);
            var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[R.Tiles[k]], o.Width);
            for (var i = 0; i < maps.Island.Length; i++)
            {
                if (maps.Island[i] < 0)
                    (n[0][i], n[1][i], n[2][i]) = (0f, 1f, 0f);
            }
            return n;
        });
        var loudOut = R.Outputs(R.Run(loud, "loud", ("mode", "spatial")));
        for (var k = 0; k < 2; k++)
        {
            var source = new UvMapSource(c.Figure, c.UvSet);
            var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[R.Tiles[k]], loudOut[k].Width);
            var differ = Enumerable.Range(0, maps.Island.Length).Count(i => maps.Island[i] >= 0 &&
                (loudOut[k][0][i] != spatialOut[k][0][i] || loudOut[k][1][i] != spatialOut[k][1][i] || loudOut[k][2][i] != spatialOut[k][2][i]));
            output.WriteLine($"{R.Tiles[k]}: {differ} island texels differ with a green gutter in the new set");
            Assert.Equal(0, differ);
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T5-2")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T5-2")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T5-2")).FullName;
    }

    /// <summary>Full-resolution sheets: whole tiles (global, spatial, mix 0.5), close-ups at the tan line, island borders and nails, low-pass layers.</summary>
    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var folder = ReviewFolder();
        using var c = R.Prepare(shrink: 1, TanWithLine);
        var size = c.Original[0].Width;
        var watch = Stopwatch.StartNew();
        var spatial = R.Run(c, "spatial", ("mode", "spatial"));
        var spatialSeconds = watch.Elapsed.TotalSeconds;
        var global = R.Run(c, "global");
        var mixed = R.Run(c, "mix", ("mode", "spatial"), ("mix", 0.5));
        var gOut = R.Outputs(global);
        var sOut = R.Outputs(spatial);
        var hOut = R.Outputs(mixed);
        var masks = R.SkinMasks(c, size);
        var mg = Measures(c, gOut, masks);
        var ms = Measures(c, sOut, masks);
        var mh = Measures(c, hOut, masks);
        var notes = new List<string>
        {
            "T5-2 spatial tone match on a synthetic tan with a tan line (a paler band on the torso) of the samples' G2F reference skin.",
            $"Spatial run at {size}: {spatialSeconds:0.0} s for three tiles.",
            "Per tile, over the skin mask: mean dE(output, original) | low-pass dE(output, original) | high-pass dE(output, new set); low/high split by a masked Gaussian at sigma_tone.",
            "",
        };
        for (var k = 0; k < 3; k++)
            notes.Add($"{R.Tiles[k]}: global {mg[k].DeltaE:0.00} | {mg[k].Low:0.00} | {mg[k].High:0.00}; mix 0.5 {mh[k].DeltaE:0.00} | {mh[k].Low:0.00} | {mh[k].High:0.00}; spatial {ms[k].DeltaE:0.00} | {ms[k].Low:0.00} | {ms[k].High:0.00}");
        notes.Add($"nail texels changed in the spatial output: {NailsChanged(c, sOut, masks)}");

        // 1. Whole tiles.
        var tiles = new ReviewSheet("T5-2 spatial: original | new set (tan + tan line on the torso) | global | mix 0.5 | spatial | dE(global, original) 0..8 | dE(spatial, original) 0..8", 7, 300);
        for (var k = 0; k < 3; k++)
        {
            tiles.Add($"{R.Tiles[k]} original", c.Original[k])
                .Add("new set", c.Tanned[k])
                .Add("global", gOut[k])
                .Add("mix 0.5", hOut[k])
                .Add("spatial", sOut[k])
                .Add($"dE global {mg[k].DeltaE:0.00}", Heatmap.Colorize(Heatmap.DeltaE(c.Original[k], gOut[k]), size, size, 8))
                .Add($"dE spatial {ms[k].DeltaE:0.00}", Heatmap.Colorize(Heatmap.DeltaE(c.Original[k], sOut[k]), size, size, 8));
        }
        ImageIO.SavePng(tiles.Render(), Path.Combine(folder, "tiles.png"));

        // 2. Close-ups (512 px at 4096): the tan line's upper edge, an island border on the torso and
        //    the limbs, a hand with nails.
        var crop = 512 * size / 4096;
        var source = new UvMapSource(c.Figure, c.UvSet);
        var torsoMaps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["torso"], size);
        var limbsMaps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["limbs"], size);
        var close = new ReviewSheet("T5-2 close-ups (512 px at 4096): original | new set | global | spatial | dE(spatial, original) 0..5 | changed by spatial vs new set (red), gutter dark", 6, 320);
        var places = new List<(string Name, int Tile, int X, int Y)>
        {
            ("torso tan-line edge", 0, size / 2, (int)(0.45 * size)),
            ("torso island border", 0, BorderPoint(torsoMaps.Island, size, 0.5, 0.45).X, BorderPoint(torsoMaps.Island, size, 0.5, 0.45).Y),
            ("limbs island border", 1, BorderPoint(limbsMaps.Island, size, 0.3, 0.5).X, BorderPoint(limbsMaps.Island, size, 0.3, 0.5).Y),
        };
        if (masks[1].Nails is { } nailMask)
        {
            var (nx, ny) = R.Centroid(nailMask, size, half: true);
            places.Add(("limbs hand", 1, nx, ny));
        }
        foreach (var (name, k, cx, cy) in places)
        {
            int x0 = Math.Clamp(cx - crop / 2, 0, size - crop), y0 = Math.Clamp(cy - crop / 2, 0, size - crop);
            PlanarImage Crop(PlanarImage image) => SheetImages.Crop(image, x0, y0, crop, crop);
            var island = k == 0 ? torsoMaps.Island : k == 1 ? limbsMaps.Island : null;
            var changed = new float[size * size];
            for (var i = 0; i < changed.Length; i++)
                changed[i] = sOut[k][0][i] != c.Tanned[k][0][i] || sOut[k][1][i] != c.Tanned[k][1][i] || sOut[k][2][i] != c.Tanned[k][2][i] ? 1 : 0;
            var changedView = R.Overlay(sOut[k], changed, (1f, 0f, 0f), 0.5f);
            if (island is not null)
                changedView = R.Overlay(changedView, island.Select(v => v < 0 ? 1f : 0f).ToArray(), (0f, 0f, 0f), 0.7f);
            close.Add($"{name} original", Crop(c.Original[k]))
                .Add("new set", Crop(c.Tanned[k]))
                .Add("global", Crop(gOut[k]))
                .Add("spatial", Crop(sOut[k]))
                .Add("dE spatial", Heatmap.Colorize(Heatmap.DeltaE(Crop(c.Original[k]), Crop(sOut[k])), crop, crop, 5))
                .Add("changed / gutter", Crop(changedView));
        }
        ImageIO.SavePng(close.Render(), Path.Combine(folder, "closeups.png"));

        // 3. Low-pass layers (the tone map) of the torso: O, N, global, spatial; and the high-pass of N and spatial.
        var sigma = ToneMasks.Scaled(ToneSpatial.DefaultSigma, size);
        PlanarImage Low(PlanarImage image) => ColorSpace.LabToSrgb(Split(image, masks[0].Skin, sigma).Low);
        PlanarImage High(PlanarImage image)
        {
            var high = Split(image, masks[0].Skin, sigma).High;
            var view = new PlanarImage(size, size, 3);
            for (var i = 0; i < view.PixelCount; i++)
                view[0][i] = view[1][i] = view[2][i] = Math.Clamp(0.5f + high[0][i] / 20f, 0f, 1f);
            return view;
        }
        var layers = new ReviewSheet("T5-2 torso layers: low-pass (masked Gaussian, sigma_tone) of original | new set | global | spatial, then high-pass L (grey = 0, +-10) of new set | spatial", 6, 340);
        layers.Add("low original", Low(c.Original[0]))
            .Add("low new set", Low(c.Tanned[0]))
            .Add("low global", Low(gOut[0]))
            .Add("low spatial", Low(sOut[0]))
            .Add("high new set", High(c.Tanned[0]))
            .Add("high spatial", High(sOut[0]));
        ImageIO.SavePng(layers.Render(), Path.Combine(folder, "layers.png"));

        var report = JsonNode.Parse(File.ReadAllText(spatial.Files.Single(f => Path.GetFileName(f.Path).StartsWith("tone-report_")).Path))!;
        notes.Add($"spatial report: mode {report["mode"]}, mix {report["mix"]}, spatialSigma {report["spatialSigma"]}, mean colour dE new->original {report["meanDeltaE"]!["newToOriginal"]}, result->original {report["meanDeltaE"]!["resultToOriginal"]}");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), string.Join(Environment.NewLine, notes));
        foreach (var line in notes)
            output.WriteLine(line);
    }

    /// <summary>The island texel nearest (<paramref name="fx"/>, <paramref name="fy"/>) that has gutter as a 4-neighbour.</summary>
    private static (int X, int Y) BorderPoint(int[] island, int size, double fx, double fy)
    {
        int tx = (int)(fx * size), ty = (int)(fy * size);
        var best = (tx, ty);
        var bestD = long.MaxValue;
        for (var y = 1; y < size - 1; y++)
        {
            for (var x = 1; x < size - 1; x++)
            {
                var i = y * size + x;
                if (island[i] < 0 || (island[i - 1] >= 0 && island[i + 1] >= 0 && island[i - size] >= 0 && island[i + size] >= 0))
                    continue;
                long d = (long)(x - tx) * (x - tx) + (long)(y - ty) * (y - ty);
                if (d < bestD)
                {
                    bestD = d;
                    best = (x, y);
                }
            }
        }
        return best;
    }
}
