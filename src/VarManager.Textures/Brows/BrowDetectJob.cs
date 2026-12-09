using System.Text.Json;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Brows;

/// <summary>
/// "brow-detect": brow detection on a face diffuse (docs/phase2/SPEC.md 9.1). Inputs: the figure
/// .dsf, the UV set .dsf, the face diffuse (square; its size is the tile resolution). The brow
/// search areas are the region masks <c>&lt;searchMask&gt;_L</c>/<c>_R</c> (default
/// <c>brow_search</c>, SPEC 4.3) generated for the face tile.
/// <para>
/// Parameters: <c>deltaLRef</c> (25), <c>smoothPx</c> (2), <c>threshold</c> (0.15),
/// <c>seedThreshold</c> (0.4), <c>mergeRatio</c> (0.7), <c>stackOverlap</c> (0.5), <c>minShare</c> (0.3),
/// <c>closeRadiusPx</c> (6), <c>baseSigmaMm</c> (6), <c>baseIterations</c> (3),
/// <c>eyeMarginCm</c> (0.6, around the "eye" landmark), <c>controlPoints</c> (8), <c>minAreaMm2</c> (20) (see <see cref="BrowDetectionOptions"/>);
/// <c>rules</c> (a region mask rule file instead of the built-in one), <c>searchMask</c>,
/// <c>cache</c> (a folder for the UV map and mask caches; it doesn't change the result).
/// </para>
/// <para>
/// Writes <c>face_brow_density</c> (D, 16-bit), <c>face_brow_L</c> and <c>face_brow_R</c> (the
/// brow masks), <c>face_brow_overlay</c> (<see cref="BrowOverlay"/>, the brow area only) and
/// <c>face_brow.json</c> (per brow: area, spine control points and samples, medial and lateral
/// ends in texels and on the mesh, or why it wasn't found).
/// </para>
/// </summary>
public sealed class BrowDetectJob : IJobHandler
{
    public const string TypeName = "brow-detect";

    public const string Tile = "face";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["deltaLRef", "smoothPx", "threshold", "seedThreshold", "mergeRatio", "stackOverlap", "minShare", "closeRadiusPx", "baseSigmaMm", "baseIterations", "eyeMarginCm", "controlPoints", "minAreaMm2", "rules", "searchMask", "cache"];

    public void Run(JobContext context)
    {
        if (context.Inputs.Count != 3)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf and the face diffuse.");
        var options = Options(context.Parameters);
        var rules = Rules(context);
        var searchName = context.Parameters.GetString("searchMask", "brow_search")!;
        MaskRule rule;
        try
        {
            rule = rules.Find(searchName, out var side);
            if (!rule.Sided || side != 0)
                throw new JobException($"{TypeName}: search mask {searchName} must be a sided mask (it is used as {searchName}_L and {searchName}_R).");
        }
        catch (KeyNotFoundException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        if (!rule.Tiles.Contains(Tile, StringComparer.OrdinalIgnoreCase))
            throw new JobException($"{TypeName}: search mask {searchName} is on the {string.Join(" and ", rule.Tiles)} tile, not {Tile}.");
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        var source = MaskJobInputs.Source(context, TypeName);

        context.Report("Reading the face diffuse");
        var diffuse = context.Inputs[2].LoadImage().Image;
        if (diffuse.Width != diffuse.Height)
            throw new JobException($"{TypeName}: the face diffuse is {diffuse.Width}x{diffuse.Height}; a tile is square.");
        if (diffuse.Width is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the face diffuse is {diffuse.Width} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");

        var tile = MaskSourceFiles.FigureTile(Tile);
        context.Report("Building the UV maps and brow search masks");
        var maps = MaskJobInputs.Maps(source, tile, diffuse.Width, cacheFolder, TypeName);
        float[] left, right, exclude;
        try
        {
            var generator = new RegionMaskGenerator(source.Geometry, rules);
            if (cacheFolder is not null)
            {
                var cache = new RegionMaskCache(cacheFolder);
                left = cache.GetOrGenerate(source, tile, maps, searchName + "_L", rules)[0];
                right = cache.GetOrGenerate(source, tile, maps, searchName + "_R", rules)[0];
            }
            else
            {
                left = generator.Generate(maps, searchName + "_L")[0];
                right = generator.Generate(maps, searchName + "_R")[0];
            }
            if (!generator.Landmarks.IsSided("eye"))
                throw new JobException($"{TypeName}: the mask rules have no sided \"eye\" landmark, which brow detection keeps clear of.");
            exclude = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1), options.EyeMarginCm,
                left.Zip(right, Math.Max).ToArray());
        }
        catch (Daz.DsfFormatException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        BrowDetection detection;
        context.Report("Finding the brows");
        try
        {
            detection = BrowDetector.Detect(diffuse, maps, left, right, options, exclude);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        context.Report("Drawing the overlay");
        var n = detection.Resolution;
        var files = new Dictionary<string, string>
        {
            ["density"] = Name(context.Output.WritePng($"{Tile}_brow_density", PlanarImage.FromPlanes(n, n, detection.Density), 16)),
            ["L"] = Name(context.Output.WritePng($"{Tile}_brow_L", PlanarImage.FromPlanes(n, n, detection.Left.Mask))),
            ["R"] = Name(context.Output.WritePng($"{Tile}_brow_R", PlanarImage.FromPlanes(n, n, detection.Right.Mask))),
            ["overlay"] = Name(context.Output.WritePng($"{Tile}_brow_overlay", BrowOverlay.Render(diffuse, detection))),
        };
        context.Output.Write($"{Tile}_brow", ".json", Record(context, detection, rules, searchName, options, files));
    }

    private static string Name(JobOutputFile file) => Path.GetFileName(file.Path);

    /// <summary>The detection parameters from job.json, each checked (NaN, infinity, range).</summary>
    public static BrowDetectionOptions Options(JobParameters parameters)
    {
        var d = BrowDetectionOptions.Default;
        var options = new BrowDetectionOptions
        {
            DeltaLRef = (float)parameters.GetDouble("deltaLRef", d.DeltaLRef),
            SmoothPx = (float)parameters.GetDouble("smoothPx", d.SmoothPx),
            Threshold = (float)parameters.GetDouble("threshold", d.Threshold),
            SeedThreshold = (float)parameters.GetDouble("seedThreshold", d.SeedThreshold),
            MergeRatio = (float)parameters.GetDouble("mergeRatio", d.MergeRatio),
            MinShare = (float)parameters.GetDouble("minShare", d.MinShare),
            StackOverlap = (float)parameters.GetDouble("stackOverlap", d.StackOverlap),
            EyeMarginCm = (float)parameters.GetDouble("eyeMarginCm", d.EyeMarginCm),
            CloseRadiusPx = (float)parameters.GetDouble("closeRadiusPx", d.CloseRadiusPx),
            BaseSigmaMm = (float)parameters.GetDouble("baseSigmaMm", d.BaseSigmaMm),
            BaseIterations = parameters.GetInt("baseIterations", d.BaseIterations),
            ControlPoints = parameters.GetInt("controlPoints", d.ControlPoints),
            MinAreaMm2 = (float)parameters.GetDouble("minAreaMm2", d.MinAreaMm2),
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

    private static byte[] Record(JobContext context, BrowDetection detection, MaskRuleSet rules, string searchName, BrowDetectionOptions options,
        Dictionary<string, string> files)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("tile", Tile);
            json.WriteNumber("resolution", detection.Resolution);
            json.WriteString("coordinates", "texels: texel (x, y) is at (x, y), row 0 at the top; positions in cm on the figure mesh; L is the figure's left (+x)");
            json.WriteStartObject("rules");
            json.WriteString("file", context.Parameters.GetString("rules", null) is { } path ? Path.GetFullPath(path, context.BaseFolder) : "built-in region-masks.json");
            json.WriteString("sha256", rules.Hash);
            json.WriteString("searchMask", searchName);
            json.WriteEndObject();
            json.WriteStartObject("parameters");
            json.WriteNumber("deltaLRef", options.DeltaLRef);
            json.WriteNumber("smoothPx", options.SmoothPx);
            json.WriteNumber("threshold", options.Threshold);
            json.WriteNumber("seedThreshold", options.SeedThreshold);
            json.WriteNumber("mergeRatio", options.MergeRatio);
            json.WriteNumber("stackOverlap", options.StackOverlap);
            json.WriteNumber("minShare", options.MinShare);
            json.WriteNumber("eyeMarginCm", options.EyeMarginCm);
            json.WriteNumber("closeRadiusPx", options.CloseRadiusPx);
            json.WriteNumber("baseSigmaMm", options.BaseSigmaMm);
            json.WriteNumber("baseIterations", options.BaseIterations);
            json.WriteNumber("controlPoints", options.ControlPoints);
            json.WriteNumber("minAreaMm2", options.MinAreaMm2);
            json.WriteEndObject();
            json.WriteNumber("texelMm", Round(detection.TexelMm, 5));
            json.WriteStartObject("files");
            foreach (var (key, value) in files)
                json.WriteString(key, value);
            json.WriteEndObject();
            json.WriteStartArray("brows");
            foreach (var brow in detection.Brows)
                WriteBrow(json, brow);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static void WriteBrow(Utf8JsonWriter json, BrowResult brow)
    {
        json.WriteStartObject();
        json.WriteString("side", brow.SideName);
        json.WriteBoolean("found", brow.Found);
        if (brow.Spine is not { } spine)
        {
            json.WriteString("notFound", brow.NotFound);
            json.WriteEndObject();
            return;
        }
        json.WriteNumber("areaTexels", brow.AreaTexels);
        json.WriteNumber("areaMm2", Round(brow.AreaMm2, 2));
        json.WriteNumber("lengthPx", Round(spine.LengthPx, 2));
        json.WriteNumber("lengthMm", Round(spine.LengthMm, 2));
        WritePoint(json, "medial", spine.Medial);
        WritePoint(json, "lateral", spine.Lateral);
        json.WriteStartArray("controlPoints");
        foreach (var point in spine.ControlPoints)
        {
            json.WriteStartObject();
            WritePointFields(json, point);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteStartArray("samples");
        const int every = (BrowSpine.SampleCount - 1) / 32;
        for (var j = 0; j < BrowSpine.SampleCount; j += every)
        {
            json.WriteStartObject();
            json.WriteNumber("t", Round(j / (double)(BrowSpine.SampleCount - 1), 5));
            json.WriteNumber("x", Round(spine.SampleX[j], 3));
            json.WriteNumber("y", Round(spine.SampleY[j], 3));
            json.WriteNumber("tangentX", Round(spine.TangentX[j], 5));
            json.WriteNumber("tangentY", Round(spine.TangentY[j], 5));
            json.WriteNumber("upX", Round(spine.UpX[j], 5));
            json.WriteNumber("upY", Round(spine.UpY[j], 5));
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WritePoint(Utf8JsonWriter json, string name, BrowSpinePoint point)
    {
        json.WriteStartObject(name);
        WritePointFields(json, point);
        json.WriteEndObject();
    }

    private static void WritePointFields(Utf8JsonWriter json, BrowSpinePoint point)
    {
        json.WriteNumber("t", Round(point.T, 5));
        json.WriteNumber("x", Round(point.X, 3));
        json.WriteNumber("y", Round(point.Y, 3));
        json.WriteStartArray("position");
        json.WriteNumberValue(Round(point.Position.X, 4));
        json.WriteNumberValue(Round(point.Position.Y, 4));
        json.WriteNumberValue(Round(point.Position.Z, 4));
        json.WriteEndArray();
    }

    private static double Round(double value, int digits) =>
        double.IsFinite(value) ? Math.Round(value, digits, MidpointRounding.ToEven) : 0;
}
