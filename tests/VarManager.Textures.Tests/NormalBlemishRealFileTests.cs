using System.Diagnostics;
using VarManager.Textures.Brows;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>A fact that needs real normal maps (<see cref="RealNormals"/>): skipped when they aren't there.</summary>
internal sealed class RealNormalsFactAttribute : FactAttribute
{
    public RealNormalsFactAttribute()
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        else if (RealNormals.Sets().Count == 0)
            Skip = "no real normal map sets (set VM_NORMAL_SAMPLES to a folder of set folders).";
    }
}

/// <summary>
/// Real VaM skin normal maps on the user's machine (git-ignored, never in the repo): a folder of
/// set folders, each holding one normal map per tile whose file name starts with the tile name and
/// whose stem ends in N (for example <c>torsoN.png</c>). The folder is VM_NORMAL_SAMPLES, or
/// <c>test vars/alt normals</c> next to samples/. Sets are labelled set-1, set-2 … by folder order;
/// no file or package name is used.
/// </summary>
internal static class RealNormals
{
    public static string? Root
    {
        get
        {
            if (Environment.GetEnvironmentVariable("VM_NORMAL_SAMPLES") is { Length: > 0 } configured)
                return Directory.Exists(configured) ? configured : null;
            if (Samples.Root is not { } samples)
                return null;
            var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(samples).TrimEnd(Path.DirectorySeparatorChar))!, "test vars", "alt normals");
            return Directory.Exists(folder) ? folder : null;
        }
    }

    /// <summary>(label, folder) per set, in folder-name order.</summary>
    public static IReadOnlyList<(string Label, string Folder)> Sets()
    {
        if (Root is not { } root)
            return [];
        return Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase)
            .Where(d => Directory.EnumerateFiles(d).Any(IsNormalFile))
            .Select((d, k) => ($"set-{k + 1}", d)).ToList();
    }

    private static bool IsNormalFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" && Path.GetFileNameWithoutExtension(path).EndsWith('N');
    }

    /// <summary>The set's normal map for <paramref name="tile"/>, or null.</summary>
    public static string? Find(string folder, string tile) =>
        Directory.EnumerateFiles(folder).Where(IsNormalFile)
            .Where(f => Path.GetFileName(f).StartsWith(tile, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
}

/// <summary>
/// Normal-map blemish detection (T7-2, SPEC 8.3) on real VaM normal maps (<see cref="RealNormals"/>),
/// cross-referenced with the G2F reference diffuse in samples/ (the same UV layout; the sets come
/// without their diffuse, so it stands in: a blemish only on the normal map is what is being looked for).
/// <para>
/// <b>Census:</b> every set and tile unpainted: normal candidates, how many are normal-only, and how
/// many land on features (counted against T7-1's independently built feature regions).
/// </para>
/// <para>
/// <b>Normal-only moles:</b> raised bumps and pits painted into the real normal maps at known places
/// on clean skin (no candidate of either kind near), the diffuse untouched: they must be found and
/// tagged <c>normal</c>; the same places with a matching diffuse spot must be tagged <c>both</c>;
/// the unpainted run is the control.
/// </para>
/// With VM_REVIEW set, the sheets go to out/review/T7-2/ (or VM_REVIEW_OUT/T7-2).
/// </summary>
[Collection(LargeImages.Name)]
public class NormalBlemishRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NormalBlemishRealFileTests>>
{
    private const int Resolution = 4096;

    /// <summary>
    /// Bumps from this radius (px at 4096) up are mole-sized: about 0.5 mm across on the face tile and
    /// 1 mm on the torso. Smaller ones are pore-sized, where a bump on a normal map can only be told from
    /// pores by strength; their recall is reported, the check is on the mole-sized ones.
    /// </summary>
    private const float MoleRadiusPx = 4f;

    private static readonly string[] Tiles = ["face", "torso", "limbs"];

    private static readonly ClassCache<(UvMapSource Source, RegionMaskGenerator Generator)> Mesh = new(() =>
    {
        var source = new UvMapSource(
            FindPath("Genesis 2/Female/Genesis2Female.dsf") ?? throw new Xunit.Sdk.XunitException("Genesis2Female.dsf not found under samples/."),
            FindPath("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf") ?? throw new Xunit.Sdk.XunitException("Base Female.dsf not found under samples/."));
        return (source, new RegionMaskGenerator(source.Geometry));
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

    private static string ReferenceDiffuse(string tile)
    {
        var folder = Path.Combine(Samples.Root!, "Genesis2female", "Diffuse");
        return Directory.EnumerateFiles(folder).Where(f => Path.GetFileName(f).Contains(tile, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            ?? throw new Xunit.Sdk.XunitException($"no {tile} diffuse in the G2F reference skin.");
    }

    private sealed class TileSetup
    {
        public required UvTileMaps Maps { get; init; }
        public required float[] Island { get; init; }
        public required float[] Exclude { get; init; }
        public required float[] NormalExclude { get; init; }
        /// <summary>The normal_features mask alone.</summary>
        public required float[] Features { get; init; }
        /// <summary>Per texel, the distance (px) to the nearest texel of <see cref="Features"/>.</summary>
        public required float[] FeatureDistance { get; init; }
        public required BlemishDetectionRealFileTests.FeatureTruth Truth { get; init; }
        public required PlanarImage Diffuse { get; init; }
        public required BlemishDetection DiffuseDetection { get; init; }
    }

    private static readonly CacheDictionary<string, TileSetup> SetupCache = [];

    private static TileSetup Setup(string tile)
    {
        lock (SetupCache)
        {
            if (SetupCache.TryGetValue(tile, out var cached))
                return cached;
            // VM-250: one tile at a time (the tests go tile by tile); three 4096 setups took the class over 6 GB.
            if (SetupCache.Count > 0)
            {
                SetupCache.Clear();
                LargeImages.Collect();
            }
            var (source, generator) = Mesh.Value;
            var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[tile], Resolution);
            var exclude = new float[maps.TexelCount];
            foreach (var name in BlemishDetectJob.DefaultExclusions(tile))
            {
                var mask = generator.Generate(maps, name)[0];
                for (var i = 0; i < exclude.Length; i++)
                    exclude[i] = MathF.Max(exclude[i], mask[i]);
            }
            var normalExclude = (float[])exclude.Clone();
            var features = generator.Generate(maps, BlemishDetectJob.NormalFeaturesMask)[0];
            for (var i = 0; i < normalExclude.Length; i++)
                normalExclude[i] = MathF.Max(normalExclude[i], features[i]);
            var island = maps.IslandMask()[0];
            var diffuse = ImageIO.Load(ReferenceDiffuse(tile)).Image;
            var setup = new TileSetup
            {
                Maps = maps,
                Island = island,
                Exclude = exclude,
                NormalExclude = normalExclude,
                Features = features,
                FeatureDistance = DistanceTransform.Compute(features.Select(v => v >= 0.5f).ToArray(), Resolution, Resolution).Distance,
                Truth = new BlemishDetectionRealFileTests.FeatureTruth(source, generator, tile),
                Diffuse = diffuse,
                DiffuseDetection = BlemishDetector.Detect(diffuse, island, exclude),
            };
            SetupCache[tile] = setup;
            return setup;
        }
    }

    private static bool Review => Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    private string? OnFeature(TileSetup setup, NormalBlemishCandidate c)
    {
        if (BlemishDetectJob.Position(setup.Maps, c.X, c.Y, c.Texels) is not { } p)
            return null;
        var texel = (int)MathF.Round(c.Y) * Resolution + (int)MathF.Round(c.X);
        return setup.Truth.At(setup.Maps, texel, p);
    }

    /// <summary>
    /// Every set and tile, unpainted: how many normal candidates, normal-only and both, by relief,
    /// and on features. The numbers are reported; the check is that the detection runs on every
    /// map, full size, and that fewer than 10% of each set's normal candidates land on a feature.
    /// </summary>
    [RealNormalsFact]
    public void Census_OnUnpaintedRealNormalMaps()
    {
        var rows = new List<(string Set, string Tile, int Normal, int NormalOnly, int Both, int OnFeatures)>();
        var bands = new List<(string Set, string Tile, int Band, int BandTexels, int All, int AllTexels)>();
        var unmaskedRows = new List<(string Set, int All, int Inside)>();
        // VM-250: tile by tile (sets inside), so only one tile's 4096 setup is alive at a time.
        foreach (var tile in Tiles)
        {
            foreach (var (label, folder) in RealNormals.Sets())
                CensusMap(label, folder, tile);
        }

        // VM-250: one map per call, so its detections die with the call (in a Debug build a loop's locals live to the end of the method).
        void CensusMap(string label, string folder, string tile)
        {
            if (RealNormals.Find(folder, tile) is not { } path)
            {
                output.WriteLine($"{label} {tile}: no normal map, skipped");
                return;
            }
            var setup = Setup(tile);
            LargeImages.Collect(); // VM-250: the last map's detections are garbage by now; give them back before the next
            var loaded = ImageIO.Load(path).Image;
            var native = loaded.Width;
            var (slopes, resampled) = BlemishDetectJob.SlopesAt(loaded, Resolution, NormalDefaults.VaM);
            loaded = null!;
            var clock = Stopwatch.StartNew();
            var detection = NormalBlemishDetector.DetectSlopes(slopes, setup.Island, setup.NormalExclude);
            clock.Stop();
            var cross = BlemishCrossReference.Build(setup.DiffuseDetection, detection, NormalBlemishOptions.Default.CrossRadiusPx);
            var features = detection.Candidates.Select(c => (c, f: OnFeature(setup, c))).ToList();
            var onFeatures = features.Count(x => x.f is not null);
            var bothNormal = detection.Candidates.Count - cross.NormalOnly.Count;
            rows.Add((label, tile, detection.Candidates.Count, cross.NormalOnly.Count, cross.BothCount, onFeatures));
            output.WriteLine("  response q: " + Quantiles(detection.Candidates.Select(c => c.Response)) + "; area q: " + Quantiles(detection.Candidates.Select(c => (float)c.AreaPx)) + "; scales: " + string.Join(" ", detection.Candidates.GroupBy(c => c.ScalePx).OrderBy(g => g.Key).Select(g => $"{g.Key:F1}:{g.Count()}")));
            output.WriteLine($"{label} {tile} ({native} px, resampled {resampled}): {detection.Candidates.Count} normal candidates " +
                $"(raised {detection.Candidates.Count(c => c.Relief == NormalRelief.Raised)}, pit {detection.Candidates.Count(c => c.Relief == NormalRelief.Pit)}); " +
                $"normal-only {cross.NormalOnly.Count}, matching a diffuse candidate {bothNormal} (diffuse tagged both {cross.BothCount} of {setup.DiffuseDetection.Candidates.Count}); " +
                $"on features {onFeatures}{(onFeatures > 0 ? " (" + string.Join(", ", features.Where(x => x.f is not null).GroupBy(x => x.f!).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}")) + ")" : "")}; " +
                $"noise {string.Join(" ", detection.Noise.Select(v => v.ToString("G3")))}; " +
                $"rejected {string.Join(", ", detection.Rejected.Select(p => $"{p.Key} {p.Value}"))}; {clock.Elapsed.TotalSeconds:F1} s");
            if (Review)
                WriteSheets($"{label}_{tile}", $"{label} {tile}", setup, slopes, detection, cross, features.Select(x => x.f).ToList(), null);

            // Non-circular checks of the normal_features mask (the feature truth above uses the same groups):
            // (1) without it, how many candidates fall inside it; (2) with it, the candidate density in a
            // band just outside its edge against the density over the whole tile. A mask that is too
            // tight leaves the feature's folds just past its edge, which shows as a density bump there.
            var unmasked = NormalBlemishDetector.DetectSlopes(slopes, setup.Island, setup.Exclude);
            var inside = unmasked.Candidates.Count(c => setup.Features[Texel(c)] >= 0.5f);
            var band = detection.Candidates.Where(c => InBand(setup, Texel(c))).ToList();
            var (bandTexels, allTexels) = ValidTexels(setup);
            var ratio = detection.Candidates.Count == 0 || bandTexels == 0 ? 0
                : band.Count / (double)bandTexels / (detection.Candidates.Count / (double)allTexels);
            bands.Add((label, tile, band.Count, bandTexels, detection.Candidates.Count, allTexels));
            output.WriteLine($"  without normal_features: {unmasked.Candidates.Count} candidates, {inside} inside the mask ({Share(inside, unmasked.Candidates.Count):P1}); " +
                $"with it: {band.Count} of {detection.Candidates.Count} in the {BandNear}-{BandFar} px band past its edge ({Share(bandTexels, allTexels):P1} of the valid texels), density {ratio:F1}x the tile's");
            unmaskedRows.Add((label, unmasked.Candidates.Count, inside));
            if (Review && band.Count > 0)
                WriteBandSheet($"{label}_{tile}", $"{label} {tile}", setup, slopes, band);
        }
        output.WriteLine("");
        foreach (var set in rows.GroupBy(r => r.Set))
        {
            int total = set.Sum(r => r.Normal), only = set.Sum(r => r.NormalOnly), on = set.Sum(r => r.OnFeatures);
            output.WriteLine($"{set.Key}: {total} normal candidates, {only} normal-only, {set.Sum(r => r.Both)} diffuse tagged both, {on} on features ({Share(on, total):P1})");
        }
        foreach (var set in bands.GroupBy(b => b.Set))
        {
            int band = set.Sum(b => b.Band), bandTexels = set.Sum(b => b.BandTexels), all = set.Sum(b => b.All), allTexels = set.Sum(b => b.AllTexels);
            var ratio = all == 0 || bandTexels == 0 ? 0 : band / (double)bandTexels / (all / (double)allTexels);
            var unmasked = unmaskedRows.Where(r => r.Set == set.Key).ToList();
            output.WriteLine($"{set.Key}: without normal_features {unmasked.Sum(r => r.Inside)} of {unmasked.Sum(r => r.All)} candidates inside it ({Share(unmasked.Sum(r => r.Inside), unmasked.Sum(r => r.All)):P1}); " +
                $"with it {band} of {all} in the {BandNear}-{BandFar} px band past its edge, density {ratio:F1}x the tile's (worst tile " +
                $"{set.Max(b => b.All == 0 || b.BandTexels == 0 ? 0 : b.Band / (double)b.BandTexels / (b.All / (double)b.AllTexels)):F1}x)");
            Assert.True(ratio <= MaxBandDensity, $"{set.Key}: candidate density just outside normal_features is {ratio:F1}x the tile's.");
        }
        Assert.NotEmpty(rows);
        foreach (var set in rows.GroupBy(r => r.Set))
            Assert.True(Share(set.Sum(r => r.OnFeatures), set.Sum(r => r.Normal)) < 0.10, $"{set.Key}: too many normal candidates on features.");
    }

    /// <summary>The band past the edge of normal_features where its folds would show if the mask were too tight, px at 4096.</summary>
    private const float BandNear = 48f, BandFar = 128f;

    /// <summary>
    /// The candidate density in that band may be at most this many times the tile's (per set). Folds
    /// left outside the mask showed as 4x to 10x before the margins were widened.
    /// </summary>
    private const double MaxBandDensity = 3.0;

    private static int Texel(NormalBlemishCandidate c) =>
        Math.Clamp((int)MathF.Round(c.Y), 0, Resolution - 1) * Resolution + Math.Clamp((int)MathF.Round(c.X), 0, Resolution - 1);

    private static bool InBand(TileSetup setup, int i) => setup.FeatureDistance[i] >= BandNear && setup.FeatureDistance[i] < BandFar;

    /// <summary>Valid texels (island, not excluded for the normal pass) in the band and in all.</summary>
    private static (int Band, int All) ValidTexels(TileSetup setup)
    {
        int band = 0, all = 0;
        for (var i = 0; i < setup.Island.Length; i++)
        {
            if (setup.Island[i] <= 0.5f || setup.NormalExclude[i] >= 0.5f)
                continue;
            all++;
            if (InBand(setup, i))
                band++;
        }
        return (band, all);
    }

    /// <summary>Close-ups of the candidates in the band past the edge of normal_features, relit, the mask tinted blue.</summary>
    private static void WriteBandSheet(string file, string label, TileSetup setup, PlanarImage slopes, IReadOnlyList<NormalBlemishCandidate> band)
    {
        var relit = Relight.Render(slopes, Relight.CompareAzimuth);
        var sheet = new ReviewSheet($"T7-2 band check: {label}. Candidates {BandNear}-{BandFar} px past the edge of normal_features (blue), relit (256 px at 4096, 1x)", 6, 256);
        foreach (var c in band.Take(24))
        {
            var crop = SheetImages.Crop(relit, (int)c.X - 128, (int)c.Y - 128, 256, 256);
            for (var y = 0; y < 256; y++)
            {
                for (var x = 0; x < 256; x++)
                {
                    int sx = (int)c.X - 128 + x, sy = (int)c.Y - 128 + y;
                    if (sx < 0 || sy < 0 || sx >= Resolution || sy >= Resolution)
                        continue;
                    if (setup.Features[sy * Resolution + sx] >= 0.5f)
                        Tint(crop, y * 256 + x, BlemishOverlay.ExcludedColor, 0.3f);
                }
            }
            Circle(crop, 128 + c.X - (int)c.X, 128 + c.Y - (int)c.Y, MathF.Max(6f, c.RadiusPx * 2f + 3f), 1.2f, BlemishOverlay.NormalColor);
            sheet.Add($"n{c.Index} {c.Relief} {c.Response:F1}sd {setup.FeatureDistance[Texel(c)]:F0} px out", crop);
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(ReviewFolder(), $"{file}_band.png"));
    }

    private static double Share(int part, int total) => total == 0 ? 0 : part / (double)total;

    private static string Quantiles(IEnumerable<float> values)
    {
        var v = values.Order().ToArray();
        return v.Length == 0 ? "-" : string.Join(" ", new[] { 0.1, 0.25, 0.5, 0.75, 0.9, 0.99 }.Select(q => v[(int)(q * (v.Length - 1))].ToString("F1")));
    }

    // Painted bumps ------------------------------------------------------------------------------

    /// <summary>A bump painted into a normal map: centre, radius (px), peak slope (positive raised, negative pit), and whether the diffuse gets a matching spot.</summary>
    internal sealed record Bump(float X, float Y, float Radius, float PeakSlope, bool InDiffuse)
    {
        public string Relief => PeakSlope > 0 ? NormalRelief.Raised : NormalRelief.Pit;
    }

    /// <summary>
    /// Adds a smooth dome h = A (1 − r²/R²)² (A set so the steepest slope is <see cref="Bump.PeakSlope"/>)
    /// to the slopes of a normal map: only the texels under the dome are re-encoded (8-bit), every
    /// other texel keeps its value bit for bit.
    /// </summary>
    internal static PlanarImage PaintBumps(PlanarImage normalRgb, IEnumerable<Bump> bumps, NormalConvention convention = NormalDefaults.VaM)
    {
        var result = new PlanarImage(normalRgb.Width, normalRgb.Height, 3);
        for (var c = 0; c < 3; c++)
            Array.Copy(normalRgb[c], result[c], result[c].Length);
        int w = normalRgb.Width, h = normalRgb.Height;
        foreach (var b in bumps)
        {
            // dh/dr = −4A r/R² (1 − r²/R²), steepest at r = R/√3: 8A/(3√3 R).
            var amplitude = b.PeakSlope * b.Radius * 3f * MathF.Sqrt(3f) / 8f;
            var reach = (int)MathF.Ceiling(b.Radius) + 1;
            for (var y = Math.Max(0, (int)b.Y - reach); y <= Math.Min(h - 1, (int)b.Y + reach); y++)
            {
                for (var x = Math.Max(0, (int)b.X - reach); x <= Math.Min(w - 1, (int)b.X + reach); x++)
                {
                    float dx = x - b.X, dy = y - b.Y;
                    var r2 = (dx * dx + dy * dy) / (b.Radius * b.Radius);
                    if (r2 >= 1f)
                        continue;
                    // ∂h/∂x = −4A (1 − r²/R²) x/R²; +v is up (−y), so ∂h/∂v = −∂h/∂y.
                    var k = -4f * amplitude * (1f - r2) / (b.Radius * b.Radius);
                    float dhdx = k * dx, dhdv = -k * dy;
                    var i = y * w + x;
                    var single = PlanarImage.FromPlanes(1, 1, [result[0][i]], [result[1][i]], [result[2][i]]);
                    var slopes = NormalSlopes.Decode(single, convention);
                    slopes[0][0] += dhdx;
                    slopes[1][0] += dhdv;
                    var encoded = NormalSlopes.Encode(slopes, convention);
                    for (var c = 0; c < 3; c++)
                        result[c][i] = ImageIO.Quantize8(encoded[c][0]) / 255f;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Bumps painted into the real normal maps (face and torso of every set) at places on clean skin:
    /// at least 48 px from any normal or diffuse candidate of the unpainted run, from the island edge,
    /// from exclusions and from each other, and not on a feature. Raised and pits, radius 3 to 18 px,
    /// steepest slope 0.15 to 0.5 (8° to 27°). Every fourth also gets a matching dark spot painted into
    /// the diffuse. Checks: the normal-only bumps are found (recall ≥ 90%) and tagged normal with the
    /// right relief; the bumps with a diffuse spot are tagged both; nothing new appears away from the
    /// places (the unpainted run is the control).
    /// </summary>
    [RealNormalsFact]
    public void PaintedBumps_InRealNormalMaps_AreFound_AndTaggedNormal()
    {
        var radii = new[] { 3f, 4f, 6f, 9f, 13f, 18f };
        var slopes = new[] { 0.5f, -0.35f, 0.25f, -0.5f, 0.35f, -0.25f, 0.15f, -0.15f };
        int found = 0, total = 0, tagged = 0, bothFound = 0, bothTotal = 0, bothSeen = 0, reliefRight = 0, foundLarge = 0, totalLarge = 0;
        var perRadius = new SortedDictionary<float, (int Hit, int Total)>();
        var errors = new List<float>();
        var perStrength = new SortedDictionary<float, (int Hit, int Total)>();
        // VM-250: tile by tile (sets inside), so only one tile's 4096 setup is alive at a time.
        foreach (var tile in new[] { "face", "torso" })
        {
            foreach (var (label, folder) in RealNormals.Sets())
                PaintedMap(label, folder, tile);
        }

        // VM-250: one map per call, so its images and detections die with the call (in a Debug build a loop's locals live to the end of the method).
        void PaintedMap(string label, string folder, string tile)
        {
            if (RealNormals.Find(folder, tile) is not { } path)
                return;
            var setup = Setup(tile);
            LargeImages.Collect(); // VM-250: the last map's detections are garbage by now; give them back before the next
            var loaded = ImageIO.Load(path).Image;
            PlanarImage control;
            if (loaded.Width == Resolution)
            {
                control = loaded;
            }
            else
            {
                // Not at 4096: resample the slopes (as the job does) and encode them back to 8 bit, for painted and control alike.
                var encoded = NormalSlopes.Encode(BlemishDetectJob.SlopesAt(loaded, Resolution, NormalDefaults.VaM).Slopes);
                for (var c = 0; c < 3; c++)
                {
                    var plane = encoded[c];
                    for (var i = 0; i < plane.Length; i++)
                        plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
                }
                control = encoded;
            }
            loaded = null!;
            var controlDetection = NormalBlemishDetector.Detect(control, NormalDefaults.VaM, setup.Island, setup.NormalExclude);
            var bumps = Places(setup, controlDetection, radii, slopes, seed: tile.Length * 17 + label.Length * 5 + label[^1]);
            var painted = PaintBumps(control, bumps);
            var detection = NormalBlemishDetector.Detect(painted, NormalDefaults.VaM, setup.Island, setup.NormalExclude);

            // The diffuse: a dark spot at every bump marked InDiffuse, nothing else.
            var diffuseSpots = bumps.Where(b => b.InDiffuse).Select(b => new BlemishDetectionRealFileTests.Painted(b.X, b.Y, MathF.Max(3f, b.Radius * 0.7f), 10f, 2f)).ToList();
            var diffuseDetection = diffuseSpots.Count == 0 ? setup.DiffuseDetection
                : BlemishDetector.Detect(BlemishDetectionRealFileTests.Paint(setup.Diffuse, diffuseSpots), setup.Island, setup.Exclude);
            var cross = BlemishCrossReference.Build(diffuseDetection, detection, NormalBlemishOptions.Default.CrossRadiusPx);

            var hits = 0;
            var misses = new List<string>();
            foreach (var b in bumps)
            {
                var key = MathF.Abs(b.PeakSlope);
                var entry = perStrength.GetValueOrDefault(key);
                var match = detection.Candidates
                    .Select(c => (c, d: MathF.Sqrt((c.X - b.X) * (c.X - b.X) + (c.Y - b.Y) * (c.Y - b.Y))))
                    .Where(m => m.d <= MathF.Max(3f, b.Radius * 0.75f))
                    .OrderBy(m => m.d).FirstOrDefault();
                if (b.InDiffuse)
                {
                    bothTotal++;
                    // Tagged both: a diffuse candidate at the place that matched this normal candidate.
                    var k = diffuseDetection.Candidates.ToList().FindIndex(d => MathF.Abs(d.X - b.X) < 6 && MathF.Abs(d.Y - b.Y) < 6);
                    if (match.c is not null)
                        bothSeen++;
                    if (match.c is not null && k >= 0 && cross.Matches[k].Contains(match.c))
                        bothFound++;
                    else
                        misses.Add($"  not both: {label} {tile} r {b.Radius} slope {b.PeakSlope} at ({b.X:F0}, {b.Y:F0}) normal {(match.c is null ? "missed" : "found")}, diffuse {(k >= 0 ? "found" : "missed")}");
                    continue;
                }
                total++;
                entry.Total++;
                var byRadius = perRadius.GetValueOrDefault(b.Radius);
                byRadius.Total++;
                if (match.c is not null)
                    byRadius.Hit++;
                perRadius[b.Radius] = byRadius;
                if (b.Radius >= MoleRadiusPx)
                {
                    totalLarge++;
                    if (match.c is not null)
                        foundLarge++;
                }
                if (match.c is null)
                {
                    misses.Add($"  missed {label} {tile} r {b.Radius} slope {b.PeakSlope} at ({b.X:F0}, {b.Y:F0})");
                    perStrength[key] = entry;
                    continue;
                }
                hits++;
                entry.Hit++;
                perStrength[key] = entry;
                errors.Add(match.d);
                if (cross.NormalOnly.Contains(match.c))
                    tagged++;
                else
                    misses.Add($"  not tagged normal: {label} {tile} r {b.Radius} at ({b.X:F0}, {b.Y:F0})");
                if (match.c.Relief == b.Relief)
                    reliefRight++;
            }
            // Control: everything in the painted run away from the places was in the unpainted run too.
            static bool Near(float x, float y, IEnumerable<Bump> list) => list.Any(b => MathF.Abs(x - b.X) < 100 && MathF.Abs(y - b.Y) < 100);
            // The same candidates, not just as many: each away from the places has a partner in the other
            // run at the same place (within 1 px; the tile and local noise move a little with the paint)
            // with the same relief. The places were picked 100 px from every control candidate, so none is near.
            var awayControl = controlDetection.Candidates.Where(c => !Near(c.X, c.Y, bumps)).ToList();
            var awayPainted = detection.Candidates.Where(c => !Near(c.X, c.Y, bumps)).ToList();
            static bool Partner(NormalBlemishCandidate c, List<NormalBlemishCandidate> others) =>
                others.Any(o => o.Relief == c.Relief && MathF.Abs(o.X - c.X) <= 1f && MathF.Abs(o.Y - c.Y) <= 1f);
            var lost = awayControl.Count(c => !Partner(c, awayPainted));
            var gained = awayPainted.Count(c => !Partner(c, awayControl));
            output.WriteLine($"{label} {tile}: {hits}/{bumps.Count(b => !b.InDiffuse)} normal-only bumps found; control {controlDetection.Candidates.Count} candidates; " +
                $"painted run {detection.Candidates.Count}; away from the places {lost} lost, {gained} gained");
            foreach (var line in misses)
                output.WriteLine(line);
            found += hits;
            Assert.Equal(0, lost);
            Assert.Equal(0, gained);
            Assert.Equal(awayControl.Count, awayPainted.Count);
            if (Review)
            {
                var features = detection.Candidates.Select(c => OnFeature(setup, c)).ToList();
                WriteSheets($"{label}_{tile}_painted", $"{label} {tile} with painted bumps", setup,
                    NormalSlopes.Decode(painted), detection, cross, features, bumps);
            }
        }
        foreach (var (strength, (hit, count)) in perStrength)
            output.WriteLine($"  steepest slope {strength}: {hit}/{count}");
        foreach (var (radius, (hit, count)) in perRadius)
            output.WriteLine($"  radius {radius} px: {hit}/{count}");
        errors.Sort();
        output.WriteLine($"normal-only recall {found}/{total} ({Share(found, total):P1}), radius {MoleRadiusPx} px and up {foundLarge}/{totalLarge} ({Share(foundLarge, totalLarge):P1}), tagged normal {tagged}/{found}, relief right {reliefRight}/{found}; " +
            $"with a diffuse spot: {bothSeen}/{bothTotal} found on the normal map, {bothFound} of them tagged both; position error median {(errors.Count > 0 ? errors[errors.Count / 2] : 0):F2} px, max {(errors.Count > 0 ? errors[^1] : 0):F2} px");
        Assert.True(total > 0);
        Assert.True(Share(foundLarge, totalLarge) >= 0.9, $"recall at radius {MoleRadiusPx} px and up {Share(foundLarge, totalLarge):P1}");
        Assert.True(Share(found, total) >= 0.8, $"recall {Share(found, total):P1}");
        Assert.Equal(found, tagged);
        Assert.Equal(found, reliefRight);
        Assert.Equal(bothSeen, bothFound);
    }

    /// <summary>Places on clean skin for bumps; see <see cref="PaintedBumps_InRealNormalMaps_AreFound_AndTaggedNormal"/>.</summary>
    private List<Bump> Places(TileSetup setup, NormalBlemishDetection control, float[] radii, float[] slopes, int seed)
    {
        var random = new Random(seed);
        var n = Resolution;
        var list = new List<Bump>();
        var edge = DistanceTransform.Compute(setup.Island.Select(v => v <= 0.5f).ToArray(), n, n).Distance;
        var excludeDistance = DistanceTransform.Compute(setup.NormalExclude.Select(v => v >= 0.5f).ToArray(), n, n).Distance;
        for (var attempt = 0; attempt < 200000 && list.Count < 48; attempt++)
        {
            int x = random.Next(n), y = random.Next(n), i = y * n + x;
            if (edge[i] < 48 || excludeDistance[i] < 48)
                continue;
            if (BlemishDetectJob.Position(setup.Maps, x, y, [i]) is not { } p || setup.Truth.At(setup.Maps, i, p) is not null)
                continue;
            if (control.Candidates.Any(c => MathF.Abs(c.X - x) < 100 && MathF.Abs(c.Y - y) < 100)
                || setup.DiffuseDetection.Candidates.Any(c => MathF.Abs(c.X - x) < 48 && MathF.Abs(c.Y - y) < 48)
                || list.Any(b => MathF.Abs(b.X - x) < 128 && MathF.Abs(b.Y - y) < 128))
                continue;
            var k = list.Count;
            list.Add(new Bump(x, y, radii[k % radii.Length], slopes[k % slopes.Length], InDiffuse: k % 4 == 3));
        }
        return list;
    }

    // Review sheets ------------------------------------------------------------------------------

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T7-2")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T7-2")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T7-2")).FullName;
    }

    /// <summary>
    /// Two sheets: the whole tile relit (light from the top left) at half size with the candidates
    /// ringed (orange normal-only, magenta a normal candidate matching a diffuse one, white the
    /// painted places, red square on a feature), exclusions tinted blue; and close-ups of the
    /// normal-only candidates, relit next to the diffuse at the same place.
    /// </summary>
    private static void WriteSheets(string file, string label, TileSetup setup, PlanarImage slopes, NormalBlemishDetection detection,
        BlemishCrossReference cross, IReadOnlyList<string?> features, IReadOnlyList<Bump>? bumps)
    {
        var folder = ReviewFolder();
        const int shrink = 2;
        var relit = Relight.Render(slopes, Relight.CompareAzimuth);
        var map = SheetImages.Shrink(relit, shrink);
        int mw = map.Width;
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < mw; x++)
            {
                var i = y * shrink * Resolution + x * shrink;
                if (setup.Island[i] > 0.5f && setup.NormalExclude[i] >= 0.5f)
                    Tint(map, y * mw + x, BlemishOverlay.ExcludedColor, 0.3f);
            }
        }
        var normalOnly = new HashSet<NormalBlemishCandidate>(cross.NormalOnly);
        if (bumps is not null)
        {
            foreach (var b in bumps)
                Circle(map, b.X / shrink, b.Y / shrink, MathF.Max(10f, b.Radius / shrink * 2f + 8f), 1.2f, (1f, 1f, 1f));
        }
        for (var k = 0; k < detection.Candidates.Count; k++)
        {
            var c = detection.Candidates[k];
            var color = normalOnly.Contains(c) ? BlemishOverlay.NormalColor : BlemishOverlay.BothColor;
            var r = MathF.Max(7f, c.RadiusPx / shrink * 2f + 4f);
            Circle(map, c.X / shrink, c.Y / shrink, r, 1.6f, color);
            if (features[k] is not null)
                Square(map, c.X / shrink, c.Y / shrink, r + 4, (1f, 0.1f, 0.1f));
        }
        var title = $"T7-2 normal candidates: {label} ({detection.Candidates.Count}: {cross.NormalOnly.Count} normal-only, {features.Count(f => f is not null)} on features). " +
            "Relit, light top left. Orange normal-only, magenta also on the diffuse; white painted places; red square on a feature; blue excluded";
        ImageIO.SavePng(new ReviewSheet(title, 1, 2048).Add(label, map).Render(), Path.Combine(folder, $"{file}_map.png"));

        var overlayRelit = BlemishOverlay.Render(relit, cross.Diffuse, cross);
        var overlayDiffuse = BlemishOverlay.Render(setup.Diffuse, cross.Diffuse, cross);
        var crops = new ReviewSheet($"T7-2 close-ups: {label}. Normal-only candidates, strongest first: relit normal | diffuse (128 px at 4096, 2x)", 6, 256);
        var picks = cross.NormalOnly.Take(18).ToList();
        foreach (var c in picks)
        {
            var feature = features[detection.Candidates.ToList().IndexOf(c)];
            var text = $"n{c.Index} {c.Relief} {c.Response:F1}sd A {c.AreaPx} s {c.ScalePx:F1}{(feature is null ? "" : " [" + feature + "]")}";
            crops.Add(text, SheetImages.Crop(overlayRelit, (int)c.X - 64, (int)c.Y - 64, 128, 128));
            crops.Add("diffuse", SheetImages.Crop(overlayDiffuse, (int)c.X - 64, (int)c.Y - 64, 128, 128));
        }
        if (picks.Count == 0)
            crops.AddEmpty("no normal-only candidates");
        ImageIO.SavePng(crops.Render(), Path.Combine(folder, $"{file}_crops.png"));
    }

    private static void Tint(PlanarImage image, int i, (float R, float G, float B) color, float alpha)
    {
        image[0][i] += alpha * (color.R - image[0][i]);
        image[1][i] += alpha * (color.G - image[1][i]);
        image[2][i] += alpha * (color.B - image[2][i]);
    }

    private static void Set(PlanarImage image, int x, int y, (float R, float G, float B) color)
    {
        if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
            return;
        var i = y * image.Width + x;
        image[0][i] = color.R;
        image[1][i] = color.G;
        image[2][i] = color.B;
    }

    private static void Circle(PlanarImage image, float cx, float cy, float r, float width, (float R, float G, float B) color)
    {
        var o = r + width;
        for (var y = (int)(cy - o) - 1; y <= (int)(cy + o) + 1; y++)
        {
            for (var x = (int)(cx - o) - 1; x <= (int)(cx + o) + 1; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (d >= r && d <= o)
                    Set(image, x, y, color);
            }
        }
    }

    private static void Square(PlanarImage image, float cx, float cy, float half, (float R, float G, float B) color)
    {
        for (var t = -half; t <= half; t++)
        {
            for (var k = 0; k < 2; k++)
            {
                Set(image, (int)(cx + t), (int)(cy - half - k), color);
                Set(image, (int)(cx + t), (int)(cy + half + k), color);
                Set(image, (int)(cx - half - k), (int)(cy + t), color);
                Set(image, (int)(cx + half + k), (int)(cy + t), color);
            }
        }
    }
}
