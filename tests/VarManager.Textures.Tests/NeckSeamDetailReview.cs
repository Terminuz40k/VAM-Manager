using System.Diagnostics;
using System.Globalization;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T6-2 on the user's own files in samples/ (git-ignored): the Genesis 2 Female figure and UV set
/// and the G2F-layout diffuse sets, paired as in T6-1 (the face tile of one set on the torso tile
/// of the next). samples/ holds no normal, specular or gloss maps for these sets, so each pair gets
/// pseudo maps made from its own diffuse: a normal map with the diffuse's darkness as height
/// (high-passed), twice as strong on the torso as on the face, plus a 3D base tilt on the torso's
/// (as a separately baked map can have); and a gloss map from the diffuse's fine luminance, again
/// twice as strong on the torso. One more case takes the first pair with its face diffuse softened (detail
/// at 35%), so the diffuse check has an input that fails it. Every number is measured with
/// <see cref="NeckSeamMeasures"/> on the PNG-encoded outputs, independently of the leveler.
/// The [SamplesFact] checks the criteria on the tiles shrunk to 2048 (VM-250: at 4096 the class
/// alone took over 6 GB); with VM_REVIEW set it runs at the full 4096 and also writes the seam strips
/// (relit for the normal maps) to out/review/T6-2/ (or VM_REVIEW_OUT/T6-2).
/// </summary>
[Collection(LargeImages.Name)]
public class NeckSeamDetailReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NeckSeamDetailReview>>
{
    private static readonly bool Review = Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    /// <summary>The tile size the criteria run at: the full 4096 for the review sheets, otherwise 2048.</summary>
    private static readonly int Resolution = Review ? 4096 : 2048;

    /// <summary>Pixel sizes below are given at 4096 and scaled by this.</summary>
    private static float S => Resolution / 4096f;
    private const double MaxRatioOff = 0.15;

    /// <summary>The torso normal map's added base tilt (3D, y up): about 3°.</summary>
    private static readonly (float X, float Y, float Z) TorsoTilt = (0f, 0.045f, 0.03f);

    private static string? FindPath(string suffix)
    {
        if (Samples.Root is not { } root)
            return null;
        return Directory.EnumerateFiles(root, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static List<(string Face, string Torso)> DiffuseSets()
    {
        var sets = new List<(string, string)>();
        if (Samples.Find("Genesis2female/Diffuse", "FaceD.*") is { } face && Samples.Find("Genesis2female/Diffuse", "TorsoD.*") is { } torso)
            sets.Add((face, torso));
        var converted = Path.Combine(Samples.Root!, "converted");
        if (Directory.Exists(converted))
        {
            foreach (var dir in Directory.EnumerateDirectories(converted).Order(StringComparer.OrdinalIgnoreCase))
            {
                var f = Directory.EnumerateFiles(dir, "*_face_D.png").FirstOrDefault();
                var t = Directory.EnumerateFiles(dir, "*_torso_D.png").FirstOrDefault();
                if (f is not null && t is not null)
                    sets.Add((f, t));
            }
        }
        return sets;
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T6-2")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T6-2")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T6-2")).FullName;
    }

    /// <summary>L* of a diffuse, and its fine part: L − masked Gaussian (σ 8) over the islands.</summary>
    private static (float[] L, float[] Fine) Luminance(PlanarImage diffuse, UvTileMaps maps)
    {
        var lab = ColorSpace.SrgbToLab(diffuse);
        var weight = Array.ConvertAll(maps.Island, id => id >= 0 ? 1f : 0f);
        var blur = MaskedGaussian.Blur(lab[0], weight, diffuse.Width, diffuse.Height, 8f * S);
        var fine = new float[blur.Length];
        for (var i = 0; i < fine.Length; i++)
            fine[i] = lab[0][i] - blur[i];
        return (lab[0], fine);
    }

    /// <summary>A pseudo normal map (VaM convention): fine darkness as height × strength, plus a 3D base tilt.</summary>
    private static PlanarImage PseudoNormal(float[] fine, UvTileMaps maps, float strength, (float X, float Y, float Z) tilt)
    {
        var n = maps.Resolution;
        var height = Array.ConvertAll(fine, v => -v / 100f);
        var slopes = NormalSlopes.FromHeight(height, n, n, strength);
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var t = maps.Triangle[i];
                if (t < 0)
                {
                    slopes[0][i] = slopes[1][i] = 0f;
                    continue;
                }
                var (p, q) = DetailFixture.SlopesFor(maps, t, tilt);
                slopes[0][i] += p;
                slopes[1][i] += q;
            }
        });
        return Quantize(NormalSlopes.Encode(slopes, NormalConvention.DirectX));
    }

    private static PlanarImage PseudoGloss(float[] fine, UvTileMaps maps, float level, float strength)
    {
        var image = new PlanarImage(maps.Resolution, maps.Resolution, 1);
        for (var i = 0; i < fine.Length; i++)
            image[0][i] = maps.Island[i] >= 0 ? Math.Clamp(level + strength * fine[i] / 100f, 0f, 1f) : level;
        return Quantize(image);
    }

    /// <summary>The diffuse with its detail (in each channel, σ 4 over the islands) kept at <paramref name="keep"/>.</summary>
    private static PlanarImage Soften(PlanarImage diffuse, UvTileMaps maps, float keep)
    {
        var weight = Array.ConvertAll(maps.Island, id => id >= 0 ? 1f : 0f);
        var blur = MaskedGaussian.Blur(diffuse, weight, 4f * S);
        var result = diffuse.Clone();
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < weight.Length; i++)
            {
                if (weight[i] > 0)
                    result[c][i] = blur[c][i] + keep * (diffuse[c][i] - blur[c][i]);
            }
        }
        return Quantize(result);
    }

    private static PlanarImage Quantize(PlanarImage image)
    {
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return image;
    }

    /// <summary>A sample diffuse at <see cref="Resolution"/>, quantized to 8 bit as a PNG of that size would be.</summary>
    private static PlanarImage LoadAtResolution(string path)
    {
        var image = ImageIO.Load(path).Image;
        return image.Width == Resolution ? image : Quantize(SheetImages.Shrink(image, image.Width / Resolution));
    }

    /// <summary>The image as written to an 8-bit PNG and read back: what the checks see.</summary>
    private static PlanarImage RoundTrip(PlanarImage image) => ImageIO.Load(new MemoryStream(ImageIO.EncodePng(image, 8))).Image;

    [SamplesFact]
    public void PseudoMaps_DetailWithin15Percent_AndNoRelitLine()
    {
        var sets = DiffuseSets();
        Assert.True(sets.Count >= 2, $"Need at least two G2F diffuse sets under samples/, found {sets.Count}.");
        var source = new UvMapSource(FindPath("Genesis 2/Female/Genesis2Female.dsf")!, FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf")!);
        var cache = Path.Combine(Path.GetTempPath(), "vmtex-cache-T6-1");
        var tiles = VamTileTable.Default;
        var faceMaps = new UvMapCache(cache).GetOrBuild(source, tiles["face"], Resolution);
        var torsoMaps = new UvMapCache(cache).GetOrBuild(source, tiles["torso"], Resolution);
        var table = new SeamTableCache(cache).GetOrBuild(source, tiles, Resolution);
        var review = Review ? ReviewFolder() : null;
        var lines = new List<string>();
        var failures = new List<string>();

        var cases = Enumerable.Range(0, sets.Count).Select(p => (Face: p, Torso: (p + 1) % sets.Count, Soft: false)).Append((Face: 0, Torso: 1, Soft: true)).ToList();
        for (var c = 0; c < cases.Count; c++)
        {
            var (faceSet, torsoSet, soft) = cases[c];
            var label = $"face of set {faceSet + 1}{(soft ? " (softened)" : "")}, torso of set {torsoSet + 1}";
            var faceD = LoadAtResolution(sets[faceSet].Face);
            var torsoD = LoadAtResolution(sets[torsoSet].Torso);
            if (soft)
                faceD = Soften(faceD, faceMaps, 0.35f);
            var (_, faceFine) = Luminance(faceD, faceMaps);
            var (_, torsoFine) = Luminance(torsoD, torsoMaps);
            List<SeamMapPair> pairs =
            [
                new(SeamMapKind.Diffuse, faceD, torsoD),
                new(SeamMapKind.Gloss, PseudoGloss(faceFine, faceMaps, 0.5f, 1.5f), PseudoGloss(torsoFine, torsoMaps, 0.42f, 3f)),
                new(SeamMapKind.Normal, PseudoNormal(faceFine, faceMaps, 4f, (0f, 0f, 0f)), PseudoNormal(torsoFine, torsoMaps, 8f, TorsoTilt)),
            ];
            var watch = Stopwatch.StartNew();
            var result = NeckSeamLeveler.Level(table, faceMaps, torsoMaps, pairs);
            var elapsed = watch.ElapsedMilliseconds;
            var samples = result.MeasuredSamples();
            var fp = result.Face.Placement;
            var tp = result.Torso.Placement;
            lines.Add($"case {c + 1}: {label} ({samples.Length} neck samples, {elapsed} ms for three map pairs)");
            foreach (var pair in pairs)
            {
                var leveled = result.Map(pair.Kind)!;
                var face = RoundTrip(leveled.Face);
                var torso = RoundTrip(leveled.Torso);
                var before = NeckSeamMeasures.DetailRatio(pair.Kind, pair.Face, pair.Torso, fp, tp, samples);
                var after = NeckSeamMeasures.DetailRatio(pair.Kind, face, torso, fp, tp, samples);
                var windows = NeckSeamMeasures.DetailRatioWindows(pair.Kind, face, torso, fp, tp, samples, 128);
                var within = windows.Count(r => Math.Abs(r - 1) <= MaxRatioOff);
                var others = NeckSeamLeveler.OtherSeams(result, pair);
                var worst = others.OrderByDescending(o => o.MeanAdded).FirstOrDefault();
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"  {pair.Kind}: detail ratio face/torso {before:0.000} -> {after:0.000} ({within}/{windows.Length} windows of 128 within 15%; leveler's own {leveled.DetailRatioFaceOverTorso(false, result.Measured):0.000} -> {leveled.DetailRatioFaceOverTorso(true, result.Measured):0.000}); ")
                    + string.Create(CultureInfo.InvariantCulture, $"neck step {result.MeanStep(pair.Kind, false):0.00} -> {result.MeanStep(pair.Kind, true):0.00}{(pair.Kind == SeamMapKind.Normal ? " deg" : " dE")}")
                    + (worst is null ? "" : string.Create(CultureInfo.InvariantCulture, $"; worst other seam {worst.Label} {worst.MeanBefore:0.00} -> {worst.MeanAfter:0.00}"));
                if (pair.Kind == SeamMapKind.Normal)
                {
                    var lineBefore = NeckSeamMeasures.RelitLine(pair.Face, pair.Torso, fp, tp, samples);
                    var lineAfter = NeckSeamMeasures.RelitLine(face, torso, fp, tp, samples);
                    line += string.Create(CultureInfo.InvariantCulture,
                        $"; relit line {lineBefore.Line:0.00} -> {lineAfter.Line:0.00} L* (no-seam baseline {lineBefore.Baseline:0.00} -> {lineAfter.Baseline:0.00})");
                    if (!(lineBefore.Line > NeckSeamDetailTests.MaxLine))
                        failures.Add($"case {c + 1}: the pseudo normal input shows no line ({lineBefore.Line:0.00})");
                    if (!(lineAfter.Line < NeckSeamDetailTests.MaxLine))
                        failures.Add($"case {c + 1}: relit line after {lineAfter.Line:0.00}");
                }
                lines.Add(line);
                output.WriteLine(line);
                if (!(Math.Abs(after - 1) <= MaxRatioOff))
                    failures.Add($"case {c + 1} {pair.Kind}: ratio after {after:0.000}");
                // Controls: the pseudo maps and the softened face are built to fail before.
                if ((pair.Kind != SeamMapKind.Diffuse || soft) && !(Math.Abs(before - 1) > MaxRatioOff))
                    failures.Add($"case {c + 1} {pair.Kind}: the input passes already ({before:0.000})");
                if (pair.Kind == SeamMapKind.Diffuse && others.Any(o => !(o.MeanAdded < 0.5)))
                    failures.Add($"case {c + 1}: another seam got worse by {others.Max(o => o.MeanAdded):0.00}");
            }
            if (!(result.MeanStep(SeamMapKind.Diffuse, true) < 1.5))
                failures.Add($"case {c + 1}: neck dE {result.MeanStep(SeamMapKind.Diffuse, true):0.00} (T6-1 bound)");

            if (review is not null)
            {
                var name = $"case{c + 1}";
                ImageIO.SavePng(SeamStrip.Render($"T6-2 neck seam strip, {label}: diffuse, pseudo gloss, pseudo normal (relit)", result, pairs),
                    Path.Combine(review, $"{name}_strip.png"));
                ImageIO.SavePng(RelitCloseUps($"T6-2 relit neck (pseudo normal over the diffuse, light from top left), {label}", result, pairs),
                    Path.Combine(review, $"{name}_relit.png"));
                ImageIO.SavePng(ZoomedStrips(result, pairs),
                    Path.Combine(review, $"{name}_zoom.png"));
            }
        }
        if (review is not null)
            File.WriteAllLines(Path.Combine(review, "numbers.txt"), [.. lines, ZoomOrder]);
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    /// <summary>The order of the strips in the zoom sheet (written to numbers.txt).</summary>
    private const string ZoomOrder = "zoom sheets, top to bottom (each strip: face above, torso below; first 320 neck samples at 3x): "
        + "diffuse before, diffuse after, gloss before, gloss after, normal relit from the face side before, after, normal relit along the seam before, after";

    /// <summary>
    /// The first 320 neck samples of each map's strip, before and after, enlarged 3× and stacked with
    /// 6-texel gaps (no labels, see <see cref="ZoomOrder"/>): diffuse, gloss, and the normal map relit
    /// from the face side and along the seam.
    /// </summary>
    private static PlanarImage ZoomedStrips(NeckSeamResult result, IReadOnlyList<SeamMapPair> pairs)
    {
        var segment = result.MeasuredSamples().Take(320).ToArray();
        const int depth = 32;
        var strips = new List<PlanarImage>();
        foreach (var pair in pairs)
        {
            var leveled = result.Map(pair.Kind)!;
            if (pair.Kind == SeamMapKind.Normal)
            {
                foreach (var azimuth in SeamStrip.RelitAzimuths)
                {
                    strips.Add(SeamStrip.RelitPair(pair.Face, pair.Torso, result, segment, depth, azimuth));
                    strips.Add(SeamStrip.RelitPair(leveled.Face, leveled.Torso, result, segment, depth, azimuth));
                }
                continue;
            }
            strips.Add(SeamStrip.Pair(pair.Face, pair.Torso, result, segment, depth));
            strips.Add(SeamStrip.Pair(leveled.Face, leveled.Torso, result, segment, depth));
        }
        const int gap = 6;
        var big = strips.Select(st => SheetImages.Enlarge(st, 3)).ToList();
        var sheet = new PlanarImage(big[0].Width, big.Sum(st => st.Height + gap), 3);
        foreach (var plane in sheet.Planes)
            Array.Fill(plane, 0.12f);
        var y = 0;
        foreach (var strip in big)
        {
            for (var c = 0; c < 3; c++)
                Array.Copy(strip[c], 0, sheet[c], y * sheet.Width, strip.PixelCount);
            y += strip.Height + gap;
        }
        return sheet;
    }

    /// <summary>
    /// Each tile around the middle of the neck seam (384 texels square), relit over its diffuse,
    /// before and after (normal and diffuse as leveled).
    /// </summary>
    private static PlanarImage RelitCloseUps(string title, NeckSeamResult result, IReadOnlyList<SeamMapPair> pairs)
    {
        var diffuse = pairs.First(p => p.Kind == SeamMapKind.Diffuse);
        var normal = pairs.First(p => p.Kind == SeamMapKind.Normal);
        var d = result.Map(SeamMapKind.Diffuse)!;
        var n = result.Map(SeamMapKind.Normal)!;
        var sheet = new ReviewSheet(title, columns: 2, cellSize: 768);
        var ks = result.MeasuredSamples();
        var middle = ks[ks.Length / 4];
        foreach (var (side, dBefore, nBefore, dAfter, nAfter) in new[]
        {
            (result.Face.Placement, diffuse.Face, normal.Face, d.Face, n.Face),
            (result.Torso.Placement, diffuse.Torso, normal.Torso, d.Torso, n.Torso),
        })
        {
            const int size = 384;
            var x0 = Math.Clamp((int)side.X[middle] - size / 2, 0, side.Width - size);
            var y0 = Math.Clamp((int)side.Y[middle] - size / 2, 0, side.Width - size);
            PlanarImage Lit(PlanarImage dm, PlanarImage nm) => SheetImages.Enlarge(Relight.Render(NormalSlopes.Decode(SheetImages.Crop(nm, x0, y0, size, size)),
                Relight.CompareAzimuth, SheetImages.Crop(dm, x0, y0, size, size)), 2);
            sheet.Add($"{side.Tile} before (seam through the middle)", Lit(dBefore, nBefore));
            sheet.Add($"{side.Tile} after", Lit(dAfter, nAfter));
        }
        return sheet.Render();
    }
}
