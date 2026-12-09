using System.Diagnostics;
using System.Numerics;
using VarManager.Textures.Brows;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Blemish detection (T7-1) on the user's sample skins in samples/ (git-ignored): the G2F reference
/// skin and the converter's G2F outputs, face, torso and limbs, on VaM's Base Female UV set.
/// Skipped when samples/ is absent.
/// <para>
/// <b>False positives on features</b> are counted against feature regions built here, apart from
/// the exclusion masks the detector uses (<see cref="FeatureTruth"/>): material groups of the mesh
/// grown by their own margins and tested by distance to the group's vertices, the eyeball (Sclera,
/// Cornea) for eyes and lids, the navel landmark, and the brows as found in the image by T4-1. No
/// number in here comes from a DAZ file; the regions are built at runtime from the user's files.
/// </para>
/// <para>
/// <b>Recall</b> is measured with blemishes painted into the real skins at known places, on clean
/// skin (no candidate there before), with the unpainted run as the control.
/// </para>
/// With VM_REVIEW set, the sheets go to out/review/T7-1/ (or VM_REVIEW_OUT/T7-1).
/// </summary>
[Collection(LargeImages.Name)]
public class BlemishDetectionRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BlemishDetectionRealFileTests>>
{
    private const int Resolution = 4096;

    private static readonly string[] Tiles = ["face", "torso", "limbs"];

    /// <summary>Every sample skin in the G2F base layout: (label, folder). Labels are neutral, not file names.</summary>
    private static readonly (string Label, string Where)[] Skins =
    [
        ("g2f-reference", "Genesis2female/Diffuse"),
        ("converted-g3", "converted/G3_*"),
        ("converted-g8", "converted/G8_*"),
        ("converted-g9", "converted/G9_*"),
        ("converted-v4", "converted/V4_*"),
    ];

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

    private static string? DiffusePath(string where, string tile)
    {
        var root = Samples.Root ?? throw new Xunit.Sdk.XunitException("samples/ not found.");
        var parts = where.Split('/');
        var folder = Path.Combine(root, parts[0]);
        if (!Directory.Exists(folder))
            return null;
        IEnumerable<string> dirs = parts[1].Contains('*') ? Directory.EnumerateDirectories(folder, parts[1]) : [Path.Combine(folder, parts[1])];
        return dirs.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d))
            .Where(f => Path.GetFileName(f).Contains(tile, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>One tile's UV maps, island mask and exclusion union, as the job builds them.</summary>
    private sealed class TileSetup
    {
        public required UvTileMaps Maps { get; init; }
        public required float[] Island { get; init; }
        public required float[] Exclude { get; init; }
        public required FeatureTruth Truth { get; init; }
    }

    private static TileSetup Setup(string tile)
    {
        var (source, generator) = Mesh.Value;
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[tile], Resolution);
        var exclude = new float[maps.TexelCount];
        foreach (var name in BlemishDetectJob.DefaultExclusions(tile))
        {
            var mask = generator.Generate(maps, name)[0];
            for (var i = 0; i < exclude.Length; i++)
                exclude[i] = MathF.Max(exclude[i], mask[i]);
        }
        return new TileSetup { Maps = maps, Island = maps.IslandMask()[0], Exclude = exclude, Truth = new FeatureTruth(source, generator, tile) };
    }

    /// <summary>
    /// The features no candidate should land on, built independently of the exclusion masks:
    /// per feature, the material groups it is made of and a margin in cm, tested by the distance
    /// from the candidate's 3D position to the nearest vertex of those groups (or the texel lying
    /// on the group itself). Eyes and lids: the eyeball's own vertices (Sclera, Cornea), so the
    /// whole lid counts, not just the rim. Navel: its landmark. Brows: T4-1's brow masks from the
    /// image, widened by 2 mm.
    /// </summary>
    internal sealed class FeatureTruth
    {
        /// <summary>(feature, material groups, margin in cm, tile).</summary>
        private static readonly (string Name, string[] Groups, float MarginCm, string Tile)[] GroupFeatures =
        [
            ("lips", ["Lips"], 0.3f, "face"),
            ("nostrils", ["Nostrils"], 0.3f, "face"),
            ("eyes-lids", ["Sclera", "Cornea"], 0.8f, "face"),
            ("nipples", ["Nipples"], 0.5f, "torso"),
            ("ears", ["Ears"], 0.2f, "torso"),
            ("nails", ["Fingernails", "Toenails"], 0.2f, "limbs"),
        ];

        public const float NavelRadiusCm = 1.2f;

        public const float BrowMarginMm = 2f;

        private readonly List<(string Name, Vector3[] Points, Vector3 Min, Vector3 Max, float Margin, HashSet<string> Groups)> _features = [];
        private readonly MeshLandmark? _navel;

        public FeatureTruth(UvMapSource source, RegionMaskGenerator generator, string tile)
        {
            var geometry = source.Geometry;
            foreach (var (name, groups, margin, featureTile) in GroupFeatures)
            {
                if (featureTile != tile)
                    continue;
                var ids = groups.Select(geometry.MaterialGroupIndex).Where(g => g >= 0).ToHashSet();
                var vertices = new HashSet<int>();
                for (var p = 0; p < geometry.PolygonCount; p++)
                {
                    if (ids.Contains(geometry.MaterialGroup[p]))
                    {
                        foreach (var v in geometry.PolygonCorners(p))
                            vertices.Add(v);
                    }
                }
                var points = vertices.Order().Select(v => new Vector3(geometry.Positions[3 * v], geometry.Positions[3 * v + 1], geometry.Positions[3 * v + 2])).ToArray();
                if (points.Length == 0)
                    throw new Xunit.Sdk.XunitException($"The figure has no vertices in {string.Join("/", groups)}.");
                _features.Add((name, points,
                    points.Aggregate(Vector3.Min) - new Vector3(margin), points.Aggregate(Vector3.Max) + new Vector3(margin), margin,
                    groups.ToHashSet(StringComparer.OrdinalIgnoreCase)));
            }
            if (tile == "torso")
                _navel = generator.Landmarks.Get("navel", 0);
        }

        /// <summary>The brow masks (face tile only), set per skin: they come from the image.</summary>
        public float[]? Brows { get; set; }

        public IEnumerable<string> Names => _features.Select(f => f.Name).Concat(_navel is null ? [] : ["navel"]).Concat(Brows is null ? [] : ["brows"]);

        /// <summary>The feature at texel <paramref name="texel"/> (3D position <paramref name="p"/>), or null for plain skin.</summary>
        public string? At(UvTileMaps maps, int texel, Vector3 p)
        {
            var surface = maps.Surface[texel] >= 0 ? maps.SurfaceNames[maps.Surface[texel]] : null;
            foreach (var feature in _features)
            {
                if (surface is not null && feature.Groups.Contains(surface))
                    return feature.Name;
                if (p.X < feature.Min.X || p.Y < feature.Min.Y || p.Z < feature.Min.Z || p.X > feature.Max.X || p.Y > feature.Max.Y || p.Z > feature.Max.Z)
                    continue;
                var limit = feature.Margin * feature.Margin;
                foreach (var q in feature.Points)
                {
                    if (Vector3.DistanceSquared(p, q) <= limit)
                        return feature.Name;
                }
            }
            if (_navel is not null && _navel.DistanceTo(p) <= NavelRadiusCm)
                return "navel";
            if (Brows is not null && Brows[texel] > 0.5f)
                return "brows";
            return null;
        }
    }

    /// <summary>T4-1's brow masks on the face, widened by <see cref="FeatureTruth.BrowMarginMm"/>.</summary>
    private static float[] BrowTruth(PlanarImage diffuse, UvTileMaps maps)
    {
        var generator = Mesh.Value.Generator;
        var left = generator.Generate(maps, "brow_search_L")[0];
        var right = generator.Generate(maps, "brow_search_R")[0];
        var union = left.Zip(right, Math.Max).ToArray();
        var eye = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1), BrowDetectionOptions.Default.EyeMarginCm, union);
        var detection = BrowDetector.Detect(diffuse, maps, left, right, null, eye);
        var brows = new float[maps.TexelCount];
        var sizes = new List<float>();
        for (var i = 0; i < brows.Length; i++)
        {
            brows[i] = MathF.Max(detection.Left.Mask[i], detection.Right.Mask[i]);
            if (brows[i] > 0.5f && maps.Triangle[i] >= 0)
                sizes.Add(maps.TexelSizeMm[maps.Triangle[i]]);
        }
        if (sizes.Count == 0)
            return brows;
        var radius = FeatureTruth.BrowMarginMm / BlemishDetector.Median(sizes);
        return Morphology.Dilate(brows, maps.Resolution, maps.Resolution, radius);
    }

    private sealed record Classified(BlemishCandidate Candidate, string? Feature);

    private sealed record TileResult(string Skin, string Tile, IReadOnlyList<Classified> Candidates, IReadOnlyDictionary<string, int> Rejected, double Seconds)
    {
        public int OnFeatures => Candidates.Count(c => c.Feature is not null);
    }

    private static IReadOnlyList<Classified> Classify(TileSetup setup, BlemishDetection detection) =>
        detection.Candidates.Select(c =>
        {
            var p = BlemishDetectJob.Position(setup.Maps, c);
            var texel = (int)MathF.Round(c.Y) * Resolution + (int)MathF.Round(c.X);
            return new Classified(c, p is { } q ? setup.Truth.At(setup.Maps, texel, q) : null);
        }).ToList();

    private static bool Review => Environment.GetEnvironmentVariable("VM_REVIEW") is { Length: > 0 };

    /// <summary>
    /// Every sample skin and tile: candidates after exclusions, the share on features, and (with
    /// VM_REVIEW) the candidate sheets. The acceptance check: under 10% of each skin's candidates
    /// land on a feature.
    /// </summary>
    [SamplesFact]
    public void FalsePositivesOnFeatures_AreUnderTenPercent()
    {
        var results = new List<TileResult>();
        foreach (var tile in Tiles)
        {
            var setup = Setup(tile);
            foreach (var (label, where) in Skins)
            {
                if (DiffusePath(where, tile) is not { } path)
                {
                    output.WriteLine($"{label} {tile}: no diffuse, skipped");
                    continue;
                }
                var diffuse = ImageIO.Load(path).Image;
                Assert.Equal(Resolution, diffuse.Width);
                setup.Truth.Brows = tile == "face" ? BrowTruth(diffuse, setup.Maps) : null;
                var clock = Stopwatch.StartNew();
                var detection = BlemishDetector.Detect(diffuse, setup.Island, setup.Exclude);
                clock.Stop();
                var classified = Classify(setup, detection);
                var result = new TileResult(label, tile, classified, detection.Rejected, clock.Elapsed.TotalSeconds);
                results.Add(result);
                output.WriteLine(Line(result));
                if (Review)
                    WriteSheets(label, tile, diffuse, setup, detection, classified);
            }
        }

        output.WriteLine("");
        foreach (var skin in results.GroupBy(r => r.Skin))
        {
            var total = skin.Sum(r => r.Candidates.Count);
            var on = skin.Sum(r => r.OnFeatures);
            output.WriteLine($"{skin.Key}: {total} candidates, {on} on features ({Share(on, total):P1})");
        }
        var all = results.Sum(r => r.Candidates.Count);
        var allOn = results.Sum(r => r.OnFeatures);
        output.WriteLine($"all: {all} candidates, {allOn} on features ({Share(allOn, all):P1})");

        Assert.NotEmpty(results);
        foreach (var skin in results.GroupBy(r => r.Skin))
        {
            var total = skin.Sum(r => r.Candidates.Count);
            Assert.True(Share(skin.Sum(r => r.OnFeatures), total) < 0.10, $"{skin.Key}: {Share(skin.Sum(r => r.OnFeatures), total):P1} of candidates on features.");
        }
    }

    private static double Share(int part, int total) => total == 0 ? 0 : part / (double)total;

    private static string Line(TileResult r)
    {
        var perFeature = r.Candidates.Where(c => c.Feature is not null).GroupBy(c => c.Feature!).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key} {g.Count()}");
        var channels = r.Candidates.GroupBy(c => c.Candidate.Channel).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}");
        return $"{r.Skin} {r.Tile}: {r.Candidates.Count} candidates ({string.Join(", ", channels)}), {r.OnFeatures} on features " +
            $"({Share(r.OnFeatures, r.Candidates.Count):P1}{(r.OnFeatures > 0 ? ": " + string.Join(", ", perFeature) : "")}); " +
            $"rejected {string.Join(", ", r.Rejected.Select(p => $"{p.Key} {p.Value}"))}; {r.Seconds:F1} s";
    }

    // Painted blemishes ----------------------------------------------------------------------------

    /// <summary>A blemish painted into a real skin: centre, radius (px), and how much darker and redder at its core.</summary>
    internal sealed record Painted(float X, float Y, float Radius, float DarkerL, float RedderA)
    {
        public string Kind => DarkerL > 4 && RedderA > 4 ? "both" : DarkerL > 4 ? "dark" : "red";
    }

    /// <summary>
    /// Paints soft discs in Lab: L down by <see cref="Painted.DarkerL"/> and a up by
    /// <see cref="Painted.RedderA"/> at the core, falling off over the outer 30% of the radius.
    /// </summary>
    internal static PlanarImage Paint(PlanarImage diffuse, IEnumerable<Painted> blemishes)
    {
        var result = diffuse.Clone();
        int w = diffuse.Width, h = diffuse.Height;
        foreach (var b in blemishes)
        {
            var reach = (int)MathF.Ceiling(b.Radius + 1);
            for (var y = Math.Max(0, (int)b.Y - reach); y <= Math.Min(h - 1, (int)b.Y + reach); y++)
            {
                for (var x = Math.Max(0, (int)b.X - reach); x <= Math.Min(w - 1, (int)b.X + reach); x++)
                {
                    var d = MathF.Sqrt((x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y));
                    var t = Math.Clamp((b.Radius - d) / (0.3f * b.Radius + 0.5f), 0f, 1f);
                    if (t <= 0)
                        continue;
                    var weight = t * t * (3 - 2 * t);
                    var i = y * w + x;
                    var lab = ColorSpace.SrgbToLab(result[0][i], result[1][i], result[2][i]);
                    var (r, g, bb) = ColorSpace.LabToSrgb(new Lab(lab.L - weight * b.DarkerL, lab.A + weight * b.RedderA, lab.B + weight * 0.5 * b.RedderA));
                    result[0][i] = (float)Math.Clamp(r, 0, 1);
                    result[1][i] = (float)Math.Clamp(g, 0, 1);
                    result[2][i] = (float)Math.Clamp(bb, 0, 1);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Blemishes painted at known places on clean skin of the reference and two converted skins
    /// (face and torso): recall, position error, and the control (the same skin unpainted has no
    /// candidate at any of the places, and gains none elsewhere).
    /// </summary>
    [SamplesFact]
    public void PaintedBlemishes_AreFound_OnRealSkins()
    {
        var radii = new[] { 2f, 3f, 4f, 6f, 9f, 13f, 18f };
        var lines = new List<string>();
        int found = 0, total = 0;
        var errors = new List<float>();
        var allKeys = new List<string>();
        var hitKeys = new List<string>();
        static string Key(Painted b) => $"{b.Kind} dL {b.DarkerL} da {b.RedderA}";
        foreach (var tile in new[] { "face", "torso" })
        {
            var setup = Setup(tile);
            foreach (var (label, where) in Skins.Where(s => s.Label is "g2f-reference" or "converted-g8" or "converted-v4"))
            {
                if (DiffusePath(where, tile) is not { } path)
                    continue;
                var diffuse = ImageIO.Load(path).Image;
                var control = BlemishDetector.Detect(diffuse, setup.Island, setup.Exclude);
                var painted = Places(setup, control, radii, seed: tile.Length * 31 + label.Length);
                var detection = BlemishDetector.Detect(Paint(diffuse, painted), setup.Island, setup.Exclude);

                var hits = 0;
                foreach (var b in painted)
                {
                    allKeys.Add(Key(b));
                    var match = detection.Candidates
                        .Select(c => (c, d: MathF.Sqrt((c.X - b.X) * (c.X - b.X) + (c.Y - b.Y) * (c.Y - b.Y))))
                        .Where(m => m.d <= MathF.Max(3f, b.Radius))
                        .OrderBy(m => m.d).FirstOrDefault();
                    if (match.c is null)
                    {
                        lines.Add($"  missed {label} {tile} {b.Kind} r {b.Radius} dL {b.DarkerL:F1} da {b.RedderA:F1} at ({b.X:F0}, {b.Y:F0})");
                        continue;
                    }
                    hits++;
                    errors.Add(match.d);
                    hitKeys.Add(Key(b));
                }
                // Control: the places were picked at least 48 px from every control candidate, so
                // "near" only reports the control candidates within 40 px of one (a sanity count,
                // not a check). The check is that painting adds or removes no candidate away from
                // the places: everything new in the painted run is a painted blemish.
                var near = control.Candidates.Count(c => painted.Any(b => MathF.Abs(c.X - b.X) < 40 && MathF.Abs(c.Y - b.Y) < 40));
                var extra = detection.Candidates.Count(c => !painted.Any(b => MathF.Abs(c.X - b.X) < 40 && MathF.Abs(c.Y - b.Y) < 40)) - (control.Candidates.Count - near);
                lines.Add($"{label} {tile}: {hits}/{painted.Count} found; control {control.Candidates.Count} candidates, {near} near the places; painted run {detection.Candidates.Count} ({extra:+0;-0;0} away from the places)");
                found += hits;
                total += painted.Count;
                Assert.Equal(0, extra);
            }
        }
        foreach (var line in lines)
            output.WriteLine(line);
        foreach (var group in allKeys.GroupBy(k => k).OrderBy(g => g.Key, StringComparer.Ordinal))
            output.WriteLine($"  {group.Key}: {hitKeys.Count(k => k == group.Key)}/{group.Count()}");
        errors.Sort();
        output.WriteLine($"recall {found}/{total} ({Share(found, total):P1}); position error median {(errors.Count > 0 ? errors[errors.Count / 2] : 0):F2} px, max {(errors.Count > 0 ? errors[^1] : 0):F2} px");
        Assert.True(total > 0);
        Assert.True(Share(found, total) >= 0.9, $"recall {Share(found, total):P1}");
        Assert.True(errors[errors.Count / 2] <= 1.5f);
    }

    /// <summary>
    /// Places on clean skin: island, not excluded, not on a feature, at least 48 px from any control
    /// candidate, from the island edge and from each other. Kinds and strengths cycle.
    /// </summary>
    private static List<Painted> Places(TileSetup setup, BlemishDetection control, float[] radii, int seed)
    {
        var random = new Random(seed);
        var n = Resolution;
        var list = new List<Painted>();
        var kinds = new (float L, float A)[] { (10f, 1f), (7f, 2f), (1f, 9f), (1.5f, 7f), (8f, 7f), (14f, 4f), (5.5f, 1f), (1f, 5.5f), (4.5f, 1f), (1f, 4.5f) };
        var edge = DistanceTransform.Compute(setup.Island.Select(v => v <= 0.5f).ToArray(), n, n).Distance;
        var excludeDistance = DistanceTransform.Compute(setup.Exclude.Select(v => v >= 0.5f).ToArray(), n, n).Distance;
        for (var attempt = 0; attempt < 200000 && list.Count < 70; attempt++)
        {
            int x = random.Next(n), y = random.Next(n), i = y * n + x;
            if (edge[i] < 48 || excludeDistance[i] < 48)
                continue;
            if (BlemishDetectJob.Position(setup.Maps, new BlemishCandidate { X = x, Y = y, Texels = [i] }) is not { } p || setup.Truth.At(setup.Maps, i, p) is not null)
                continue;
            if (control.Candidates.Any(c => MathF.Abs(c.X - x) < 48 && MathF.Abs(c.Y - y) < 48) || list.Any(b => MathF.Abs(b.X - x) < 96 && MathF.Abs(b.Y - y) < 96))
                continue;
            var k = list.Count;
            var (dl, da) = kinds[k % kinds.Length];
            list.Add(new Painted(x, y, radii[k % radii.Length], dl, da));
        }
        return list;
    }

    // Review sheets ------------------------------------------------------------------------------

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T7-1")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T7-1")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T7-1")).FullName;
    }

    /// <summary>
    /// Two sheets per skin and tile: the whole tile at half size with every candidate ringed
    /// (yellow darker, cyan redder, magenta both; red square = on a feature), exclusions tinted
    /// blue, feature regions dotted green; and close-ups of the strongest candidates and of every
    /// candidate on a feature.
    /// </summary>
    private static void WriteSheets(string label, string tile, PlanarImage diffuse, TileSetup setup, BlemishDetection detection, IReadOnlyList<Classified> classified)
    {
        var folder = ReviewFolder();
        const int shrink = 2;
        var map = SheetImages.Shrink(SheetImages.ToRgb(diffuse), shrink);
        int mw = map.Width, n = Resolution;
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < mw; x++)
            {
                var i = y * shrink * n + x * shrink;
                if (detection.Excluded[i] > 0)
                    Tint(map, y * mw + x, BlemishOverlay.ExcludedColor, setup.Island[i] > 0.5f ? 0.35f : 0.6f);
            }
        }
        // Feature regions, dotted every 8 texels at full size.
        for (var y = 0; y < n; y += 8)
        {
            for (var x = 0; x < n; x += 8)
            {
                var i = y * n + x;
                if (setup.Maps.Triangle[i] < 0 || !BrowDetector.TexelPosition(setup.Maps, x, y, out var p) || setup.Truth.At(setup.Maps, i, p) is null)
                    continue;
                Dot(map, x / shrink, y / shrink, 1.2f, (0.2f, 1f, 0.3f));
            }
        }
        foreach (var c in classified)
        {
            var color = BlemishOverlay.ColorOf(c.Candidate.Channel);
            var r = MathF.Max(7f, c.Candidate.RadiusPx / shrink * 2f + 4f);
            Circle(map, c.Candidate.X / shrink, c.Candidate.Y / shrink, r, 1.6f, color);
            if (c.Feature is not null)
                Square(map, c.Candidate.X / shrink, c.Candidate.Y / shrink, r + 4, (1f, 0.1f, 0.1f));
        }
        var title = $"T7-1 blemish candidates: {label} {tile} ({classified.Count}, {classified.Count(c => c.Feature is not null)} on features). Yellow darker, cyan redder, magenta both; red square on a feature; blue excluded; green dots feature regions";
        ImageIO.SavePng(new ReviewSheet(title, 1, 2048).Add($"{label} {tile}", map).Render(), Path.Combine(folder, $"{label}_{tile}_map.png"));

        var overlay = BlemishOverlay.Render(diffuse, detection);
        var crops = new ReviewSheet($"T7-1 close-ups: {label} {tile}. Strongest candidates, then every candidate on a feature (128 px crops at 4096, 2x)", 6, 256);
        var picks = classified.Take(24).Concat(classified.Skip(24).Where(c => c.Feature is not null).Take(18)).ToList();
        foreach (var c in picks)
        {
            var k = c.Candidate;
            var crop = SheetImages.Crop(overlay, (int)k.X - 64, (int)k.Y - 64, 128, 128);
            crops.Add($"#{k.Index} {k.Channel} dL {k.DeltaL:F1} da {k.DeltaA:F1} A {k.AreaPx}{(c.Feature is null ? "" : " [" + c.Feature + "]")}", crop);
        }
        if (picks.Count == 0)
            crops.AddEmpty("no candidates");
        ImageIO.SavePng(crops.Render(), Path.Combine(folder, $"{label}_{tile}_crops.png"));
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

    private static void Dot(PlanarImage image, float cx, float cy, float r, (float R, float G, float B) color)
    {
        for (var y = (int)(cy - r); y <= (int)(cy + r); y++)
        {
            for (var x = (int)(cx - r); x <= (int)(cx + r); x++)
            {
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r)
                    Set(image, x, y, color);
            }
        }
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
