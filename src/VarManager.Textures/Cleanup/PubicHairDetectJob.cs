using System.Text.Json;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// "pubic-detect": pubic hair detection (docs/phase2/SPEC.md 8.4, <see cref="PubicHairDetector"/>).
/// <para>
/// Inputs, in order: the figure .dsf, the UV set .dsf, the diffuse of each tile in <c>tiles</c>
/// (square; its size is the tile resolution) and, optionally, the normal map of each tile in the
/// same order (all or none).
/// </para>
/// <para>
/// Parameters: <c>tiles</c> (comma-separated, default <c>torso</c>; the genitals tile waits for
/// open check O7: it has no UV data or masks yet, so it is refused with that reason);
/// <c>threshold</c> (the slider, 0..1, default 0.4) and the other detection values of
/// <see cref="PubicHairOptions"/> (<c>baseSigmaPx</c>, <c>baseIterations</c>, <c>baseKeep</c>,
/// <c>deltaLRef</c>, <c>windowSigmaPx</c>, <c>darkRef</c>, <c>detailSigmaPx</c>, <c>noiseFactor</c>,
/// <c>energyRef</c>, <c>strandShareLow</c>, <c>strandShareHigh</c>, <c>gradientSigmaPx</c>, <c>coherenceLow</c>, <c>coherenceHigh</c>,
/// <c>darkWeight</c>, <c>energyWeight</c>, <c>coherenceWeight</c>, <c>normalWeight</c>,
/// <c>normalEnergyRange</c>, <c>closeRadiusPx</c>, <c>dilateRadiusPx</c>, <c>minAreaPx</c>,
/// <c>seamFactor</c>); <c>search</c> (the search region mask, default <c>pubic_search</c>);
/// <c>exclude</c> (comma-separated region masks never measured, default none); <c>seams</c>
/// (true, default: continue the mask across the UV set's seams between and inside the tiles);
/// <c>normalConvention</c> (directx, VaM's, or opengl); <c>rules</c> (a region mask rule file
/// instead of the built-in one); <c>cache</c> (a folder for the UV map, mask and seam caches; it
/// doesn't change the result).
/// </para>
/// <para>
/// Writes, per tile, <c>&lt;tile&gt;_pubic_mask</c> (the hair mask, 0 or 1),
/// <c>&lt;tile&gt;_pubic_score</c> (the score, 16-bit, for re-thresholding in the UI),
/// <c>&lt;tile&gt;_pubic_overlay</c> (<see cref="PubicHairOverlay"/>) and, with a normal map,
/// <c>&lt;tile&gt;_pubic_normal_overlay</c> (over the relit normal map); and <c>pubic_hair.json</c>
/// (parameters, per tile counts and area, the regions with the tiles they span and whether they
/// cross a seam).
/// </para>
/// </summary>
public sealed class PubicHairDetectJob : IJobHandler
{
    public const string TypeName = "pubic-detect";

    public const string DefaultSearch = "pubic_search";

    /// <summary>The largest tile this job takes (the detection holds about 20 float planes of the search area's crop).</summary>
    public const int MaxResolution = 8192;

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["tiles", "threshold", "baseSigmaPx", "baseIterations", "baseKeep", "deltaLRef", "windowSigmaPx", "darkRef", "detailSigmaPx", "noiseFactor", "energyRef",
         "strandShareLow", "strandShareHigh", "gradientSigmaPx", "coherenceLow", "coherenceHigh", "darkWeight", "energyWeight", "coherenceWeight", "normalWeight", "normalEnergyRange",
         "closeRadiusPx", "dilateRadiusPx", "minAreaPx", "seamFactor", "search", "exclude", "seams", "normalConvention", "rules", "cache"];

    public void Run(JobContext context)
    {
        var options = Options(context.Parameters);
        var convention = Convention(context.Parameters);
        var tileNames = TileNames(context.Parameters);
        var count = tileNames.Count;
        if (context.Inputs.Count != 2 + count && context.Inputs.Count != 2 + 2 * count)
        {
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf, the diffuse of each tile ({string.Join(", ", tileNames)}) " +
                $"and, optionally, the normal map of each tile in the same order ({context.Inputs.Count} inputs given).");
        }
        var withNormals = context.Inputs.Count == 2 + 2 * count;
        var tiles = new List<VamTile>();
        foreach (var name in tileNames)
        {
            try
            {
                tiles.Add(MaskSourceFiles.FigureTile(name));
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
        }
        var rules = Rules(context);
        var searchName = context.Parameters.GetString("search", DefaultSearch)!;
        var exclusions = Exclusions(context.Parameters);
        foreach (var tile in tiles)
        {
            CheckMask(rules, searchName, tile.Name, "search");
            foreach (var name in exclusions)
                CheckMask(rules, name, tile.Name, "exclusion");
        }
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        var source = MaskJobInputs.Source(context, TypeName);
        var useSeams = context.Parameters.GetBool("seams", true);

        var inputs = new List<PubicHairTile>();
        var maps = new List<UvTileMaps>();
        var diffuses = new List<PlanarImage>();
        var slopesList = new List<PlanarImage?>();
        for (var t = 0; t < count; t++)
        {
            var tile = tiles[t];
            var diffuse = context.Inputs[2 + t].LoadImage().Image;
            if (diffuse.Width != diffuse.Height)
                throw new JobException($"{TypeName}: the {tile.Name} diffuse is {diffuse.Width}x{diffuse.Height}; a tile is square.");
            if (diffuse.Width is < MaskJobInputs.MinResolution or > MaxResolution)
                throw new JobException($"{TypeName}: the {tile.Name} diffuse is {diffuse.Width} px; this job takes tiles of {MaskJobInputs.MinResolution} to {MaxResolution} px (scale a larger one down first).");
            var tileMaps = MaskJobInputs.Maps(source, tile, diffuse.Width, cacheFolder, TypeName);
            var masks = new RegionMasks(source, tile, tileMaps, rules, cacheFolder);
            var search = masks.Union([searchName]);
            var exclude = exclusions.Count == 0 ? null : masks.Union(exclusions);
            PlanarImage? slopes = null;
            if (withNormals)
                slopes = BlemishDetectJob.SlopesAt(context.Inputs[2 + count + t].LoadImage().Image, diffuse.Width, convention, TypeName).Slopes;
            inputs.Add(new PubicHairTile
            {
                Name = tile.Name,
                Diffuse = diffuse,
                NormalSlopes = slopes,
                Island = tileMaps.IslandMask()[0],
                Search = search,
                Exclude = exclude,
            });
            maps.Add(tileMaps);
            diffuses.Add(diffuse);
            slopesList.Add(slopes);
        }

        List<PubicHairSeamLink> links = [];
        string seamNote;
        if (!useSeams)
        {
            seamNote = "seams off (parameter seams: false)";
        }
        else
        {
            var resolution = inputs.Max(t => t.Diffuse.Width);
            SeamTable table;
            try
            {
                table = cacheFolder is null
                    ? SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, resolution)
                    : new SeamTableCache(cacheFolder).GetOrBuild(source, VamTileTable.Default, resolution);
            }
            catch (Daz.DsfFormatException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            links = PubicHairDetector.LinksFromSeamTable(table, tileNames, inputs.Select(t => t.Diffuse.Width).ToList());
            seamNote = "the UV set's seam table: every seam between or inside the tiles searched. The torso|genitals seam joins in once the genitals tile has UV data (open check O7).";
        }

        PubicHairDetection detection;
        try
        {
            detection = PubicHairDetector.Detect(inputs, links, options);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        var files = new List<Dictionary<string, string>>();
        for (var t = 0; t < count; t++)
        {
            var result = detection.Tiles[t];
            var n = result.Resolution;
            var name = result.Name;
            var tileFiles = new Dictionary<string, string>
            {
                ["mask"] = FileName(context.Output.WritePng($"{name}_pubic_mask", PlanarImage.FromPlanes(n, n, result.Mask))),
                ["score"] = FileName(context.Output.WritePng($"{name}_pubic_score", PlanarImage.FromPlanes(n, n, result.Score), 16)),
                ["overlay"] = FileName(context.Output.WritePng($"{name}_pubic_overlay", PubicHairOverlay.Render(diffuses[t], inputs[t].Search, result.Mask))),
            };
            if (slopesList[t] is { } slopes)
            {
                var relit = Review.Relight.Render(slopes, Review.Relight.CompareAzimuth);
                tileFiles["normalOverlay"] = FileName(context.Output.WritePng($"{name}_pubic_normal_overlay", PubicHairOverlay.Render(relit, inputs[t].Search, result.Mask)));
            }
            files.Add(tileFiles);
        }
        context.Output.Write("pubic_hair", ".json", Record(context, detection, maps, rules, searchName, exclusions, options, files, withNormals, convention, seamNote));
    }

    /// <summary>The detection parameters from job.json, each checked (NaN, infinity, range).</summary>
    public static PubicHairOptions Options(JobParameters parameters)
    {
        var d = PubicHairOptions.Default;
        var options = new PubicHairOptions
        {
            Threshold = (float)parameters.GetDouble("threshold", d.Threshold),
            BaseSigmaPx = (float)parameters.GetDouble("baseSigmaPx", d.BaseSigmaPx),
            BaseIterations = parameters.GetInt("baseIterations", d.BaseIterations),
            BaseKeep = (float)parameters.GetDouble("baseKeep", d.BaseKeep),
            DeltaLRef = (float)parameters.GetDouble("deltaLRef", d.DeltaLRef),
            WindowSigmaPx = (float)parameters.GetDouble("windowSigmaPx", d.WindowSigmaPx),
            DarkRef = (float)parameters.GetDouble("darkRef", d.DarkRef),
            DetailSigmaPx = (float)parameters.GetDouble("detailSigmaPx", d.DetailSigmaPx),
            NoiseFactor = (float)parameters.GetDouble("noiseFactor", d.NoiseFactor),
            EnergyRef = (float)parameters.GetDouble("energyRef", d.EnergyRef),
            StrandShareLow = (float)parameters.GetDouble("strandShareLow", d.StrandShareLow),
            StrandShareHigh = (float)parameters.GetDouble("strandShareHigh", d.StrandShareHigh),
            GradientSigmaPx = (float)parameters.GetDouble("gradientSigmaPx", d.GradientSigmaPx),
            CoherenceLow = (float)parameters.GetDouble("coherenceLow", d.CoherenceLow),
            CoherenceHigh = (float)parameters.GetDouble("coherenceHigh", d.CoherenceHigh),
            DarkWeight = (float)parameters.GetDouble("darkWeight", d.DarkWeight),
            EnergyWeight = (float)parameters.GetDouble("energyWeight", d.EnergyWeight),
            CoherenceWeight = (float)parameters.GetDouble("coherenceWeight", d.CoherenceWeight),
            NormalWeight = (float)parameters.GetDouble("normalWeight", d.NormalWeight),
            NormalEnergyRange = (float)parameters.GetDouble("normalEnergyRange", d.NormalEnergyRange),
            CloseRadiusPx = (float)parameters.GetDouble("closeRadiusPx", d.CloseRadiusPx),
            DilateRadiusPx = (float)parameters.GetDouble("dilateRadiusPx", d.DilateRadiusPx),
            MinAreaPx = (float)parameters.GetDouble("minAreaPx", d.MinAreaPx),
            SeamFactor = (float)parameters.GetDouble("seamFactor", d.SeamFactor),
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

    private static NormalConvention Convention(JobParameters parameters) =>
        (parameters.GetString("normalConvention", NormalDefaults.VaMName) ?? NormalDefaults.VaMName).ToLowerInvariant() switch
        {
            "opengl" => NormalConvention.OpenGL,
            "directx" => NormalConvention.DirectX,
            var other => throw new JobException($"{TypeName}: normalConvention is opengl or directx, not \"{other}\"."),
        };

    private static List<string> TileNames(JobParameters parameters)
    {
        var text = parameters.GetString("tiles", "torso") ?? "torso";
        var names = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.ToLowerInvariant()).ToList();
        if (names.Count == 0)
            throw new JobException($"{TypeName}: \"tiles\" is empty; give torso (and genitals, once it has UV data).");
        if (names.Distinct().Count() != names.Count)
            throw new JobException($"{TypeName}: a tile is listed twice in \"tiles\" ({text}).");
        return names;
    }

    private static IReadOnlyList<string> Exclusions(JobParameters parameters)
    {
        if (parameters.GetString("exclude", null) is not { } text || text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return [];
        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CheckMask(MaskRuleSet rules, string name, string tile, string what)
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
            throw new JobException($"{TypeName}: {what} mask {name} is on the {string.Join(" and ", rule.Tiles)} tile, not {tile}.");
        if (rule.Skip is { } why)
            throw new JobException($"{TypeName}: {what} mask {name} is skipped in the rules ({why}).");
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

    /// <summary>Region masks for one tile, generated (or read from the cache) once each.</summary>
    private sealed class RegionMasks(UvMapSource source, VamTile tile, UvTileMaps maps, MaskRuleSet rules, string? cacheFolder)
    {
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
                    var mask = _cache is not null
                        ? _cache.GetOrGenerate(source, tile, maps, name, rules)[0]
                        : (_generator ??= new RegionMaskGenerator(source.Geometry, rules)).Generate(maps, name)[0];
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

    private static string FileName(JobOutputFile file) => Path.GetFileName(file.Path);

    /// <summary>The mask's area on the mesh in cm²: each texel counts its triangle's texel size squared.</summary>
    public static double AreaCm2(UvTileMaps maps, float[] mask)
    {
        double sum = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] > 0.5f && maps.Triangle[i] >= 0)
            {
                double mm = maps.TexelSizeMm[maps.Triangle[i]];
                sum += mm * mm;
            }
        }
        return sum / 100.0;
    }

    private static byte[] Record(JobContext context, PubicHairDetection detection, List<UvTileMaps> maps, MaskRuleSet rules, string searchName,
        IReadOnlyList<string> exclusions, PubicHairOptions o, List<Dictionary<string, string>> files, bool withNormals, NormalConvention convention, string seamNote)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("coordinates", "texels: texel (x, y) is at (x, y), row 0 at the top; area in cm² on the figure mesh");
            json.WriteStartObject("rules");
            json.WriteString("file", context.Parameters.GetString("rules", null) is { } path ? Path.GetFullPath(path, context.BaseFolder) : "built-in region-masks.json");
            json.WriteString("sha256", rules.Hash);
            json.WriteString("search", searchName);
            json.WriteStartArray("exclude");
            foreach (var name in exclusions)
                json.WriteStringValue(name);
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteStartObject("parameters");
            json.WriteNumber("threshold", o.Threshold);
            json.WriteNumber("baseSigmaPx", o.BaseSigmaPx);
            json.WriteNumber("baseIterations", o.BaseIterations);
            json.WriteNumber("baseKeep", o.BaseKeep);
            json.WriteNumber("deltaLRef", o.DeltaLRef);
            json.WriteNumber("windowSigmaPx", o.WindowSigmaPx);
            json.WriteNumber("darkRef", o.DarkRef);
            json.WriteNumber("detailSigmaPx", o.DetailSigmaPx);
            json.WriteNumber("noiseFactor", o.NoiseFactor);
            json.WriteNumber("energyRef", o.EnergyRef);
            json.WriteNumber("strandShareLow", o.StrandShareLow);
            json.WriteNumber("strandShareHigh", o.StrandShareHigh);
            json.WriteNumber("gradientSigmaPx", o.GradientSigmaPx);
            json.WriteNumber("coherenceLow", o.CoherenceLow);
            json.WriteNumber("coherenceHigh", o.CoherenceHigh);
            json.WriteNumber("darkWeight", o.DarkWeight);
            json.WriteNumber("energyWeight", o.EnergyWeight);
            json.WriteNumber("coherenceWeight", o.CoherenceWeight);
            json.WriteNumber("normalWeight", o.NormalWeight);
            json.WriteNumber("normalEnergyRange", o.NormalEnergyRange);
            json.WriteNumber("closeRadiusPx", o.CloseRadiusPx);
            json.WriteNumber("dilateRadiusPx", o.DilateRadiusPx);
            json.WriteNumber("minAreaPx", o.MinAreaPx);
            json.WriteNumber("seamFactor", o.SeamFactor);
            json.WriteEndObject();
            if (withNormals)
                json.WriteString("normalConvention", convention == NormalConvention.DirectX ? "directx" : "opengl");
            json.WriteStartObject("seams");
            json.WriteString("source", seamNote);
            json.WriteNumber("links", detection.Links);
            json.WriteNumber("linksUsed", detection.LinksUsed);
            json.WriteEndObject();
            json.WriteStartArray("notes");
            json.WriteStringValue("The genitals tile isn't searched yet: it has no UV data or region masks until open check O7 (T11-8). The search, the seam handling and the regions already take several tiles.");
            json.WriteEndArray();

            json.WriteStartArray("tiles");
            for (var t = 0; t < detection.Tiles.Count; t++)
            {
                var r = detection.Tiles[t];
                json.WriteStartObject();
                json.WriteString("tile", r.Name);
                json.WriteNumber("resolution", r.Resolution);
                json.WriteBoolean("normalMap", withNormals);
                json.WriteStartObject("files");
                foreach (var (key, value) in files[t])
                    json.WriteString(key, value);
                json.WriteEndObject();
                json.WriteStartObject("crop");
                json.WriteNumber("x", r.Crop.X);
                json.WriteNumber("y", r.Crop.Y);
                json.WriteNumber("width", r.Crop.Width);
                json.WriteNumber("height", r.Crop.Height);
                json.WriteEndObject();
                json.WriteNumber("detailSpread", Round(r.DetailSpread, 4));
                if (withNormals)
                    json.WriteNumber("normalEnergyReference", Round(r.NormalEnergyReference, 6));
                json.WriteNumber("strongTexels", r.StrongTexels);
                json.WriteNumber("seamTexels", r.SeamTexels);
                json.WriteNumber("maskTexels", r.MaskTexels);
                json.WriteNumber("areaCm2", Round(AreaCm2(maps[t], r.Mask), 3));
                json.WriteEndObject();
            }
            json.WriteEndArray();

            json.WriteNumber("droppedRegions", detection.DroppedRegions);
            json.WriteStartArray("regions");
            foreach (var region in detection.Regions)
            {
                json.WriteStartObject();
                json.WriteNumber("id", region.Id);
                json.WriteNumber("areaPx", Round(region.AreaPx, 1));
                json.WriteBoolean("crossesSeam", region.CrossesSeam);
                json.WriteNumber("seamLinks", region.SeamLinks);
                json.WriteStartArray("tiles");
                for (var t = 0; t < detection.Tiles.Count; t++)
                {
                    if (region.Boxes[t] is not { } box)
                        continue;
                    json.WriteStartObject();
                    json.WriteString("tile", detection.Tiles[t].Name);
                    json.WriteNumber("texels", region.Texels[t]);
                    json.WriteStartObject("box");
                    json.WriteNumber("x", box.X);
                    json.WriteNumber("y", box.Y);
                    json.WriteNumber("width", box.Width);
                    json.WriteNumber("height", box.Height);
                    json.WriteEndObject();
                    json.WriteEndObject();
                }
                json.WriteEndArray();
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
