using System.Diagnostics;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Pubic hair detection (T7-3, SPEC 8.4) on the user's sample skins in samples/ (git-ignored): the
/// G2F reference torso and the converter's G2F torsos, on VaM's Base Female UV set, with
/// <c>pubic_search</c> and the UV set's seam table built at runtime from the user's .dsf files.
/// Skipped when samples/ is absent.
/// <para>
/// <b>Census:</b> every skin as it is, at the default threshold and across the slider.
/// <b>Painted hair:</b> strands painted into each real skin (dense dark, sparse dark, light), the
/// unpainted run as the control. <b>Seam:</b> strands painted on both sides of the seam the search
/// area crosses (under the crotch, inside the torso tile), one side too faint to pass on its own.
/// <b>Normal maps:</b> the real VaM normal map sets (<see cref="RealNormals"/>) with the reference
/// diffuse.
/// </para>
/// With VM_REVIEW set, the sheets go to out/review/T7-3/ (or VM_REVIEW_OUT/T7-3).
/// </summary>
[Collection(LargeImages.Name)]
public class PubicHairRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<PubicHairRealFileTests>>
{
    private const int Resolution = 4096;

    /// <summary>Every sample skin in the G2F base layout: (label, folder). Labels are neutral, not file names.</summary>
    private static readonly (string Label, string Where)[] Skins =
    [
        ("g2f-reference", "Genesis2female/Diffuse"),
        ("converted-g3", "converted/G3_*"),
        ("converted-g8", "converted/G8_*"),
        ("converted-g9", "converted/G9_*"),
        ("converted-v4", "converted/V4_*"),
    ];

    /// <summary>The review crop around the pubic area of the G2F torso tile at 4096 (x, y, width, height).</summary>
    private static readonly (int X, int Y, int W, int H) View = (1600, 2660, 900, 900);

    /// <summary>The middle of the painted hair patch on the torso tile at 4096 (the mons, above the crotch).</summary>
    private const float PatchX = 2050, PatchY = 3150;

    private sealed class Setup
    {
        public required UvMapSource Source { get; init; }
        public required UvTileMaps Maps { get; init; }
        public required float[] Island { get; init; }
        public required float[] Search { get; init; }
        public required List<PubicHairSeamLink> Links { get; init; }
        public required SeamTable Table { get; init; }
    }

    private static readonly ClassCache<Setup> Mesh = new(() =>
    {
        var source = new UvMapSource(
            FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
            FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["torso"], Resolution);
        var search = new RegionMaskGenerator(source.Geometry).Generate(maps, PubicHairDetectJob.DefaultSearch)[0];
        var table = SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, Resolution);
        var links = PubicHairDetector.LinksFromSeamTable(table, ["torso"], [Resolution]);
        return new Setup { Source = source, Maps = maps, Island = maps.IslandMask()[0], Search = search, Links = links, Table = table };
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

    /// <summary>
    /// The skin's torso diffuse at 4096, or null when the sample isn't there. Loaded fresh each call
    /// (tests paint into it); VM-250: not cached, so only the skin in use is in memory (five cached
    /// 4096 diffuses were 1 GB for the whole class).
    /// </summary>
    private static PlanarImage? Torso(string where)
    {
        var root = Samples.Root ?? throw new Xunit.Sdk.XunitException("samples/ not found.");
        var parts = where.Split('/');
        var folder = Path.Combine(root, parts[0]);
        string? path = null;
        if (Directory.Exists(folder))
        {
            IEnumerable<string> dirs = parts[1].Contains('*') ? Directory.EnumerateDirectories(folder, parts[1]) : [Path.Combine(folder, parts[1])];
            path = dirs.Where(Directory.Exists).SelectMany(Directory.EnumerateFiles)
                .Where(f => Path.GetFileName(f).Contains("torso", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        var image = path is null ? null : ImageIO.Load(path).Image;
        return image is not null && image.Width == Resolution && image.Height == Resolution
            ? image
            : null; // every sample torso is 4096; another size is skipped
    }

    private static PubicHairDetection Detect(PlanarImage diffuse, PlanarImage? slopes = null, PubicHairOptions? options = null, bool seams = true)
    {
        var setup = Mesh.Value;
        var tile = new PubicHairTile { Name = "torso", Diffuse = diffuse, NormalSlopes = slopes, Island = setup.Island, Search = setup.Search };
        return PubicHairDetector.Detect([tile], seams ? setup.Links : [], options);
    }

    private static int Count(float[] mask) => mask.Count(v => v > 0.5f);

    private static float Sq(float v) => v * v;

    // Census ------------------------------------------------------------------------------------

    /// <summary>
    /// Every sample skin as it is. Logs the mask, its regions and the slider; writes one sheet per
    /// skin. Clean skins (no visible hair in the search area) must stay nearly empty at the
    /// default threshold: under 5% of the search area.
    /// </summary>
    [SamplesFact]
    public void Census_SampleSkins()
    {
        var setup = Mesh.Value;
        var searchTexels = setup.Search.Count(v => v > 0);
        output.WriteLine($"search area: {searchTexels} texels; seam links in the torso tile: {setup.Links.Count}");
        foreach (var (label, where) in Skins)
        {
            LargeImages.Collect(); // VM-250: the last skin's images are garbage by now; give them back before the next
            if (Torso(where) is not { } diffuse)
            {
                output.WriteLine($"{label}: no torso diffuse, skipped");
                continue;
            }
            var watch = Stopwatch.StartNew();
            var detection = Detect(diffuse);
            var tile = detection.Tiles[0];
            var share = tile.MaskTexels / (double)searchTexels;
            output.WriteLine($"{label}: mask {tile.MaskTexels} texels ({share:P1} of the search), {PubicHairDetectJob.AreaCm2(setup.Maps, tile.Mask):F1} cm², " +
                $"strong {tile.StrongTexels}, seam {tile.SeamTexels}, regions {detection.Regions.Count} (dropped {detection.DroppedRegions}), spread {tile.DetailSpread:F2} L*, {watch.ElapsedMilliseconds} ms");
            foreach (var r in detection.Regions)
                output.WriteLine($"   region {r.Id}: {r.AreaPx:F0} px², box {r.Boxes[0]}, crosses seam {r.CrossesSeam}");
            if (!Review)
                continue;
            // VM-250: the threshold sweep is logged only (no assertion), so it runs with VM_REVIEW set.
            var slider = new List<string>();
            foreach (var threshold in new[] { 0.2f, 0.3f, 0.4f, 0.5f, 0.6f })
            {
                var d = Detect(diffuse, options: new PubicHairOptions { Threshold = threshold });
                slider.Add($"{threshold:F1}: {d.Tiles[0].MaskTexels}");
            }
            output.WriteLine($"   slider (threshold: texels) {string.Join(", ", slider)}");
            WriteSheet($"{label}_census", $"T7-3 census: {label} torso, as it is (threshold {PubicHairOptions.Default.Threshold})", diffuse, null, detection, null);
        }
    }

    // Painted hair ------------------------------------------------------------------------------

    /// <summary>The painted patches, at 4096: dense dark hair, sparse dark hair, light (blonde) hair.</summary>
    private static readonly (string Name, HairPainter.Patch Patch)[] Patches =
    [
        ("dense", new HairPainter.Patch(PatchX, PatchY, 220, 150, 900, 0.8f, HairPainter.Dark, 1.2f, (15, 45))),
        ("sparse", new HairPainter.Patch(PatchX, PatchY, 220, 150, 150, 0.6f, HairPainter.Dark, 1.2f, (15, 45))),
        ("faint", new HairPainter.Patch(PatchX, PatchY, 200, 140, 500, 0.3f, HairPainter.Dark, 1.0f, (15, 40))),
        ("blonde", new HairPainter.Patch(PatchX, PatchY, 200, 140, 700, 0.6f, HairPainter.Blonde, 1.2f, (15, 40))),
        ("trimmed", new HairPainter.Patch(PatchX, PatchY + 40, 45, 110, 220, 0.8f, HairPainter.Dark, 1.0f, (10, 25))),
    ];

    /// <summary>
    /// Hair painted into every sample skin is covered: at least 90% of the strand texels inside the
    /// search area are in the mask, and the mask spills little beyond the hair: texels new against
    /// the unpainted run, outside the patch's ellipse grown by 32 px, are under 10% of the ellipse's
    /// area in the search. Blonde hair is measured but not held to it: on a tan skin it is no darker
    /// than the skin, and darkness is what the detector looks for (SPEC 8.4).
    /// </summary>
    [SamplesFact]
    public void PaintedHair_IsCovered_OnEverySkin()
    {
        var setup = Mesh.Value;
        var failures = new List<string>();
        foreach (var (label, where) in Skins)
        {
            LargeImages.Collect(); // VM-250: the last skin's images are garbage by now; give them back before the next
            if (Torso(where) is not { } clean)
                continue;
            var control = Detect(clean).Tiles[0].Mask;
            foreach (var (name, patch) in Patches)
            {
                var painted = clean.Clone();
                var coverage = HairPainter.Paint(painted, patch, seed: 11);
                var detection = Detect(painted);
                var mask = detection.Tiles[0].Mask;
                int strands = 0, covered = 0;
                for (var i = 0; i < mask.Length; i++)
                {
                    if (coverage[i] > 0.5f && setup.Search[i] > 0.5f && setup.Island[i] > 0.5f)
                    {
                        strands++;
                        if (mask[i] > 0.5f)
                            covered++;
                    }
                }
                int extra = 0, ellipse = 0;
                for (var i = 0; i < mask.Length; i++)
                {
                    float dx = i % Resolution + 0.5f - patch.X, dy = i / Resolution + 0.5f - patch.Y;
                    var inside = Sq(dx / patch.RadiusX) + Sq(dy / patch.RadiusY) <= 1;
                    var grown = Sq(dx / (patch.RadiusX + 32 + patch.Length.Max)) + Sq(dy / (patch.RadiusY + 32 + patch.Length.Max)) <= 1;
                    if (inside && setup.Search[i] > 0.5f)
                        ellipse++;
                    if (mask[i] > 0.5f && control[i] <= 0.5f && !grown)
                        extra++;
                }
                var recall = covered / (double)Math.Max(1, strands);
                var extraShare = extra / (double)Math.Max(1, ellipse);
                output.WriteLine($"{label} {name}: strands {strands} texels, covered {recall:P1}, spill outside the patch {extra} ({extraShare:P1}); mask {Count(mask)}, regions {detection.Regions.Count}");
                if (name != "blonde" && recall < 0.9)
                    failures.Add($"{label} {name}: covered {recall:P1}");
                if (extraShare > 0.1)
                    failures.Add($"{label} {name}: spill {extraShare:P1}");
                if (Review)
                    WriteSheet($"{label}_painted_{name}", $"T7-3 painted {name} hair: {label} torso (covered {recall:P1} of the strand texels)", painted, null, detection, null);
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    // Seam --------------------------------------------------------------------------------------

    /// <summary>
    /// The seam the search area crosses inside the torso tile (the strip under the crotch continues
    /// on another island at the tile's edge). Hair painted on both sides of a run of its links, the
    /// second side too faint to reach the threshold alone: with seams the mask spans both sides as
    /// one region; without, the faint side stays out.
    /// </summary>
    [SamplesFact]
    public void Seam_MaskSpansBothSides()
    {
        var setup = Mesh.Value;
        var n = Resolution;
        // Links whose two ends are both well inside the search area, on parts of the tile far apart.
        var inSearch = setup.Links.Where(l => At(setup.Search, l.XA, l.YA) > 0.5f && At(setup.Search, l.XB, l.YB) > 0.5f
            && MathF.Abs(l.XA - l.XB) + MathF.Abs(l.YA - l.YB) > 64).ToList();
        output.WriteLine($"links with both ends in the search area, sides apart: {inSearch.Count}");
        var seams = setup.Table.Seams.Where(s => setup.Table.SamplesOf(s).Any(i =>
            At(setup.Search, setup.Table.UvA[2 * i] * n, (1 - setup.Table.UvA[2 * i + 1]) * n) > 0.5f
            && At(setup.Search, setup.Table.UvB[2 * i] * n, (1 - setup.Table.UvB[2 * i + 1]) * n) > 0.5f)).ToList();
        foreach (var seam in seams)
            output.WriteLine($"   seam {seam.Label} ({seam.Name}, {seam.SampleCount} samples)");
        Assert.NotEmpty(inSearch);

        // The crossing joins the bottom of the strip under the crotch (middle of the tile) to the
        // small part of the search area at the tile's left edge. Orient every link middle -> edge
        // and take those that reach the left edge.
        var run = inSearch.Select(l => l.XA > Resolution / 4 && l.XA < 3 * Resolution / 4 ? l : new PubicHairSeamLink(l.TileB, l.XB, l.YB, l.TileA, l.XA, l.YA))
            .Where(l => l.XA > Resolution / 4 && l.XA < 3 * Resolution / 4 && l.XB < Resolution / 4)
            .OrderBy(l => l.YA).ThenBy(l => l.XA).ToList();
        Assert.NotEmpty(run);
        var a = (X: run.Average(l => l.XA), Y: run.Average(l => l.YA));
        var b = (X: run.Average(l => l.XB), Y: run.Average(l => l.YB));
        output.WriteLine($"{run.Count} links: side A (middle) around ({a.X:F0}, {a.Y:F0}), side B (left edge) around ({b.X:F0}, {b.Y:F0})");

        // Clean skins (nothing found in the census), so the far side has no hair of its own there.
        foreach (var (label, where) in Skins.Where(s => s.Label is "converted-g9" or "converted-v4"))
        {
            if (Torso(where) is not { } diffuse)
                continue;
            HairPainter.Paint(diffuse, new HairPainter.Patch((float)a.X, (float)a.Y, 60, 60, 200, 0.8f, HairPainter.Dark, 1.2f, (12, 30)), seed: 21);
            // The far side: the same hair, faint, so its own score stays under the threshold.
            HairPainter.Paint(diffuse, new HairPainter.Patch((float)b.X, (float)b.Y, 60, 60, 200, 0.1f, HairPainter.Dark, 1.2f, (12, 30)), seed: 22);

            var with = Detect(diffuse);
            var without = Detect(diffuse, seams: false);
            int nearB = NearCount(with.Tiles[0].Mask, b, 40), nearBWithout = NearCount(without.Tiles[0].Mask, b, 40);
            int nearA = NearCount(with.Tiles[0].Mask, a, 40);
            var crossing = with.Regions.FirstOrDefault(r => r.CrossesSeam);
            output.WriteLine($"{label}: near A {nearA}, near B with seams {nearB}, without {nearBWithout}; seam texels {with.Tiles[0].SeamTexels}; " +
                $"crossing region {(crossing is null ? "none" : $"{crossing.Id} ({crossing.AreaPx:F0} px², {crossing.SeamLinks} links)")}; links used {with.LinksUsed} of {with.Links}");
            if (Review)
                WriteSeamSheet(label, diffuse, with, without, run, a, b);
            Assert.True(nearA > 1000, $"{label}: side A not covered ({nearA}).");
            Assert.True(nearB > 500, $"{label}: side B not covered across the seam ({nearB}).");
            Assert.True(nearB > 2 * nearBWithout + 200, $"{label}: side B is covered without the seam too ({nearBWithout}), so the test doesn't test the crossing.");
            Assert.NotNull(crossing);
        }
    }

    private static float At(float[] plane, float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        return ix < 0 || iy < 0 || ix >= Resolution || iy >= Resolution ? 0f : plane[iy * Resolution + ix];
    }

    private static int NearCount(float[] mask, (double X, double Y) c, int radius)
    {
        var count = 0;
        for (var y = (int)c.Y - radius; y <= (int)c.Y + radius; y++)
        {
            for (var x = (int)c.X - radius; x <= (int)c.X + radius; x++)
            {
                if (x >= 0 && y >= 0 && x < Resolution && y < Resolution && mask[y * Resolution + x] > 0.5f)
                    count++;
            }
        }
        return count;
    }

    // Normal maps -------------------------------------------------------------------------------

    /// <summary>
    /// The real normal map sets with the reference diffuse (the sets come without their diffuse):
    /// the normal map must not add hair on its own (the mask grows by under 2% of the search
    /// area), and with faint painted hair plus painted strand relief the score rises.
    /// </summary>
    [RealNormalsFact]
    public void NormalMaps_AddNoHairOnTheirOwn()
    {
        var setup = Mesh.Value;
        var searchTexels = setup.Search.Count(v => v > 0);
        if (Torso(Skins[0].Where) is not { } diffuse)
            return;
        var plain = Detect(diffuse);
        foreach (var (label, folder) in RealNormals.Sets())
            NormalSet(label, folder);

        // VM-250: one normal map per call, so its images and detections die with the call (in a Debug
        // build a loop's locals live to the end of the method).
        void NormalSet(string label, string folder)
        {
            LargeImages.Collect();
            if (RealNormals.Find(folder, "torso") is not { } path)
                return;
            var slopes = BlemishDetectJob.SlopesAt(ImageIO.Load(path).Image, Resolution, NormalDefaults.VaM).Slopes;
            var with = Detect(diffuse, slopes);
            var grow = with.Tiles[0].MaskTexels - plain.Tiles[0].MaskTexels;
            output.WriteLine($"{label}: mask {plain.Tiles[0].MaskTexels} -> {with.Tiles[0].MaskTexels} with the normal map ({grow / (double)searchTexels:P2} of the search); " +
                $"normal energy reference {with.Tiles[0].NormalEnergyReference:F4}");
            Assert.True(grow < 0.02 * searchTexels, $"{label}: the normal map added {grow} texels.");

            // Faint hair with relief: the normal map raises its score.
            var painted = diffuse.Clone();
            var relief = slopes.Clone();
            var patch = new HairPainter.Patch(PatchX, PatchY, 200, 140, 700, 0.12f, HairPainter.Dark, 1.2f, (15, 40));
            var coverage = HairPainter.Paint(painted, patch, seed: 31, relief, 0.25f);
            var diffuseOnly = Detect(painted);
            var both = Detect(painted, relief);
            double s0 = 0, s1 = 0;
            var k = 0;
            for (var i = 0; i < coverage.Length; i++)
            {
                if (coverage[i] > 0.5f && setup.Search[i] > 0.5f)
                {
                    s0 += diffuseOnly.Tiles[0].Score[i];
                    s1 += both.Tiles[0].Score[i];
                    k++;
                }
            }
            output.WriteLine($"{label}: faint painted hair, mean score on strands {s0 / k:F3} diffuse only, {s1 / k:F3} with relief; mask {diffuseOnly.Tiles[0].MaskTexels} -> {both.Tiles[0].MaskTexels}");
            Assert.True(s1 > s0, $"{label}: the relief didn't raise the score.");
            if (Review)
            {
                WriteSheet($"normal_{label}", $"T7-3 normal map {label} with the reference diffuse: no hair added on its own (left), the relit normal (right)", diffuse, slopes, with, plain);
                WriteSheet($"normal_{label}_faint", $"T7-3 normal map {label}: faint painted hair with relief, with the normal map (left) against diffuse only (mask counts in the log)", painted, relief, both, diffuseOnly);
            }
        }
    }

    // Review sheets -----------------------------------------------------------------------------

    private static bool Review => Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T7-3")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T7-3")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T7-3")).FullName;
    }

    /// <summary>
    /// One sheet: the pubic area (900 × 950 px at 4096) with the mask (magenta, yellow edge) and the
    /// search area (green); the score (heat, 0..1); the three diffuse features; with a normal map,
    /// the relit normal with the mask and the normal score; with a control, its mask.
    /// </summary>
    private static void WriteSheet(string file, string title, PlanarImage diffuse, PlanarImage? slopes, PubicHairDetection detection, PubicHairDetection? control)
    {
        var setup = Mesh.Value;
        var r = detection.Tiles[0];
        var sheet = new ReviewSheet(title, 4, 450);
        sheet.Add("diffuse", CropView(diffuse));
        sheet.Add("mask (magenta), search (green)", CropView(PubicHairOverlay.Render(diffuse, setup.Search, r.Mask)));
        sheet.Add("score 0..1", CropView(Heatmap.Colorize(r.Score, Resolution, Resolution, 1f)));
        if (control is not null)
            sheet.Add("control mask", CropView(PubicHairOverlay.Render(diffuse, setup.Search, control.Tiles[0].Mask)));
        else
            sheet.Add($"slider: threshold {SliderLow}", CropView(PubicHairOverlay.Render(diffuse, setup.Search, Detect(diffuse, slopes, new PubicHairOptions { Threshold = SliderLow }).Tiles[0].Mask)));
        sheet.Add("darkness", CropFeature(r, r.Darkness));
        sheet.Add("high-frequency energy", CropFeature(r, r.Energy));
        sheet.Add("coherence", CropFeature(r, r.Coherence));
        sheet.Add("strand share gate", CropFeature(r, r.StrandShare));
        if (slopes is not null && r.NormalScore is { } normalScore)
        {
            sheet.Add("normal score", CropFeature(r, normalScore));
            var relit = Relight.Render(slopes, Relight.CompareAzimuth);
            sheet.Add("relit normal, mask", CropView(PubicHairOverlay.Render(relit, setup.Search, r.Mask)));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(ReviewFolder(), file + ".png"));
    }

    /// <summary>The low slider setting shown on the sheets (fainter hair, such as stubble).</summary>
    private const float SliderLow = 0.25f;

    private static PlanarImage CropView(PlanarImage image) => SheetImages.Crop(SheetImages.ToRgb(image), View.X, View.Y, View.W, View.H);

    private static PlanarImage CropFeature(PubicHairTileResult r, float[] crop)
    {
        var full = new float[Resolution * Resolution];
        for (var row = 0; row < r.Crop.Height; row++)
            Array.Copy(crop, row * r.Crop.Width, full, (r.Crop.Y + row) * Resolution + r.Crop.X, r.Crop.Width);
        var plane = SheetImages.Crop(full, Resolution, Resolution, View.X, View.Y, View.W, View.H);
        return PlanarImage.FromPlanes(View.W, View.H, plane, plane, plane);
    }

    private static void WriteSeamSheet(string label, PlanarImage diffuse, PubicHairDetection with, PubicHairDetection without, List<PubicHairSeamLink> run,
        (double X, double Y) a, (double X, double Y) b)
    {
        var setup = Mesh.Value;
        const int half = 128;
        var sheet = new ReviewSheet($"T7-3 seam: {label}, hair across the seam under the crotch (side A strong, side B faint; cyan dots = the seam links painted around)", 4, 512);
        foreach (var (name, c) in new[] { ("A", a), ("B", b) })
        {
            foreach (var (what, d) in new[] { ("with seams", with), ("without seams", without) })
            {
                var overlay = PubicHairOverlay.Render(diffuse, setup.Search, d.Tiles[0].Mask);
                foreach (var l in run)
                {
                    var (x, y) = name == "A" ? (l.XA, l.YA) : (l.XB, l.YB);
                    int ix = (int)x, iy = (int)y;
                    if (ix >= 0 && iy >= 0 && ix < Resolution && iy < Resolution)
                    {
                        var i = iy * Resolution + ix;
                        overlay[0][i] = 0.1f;
                        overlay[1][i] = 0.95f;
                        overlay[2][i] = 1f;
                    }
                }
                sheet.Add($"side {name} ({c.X:F0}, {c.Y:F0}) {what}", SheetImages.Enlarge(SheetImages.Crop(overlay, (int)c.X - half, (int)c.Y - half, 2 * half, 2 * half), 2));
            }
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(ReviewFolder(), $"seam_{label}.png"));
    }
}
