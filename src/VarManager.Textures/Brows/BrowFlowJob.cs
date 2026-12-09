using System.Text.Json;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Brows;

/// <summary>
/// "brow-flow": the brow hair flow field (docs/phase2/SPEC.md 9.3). Inputs, as for
/// <c>brow-detect</c>: the figure .dsf, the UV set .dsf, the face diffuse. Runs brow detection
/// (every <c>brow-detect</c> parameter applies), then <see cref="BrowFlow"/>.
/// <para>
/// Flow parameters (see <see cref="BrowFlowOptions"/>): <c>headEnd</c> (0.15), <c>tailStart</c>
/// (0.8), <c>zoneBlend</c> (0.1), <c>headAngleMedial</c> (85), <c>headAngleEnd</c> (60),
/// <c>bodyAngleBelow</c> (25), <c>bodyAngleAbove</c> (−20), <c>tailAngleStart</c> (−5),
/// <c>tailAngleEnd</c> (−10), <c>spineBlendMm</c> (0.5), <c>reachMm</c> (6), <c>detailSigmaPx</c> (4),
/// <c>gradientSigmaPx</c> (1.5), <c>integrationSigmaPx</c> (4), <c>coherenceLow</c> (0.3),
/// <c>coherenceRange</c> (0.4), <c>contrastLow</c> (3, relative to the skin), <c>contrastRange</c> (1.5),
/// <c>skinContrastFloor</c> (0.1), <c>perpendicularFade</c> (30), <c>fidelity</c> (1),
/// <c>measuredFeatherPx</c> (8).
/// </para>
/// <para>
/// Writes <c>face_brow_flow_overlay</c> (<see cref="BrowFlowOverlay"/>, the brow area),
/// <c>face_brow_flow_template</c> (the same with the template only), <c>face_brow_flow</c> (16-bit
/// over the whole tile: R, G = 0.5 + 0.5 · the direction's x, y in texels with y down, B = the
/// measured weight w; undefined texels are 0.5, 0.5, 0; renormalize decoded directions, and treat a
/// length near 0 as undefined) and <c>face_brow_flow.json</c> (parameters
/// and per brow: mean coherence and share of the mask that follows the measured strands).
/// </para>
/// </summary>
public sealed class BrowFlowJob : IJobHandler
{
    public const string TypeName = "brow-flow";

    public string Type => TypeName;

    internal static readonly string[] FlowParameters =
    [
        "headEnd", "tailStart", "zoneBlend", "headAngleMedial", "headAngleEnd", "bodyAngleBelow", "bodyAngleAbove",
        "tailAngleStart", "tailAngleEnd", "spineBlendMm", "reachMm", "detailSigmaPx", "gradientSigmaPx", "integrationSigmaPx",
        "coherenceLow", "coherenceRange", "contrastLow", "contrastRange", "skinContrastFloor", "perpendicularFade", "fidelity", "measuredFeatherPx",
    ];

    public IReadOnlyCollection<string>? ParameterNames { get; } = [.. new BrowDetectJob().ParameterNames!, .. FlowParameters];

    public void Run(JobContext context)
    {
        if (context.Inputs.Count != 3)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf and the face diffuse.");
        BrowDetectionOptions detectionOptions;
        try
        {
            detectionOptions = BrowDetectJob.Options(context.Parameters);
        }
        catch (JobException e)
        {
            throw new JobException($"{TypeName}: {StripPrefix(e.Message)}", e);
        }
        var options = Options(context.Parameters);
        context.Report("Finding the brows");
        var (diffuse, maps, detection) = Detect(context, detectionOptions);

        BrowFlowField field;
        context.Report("Measuring the hair direction");
        try
        {
            field = BrowFlow.Compute(diffuse, maps, detection, options);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        context.Report("Drawing the overlays");
        var files = new Dictionary<string, string>
        {
            ["overlay"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_flow_overlay", BrowFlowOverlay.Render(diffuse, detection, field))),
            ["template"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_flow_template", BrowFlowOverlay.Render(diffuse, detection, field, templateOnly: true))),
            ["flow"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_flow", FlowMap(field), 16)),
        };
        context.Output.Write($"{BrowDetectJob.Tile}_brow_flow", ".json", Record(detection, field, options, files));
    }

    private static string StripPrefix(string message) =>
        message.StartsWith(BrowDetectJob.TypeName + ": ", StringComparison.Ordinal) ? message[(BrowDetectJob.TypeName.Length + 2)..] : message;

    private static string Name(JobOutputFile file) => Path.GetFileName(file.Path);

    /// <summary>The flow parameters from job.json, each checked (NaN, infinity, range).</summary>
    public static BrowFlowOptions Options(JobParameters parameters)
    {
        var d = BrowFlowOptions.Default;
        var options = new BrowFlowOptions
        {
            HeadEnd = (float)parameters.GetDouble("headEnd", d.HeadEnd),
            TailStart = (float)parameters.GetDouble("tailStart", d.TailStart),
            ZoneBlend = (float)parameters.GetDouble("zoneBlend", d.ZoneBlend),
            HeadAngleMedial = (float)parameters.GetDouble("headAngleMedial", d.HeadAngleMedial),
            HeadAngleEnd = (float)parameters.GetDouble("headAngleEnd", d.HeadAngleEnd),
            BodyAngleBelow = (float)parameters.GetDouble("bodyAngleBelow", d.BodyAngleBelow),
            BodyAngleAbove = (float)parameters.GetDouble("bodyAngleAbove", d.BodyAngleAbove),
            TailAngleStart = (float)parameters.GetDouble("tailAngleStart", d.TailAngleStart),
            TailAngleEnd = (float)parameters.GetDouble("tailAngleEnd", d.TailAngleEnd),
            SpineBlendMm = (float)parameters.GetDouble("spineBlendMm", d.SpineBlendMm),
            ReachMm = (float)parameters.GetDouble("reachMm", d.ReachMm),
            DetailSigmaPx = (float)parameters.GetDouble("detailSigmaPx", d.DetailSigmaPx),
            GradientSigmaPx = (float)parameters.GetDouble("gradientSigmaPx", d.GradientSigmaPx),
            IntegrationSigmaPx = (float)parameters.GetDouble("integrationSigmaPx", d.IntegrationSigmaPx),
            CoherenceLow = (float)parameters.GetDouble("coherenceLow", d.CoherenceLow),
            CoherenceRange = (float)parameters.GetDouble("coherenceRange", d.CoherenceRange),
            ContrastLow = (float)parameters.GetDouble("contrastLow", d.ContrastLow),
            ContrastRange = (float)parameters.GetDouble("contrastRange", d.ContrastRange),
            SkinContrastFloor = (float)parameters.GetDouble("skinContrastFloor", d.SkinContrastFloor),
            PerpendicularFade = (float)parameters.GetDouble("perpendicularFade", d.PerpendicularFade),
            Fidelity = (float)parameters.GetDouble("fidelity", d.Fidelity),
            MeasuredFeatherPx = (float)parameters.GetDouble("measuredFeatherPx", d.MeasuredFeatherPx),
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

    /// <summary>Brow detection as <c>brow-detect</c> runs it: search masks, eye margin, detection.</summary>
    private static (PlanarImage Diffuse, UvTileMaps Maps, BrowDetection Detection) Detect(JobContext context, BrowDetectionOptions options)
    {
        MaskRuleSet rules;
        try
        {
            rules = context.Parameters.GetString("rules", null) is { } path
                ? MaskRuleSet.Load(Path.GetFullPath(path, context.BaseFolder))
                : MaskRuleSet.Default;
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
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
        if (!rule.Tiles.Contains(BrowDetectJob.Tile, StringComparer.OrdinalIgnoreCase))
            throw new JobException($"{TypeName}: search mask {searchName} is on the {string.Join(" and ", rule.Tiles)} tile, not {BrowDetectJob.Tile}.");
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        var source = MaskJobInputs.Source(context, TypeName);

        var diffuse = context.Inputs[2].LoadImage().Image;
        if (diffuse.Width != diffuse.Height)
            throw new JobException($"{TypeName}: the face diffuse is {diffuse.Width}x{diffuse.Height}; a tile is square.");
        if (diffuse.Width is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the face diffuse is {diffuse.Width} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");

        var tile = MaskSourceFiles.FigureTile(BrowDetectJob.Tile);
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

        try
        {
            return (diffuse, maps, BrowDetector.Detect(diffuse, maps, left, right, options, exclude));
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    /// <summary>The flow over the whole tile: R, G = 0.5 + 0.5 · direction, B = w; undefined texels 0.5, 0.5, 0.</summary>
    public static PlanarImage FlowMap(BrowFlowField field)
    {
        var n = field.Resolution;
        var image = new PlanarImage(n, n, 3);
        Array.Fill(image[0], 0.5f);
        Array.Fill(image[1], 0.5f);
        for (var row = 0; row < field.Height; row++)
        {
            for (var col = 0; col < field.Width; col++)
            {
                var i = row * field.Width + col;
                if (field.Owner[i] == 0)
                    continue;
                var j = (field.Y + row) * n + field.X + col;
                image[0][j] = 0.5f + 0.5f * field.DirectionX[i];
                image[1][j] = 0.5f + 0.5f * field.DirectionY[i];
                image[2][j] = field.Weight[i];
            }
        }
        return image;
    }

    /// <summary>Per brow: how much of its mask follows the measured strands, and how far the flow turns from the template there.</summary>
    public sealed record BrowFlowStats(int Side, int MaskTexels, float MeanCoherence, float MeasuredShare, float MeanTurnDegrees);

    public static BrowFlowStats Stats(BrowResult brow, BrowFlowField field)
    {
        var n = field.Resolution;
        double coherence = 0, turn = 0;
        int count = 0, measured = 0;
        for (var row = 0; row < field.Height; row++)
        {
            for (var col = 0; col < field.Width; col++)
            {
                var i = row * field.Width + col;
                if (field.Owner[i] != brow.Side || brow.Mask[(field.Y + row) * n + field.X + col] <= 0.5f)
                    continue;
                count++;
                coherence += field.Coherence[i];
                measured += field.Weight[i] >= 0.5f ? 1 : 0;
                var dot = Math.Clamp(field.DirectionX[i] * field.TemplateX[i] + field.DirectionY[i] * field.TemplateY[i], -1f, 1f);
                turn += Math.Acos(dot) * 180 / Math.PI;
            }
        }
        return count == 0
            ? new BrowFlowStats(brow.Side, 0, 0, 0, 0)
            : new BrowFlowStats(brow.Side, count, (float)(coherence / count), measured / (float)count, (float)(turn / count));
    }

    private static byte[] Record(BrowDetection detection, BrowFlowField field, BrowFlowOptions options, Dictionary<string, string> files)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("tile", BrowDetectJob.Tile);
            json.WriteNumber("resolution", detection.Resolution);
            json.WriteString("directions", "unit vectors in texels, x right, y down (row 0 at the top), from a hair's root toward its tip");
            json.WriteString("flowMap", "R, G = 0.5 + 0.5 * direction x, y; B = measured weight w. Renormalize (2R - 1, 2G - 1) after decoding; a length near 0 (0.5, 0.5) means undefined");
            json.WriteStartObject("parameters");
            json.WriteNumber("headEnd", options.HeadEnd);
            json.WriteNumber("tailStart", options.TailStart);
            json.WriteNumber("zoneBlend", options.ZoneBlend);
            json.WriteNumber("headAngleMedial", options.HeadAngleMedial);
            json.WriteNumber("headAngleEnd", options.HeadAngleEnd);
            json.WriteNumber("bodyAngleBelow", options.BodyAngleBelow);
            json.WriteNumber("bodyAngleAbove", options.BodyAngleAbove);
            json.WriteNumber("tailAngleStart", options.TailAngleStart);
            json.WriteNumber("tailAngleEnd", options.TailAngleEnd);
            json.WriteNumber("spineBlendMm", options.SpineBlendMm);
            json.WriteNumber("reachMm", options.ReachMm);
            json.WriteNumber("detailSigmaPx", options.DetailSigmaPx);
            json.WriteNumber("gradientSigmaPx", options.GradientSigmaPx);
            json.WriteNumber("integrationSigmaPx", options.IntegrationSigmaPx);
            json.WriteNumber("coherenceLow", options.CoherenceLow);
            json.WriteNumber("coherenceRange", options.CoherenceRange);
            json.WriteNumber("contrastLow", options.ContrastLow);
            json.WriteNumber("contrastRange", options.ContrastRange);
            json.WriteNumber("skinContrastFloor", options.SkinContrastFloor);
            json.WriteNumber("perpendicularFade", options.PerpendicularFade);
            json.WriteNumber("fidelity", options.Fidelity);
            json.WriteNumber("measuredFeatherPx", options.MeasuredFeatherPx);
            json.WriteEndObject();
            json.WriteNumber("texelMm", Round(detection.TexelMm, 5));
            json.WriteStartArray("region");
            json.WriteNumberValue(field.X);
            json.WriteNumberValue(field.Y);
            json.WriteNumberValue(field.Width);
            json.WriteNumberValue(field.Height);
            json.WriteEndArray();
            json.WriteStartObject("files");
            foreach (var (key, value) in files)
                json.WriteString(key, value);
            json.WriteEndObject();
            json.WriteStartArray("brows");
            foreach (var brow in detection.Brows)
            {
                json.WriteStartObject();
                json.WriteString("side", brow.SideName);
                json.WriteBoolean("found", brow.Found);
                if (!brow.Found)
                {
                    json.WriteString("notFound", brow.NotFound);
                }
                else
                {
                    var stats = Stats(brow, field);
                    json.WriteNumber("skinContrast", Round(field.SkinContrast(brow.Side), 5));
                    json.WriteNumber("maskTexels", stats.MaskTexels);
                    json.WriteNumber("meanCoherence", Round(stats.MeanCoherence, 4));
                    json.WriteNumber("measuredShare", Round(stats.MeasuredShare, 4));
                    json.WriteNumber("meanTurnDegrees", Round(stats.MeanTurnDegrees, 2));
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
