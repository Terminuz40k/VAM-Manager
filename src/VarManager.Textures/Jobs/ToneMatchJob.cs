using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "tone-match": tone match of a new body set onto the original character's skin tone, global
/// (docs/phase2/SPEC.md 6.1), spatial (6.2) or a mix of the two. Writes <c>&lt;new tile&gt;_tone_&lt;hash&gt;.png</c> per body tile and
/// <c>tone-report_&lt;hash&gt;.json</c>.
/// </summary>
/// <remarks>
/// Inputs, in this order: the original's diffuse tiles (O), then the new set's diffuse tiles (N), each
/// in the order of <c>tiles</c>; then, normally, the figure .dsf and the UV set .dsf both sets are on.
/// The UV set gives the island map (statistics skip the gutter; only island texels are transformed and
/// the pad is rebuilt from them, texture rule 4; gutter beyond the pad stays bit-identical), the
/// fingernail and toenail surfaces (left unchanged, feathered) and the <c>areola</c> region mask
/// (excluded from the statistics only). The genitals tile has no UV data yet (open check O7): there
/// a flat background (one colour round the border, such as a black gutter) is found in the image,
/// left unchanged and kept out of the statistics; everything else gets the transform.
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>tiles</c>: comma-separated body tiles, default <c>torso,limbs,genitals</c>.</item>
/// <item><c>strength</c>: 0 (the new set unchanged, bit-identical) to 1 (default).</item>
/// <item><c>mode</c>: <c>global</c> (default) or <c>spatial</c>. Spatial is <c>base(O) + detail(N)</c>:
/// each island's masked low-pass in Lab from the original, its detail from the new set, so the
/// original's tone map (blush, tan lines or none) carries across. Needs O and N tiles of one size.</item>
/// <item><c>mix</c>: 0 (global output, byte-identical to the global mode) to 1 (spatial output),
/// blended in Lab; default 0 in global mode and 1 in spatial mode.</item>
/// <item><c>spatialSigma</c>: σ_tone of the low-pass in texels at 4096, scaled with the tile (default 60).</item>
/// <item><c>abTransfer</c>: <c>separate</c> (default, one scale per channel) or <c>joint</c>
/// (Monge–Kantorovich linear map on a and b).</item>
/// <item><c>minScale</c>, <c>maxScale</c>: the clamp on σO/σN, default 0.7 and 1.3.</item>
/// <item><c>trim</c>: trimmed-mean cut per end, default 0.05. <c>outlierSigma</c>: default 2.5.</item>
/// <item><c>feather</c>: the nail feather in texels at 4096, scaled with the tile (default 4).</item>
/// <item><c>dither</c>: triangular dither on edited texels, default true; the job's seed drives it.</item>
/// <item><c>bitDepth</c>: 8 or 16; default each new tile's own.</item>
/// <item><c>cache</c>: a folder for the UV map and region mask caches; it doesn't change the result.</item>
/// <item><c>withoutUvSet</c>: true runs without the .dsf inputs: no nail protection, no island
/// map, no padding (the default refuses that, because nails would be tone-matched too).</item>
/// </list>
/// </remarks>
public sealed class ToneMatchJob : IJobHandler
{
    public const string TypeName = "tone-match";

    public static readonly IReadOnlyList<string> BodyTiles = ["torso", "limbs", "genitals"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["tiles", "strength", "mode", "mix", "spatialSigma", "abTransfer", "minScale", "maxScale", "trim", "outlierSigma", "feather", "dither", "bitDepth", "cache", "withoutUvSet"];

    public void Run(JobContext context)
    {
        try
        {
            RunCore(context);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    private void RunCore(JobContext context)
    {
        var p = context.Parameters;
        var tiles = ParseTiles(p.GetString("tiles", string.Join(",", BodyTiles))!);
        var abMode = (p.GetString("abTransfer", "separate") ?? "separate").ToLowerInvariant();
        if (abMode is not ("separate" or "joint"))
            throw new JobException($"{TypeName}: abTransfer is separate or joint, not \"{abMode}\".");
        var transformOptions = new ToneTransformOptions
        {
            Strength = p.GetDouble("strength", 1),
            MinScale = p.GetDouble("minScale", ToneTransformOptions.DefaultMinScale),
            MaxScale = p.GetDouble("maxScale", ToneTransformOptions.DefaultMaxScale),
            JointAb = abMode == "joint",
        };
        var statsOptions = new ToneStatisticsOptions
        {
            Trim = p.GetDouble("trim", ToneStatisticsOptions.DefaultTrim),
            OutlierSigma = p.GetDouble("outlierSigma", ToneStatisticsOptions.DefaultOutlierSigma),
        };
        try
        {
            transformOptions.Validate();
            statsOptions.Validate();
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        var feather = p.GetDouble("feather", ToneMasks.DefaultFeather);
        if (!(feather is >= 0 and <= 256))
            throw new JobException($"{TypeName}: feather is 0 to 256 texels (at 4096), not {feather}.");
        var mode = (p.GetString("mode", "global") ?? "global").ToLowerInvariant();
        if (mode is not ("global" or "spatial"))
            throw new JobException($"{TypeName}: mode is global or spatial, not \"{mode}\".");
        var mix = p.GetDouble("mix", mode == "spatial" ? 1 : 0);
        if (!(mix is >= 0 and <= 1))
            throw new JobException($"{TypeName}: mix is 0 (global) to 1 (spatial), not {mix}.");
        if (mode == "global" && mix > 0)
            throw new JobException($"{TypeName}: mix {mix} needs mode spatial (mode global is mix 0).");
        if (mode == "spatial" && mix == 0)
            throw new JobException($"{TypeName}: mode spatial with mix 0 is the global mode; use mode global, or a mix above 0.");
        var spatialSigma = p.GetDouble("spatialSigma", ToneSpatial.DefaultSigma);
        if (!(spatialSigma is >= 4 and <= 512))
            throw new JobException($"{TypeName}: spatialSigma is 4 to 512 texels (at 4096), not {spatialSigma}.");
        if (mix == 0 && p.Has("spatialSigma"))
            throw new JobException($"{TypeName}: spatialSigma means nothing in the global mode (mix 0).");
        var dither = p.GetBool("dither", true);
        int? bitDepth = p.Has("bitDepth") ? p.GetInt("bitDepth", 8) : null;
        if (bitDepth is not (null or 8 or 16))
            throw new JobException($"{TypeName}: bitDepth is 8 or 16, not {bitDepth}.");

        var inputs = context.Inputs;
        var withoutUv = p.GetBool("withoutUvSet", false);
        var images = 2 * tiles.Count;
        var dsfCount = inputs.Count(i => i.Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase));
        if (withoutUv ? inputs.Count != images || dsfCount != 0 : inputs.Count != images + 2 || dsfCount != 2
            || !inputs[images].Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase) || !inputs[images + 1].Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase))
        {
            throw new JobException(withoutUv
                ? $"{TypeName}: give the original's {tiles.Count} tile(s) ({string.Join(", ", tiles)}), then the new set's, and no .dsf files (withoutUvSet is true)."
                : $"{TypeName}: give the original's {tiles.Count} tile(s) ({string.Join(", ", tiles)}), then the new set's, then the figure .dsf and the UV set .dsf " +
                  "(or set withoutUvSet: true to run without nail protection and padding).");
        }
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        if (withoutUv && cacheFolder is not null)
            throw new JobException($"{TypeName}: cache holds UV data; it means nothing with withoutUvSet.");

        UvMapSource? source = null;
        if (!withoutUv)
        {
            var figure = inputs[images].FilePath ?? throw new JobException($"{TypeName}: the figure must be a plain .dsf file.");
            var uvSet = inputs[images + 1].FilePath ?? throw new JobException($"{TypeName}: the UV set must be a plain .dsf file.");
            try
            {
                source = MaskSourceFiles.Open(figure, uvSet);
            }
            catch (FileNotFoundException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
        }
        var masks = new TileMaskProvider(source, cacheFolder, (float)feather);
        var notes = new List<string>();

        // Statistics: all body tiles of a set together (SPEC 6.1).
        var original = new ToneSampler(statsOptions);
        var incoming = new ToneSampler(statsOptions);
        var tileRecords = new JsonArray();
        for (var k = 0; k < tiles.Count; k++)
        {
            var o = Load(inputs[k], tiles[k], "original");
            var om = masks.For(tiles[k], o.Image, notes);
            original.Add(o.Image, om.Stats);
            var n = Load(inputs[tiles.Count + k], tiles[k], "new set");
            var nm = masks.For(tiles[k], n.Image, notes);
            incoming.Add(n.Image, nm.Stats);
        }
        ToneStats statsO, statsN;
        try
        {
            statsO = original.Compute();
            statsN = incoming.Compute();
        }
        catch (InvalidOperationException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        RefuseImplausible(statsO, "original");
        RefuseImplausible(statsN, "new set");
        var transform = ToneTransform.Fit(statsO, statsN, transformOptions);
        if (transform.JointFellBack)
            notes.Add("abTransfer joint: a covariance was degenerate (no spread in a or b, or a and b fully correlated), so separate per-channel scales were used.");

        // One transform for every texel of every tile; nails kept; islands re-padded. Outputs are
        // encoded here and written only once every tile and the result statistics succeeded, so a
        // failure leaves nothing behind.
        var pending = new List<(string Name, byte[] Bytes)>();
        var result = new ToneSampler(statsOptions);
        for (var k = 0; k < tiles.Count; k++)
        {
            var input = inputs[tiles.Count + k];
            var loaded = Load(input, tiles[k], "new set");
            var tileMasks = masks.For(tiles[k], loaded.Image, notes);
            var depth = bitDepth ?? loaded.BitDepth;
            float[][]? shift = null;
            if (mix > 0 && transformOptions.Strength > 0)
            {
                // Spatial (SPEC 6.2): base(O) − base(N) per island, the gutter, nails and any flat
                // background taking no part. The original is read again here, one tile at a time.
                var o = Load(inputs[k], tiles[k], "original");
                if (!o.Image.SameSize(loaded.Image))
                    throw new JobException($"{TypeName}: the spatial mode needs the original's and the new set's {tiles[k]} tile at one size " +
                        $"({o.Image.Width}×{o.Image.Height} and {loaded.Image.Width}×{loaded.Image.Height}); resize one first, or use mode global.");
                var om = masks.For(tiles[k], o.Image, notes);
                shift = ToneSpatial.BaseShift(o.Image, om.Regions, loaded.Image, tileMasks.Regions, ToneMasks.Scaled((float)spatialSigma, loaded.Image.Width));
            }
            var applyOptions = new ToneApplyOptions
            {
                Dither = dither, BitDepth = depth, Seed = context.Seed, Stream = DitherStream(tiles[k]),
                SpatialShift = shift, Mix = mix, SpatialStrength = transformOptions.Strength,
            };
            var output = ToneApply.Apply(loaded.Image, transform, tileMasks.Keep, applyOptions);
            if (tileMasks.Island is { } island && !ToneApply.IsUnchanged(transform, applyOptions))
                EdgePadding.Apply(output, island);
            result.Add(output, tileMasks.Stats);
            var bytes = ImageIO.EncodePng(output, depth);
            pending.Add((input.Name + "_tone", bytes));
            tileRecords.Add(new JsonObject
            {
                ["tile"] = tiles[k],
                ["original"] = inputs[k].Source,
                ["new"] = input.Source,
                ["output"] = OutputRules.HashedName(input.Name + "_tone", ".png", bytes),
                ["width"] = loaded.Image.Width,
                ["height"] = loaded.Image.Height,
                ["bitDepth"] = depth,
                ["uvData"] = tileMasks.Island is not null,
                ["nailTexels"] = tileMasks.NailTexels,
                ["gutterTexels"] = tileMasks.BackgroundTexels,
                ["statsTexels"] = tileMasks.Stats.Count(v => v > 0.5f),
            });
        }
        ToneStats statsOut;
        try
        {
            statsOut = result.Compute();
        }
        catch (InvalidOperationException e)
        {
            throw new JobException($"{TypeName}: the result's statistics: {e.Message}", e);
        }

        var report = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["mode"] = mix == 0 ? "global" : mix == 1 ? "spatial" : "mix",
            ["abTransfer"] = abMode,
            ["strength"] = transformOptions.Strength,
            ["tiles"] = tileRecords,
            ["original"] = Stats(statsO),
            ["new"] = Stats(statsN),
            ["result"] = Stats(statsOut),
            ["meanDeltaE"] = new JsonObject
            {
                ["newToOriginal"] = Round(ColorSpace.DeltaE76(statsN.MeanLab, statsO.MeanLab)),
                ["resultToOriginal"] = Round(ColorSpace.DeltaE76(statsOut.MeanLab, statsO.MeanLab)),
            },
            ["transform"] = new JsonObject
            {
                ["matrix"] = Numbers(transform.Matrix),
                ["offset"] = Numbers(transform.Offset),
                ["rawScales"] = Numbers(transform.RawScales),
                ["clamped"] = new JsonArray(transform.Clamped.Select(c => (JsonNode)c).ToArray()),
            },
            ["notes"] = new JsonArray(notes.Distinct().Select(n => (JsonNode)n).ToArray()),
        };
        if (mix > 0)
        {
            // Added only for the spatial mode, so a global run's report stays as T5-1 wrote it.
            report["mix"] = mix;
            report["spatialSigma"] = spatialSigma;
        }
        foreach (var (name, bytes) in pending)
            context.Output.Write(name, ".png", bytes);
        context.Output.Write("tone-report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
    }

    /// <summary>
    /// The dither stream of a tile, from its name (FNV-1a), so a tile's dither doesn't change with
    /// which other tiles the job lists.
    /// </summary>
    public static int DitherStream(string tile)
    {
        var hash = 2166136261u;
        foreach (var ch in tile.ToLowerInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return unchecked((int)hash);
    }

    /// <summary>Refuses statistics that can't describe skin (a gutter or background counted as skin).</summary>
    private static void RefuseImplausible(ToneStats stats, string set)
    {
        var problems = stats.Implausibilities();
        if (problems.Count > 0)
            throw new JobException($"{TypeName}: the {set}'s skin statistics don't look like skin ({string.Join("; ", problems)}). " +
                "The gutter or a background was probably counted: give the UV set (.dsf inputs), or use tiles whose gutter is one flat colour far from the skin.");
    }

    private static List<string> ParseTiles(string text)
    {
        var tiles = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant()).ToList();
        if (tiles.Count == 0)
            throw new JobException($"{TypeName}: tiles names at least one of {string.Join(", ", BodyTiles)}.");
        foreach (var tile in tiles)
        {
            if (!BodyTiles.Contains(tile))
                throw new JobException($"{TypeName}: \"{tile}\" isn't a body tile; tiles are {string.Join(", ", BodyTiles)} (the face keeps its own tone).");
        }
        if (tiles.Distinct().Count() != tiles.Count)
            throw new JobException($"{TypeName}: a tile is named twice in \"{text}\".");
        return tiles;
    }

    private static LoadedImage Load(JobInput input, string tile, string set)
    {
        var loaded = input.LoadImage();
        if (loaded.Image.Channels < 3)
            throw new JobException($"{TypeName}: the {set}'s {tile} tile \"{input.Source}\" is greyscale; the tone match needs a colour diffuse map.");
        return loaded;
    }

    private static JsonObject Stats(ToneStats s) => new()
    {
        ["mean"] = Numbers(s.Mean),
        ["median"] = Numbers(s.Median),
        ["spread"] = Numbers(s.Spread),
        ["correlationAb"] = Round(s.CorrelationAb),
        ["samples"] = s.Samples,
        ["inliers"] = s.Inliers,
    };

    private static JsonArray Numbers(IEnumerable<double> values) => new(values.Select(v => (JsonNode)Round(v)).ToArray());

    private static double Round(double v) => Math.Round(v, 6);

    /// <summary>
    /// The masks of one tile image. <c>Keep</c> is 1 where the texel is left exactly as in the new set
    /// (gutter or flat background, nails), feathered round the nails, 0 where the transform applies.
    /// <c>Regions</c> is the spatial mode's region map: the island id, or −1 on the gutter, nail
    /// surfaces and a flat background (one region for a tile without UV data).
    /// </summary>
    private sealed record TileMasks(int[]? Island, float[]? Keep, float[] Stats, int NailTexels, int BackgroundTexels, int[] Regions);

    /// <summary>
    /// Builds each tile's masks: from the UV set once per tile and resolution, or, for a tile without
    /// UV data, from the image itself (its flat background) every time.
    /// </summary>
    private sealed class TileMaskProvider(UvMapSource? source, string? cache, float feather)
    {
        private readonly Dictionary<(string Tile, int Width, int Height), TileMasks> _built = [];
        private RegionMaskGenerator? _generator;

        public TileMasks For(string tile, PlanarImage image, List<string> notes)
        {
            int w = image.Width, h = image.Height;
            if (source is null || VamTileTable.Default[tile].Mesh != VamTile.FigureMesh)
            {
                notes.Add(source is null
                    ? "No UV set: nails were not protected and islands were not re-padded; a flat background (a gutter of one colour round the border) was left unchanged and kept out of the statistics."
                    : $"The {tile} tile has no UV data yet (open check O7): its flat background was left unchanged and kept out of the statistics, it was not re-padded, and genital_mucosa is left to the outlier cut.");
                var background = ToneMasks.FlatBackground(image);
                var count = background?.Count(v => v > 0) ?? 0;
                notes.Add(background is null
                    ? $"The {tile} tile ({w}×{h}) has no flat background far from the skin colour: every texel was edited and counted (minus outliers)."
                    : $"The {tile} tile ({w}×{h}): {count} flat-background texels left unchanged.");
                var regions = new int[w * h];
                if (background is not null)
                {
                    for (var i = 0; i < regions.Length; i++)
                        regions[i] = background[i] > 0.5f ? -1 : 0;
                }
                return new TileMasks(null, background, ToneMasks.StatsMask(w, h, null, background, null, 0), 0, count, regions);
            }
            if (_built.TryGetValue((tile, w, h), out var found))
                return found;
            if (w != h)
                throw new JobException($"{TypeName}: the {tile} tile is {w}×{h}; a tile with UV data is square.");
            if (w is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
                throw new JobException($"{TypeName}: the {tile} tile is {w} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");
            var vamTile = VamTileTable.Default[tile];
            var maps = MaskJobInputs.Maps(source, vamTile, w, cache, TypeName);
            var kept = ToneMasks.KeptSurfaceMask(maps);
            var nails = ToneMasks.KeepWeight(kept, w, h, ToneMasks.Scaled(feather, w));
            var exclusions = new List<float[]>();
            if (tile == "torso" && Areola(maps, vamTile, notes) is { } areola)
                exclusions.Add(areola);
            var stats = ToneMasks.StatsMask(w, h, maps.Island, nails, exclusions, ToneMasks.Scaled(ToneMasks.StatsErosion, w));
            // The gutter is not edited: island texels get the transform, then the pad is rebuilt from them.
            var keep = ToneMasks.WithGutter(nails, maps.Island);
            var islandRegions = new int[w * h];
            for (var i = 0; i < islandRegions.Length; i++)
                islandRegions[i] = kept[i] > 0.5f ? -1 : maps.Island[i];
            var masks = new TileMasks(maps.Island, keep, stats, kept.Count(v => v > 0.5f), maps.Island.Count(i => i < 0), islandRegions);
            _built[(tile, w, h)] = masks;
            return masks;
        }

        /// <summary>
        /// The areola mask, or null with a note when the figure lacks what its rule needs (a mesh
        /// without the landmarks): the outlier cut then has to catch the areolas.
        /// </summary>
        private float[]? Areola(UvTileMaps maps, VamTile tile, List<string> notes)
        {
            try
            {
                return cache is not null
                    ? new RegionMaskCache(cache).GetOrGenerate(source!, tile, maps, "areola")[0]
                    : (_generator ??= new RegionMaskGenerator(source!.Geometry)).Generate(maps, "areola")[0];
            }
            catch (Daz.DsfFormatException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException or InvalidDataException)
            {
                notes.Add($"The areola mask couldn't be generated ({e.Message}); areolas were left to the outlier cut.");
                return null;
            }
        }
    }
}
