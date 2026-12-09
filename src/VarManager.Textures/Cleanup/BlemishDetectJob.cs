using System.Numerics;
using System.Text.Json;
using VarManager.Textures.Brows;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// "blemish-detect": blemish candidates on a diffuse tile (docs/phase2/SPEC.md 8.2). Inputs: the
/// figure .dsf, the UV set .dsf, the diffuse (square; its size is the tile resolution) and,
/// optionally, the normal map (SPEC 8.3: curvature blobs, cross-referenced with the diffuse
/// candidates; each candidate tagged diffuse, normal or both).
/// <para>
/// Parameters: <c>tile</c> (face, torso or limbs; required); <c>exclude</c> (comma-separated region
/// mask names, default per tile: face <c>face_features</c>, torso <c>areola</c> and
/// <c>pubic_search</c>, limbs <c>fingernails</c> and <c>toenails</c>; <c>none</c> for no exclusion);
/// <c>deltaL</c> (4), <c>deltaA</c> (4), <c>minScalePx</c> (2), <c>maxScalePx</c> (12),
/// <c>minAreaPx</c> (4), <c>maxAreaPx</c> (1500), <c>minCircularity</c> (0.4), <c>seedFactor</c>,
/// <c>minRingContrast</c>, <c>minRingCoverage</c>, <c>maxRingShare</c>, <c>crowdRadiusPx</c>, <c>crowdCount</c>, <c>crowdRatio</c> (see <see cref="BlemishOptions"/>);
/// <c>rules</c> (a region mask rule file instead of the built-in one); <c>cache</c> (a folder for the
/// UV map and mask caches; it doesn't change the result). With a normal map: <c>normalConvention</c>
/// (directx or opengl), <c>normalExclude</c> (default the exclusions plus <c>normal_features</c>),
/// <c>crossRadiusPx</c> and the <c>normal…</c> detection values (see <see cref="NormalBlemishOptions"/>).
/// The <c>normal…</c> values and <c>normalConvention</c> are checked even when no normal map is given,
/// so a job file with a bad value fails whatever its inputs.
/// </para>
/// <para>
/// Writes <c>&lt;tile&gt;_blemish_candidates.json</c> (the candidate list: id, tile, centre, box,
/// area, circularity, ΔL, Δa, score, channel, source <c>diffuse</c>, position on the mesh),
/// <c>&lt;tile&gt;_blemish_mask</c> (the candidates' footprints) and <c>&lt;tile&gt;_blemish_overlay</c>
/// (<see cref="BlemishOverlay"/>).
/// </para>
/// </summary>
public sealed class BlemishDetectJob : IJobHandler
{
    public const string TypeName = "blemish-detect";

    public const string Source = "diffuse";

    /// <summary>
    /// The largest tile this job takes. Detection holds about 25 float planes of the tile at its
    /// peak (Lab, weights, the incremental blurs, responses and the output planes): about 1.7 GB at
    /// 4096 and four times that per doubling, so 8192 (about 7 GB) is the ceiling.
    /// </summary>
    public const int MaxResolution = 8192;

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["tile", "exclude", "deltaL", "deltaA", "minScalePx", "maxScalePx", "minAreaPx", "maxAreaPx", "minCircularity", "seedFactor", "minRingContrast", "minRingCoverage", "maxRingShare", "crowdRadiusPx", "crowdCount", "crowdRatio", "rules", "cache",
         "normalConvention", "normalThreshold", "normalMinScalePx", "normalMaxScalePx", "normalMinAreaPx", "normalMaxAreaPx", "normalMinCircularity", "normalSeedFactor",
         "normalMinRingContrast", "normalMinRingCoverage", "normalMaxRingShare", "normalCrowdRadiusPx", "normalCrowdCount", "normalCrowdRatio", "normalMinNoise", "normalLocalNoiseSigmaPx", "normalExclude", "crossRadiusPx"];

    /// <summary>The exclusions of SPEC 8.2 per tile (pubic_search is handled by 8.4).</summary>
    public static IReadOnlyList<string> DefaultExclusions(string tile) => tile.ToLowerInvariant() switch
    {
        "face" => ["face_features"],
        "torso" => ["areola", "pubic_search"],
        "limbs" => ["fingernails", "toenails"],
        _ => [],
    };

    public void Run(JobContext context)
    {
        if (context.Inputs.Count is not (3 or 4))
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf, the diffuse and, optionally, the normal map.");
        var options = Options(context.Parameters);
        var convention = Convention(context.Parameters);
        // Checked even without a normal map (see the class summary), then dropped.
        NormalBlemishOptions? normalOptions = NormalOptions(context.Parameters);
        if (context.Inputs.Count == 3)
            normalOptions = null;
        var tile = MaskJobInputs.Tile(context, TypeName);
        var rules = Rules(context);
        var exclusions = Exclusions(context.Parameters, tile.Name);
        CheckMasks(rules, exclusions, tile.Name);
        var normalExclusions = normalOptions is null ? [] : NormalExclusions(context.Parameters, rules, tile.Name, exclusions);
        CheckMasks(rules, normalExclusions, tile.Name);
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        var source = MaskJobInputs.Source(context, TypeName);

        context.Report("Reading the diffuse");
        var diffuse = context.Inputs[2].LoadImage().Image;
        if (diffuse.Width != diffuse.Height)
            throw new JobException($"{TypeName}: the diffuse is {diffuse.Width}x{diffuse.Height}; a tile is square.");
        if (diffuse.Width is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the diffuse is {diffuse.Width} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");

        if (diffuse.Width > MaxResolution)
        {
            throw new JobException($"{TypeName}: the diffuse is {diffuse.Width} px; this job takes tiles up to {MaxResolution} px. " +
                "Detection holds about 25 float planes of the tile (about 1.7 GB at 4096, 7 GB at 8192); scale the tile down first.");
        }

        context.Report("Building the UV maps and masks");
        var maps = MaskJobInputs.Maps(source, tile, diffuse.Width, cacheFolder, TypeName);
        var masks = new MaskSource(source, tile, maps, rules, cacheFolder);
        var exclude = masks.Union(exclusions);

        context.Report("Finding candidates on the diffuse");
        var island = maps.IslandMask()[0];
        var detection = BlemishDetector.Detect(diffuse, island, exclude, options);
        var n = maps.Resolution;

        // SPEC 8.3: the normal map, when given, is searched for curvature blobs and cross-referenced.
        NormalPass? normalPass = null;
        if (normalOptions is not null)
        {
            context.Report("Finding candidates on the normal map");
            var normalExclude = masks.Union(normalExclusions);
            var (slopes, resampled) = LoadSlopes(context.Inputs[3], n, convention);
            var normalDetection = NormalBlemishDetector.DetectSlopes(slopes, island, normalExclude, normalOptions);
            var cross = BlemishCrossReference.Build(detection, normalDetection, normalOptions.CrossRadiusPx);
            normalPass = new NormalPass(normalDetection, cross, normalOptions, convention, resampled, slopes, normalExclusions);
        }

        context.Report("Drawing the overlay");
        var footprints = detection.Mask;
        if (normalPass is not null)
        {
            footprints = (float[])footprints.Clone();
            foreach (var candidate in normalPass.Detection.Candidates)
            {
                foreach (var i in candidate.Texels)
                    footprints[i] = 1f;
            }
        }
        var files = new Dictionary<string, string>
        {
            ["mask"] = Name(context.Output.WritePng($"{tile.Name}_blemish_mask", PlanarImage.FromPlanes(n, n, footprints))),
            ["overlay"] = Name(context.Output.WritePng($"{tile.Name}_blemish_overlay", BlemishOverlay.Render(diffuse, detection, normalPass?.Cross))),
        };
        if (normalPass is not null)
        {
            var relit = Review.Relight.Render(normalPass.Slopes, Review.Relight.CompareAzimuth);
            files["normalOverlay"] = Name(context.Output.WritePng($"{tile.Name}_blemish_normal_overlay", BlemishOverlay.Render(relit, detection, normalPass.Cross)));
        }
        context.Output.Write($"{tile.Name}_blemish_candidates", ".json", Record(context, tile.Name, maps, detection, rules, exclusions, options, files, normalPass));
    }

    /// <summary>What the normal map added (SPEC 8.3).</summary>
    private sealed record NormalPass(NormalBlemishDetection Detection, BlemishCrossReference Cross, NormalBlemishOptions Options,
        NormalConvention Convention, string Resampled, PlanarImage Slopes, IReadOnlyList<string> Exclusions);

    /// <summary>
    /// The normal map as slopes at the tile resolution <paramref name="n"/>. A map larger by a whole
    /// factor is box-averaged in slope space; any other size is resampled bilinearly (slopes, not
    /// colours, so the result stays a valid normal field). Returns how it was resampled.
    /// </summary>
    private static (PlanarImage Slopes, string Resampled) LoadSlopes(JobInput input, int n, NormalConvention convention) =>
        SlopesAt(input.LoadImage().Image, n, convention);

    /// <summary>
    /// A normal map (values 0..1) as slopes at <paramref name="n"/> px; see <see cref="LoadSlopes"/>.
    /// The image is sanitized in place (NaN and infinity become a flat normal, values are clamped to
    /// 0..1), so no second copy of a large map is held; pass a copy to keep the original.
    /// <paramref name="job"/> names the job in error messages.
    /// </summary>
    public static (PlanarImage Slopes, string Resampled) SlopesAt(PlanarImage image, int n, NormalConvention convention, string job = TypeName)
    {
        if (image.Channels < 3)
            throw new JobException($"{job}: the normal map has {image.Channels} channel(s); a normal map has 3 or 4.");
        if (image.Width != image.Height)
            throw new JobException($"{job}: the normal map is {image.Width}x{image.Height}; a tile is square.");
        if (image.Width < MaskJobInputs.MinResolution)
            throw new JobException($"{job}: the normal map is {image.Width} px; a tile is at least {MaskJobInputs.MinResolution}.");
        if (image.Width > MaxResolution)
        {
            throw new JobException($"{job}: the normal map is {image.Width} px; this job takes normal maps up to {MaxResolution} px " +
                "(decoding a larger one holds several GB of float planes); scale it down first.");
        }
        for (var c = 0; c < 3; c++)
        {
            var plane = image[c];
            var flat = c == 2 ? 1f : 0.5f;
            Parallel.For(0, image.Height, y =>
            {
                for (int i = y * image.Width, end = i + image.Width; i < end; i++)
                    plane[i] = float.IsFinite(plane[i]) ? Math.Clamp(plane[i], 0f, 1f) : flat;
            });
        }
        var slopes = NormalSlopes.Decode(image, convention);
        image = null!;
        var m = slopes.Width;
        if (m == n)
            return (slopes, "none");
        if (m > n && m % n == 0)
        {
            var k = m / n;
            var result = new PlanarImage(n, n, 2);
            var inv = 1f / (k * k);
            for (var c = 0; c < 2; c++)
            {
                float[] source = slopes[c], target = result[c];
                Parallel.For(0, n, y =>
                {
                    for (var x = 0; x < n; x++)
                    {
                        var sum = 0f;
                        for (var dy = 0; dy < k; dy++)
                        {
                            var row = (y * k + dy) * m + x * k;
                            for (var dx = 0; dx < k; dx++)
                                sum += source[row + dx];
                        }
                        target[y * n + x] = sum * inv;
                    }
                });
            }
            return (result, $"box {k}x down from {m} px (slopes)");
        }
        return (PlanarImage.FromPlanes(n, n,
            Converter.PushPull.BilinearResize(slopes[0], m, m, n, n),
            Converter.PushPull.BilinearResize(slopes[1], m, m, n, n)), $"bilinear from {m} px (slopes)");
    }

    /// <summary>The normal map's green convention from <c>normalConvention</c> (default VaM's, directx).</summary>
    public static NormalConvention Convention(JobParameters parameters) =>
        (parameters.GetString("normalConvention", NormalDefaults.VaMName) ?? NormalDefaults.VaMName).ToLowerInvariant() switch
        {
            "opengl" => NormalConvention.OpenGL,
            "directx" => NormalConvention.DirectX,
            var other => throw new JobException($"{TypeName}: normalConvention is opengl or directx, not \"{other}\"."),
        };

    /// <summary>The normal-map detection parameters from job.json (prefix <c>normal</c>, and <c>crossRadiusPx</c>), each checked.</summary>
    public static NormalBlemishOptions NormalOptions(JobParameters parameters)
    {
        var d = NormalBlemishOptions.Default;
        var options = new NormalBlemishOptions
        {
            Threshold = (float)parameters.GetDouble("normalThreshold", d.Threshold),
            MinScalePx = (float)parameters.GetDouble("normalMinScalePx", d.MinScalePx),
            MaxScalePx = (float)parameters.GetDouble("normalMaxScalePx", d.MaxScalePx),
            MinAreaPx = (float)parameters.GetDouble("normalMinAreaPx", d.MinAreaPx),
            MaxAreaPx = (float)parameters.GetDouble("normalMaxAreaPx", d.MaxAreaPx),
            MinCircularity = (float)parameters.GetDouble("normalMinCircularity", d.MinCircularity),
            SeedFactor = (float)parameters.GetDouble("normalSeedFactor", d.SeedFactor),
            MinRingContrast = (float)parameters.GetDouble("normalMinRingContrast", d.MinRingContrast),
            MinRingCoverage = (float)parameters.GetDouble("normalMinRingCoverage", d.MinRingCoverage),
            MaxRingShare = (float)parameters.GetDouble("normalMaxRingShare", d.MaxRingShare),
            CrowdRadiusPx = (float)parameters.GetDouble("normalCrowdRadiusPx", d.CrowdRadiusPx),
            CrowdCount = parameters.GetInt("normalCrowdCount", d.CrowdCount),
            CrowdRatio = (float)parameters.GetDouble("normalCrowdRatio", d.CrowdRatio),
            MinNoise = (float)parameters.GetDouble("normalMinNoise", d.MinNoise),
            LocalNoiseSigmaPx = (float)parameters.GetDouble("normalLocalNoiseSigmaPx", d.LocalNoiseSigmaPx),
            CrossRadiusPx = (float)parameters.GetDouble("crossRadiusPx", d.CrossRadiusPx),
        };
        try
        {
            options.Validate();
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        return options;
    }

    /// <summary>The mask added to the exclusions for the normal pass by default (built-in rules).</summary>
    public const string NormalFeaturesMask = "normal_features";

    /// <summary>
    /// The normal pass's exclusions: <c>normalExclude</c> (comma-separated, or <c>none</c>), by
    /// default the diffuse exclusions plus <see cref="NormalFeaturesMask"/> when the rule set has it
    /// for this tile (lid, ear, navel and nail folds are all curvature on a normal map).
    /// </summary>
    private static IReadOnlyList<string> NormalExclusions(JobParameters parameters, MaskRuleSet rules, string tile, IReadOnlyList<string> diffuseExclusions)
    {
        if (parameters.GetString("normalExclude", null) is { } text)
        {
            if (text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
                return [];
            return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        var list = diffuseExclusions.ToList();
        if (rules.Masks.FirstOrDefault(m => m.Name.Equals(NormalFeaturesMask, StringComparison.OrdinalIgnoreCase)) is { } rule
            && rule.Tiles.Contains(tile, StringComparer.OrdinalIgnoreCase)
            && !list.Contains(NormalFeaturesMask, StringComparer.OrdinalIgnoreCase))
            list.Add(NormalFeaturesMask);
        return list;
    }

    private static void CheckMasks(MaskRuleSet rules, IReadOnlyList<string> names, string tile)
    {
        foreach (var name in names)
        {
            MaskRule rule;
            try
            {
                rule = rules.Find(name, out _);
            }
            catch (KeyNotFoundException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            if (!rule.Tiles.Contains(tile, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"{TypeName}: exclusion mask {name} is on the {string.Join(" and ", rule.Tiles)} tile, not {tile}.");
        }
    }

    /// <summary>Region masks for one tile, generated (or read from the cache) once each.</summary>
    private sealed class MaskSource(UvMapSource source, VamTile tile, UvTileMaps maps, MaskRuleSet rules, string? cacheFolder)
    {
        private readonly Dictionary<string, float[]> _masks = new(StringComparer.OrdinalIgnoreCase);
        private readonly RegionMaskCache? _cache = cacheFolder is null ? null : new RegionMaskCache(cacheFolder);
        private RegionMaskGenerator? _generator;

        /// <summary>The union (texel maximum) of the named masks.</summary>
        public float[] Union(IReadOnlyList<string> names)
        {
            var union = new float[maps.TexelCount];
            try
            {
                foreach (var name in names)
                {
                    if (!_masks.TryGetValue(name, out var mask))
                    {
                        mask = _cache is not null
                            ? _cache.GetOrGenerate(source, tile, maps, name, rules)[0]
                            : (_generator ??= new RegionMaskGenerator(source.Geometry, rules)).Generate(maps, name)[0];
                        _masks[name] = mask;
                    }
                    for (var i = 0; i < union.Length; i++)
                        union[i] = MathF.Max(union[i], mask[i]);
                }
            }
            catch (Daz.DsfFormatException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            return union;
        }
    }

    private static string Name(JobOutputFile file) => Path.GetFileName(file.Path);

    private static IReadOnlyList<string> Exclusions(JobParameters parameters, string tile)
    {
        if (parameters.GetString("exclude", null) is not { } text)
            return DefaultExclusions(tile);
        if (text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return [];
        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The detection parameters from job.json, each checked (NaN, infinity, range).</summary>
    public static BlemishOptions Options(JobParameters parameters)
    {
        var d = BlemishOptions.Default;
        var options = new BlemishOptions
        {
            DeltaL = (float)parameters.GetDouble("deltaL", d.DeltaL),
            DeltaA = (float)parameters.GetDouble("deltaA", d.DeltaA),
            MinScalePx = (float)parameters.GetDouble("minScalePx", d.MinScalePx),
            MaxScalePx = (float)parameters.GetDouble("maxScalePx", d.MaxScalePx),
            MinAreaPx = (float)parameters.GetDouble("minAreaPx", d.MinAreaPx),
            MaxAreaPx = (float)parameters.GetDouble("maxAreaPx", d.MaxAreaPx),
            MinCircularity = (float)parameters.GetDouble("minCircularity", d.MinCircularity),
            SeedFactor = (float)parameters.GetDouble("seedFactor", d.SeedFactor),
            MinRingContrast = (float)parameters.GetDouble("minRingContrast", d.MinRingContrast),
            MinRingCoverage = (float)parameters.GetDouble("minRingCoverage", d.MinRingCoverage),
            MaxRingShare = (float)parameters.GetDouble("maxRingShare", d.MaxRingShare),
            CrowdRadiusPx = (float)parameters.GetDouble("crowdRadiusPx", d.CrowdRadiusPx),
            CrowdCount = parameters.GetInt("crowdCount", d.CrowdCount),
            CrowdRatio = (float)parameters.GetDouble("crowdRatio", d.CrowdRatio),
        };
        try
        {
            options.Validate();
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        return options;
    }

    private static MaskRuleSet Rules(JobContext context)
    {
        try
        {
            return context.Parameters.GetString("rules", null) is { } path
                ? MaskRuleSet.Load(Path.GetFullPath(path, context.BaseFolder))
                : MaskRuleSet.Default;
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    /// <summary>The candidate's position on the mesh (cm): at its centroid, or at its footprint texel nearest the centroid.</summary>
    public static Vector3? Position(UvTileMaps maps, BlemishCandidate candidate) => Position(maps, candidate.X, candidate.Y, candidate.Texels);

    /// <summary>The position on the mesh (cm) of a footprint with centroid (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static Vector3? Position(UvTileMaps maps, float x, float y, int[] texels)
    {
        var n = maps.Resolution;
        int cx = Math.Clamp((int)MathF.Round(x), 0, n - 1), cy = Math.Clamp((int)MathF.Round(y), 0, n - 1);
        if (BrowDetector.TexelPosition(maps, cx, cy, out var p))
            return p;
        foreach (var i in texels.OrderBy(i => (i % n - x) * (i % n - x) + (i / n - y) * (i / n - y)).ThenBy(i => i))
        {
            if (BrowDetector.TexelPosition(maps, i % n, i / n, out p))
                return p;
        }
        return null;
    }

    private static byte[] Record(JobContext context, string tile, UvTileMaps maps, BlemishDetection detection, MaskRuleSet rules,
        IReadOnlyList<string> exclusions, BlemishOptions options, Dictionary<string, string> files, NormalPass? normal)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("tile", tile);
            json.WriteString("source", Source);
            json.WriteStartArray("sources");
            json.WriteStringValue(BlemishSource.Diffuse);
            if (normal is not null)
                json.WriteStringValue(BlemishSource.Normal);
            json.WriteEndArray();
            json.WriteNumber("resolution", detection.Width);
            json.WriteString("coordinates", "texels: texel (x, y) is at (x, y), row 0 at the top; position in cm on the figure mesh, L is the figure's left (+x)");
            json.WriteStartObject("rules");
            json.WriteString("file", context.Parameters.GetString("rules", null) is { } path ? Path.GetFullPath(path, context.BaseFolder) : "built-in region-masks.json");
            json.WriteString("sha256", rules.Hash);
            json.WriteEndObject();
            json.WriteStartArray("exclude");
            foreach (var name in exclusions)
                json.WriteStringValue(name);
            json.WriteEndArray();
            json.WriteStartObject("parameters");
            json.WriteNumber("deltaL", options.DeltaL);
            json.WriteNumber("deltaA", options.DeltaA);
            json.WriteNumber("minScalePx", options.MinScalePx);
            json.WriteNumber("maxScalePx", options.MaxScalePx);
            json.WriteNumber("minAreaPx", options.MinAreaPx);
            json.WriteNumber("maxAreaPx", options.MaxAreaPx);
            json.WriteNumber("minCircularity", options.MinCircularity);
            json.WriteNumber("seedFactor", options.SeedFactor);
            json.WriteNumber("minRingContrast", options.MinRingContrast);
            json.WriteNumber("minRingCoverage", options.MinRingCoverage);
            json.WriteNumber("maxRingShare", options.MaxRingShare);
            json.WriteNumber("crowdRadiusPx", options.CrowdRadiusPx);
            json.WriteNumber("crowdCount", options.CrowdCount);
            json.WriteNumber("crowdRatio", options.CrowdRatio);
            json.WriteEndObject();
            json.WriteStartArray("scalesPx");
            foreach (var sigma in detection.Scales)
                json.WriteNumberValue(Round(sigma, 4));
            json.WriteEndArray();
            json.WriteStartObject("files");
            foreach (var (key, value) in files)
                json.WriteString(key, value);
            json.WriteEndObject();
            json.WriteNumber("count", detection.Candidates.Count + (normal?.Cross.NormalOnly.Count ?? 0));
            json.WriteStartObject("counts");
            json.WriteNumber(BlemishSource.Diffuse, detection.Candidates.Count - (normal?.Cross.BothCount ?? 0));
            json.WriteNumber(BlemishSource.Normal, normal?.Cross.NormalOnly.Count ?? 0);
            json.WriteNumber(BlemishSource.Both, normal?.Cross.BothCount ?? 0);
            json.WriteEndObject();
            json.WriteStartObject("rejected");
            foreach (var (reason, count) in detection.Rejected)
                json.WriteNumber(reason, count);
            json.WriteEndObject();
            if (normal is not null)
                WriteNormalSummary(json, normal);
            json.WriteStartArray("candidates");
            for (var k = 0; k < detection.Candidates.Count; k++)
            {
                var candidate = detection.Candidates[k];
                json.WriteStartObject();
                json.WriteString("id", $"{tile}-d{candidate.Index:D4}");
                json.WriteString("tile", tile);
                json.WriteString("source", normal is null ? Source : normal.Cross.SourceOf(k));
                json.WriteString("channel", candidate.Channel);
                json.WriteNumber("score", Round(candidate.Score, 3));
                json.WriteNumber("x", Round(candidate.X, 2));
                json.WriteNumber("y", Round(candidate.Y, 2));
                WriteBox(json, candidate.BoxX, candidate.BoxY, candidate.BoxWidth, candidate.BoxHeight);
                json.WriteNumber("areaPx", candidate.AreaPx);
                json.WriteNumber("radiusPx", Round(candidate.RadiusPx, 2));
                json.WriteNumber("circularity", Round(candidate.Circularity, 3));
                json.WriteNumber("deltaL", Round(candidate.DeltaL, 2));
                json.WriteNumber("deltaA", Round(candidate.DeltaA, 2));
                json.WriteNumber("ringSpreadL", Round(candidate.RingSpreadL, 2));
                json.WriteNumber("ringSpreadA", Round(candidate.RingSpreadA, 2));
                json.WriteNumber("scalePx", Round(candidate.ScalePx, 3));
                WritePosition(json, Position(maps, candidate.X, candidate.Y, candidate.Texels));
                if (normal is not null && normal.Cross.Matches[k].Count > 0)
                {
                    json.WriteStartArray("normal");
                    foreach (var match in normal.Cross.Matches[k])
                        WriteNormal(json, tile, match);
                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }
            if (normal is not null)
            {
                foreach (var candidate in normal.Cross.NormalOnly)
                {
                    json.WriteStartObject();
                    json.WriteString("id", NormalId(tile, candidate));
                    json.WriteString("tile", tile);
                    json.WriteString("source", BlemishSource.Normal);
                    json.WriteString("channel", BlemishSource.Normal);
                    json.WriteNumber("score", Round(candidate.Score, 3));
                    json.WriteNumber("x", Round(candidate.X, 2));
                    json.WriteNumber("y", Round(candidate.Y, 2));
                    WriteBox(json, candidate.BoxX, candidate.BoxY, candidate.BoxWidth, candidate.BoxHeight);
                    json.WriteNumber("areaPx", candidate.AreaPx);
                    json.WriteNumber("radiusPx", Round(candidate.RadiusPx, 2));
                    json.WriteNumber("circularity", Round(candidate.Circularity, 3));
                    json.WriteNumber("scalePx", Round(candidate.ScalePx, 3));
                    json.WriteString("relief", candidate.Relief);
                    json.WriteNumber("coreAreaPx", candidate.CoreAreaPx);
                    json.WriteNumber("response", Round(candidate.Response, 2));
                    json.WriteNumber("ringSpread", Round(candidate.RingSpread, 2));
                    WritePosition(json, Position(maps, candidate.X, candidate.Y, candidate.Texels));
                    json.WriteEndObject();
                }
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// <summary>A normal-map candidate's id: <c>&lt;tile&gt;-nNNNN</c>, numbered by the normal detection's score order.</summary>
    public static string NormalId(string tile, NormalBlemishCandidate candidate) => $"{tile}-n{candidate.Index:D4}";

    private static void WriteNormalSummary(Utf8JsonWriter json, NormalPass normal)
    {
        var o = normal.Options;
        json.WriteStartObject("normal");
        json.WriteString("convention", normal.Convention == NormalConvention.DirectX ? "directx" : "opengl");
        json.WriteString("resampled", normal.Resampled);
        json.WriteStartArray("exclude");
        foreach (var name in normal.Exclusions)
            json.WriteStringValue(name);
        json.WriteEndArray();
        json.WriteStartObject("parameters");
        json.WriteNumber("normalThreshold", o.Threshold);
        json.WriteNumber("normalMinScalePx", o.MinScalePx);
        json.WriteNumber("normalMaxScalePx", o.MaxScalePx);
        json.WriteNumber("normalMinAreaPx", o.MinAreaPx);
        json.WriteNumber("normalMaxAreaPx", o.MaxAreaPx);
        json.WriteNumber("normalMinCircularity", o.MinCircularity);
        json.WriteNumber("normalSeedFactor", o.SeedFactor);
        json.WriteNumber("normalMinRingContrast", o.MinRingContrast);
        json.WriteNumber("normalMinRingCoverage", o.MinRingCoverage);
        json.WriteNumber("normalMaxRingShare", o.MaxRingShare);
        json.WriteNumber("normalCrowdRadiusPx", o.CrowdRadiusPx);
        json.WriteNumber("normalCrowdCount", o.CrowdCount);
        json.WriteNumber("normalCrowdRatio", o.CrowdRatio);
        json.WriteNumber("normalMinNoise", o.MinNoise);
        json.WriteNumber("normalLocalNoiseSigmaPx", o.LocalNoiseSigmaPx);
        json.WriteNumber("crossRadiusPx", o.CrossRadiusPx);
        json.WriteEndObject();
        json.WriteStartArray("scalesPx");
        foreach (var sigma in normal.Detection.Scales)
            json.WriteNumberValue(Round(sigma, 4));
        json.WriteEndArray();
        json.WriteStartArray("noise");
        foreach (var value in normal.Detection.Noise)
            json.WriteNumberValue(Round(value, 7));
        json.WriteEndArray();
        json.WriteNumber("count", normal.Detection.Candidates.Count);
        json.WriteStartObject("rejected");
        foreach (var (reason, count) in normal.Detection.Rejected)
            json.WriteNumber(reason, count);
        json.WriteEndObject();
        json.WriteEndObject();
    }

    /// <summary>A normal-map candidate matched to a diffuse one: its own id and measurements.</summary>
    private static void WriteNormal(Utf8JsonWriter json, string tile, NormalBlemishCandidate candidate)
    {
        json.WriteStartObject();
        json.WriteString("id", NormalId(tile, candidate));
        json.WriteString("relief", candidate.Relief);
        json.WriteNumber("score", Round(candidate.Score, 3));
        json.WriteNumber("response", Round(candidate.Response, 2));
        json.WriteNumber("x", Round(candidate.X, 2));
        json.WriteNumber("y", Round(candidate.Y, 2));
        WriteBox(json, candidate.BoxX, candidate.BoxY, candidate.BoxWidth, candidate.BoxHeight);
        json.WriteNumber("areaPx", candidate.AreaPx);
        json.WriteNumber("coreAreaPx", candidate.CoreAreaPx);
        json.WriteNumber("scalePx", Round(candidate.ScalePx, 3));
        json.WriteEndObject();
    }

    private static void WriteBox(Utf8JsonWriter json, int x, int y, int width, int height)
    {
        json.WriteStartObject("box");
        json.WriteNumber("x", x);
        json.WriteNumber("y", y);
        json.WriteNumber("width", width);
        json.WriteNumber("height", height);
        json.WriteEndObject();
    }

    private static void WritePosition(Utf8JsonWriter json, Vector3? position)
    {
        if (position is not { } p)
            return;
        json.WriteStartArray("position");
        json.WriteNumberValue(Round(p.X, 4));
        json.WriteNumberValue(Round(p.Y, 4));
        json.WriteNumberValue(Round(p.Z, 4));
        json.WriteEndArray();
    }

    private static double Round(double value, int digits) =>
        double.IsFinite(value) ? Math.Round(value, digits, MidpointRounding.ToEven) : 0;
}
