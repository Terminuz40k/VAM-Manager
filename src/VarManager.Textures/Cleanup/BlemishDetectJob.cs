using System.Numerics;
using System.Text.Json;
using VarManager.Textures.Brows;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// "blemish-detect": blemish candidates on a diffuse tile (docs/phase2/SPEC.md 8.2). Inputs: the
/// figure .dsf, the UV set .dsf and the diffuse (square; its size is the tile resolution).
/// <para>
/// Parameters: <c>tile</c> (face, torso or limbs; required); <c>exclude</c> (comma-separated region
/// mask names, default per tile: face <c>face_features</c>, torso <c>areola</c> and
/// <c>pubic_search</c>, limbs <c>fingernails</c> and <c>toenails</c>; <c>none</c> for no exclusion);
/// <c>deltaL</c> (4), <c>deltaA</c> (4), <c>minScalePx</c> (2), <c>maxScalePx</c> (12),
/// <c>minAreaPx</c> (4), <c>maxAreaPx</c> (1500), <c>minCircularity</c> (0.4), <c>seedFactor</c>,
/// <c>minRingContrast</c>, <c>minRingCoverage</c>, <c>maxRingShare</c>, <c>crowdRadiusPx</c>, <c>crowdCount</c>, <c>crowdRatio</c> (see <see cref="BlemishOptions"/>);
/// <c>rules</c> (a region mask rule file instead of the built-in one); <c>cache</c> (a folder for the
/// UV map and mask caches; it doesn't change the result).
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
        ["tile", "exclude", "deltaL", "deltaA", "minScalePx", "maxScalePx", "minAreaPx", "maxAreaPx", "minCircularity", "seedFactor", "minRingContrast", "minRingCoverage", "maxRingShare", "crowdRadiusPx", "crowdCount", "crowdRatio", "rules", "cache"];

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
        if (context.Inputs.Count != 3)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf and the diffuse.");
        var options = Options(context.Parameters);
        var tile = MaskJobInputs.Tile(context, TypeName);
        var rules = Rules(context);
        var exclusions = Exclusions(context.Parameters, tile.Name);
        foreach (var name in exclusions)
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
            if (!rule.Tiles.Contains(tile.Name, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"{TypeName}: exclusion mask {name} is on the {string.Join(" and ", rule.Tiles)} tile, not {tile.Name}.");
        }
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        var source = MaskJobInputs.Source(context, TypeName);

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

        var maps = MaskJobInputs.Maps(source, tile, diffuse.Width, cacheFolder, TypeName);
        var exclude = new float[maps.TexelCount];
        try
        {
            var cache = cacheFolder is null ? null : new RegionMaskCache(cacheFolder);
            RegionMaskGenerator? generator = null;
            foreach (var name in exclusions)
            {
                var mask = cache is not null
                    ? cache.GetOrGenerate(source, tile, maps, name, rules)[0]
                    : (generator ??= new RegionMaskGenerator(source.Geometry, rules)).Generate(maps, name)[0];
                for (var i = 0; i < exclude.Length; i++)
                    exclude[i] = MathF.Max(exclude[i], mask[i]);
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

        var detection = BlemishDetector.Detect(diffuse, maps.IslandMask()[0], exclude, options);
        var n = maps.Resolution;
        var files = new Dictionary<string, string>
        {
            ["mask"] = Name(context.Output.WritePng($"{tile.Name}_blemish_mask", PlanarImage.FromPlanes(n, n, detection.Mask))),
            ["overlay"] = Name(context.Output.WritePng($"{tile.Name}_blemish_overlay", BlemishOverlay.Render(diffuse, detection))),
        };
        context.Output.Write($"{tile.Name}_blemish_candidates", ".json", Record(context, tile.Name, maps, detection, rules, exclusions, options, files));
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
    public static Vector3? Position(UvTileMaps maps, BlemishCandidate candidate)
    {
        var n = maps.Resolution;
        int cx = Math.Clamp((int)MathF.Round(candidate.X), 0, n - 1), cy = Math.Clamp((int)MathF.Round(candidate.Y), 0, n - 1);
        if (BrowDetector.TexelPosition(maps, cx, cy, out var p))
            return p;
        foreach (var i in candidate.Texels.OrderBy(i => (i % n - candidate.X) * (i % n - candidate.X) + (i / n - candidate.Y) * (i / n - candidate.Y)).ThenBy(i => i))
        {
            if (BrowDetector.TexelPosition(maps, i % n, i / n, out p))
                return p;
        }
        return null;
    }

    private static byte[] Record(JobContext context, string tile, UvTileMaps maps, BlemishDetection detection, MaskRuleSet rules,
        IReadOnlyList<string> exclusions, BlemishOptions options, Dictionary<string, string> files)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("tile", tile);
            json.WriteString("source", Source);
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
            json.WriteNumber("count", detection.Candidates.Count);
            json.WriteStartObject("rejected");
            foreach (var (reason, count) in detection.Rejected)
                json.WriteNumber(reason, count);
            json.WriteEndObject();
            json.WriteStartArray("candidates");
            foreach (var candidate in detection.Candidates)
            {
                json.WriteStartObject();
                json.WriteString("id", $"{tile}-d{candidate.Index:D4}");
                json.WriteString("tile", tile);
                json.WriteString("source", Source);
                json.WriteString("channel", candidate.Channel);
                json.WriteNumber("score", Round(candidate.Score, 3));
                json.WriteNumber("x", Round(candidate.X, 2));
                json.WriteNumber("y", Round(candidate.Y, 2));
                json.WriteStartObject("box");
                json.WriteNumber("x", candidate.BoxX);
                json.WriteNumber("y", candidate.BoxY);
                json.WriteNumber("width", candidate.BoxWidth);
                json.WriteNumber("height", candidate.BoxHeight);
                json.WriteEndObject();
                json.WriteNumber("areaPx", candidate.AreaPx);
                json.WriteNumber("radiusPx", Round(candidate.RadiusPx, 2));
                json.WriteNumber("circularity", Round(candidate.Circularity, 3));
                json.WriteNumber("deltaL", Round(candidate.DeltaL, 2));
                json.WriteNumber("deltaA", Round(candidate.DeltaA, 2));
                json.WriteNumber("ringSpreadL", Round(candidate.RingSpreadL, 2));
                json.WriteNumber("ringSpreadA", Round(candidate.RingSpreadA, 2));
                json.WriteNumber("scalePx", Round(candidate.ScalePx, 3));
                if (Position(maps, candidate) is { } p)
                {
                    json.WriteStartArray("position");
                    json.WriteNumberValue(Round(p.X, 4));
                    json.WriteNumberValue(Round(p.Y, 4));
                    json.WriteNumberValue(Round(p.Z, 4));
                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static double Round(double value, int digits) =>
        double.IsFinite(value) ? Math.Round(value, digits, MidpointRounding.ToEven) : 0;
}
