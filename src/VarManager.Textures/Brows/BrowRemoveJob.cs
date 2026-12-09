using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Brows;

/// <summary>
/// "brow-remove": brow removal on a face tile (docs/phase2/SPEC.md 9.2). Finds the brows on the
/// face diffuse as <c>brow-detect</c> does (SPEC 9.1, the same parameters), grows their masks by
/// <c>editDilatePx</c> and fills the normal map with <see cref="BrowRemoval"/>, base policy keep:
/// the brow ridge stays, the strand relief is replaced by forehead and brow-bone skin.
/// </summary>
/// <remarks>
/// Inputs: the figure .dsf, the UV set .dsf, then the face images in the order <c>roles</c> names
/// them (default <c>diffuse,normal</c>; <c>specular</c> and <c>gloss</c> may follow). All images are
/// square and the same size, the tile resolution.
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>mode</c>: <c>removeOnly</c> (the default, SPEC 9.2's "remove only": no strands are
/// generated) or <c>generate</c> (SPEC 9.4 steps 1–5: after the removal, new strands are drawn
/// along the brow flow field of SPEC 9.3 with <see cref="BrowStrands"/> and their slopes added to the
/// cleaned normal, only inside the edit mask). Every <c>brow-flow</c> parameter applies to the flow;
/// the strands take <c>density</c>, <c>densityGamma</c>, <c>rootFeatherPx</c>, <c>rootFeatherDensity</c>,
/// <c>poissonSpacing</c>, <c>lengthMinMm</c>, <c>lengthMaxMm</c>, <c>stepPx</c>, <c>angleJitter</c>,
/// <c>bend</c>, <c>widthMm</c>, <c>minWidthPx</c>, <c>tipTaper</c>, <c>heightMin</c>, <c>heightMax</c>,
/// <c>strength</c>, <c>supersample</c> and <c>downsample</c> (<see cref="BrowStrandOptions"/>); the job's seed places them.
/// Two optional layers, both off (0) by default (SPEC 9.4 steps 6–7, <see cref="BrowStrandLayers"/>):
/// <c>diffuseDetail</c> (0 .. 1, with <c>diffuseDetailSigmaPx</c> and <c>diffuseDetailRefL</c>) mixes
/// height from the painted hairs into the strands, weighted by the flow's w; <c>diffuseDarken</c>
/// (L*) darkens the diffuse under the relief's coverage (the strands', mixed like the height with the detail on) and writes it as <c>&lt;diffuse&gt;_brows</c>
/// (from the cleaned diffuse with <c>removeDiffuse</c>, whose <c>_nobrow</c> is then written only with
/// <c>debug</c>). The specular and gloss maps are not darkened.</item>
/// <item><c>removeDiffuse</c>: false (default); true also removes the brow from the diffuse, and
/// from the specular and gloss maps if given, base policy replace, with the same correspondence.</item>
/// <item><c>editDilatePx</c>: growth of the brow mask into the edit mask, px × s (default 12).</item>
/// <item><c>eyeDonorMarginCm</c>: texels within this distance of an eye opening never donate
/// (lashes, lid make-up; default 1.0 cm). Stray dark texels the detector saw outside the masks
/// (D above its threshold) never donate either.</item>
/// <item><c>normalPolicy</c>: <c>keep</c> (default, SPEC 9.2); <c>replace</c> only for comparison.</item>
/// <item><c>normalConvention</c>: <c>directx</c> (default, VaM) or <c>opengl</c>.</item>
/// <item>The fill: <c>dilate</c>, <c>feather</c>, <c>padding</c>, <c>patchSize</c>, <c>donorRadius</c>,
/// <c>emIterations</c>, <c>searchIterations</c>, <c>coarsestSize</c>, <c>baseSigma</c>, <c>shapeSigma</c>,
/// <c>tolerance</c>, <c>maxAngle</c>, <c>rotateNormals</c>, <c>baseCorrection</c>, as for <c>cleanup-fill</c>.</item>
/// <item>The detection: every <c>brow-detect</c> parameter (<c>threshold</c>, <c>baseSigmaMm</c>, …,
/// <c>rules</c>, <c>searchMask</c>, <c>cache</c>).</item>
/// <item><c>debug</c>: true also writes the brow masks and the fill's blend weight.</item>
/// </list>
/// Writes <c>&lt;normal&gt;_nobrow</c> (and <c>&lt;diffuse&gt;_nobrow</c>, … with the diffuse option)
/// at the input's bit depth, <c>face_brow_edit</c> (the edit mask: every texel the job may change,
/// the fill's footprint, which is the brow mask grown by <c>editDilatePx</c>, then by the fill's own
/// <c>dilate</c>, plus the gutter re-padded round it) and <c>face_brow_remove.json</c>.
/// With <c>generate</c> the normal map is <c>&lt;normal&gt;_brows</c> instead (the cleaned one only
/// with <c>debug</c>, which also writes the strand height, 16-bit, as <c>face_brow_strands</c>).
/// The job's <c>seed</c> drives the fill; same job and seed, same bytes.
/// </remarks>
public sealed class BrowRemoveJob : IJobHandler
{
    public const string TypeName = "brow-remove";

    public const string RemoveOnly = "removeOnly";

    public const string Generate = "generate";

    public const float DefaultEyeDonorMarginCm = 1.0f;

    private static readonly string[] FillParameters =
    [
        "dilate", "feather", "padding", "patchSize", "donorRadius", "emIterations", "searchIterations", "coarsestSize",
        "baseSigma", "shapeSigma", "tolerance", "maxAngle", "rotateNormals", "baseCorrection",
    ];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
    [
        .. new BrowDetectJob().ParameterNames!,
        .. FillParameters,
        .. BrowFlowJob.FlowParameters,
        .. StrandParameters,
        "roles", "mode", "removeDiffuse", "editDilatePx", "eyeDonorMarginCm", "normalPolicy", "normalConvention", "debug",
    ];

    private static readonly string[] StrandParameters =
    [
        "density", "densityGamma", "rootFeatherPx", "rootFeatherDensity", "poissonSpacing", "lengthMinMm", "lengthMaxMm", "stepPx",
        "angleJitter", "bend", "widthMm", "minWidthPx", "tipTaper", "heightMin", "heightMax", "strength", "supersample", "downsample",
        "diffuseDetail", "diffuseDetailSigmaPx", "diffuseDetailRefL", "diffuseDarken",
    ];

    /// <summary>The strand parameters from job.json, each checked (NaN, infinity, range).</summary>
    public static BrowStrandOptions StrandOptions(JobParameters parameters)
    {
        var d = BrowStrandOptions.Default;
        var options = new BrowStrandOptions
        {
            Density = (float)parameters.GetDouble("density", d.Density),
            DensityGamma = (float)parameters.GetDouble("densityGamma", d.DensityGamma),
            RootFeatherPx = (float)parameters.GetDouble("rootFeatherPx", d.RootFeatherPx),
            RootFeatherDensity = (float)parameters.GetDouble("rootFeatherDensity", d.RootFeatherDensity),
            PoissonSpacing = (float)parameters.GetDouble("poissonSpacing", d.PoissonSpacing),
            LengthMinMm = (float)parameters.GetDouble("lengthMinMm", d.LengthMinMm),
            LengthMaxMm = (float)parameters.GetDouble("lengthMaxMm", d.LengthMaxMm),
            StepPx = (float)parameters.GetDouble("stepPx", d.StepPx),
            AngleJitter = (float)parameters.GetDouble("angleJitter", d.AngleJitter),
            Bend = (float)parameters.GetDouble("bend", d.Bend),
            WidthMm = (float)parameters.GetDouble("widthMm", d.WidthMm),
            MinWidthPx = (float)parameters.GetDouble("minWidthPx", d.MinWidthPx),
            TipTaper = (float)parameters.GetDouble("tipTaper", d.TipTaper),
            HeightMin = (float)parameters.GetDouble("heightMin", d.HeightMin),
            HeightMax = (float)parameters.GetDouble("heightMax", d.HeightMax),
            Strength = (float)parameters.GetDouble("strength", d.Strength),
            Supersample = parameters.GetInt("supersample", d.Supersample),
            Downsample = (parameters.GetString("downsample", d.Downsample) ?? d.Downsample).ToLowerInvariant(),
            DiffuseDetail = (float)parameters.GetDouble("diffuseDetail", d.DiffuseDetail),
            DiffuseDetailSigmaPx = (float)parameters.GetDouble("diffuseDetailSigmaPx", d.DiffuseDetailSigmaPx),
            DiffuseDetailRefL = (float)parameters.GetDouble("diffuseDetailRefL", d.DiffuseDetailRefL),
            DiffuseDarken = (float)parameters.GetDouble("diffuseDarken", d.DiffuseDarken),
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

    public void Run(JobContext context)
    {
        try
        {
            RunChecked(context);
        }
        catch (Daz.DsfFormatException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    private static void RunChecked(JobContext context)
    {
        var p = context.Parameters;
        var mode = p.GetString("mode", RemoveOnly) ?? RemoveOnly;
        var generate = string.Equals(mode, Generate, StringComparison.OrdinalIgnoreCase);
        if (!generate && !string.Equals(mode, RemoveOnly, StringComparison.OrdinalIgnoreCase))
            throw new JobException($"{TypeName}: mode is \"{RemoveOnly}\" or \"{Generate}\", not \"{mode}\".");
        BrowFlowOptions? flowOptions = null;
        BrowStrandOptions? strandOptions = null;
        if (generate)
        {
            try
            {
                flowOptions = BrowFlowJob.Options(p);
            }
            catch (JobException e)
            {
                var message = e.Message.StartsWith(BrowFlowJob.TypeName + ": ", StringComparison.Ordinal) ? e.Message[(BrowFlowJob.TypeName.Length + 2)..] : e.Message;
                throw new JobException($"{TypeName}: {message}", e);
            }
            strandOptions = StrandOptions(p);
        }

        if (context.Inputs.Count < 4)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf, then the face images (diffuse and normal; see \"roles\").");
        var images = context.Inputs.Skip(2).ToList();
        var roles = (p.GetString("roles", "diffuse,normal") ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(r => r.ToLowerInvariant()).ToArray();
        if (roles.Length != images.Count)
            throw new JobException($"{TypeName}: \"roles\" names {roles.Length} roles for {images.Count} image inputs; give one per image, in order.");
        string[] known = ["diffuse", "normal", "specular", "gloss"];
        if (roles.FirstOrDefault(r => !known.Contains(r)) is { } unknown)
            throw new JobException($"{TypeName}: \"{unknown}\" isn't a role; roles are {string.Join(", ", known)}.");
        foreach (var role in known)
        {
            if (roles.Count(r => r == role) > 1)
                throw new JobException($"{TypeName}: only one input may be the {role}.");
        }
        if (!roles.Contains("diffuse") || !roles.Contains("normal"))
            throw new JobException($"{TypeName}: give the face diffuse (the brows are found on it) and the face normal map.");

        var removeDiffuse = p.GetBool("removeDiffuse", false);
        if (!removeDiffuse && (roles.Contains("specular") || roles.Contains("gloss")))
            throw new JobException($"{TypeName}: the specular and gloss maps are edited with the diffuse; set removeDiffuse to true, or leave them out.");
        var convention = (p.GetString("normalConvention", NormalDefaults.VaMName) ?? NormalDefaults.VaMName).ToLowerInvariant() switch
        {
            "opengl" => NormalConvention.OpenGL,
            "directx" => NormalConvention.DirectX,
            var other => throw new JobException($"{TypeName}: normalConvention is opengl or directx, not \"{other}\"."),
        };
        var normalPolicy = (p.GetString("normalPolicy", "keep") ?? "keep").ToLowerInvariant() switch
        {
            "keep" => BasePolicy.Keep,
            "replace" => BasePolicy.Replace,
            var other => throw new JobException($"{TypeName}: normalPolicy is keep or replace, not \"{other}\"."),
        };
        var editDilate = p.GetDouble("editDilatePx", BrowRemovalOptions.DefaultEditDilatePx);
        if (!double.IsFinite(editDilate) || editDilate < 0 || editDilate > BrowRemovalOptions.MaxEditDilatePx)
            throw new JobException($"{TypeName}: editDilatePx is 0 to {BrowRemovalOptions.MaxEditDilatePx}, not {editDilate}.");
        var eyeMargin = p.GetDouble("eyeDonorMarginCm", DefaultEyeDonorMarginCm);
        if (!double.IsFinite(eyeMargin) || eyeMargin < 0 || eyeMargin > 10)
            throw new JobException($"{TypeName}: eyeDonorMarginCm is 0 to 10 cm, not {eyeMargin}.");
        var maxAngle = p.GetDouble("maxAngle", DonorConstraints.DefaultMaxAngleDegrees);
        if (!double.IsFinite(maxAngle) || maxAngle is < 0 or > 180)
            throw new JobException($"{TypeName}: maxAngle is 0 to 180 degrees, not {maxAngle}.");
        var donorRadius = p.GetDouble("donorRadius", 0);
        if (!double.IsFinite(donorRadius) || donorRadius < 0 || donorRadius > 1e6)
            throw new JobException($"{TypeName}: donorRadius is 0 (10% of the width) or a positive number of texels, not {donorRadius}.");
        var detectionOptions = BrowDetectJob.Options(p);
        var fillOptions = CleanupFillJob.Options(context, TypeName);
        var debug = p.GetBool("debug", false);

        // The images: all square, one size (the tile resolution).
        context.Report("Reading the face maps");
        var loaded = images.Select(i => i.LoadImage()).ToList();
        var first = loaded[0].Image;
        for (var k = 0; k < loaded.Count; k++)
        {
            var image = loaded[k].Image;
            if (!image.SameSize(first))
                throw new JobException($"{TypeName}: \"{images[k].Source}\" is {image.Width}×{image.Height}; \"{images[0].Source}\" is {first.Width}×{first.Height}. The maps of one tile are the same size.");
        }
        if (first.Width != first.Height)
            throw new JobException($"{TypeName}: the face maps are {first.Width}×{first.Height}; a tile is square.");
        if (first.Width is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the face maps are {first.Width} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");
        int Index(string role) => Array.IndexOf(roles, role);
        PlanarImage? Image(string role) => Index(role) is var k and >= 0 ? loaded[k].Image : null;
        var diffuse = Image("diffuse")!;
        var normal = Image("normal")!;
        if (normal.Channels < 3)
            throw new JobException($"{TypeName}: the normal map has {normal.Channels} channels; it needs R, G and B.");

        // Detection, as brow-detect.
        context.Report("Finding the brows");
        var setup = Detect(context, diffuse, detectionOptions);
        var detection = setup.Detection;
        var maps = setup.Maps;
        var n = detection.Resolution;
        var found = detection.Brows.Where(b => b.Found).ToList();
        if (found.Count == 0)
            throw new JobException($"{TypeName}: no brow found: {string.Join("; ", detection.Brows.Select(b => $"{b.SideName}: {b.NotFound}"))}. Nothing written.");
        var browMask = new float[n * n];
        foreach (var brow in found)
        {
            for (var i = 0; i < browMask.Length; i++)
                browMask[i] = Math.Max(browMask[i], brow.Mask[i]);
        }

        // Donors: never the eye surroundings, never stray brow texels the detector saw.
        var islands = maps.Island;
        var radius = (float)editDilate * n / BrowDetectionOptions.ReferenceResolution;
        var edit = BrowRemoval.EditMask(browMask, n, n, islands, radius);
        var reach = (donorRadius > 0 ? donorRadius : DonorConstraints.DefaultRadiusFraction * n) + 2;
        var exclusion = DonorExclusion(maps, setup.Generator, edit, detection, detectionOptions.Threshold, (float)eyeMargin, (float)reach);
        var constraints = new DonorConstraints
        {
            Islands = islands,
            Exclusion = exclusion,
            DonorRadius = (float)donorRadius,
            Frame = maps.FrameMap(),
            MaxAngleDegrees = (float)maxAngle,
        };
        var options = new BrowRemovalOptions
        {
            EditDilatePx = (float)editDilate,
            RemoveDiffuse = removeDiffuse,
            NormalPolicy = normalPolicy,
            Fill = fillOptions,
        };
        var removalMaps = new BrowRemovalMaps
        {
            Normal = normal,
            Convention = convention,
            Diffuse = diffuse,
            Specular = removeDiffuse ? Image("specular") : null,
            Gloss = removeDiffuse ? Image("gloss") : null,
        };

        BrowRemovalResult result;
        context.Report("Filling the brows");
        try
        {
            result = BrowRemoval.Remove(removalMaps, browMask, constraints, options);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        var fill = result.Fill;
        if (!fill.BaseConverged)
            throw new JobException($"{TypeName}: the base layer's solve stopped at residual {fill.BaseStats.RelativeResidual:g3}, above the tolerance; nothing written.");
        var match = fill.Match;
        if (match.Check.Violations > 0)
            throw new JobException($"{TypeName}: {match.Check.Violations} texels got a donor that breaks a donor rule; nothing written.");
        if (match.Unfilled == match.Targets)
            throw new JobException($"{TypeName}: none of the {match.Targets} brow texels has a texel that may donate to it (check donorRadius, maxAngle and eyeDonorMarginCm); nothing written.");

        // Checks straight from the inputs, independent of the donor rules' own bookkeeping.
        var donor = match.Correspondence.Donor;
        var donorsExcluded = 0;
        for (var i = 0; i < donor.Length; i++)
        {
            if (donor[i] >= 0 && (exclusion[donor[i]] > 0.5f || edit[donor[i]] > 0.5f))
                donorsExcluded++;
        }
        if (donorsExcluded > 0)
            throw new JobException($"{TypeName}: {donorsExcluded} texels took their content from the brows, the eye surroundings or stray brow texels; nothing written.");

        // Strand generation (SPEC 9.4 steps 1-5): the flow field, the strands inside the edit mask,
        // their slopes added to the cleaned normal.
        // Optional (SPEC 9.4 steps 6-7, both off by default): height from the painted hairs where the
        // flow read them, and the diffuse darkened under the strands' coverage.
        BrowStrandResult? strands = null;
        PlanarImage? generated = null;
        PlanarImage? darkened = null;
        if (generate)
        {
            try
            {
                context.Report("Measuring the hair direction");
                var field = BrowFlow.Compute(diffuse, maps, detection, flowOptions);
                context.Report("Growing the hairs");
                strands = BrowStrands.Render(detection, field, result.EditMask, context.Seed, strandOptions);
                if (strandOptions!.DiffuseDetail > 0)
                    strands = BrowStrandLayers.MixDiffuseDetail(strands, diffuse, field, result.EditMask, strandOptions, maps);
                generated = BrowStrands.Apply(result.Normal, convention, strands, strandOptions.Strength, result.EditMask);
                if (strandOptions.DiffuseDarken > 0)
                    darkened = BrowStrandLayers.Darken(result.Diffuse ?? diffuse, strands, strandOptions.DiffuseDarken, result.EditMask);
            }
            catch (ArgumentException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            if (strands.Strands.Count == 0)
                throw new JobException($"{TypeName}: no strand could be drawn (the flow field or the edit mask leaves no room for a root); nothing written.");
        }

        string Name(JobOutputFile file) => Path.GetFileName(file.Path);
        var normalName = images[Index("normal")].Name;
        var normalDepth = loaded[Index("normal")].BitDepth;
        var files = new JsonObject
        {
            ["normal"] = Name(generated is not null
                ? context.Output.WritePng(normalName + "_brows", generated, normalDepth)
                : context.Output.WritePng(normalName + "_nobrow", result.Normal, normalDepth)),
        };
        if (generated is not null && debug)
        {
            files["normalNoBrow"] = Name(context.Output.WritePng(normalName + "_nobrow", result.Normal, normalDepth));
            var top = strands!.Height.Length == 0 ? 0f : strands.Height.Max();
            var shown = new float[n * n];
            var (rx, ry, rw, rh) = strands.Region;
            for (var row = 0; row < rh; row++)
            {
                for (var col = 0; col < rw; col++)
                    shown[(ry + row) * n + rx + col] = top > 0 ? strands.Height[row * rw + col] / top : 0f;
            }
            files["strandHeight"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_strands", PlanarImage.FromPlanes(n, n, shown), 16));
        }
        if (darkened is not null)
        {
            // The strand layer: the (cleaned, with removeDiffuse) diffuse darkened under the strands.
            files["diffuse"] = Name(context.Output.WritePng(images[Index("diffuse")].Name + "_brows", darkened, loaded[Index("diffuse")].BitDepth));
            if (result.Diffuse is not null && debug)
                files["diffuseNoBrow"] = Name(context.Output.WritePng(images[Index("diffuse")].Name + "_nobrow", result.Diffuse, loaded[Index("diffuse")].BitDepth));
        }
        foreach (var (role, image) in new[] { ("diffuse", darkened is null ? result.Diffuse : null), ("specular", result.Specular), ("gloss", result.Gloss) })
        {
            if (image is not null)
                files[role] = Name(context.Output.WritePng(images[Index(role)].Name + "_nobrow", image, loaded[Index(role)].BitDepth));
        }
        // The edit mask written out is the fill's footprint: every texel that may differ from the input.
        files["edit"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_edit", PlanarImage.FromPlanes(n, n, fill.Footprint)));
        if (debug)
        {
            foreach (var brow in detection.Brows)
                files["brow" + brow.SideName] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_{brow.SideName}", PlanarImage.FromPlanes(n, n, brow.Mask)));
            files["alpha"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_alpha", PlanarImage.FromPlanes(n, n, fill.Alpha)));
            files["donorExclusion"] = Name(context.Output.WritePng($"{BrowDetectJob.Tile}_brow_donor-exclusion", PlanarImage.FromPlanes(n, n, exclusion)));
        }

        var report = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["tile"] = BrowDetectJob.Tile,
            ["resolution"] = n,
            ["mode"] = generate ? Generate : RemoveOnly,
            ["removeDiffuse"] = removeDiffuse,
            ["normalPolicy"] = normalPolicy.ToString().ToLowerInvariant(),
            ["normalConvention"] = convention == NormalConvention.DirectX ? "directx" : "opengl",
            ["brows"] = new JsonArray(detection.Brows.Select(b => (JsonNode)(b.Found
                ? new JsonObject { ["side"] = b.SideName, ["found"] = true, ["areaMm2"] = Math.Round(b.AreaMm2, 2), ["areaTexels"] = b.AreaTexels }
                : new JsonObject { ["side"] = b.SideName, ["found"] = false, ["notFound"] = b.NotFound })).ToArray()),
            ["editDilatePx"] = editDilate,
            ["editDilate"] = Math.Round(result.EditDilate, 3),
            ["editTexels"] = fill.Footprint.Count(v => v > 0),
            ["browGrownTexels"] = result.EditTexels,
            ["eyeDonorMarginCm"] = eyeMargin,
            ["targets"] = match.Targets,
            ["filled"] = match.Targets - match.Unfilled,
            ["unfilled"] = match.Unfilled,
            ["violations"] = match.Check.Violations,
            ["donorsExcluded"] = donorsExcluded,
            ["maxAngle"] = maxAngle,
            ["normalBaseShift"] = fill.NormalBaseShiftDegrees is { } shift ? Math.Round(shift, 4) : null,
            ["dilate"] = fill.Dilate,
            ["feather"] = fill.Feather,
            ["padding"] = fill.PadRadius,
            ["paddedTexels"] = fill.PaddedTexels,
            ["shapeSigma"] = fill.ShapeSigma,
            ["baseSigma"] = fill.BaseSigma,
            ["patchSize"] = match.PatchSize,
            ["donorRadius"] = match.DonorRadius,
            ["files"] = files,
        };
        if (strands is not null)
            report["strands"] = StrandRecord(strands, strandOptions!, flowOptions!, context.Seed);
        context.Output.Write($"{BrowDetectJob.Tile}_brow_remove", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
    }

    /// <summary>The strand part of the report: the parameters, the seed and per brow what was drawn.</summary>
    private static JsonObject StrandRecord(BrowStrandResult strands, BrowStrandOptions o, BrowFlowOptions flow, int seed)
    {
        static double R(double v, int digits) => double.IsFinite(v) ? Math.Round(v, digits, MidpointRounding.ToEven) : 0;
        var perBrow = new JsonArray();
        foreach (var side in strands.Requested.Keys.Order())
        {
            var mine = strands.Strands.Where(s => s.Side == side).ToList();
            perBrow.Add(new JsonObject
            {
                ["side"] = side > 0 ? "L" : "R",
                ["requested"] = strands.Requested[side],
                ["drawn"] = mine.Count,
                ["clipped"] = mine.Count(s => s.Clipped),
                ["meanLengthMm"] = mine.Count == 0 ? 0 : R(mine.Average(s => s.LengthPx) * strands.TexelMm, 3),
                ["meanTargetLengthMm"] = mine.Count == 0 ? 0 : R(mine.Average(s => s.TargetLengthPx) * strands.TexelMm, 3),
            });
        }
        return new JsonObject
        {
            ["seed"] = seed,
            ["texelMm"] = R(strands.TexelMm, 5),
            ["widthPx"] = strands.Strands.Count == 0 ? 0 : R(strands.Strands[0].WidthPx, 4),
            ["region"] = new JsonArray(strands.Region.X, strands.Region.Y, strands.Region.Width, strands.Region.Height),
            ["parameters"] = new JsonObject
            {
                ["density"] = o.Density, ["densityGamma"] = o.DensityGamma, ["rootFeatherPx"] = o.RootFeatherPx,
                ["rootFeatherDensity"] = o.RootFeatherDensity, ["poissonSpacing"] = o.PoissonSpacing, ["lengthMinMm"] = o.LengthMinMm,
                ["lengthMaxMm"] = o.LengthMaxMm, ["stepPx"] = o.StepPx, ["angleJitter"] = o.AngleJitter, ["bend"] = o.Bend,
                ["widthMm"] = o.WidthMm, ["minWidthPx"] = o.MinWidthPx, ["tipTaper"] = o.TipTaper, ["heightMin"] = o.HeightMin,
                ["heightMax"] = o.HeightMax, ["strength"] = o.Strength, ["supersample"] = o.Supersample, ["downsample"] = o.Downsample, ["fidelity"] = flow.Fidelity,
                ["diffuseDetail"] = o.DiffuseDetail, ["diffuseDetailSigmaPx"] = o.DiffuseDetailSigmaPx, ["diffuseDetailRefL"] = o.DiffuseDetailRefL,
                ["diffuseDarken"] = o.DiffuseDarken,
            },
            ["brows"] = perBrow,
        };
    }

    private sealed record DetectSetup(BrowDetection Detection, UvTileMaps Maps, RegionMaskGenerator Generator);

    /// <summary>Brow detection as <see cref="BrowDetectJob"/> runs it: search masks, eye margin, detector.</summary>
    private static DetectSetup Detect(JobContext context, PlanarImage diffuse, BrowDetectionOptions options)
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
        try
        {
            var rule = rules.Find(searchName, out var side);
            if (!rule.Sided || side != 0)
                throw new JobException($"{TypeName}: search mask {searchName} must be a sided mask (it is used as {searchName}_L and {searchName}_R).");
            if (!rule.Tiles.Contains(BrowDetectJob.Tile, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"{TypeName}: search mask {searchName} is on the {string.Join(" and ", rule.Tiles)} tile, not {BrowDetectJob.Tile}.");
        }
        catch (KeyNotFoundException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        string? cacheFolder;
        try
        {
            cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");
        }
        catch (InvalidOperationException e)
        {
            throw new JobRefusedException($"{TypeName}: {e.Message}");
        }
        var source = MaskJobInputs.Source(context, TypeName);
        var tile = MaskSourceFiles.FigureTile(BrowDetectJob.Tile);
        UvTileMaps maps;
        try
        {
            maps = MaskJobInputs.Maps(source, tile, diffuse.Width, cacheFolder, TypeName);
        }
        catch (InvalidOperationException e)
        {
            // The UV cache refuses a folder that overlaps the DAZ library (texture rule 1).
            throw new JobRefusedException($"{TypeName}: {e.Message}");
        }
        try
        {
            var generator = new RegionMaskGenerator(source.Geometry, rules);
            float[] left, right;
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
            var exclude = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1), options.EyeMarginCm,
                left.Zip(right, Math.Max).ToArray());
            return new DetectSetup(BrowDetector.Detect(diffuse, maps, left, right, options, exclude), maps, generator);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    /// <summary>
    /// Texels that never donate: within <paramref name="eyeMarginCm"/> of an eye opening (lashes,
    /// lid make-up) and the dark texels the detector saw outside the edit (stray brow hairs, D above
    /// its threshold). Only texels within <paramref name="reach"/> of the edit are measured.
    /// </summary>
    private static float[] DonorExclusion(UvTileMaps maps, RegionMaskGenerator generator, float[] edit, BrowDetection detection, float threshold,
        float eyeMarginCm, float reach)
    {
        var n = maps.Resolution;
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        for (var i = 0; i < edit.Length; i++)
        {
            if (edit[i] <= 0)
                continue;
            int x = i % n, y = i / n;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }
        var r = (int)MathF.Ceiling(reach);
        var near = new float[edit.Length];
        for (var y = Math.Max(0, y0 - r); y <= Math.Min(n - 1, y1 + r); y++)
        {
            for (var x = Math.Max(0, x0 - r); x <= Math.Min(n - 1, x1 + r); x++)
                near[y * n + x] = 1f;
        }
        var result = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1), eyeMarginCm, near);
        var density = detection.Density;
        for (var i = 0; i < result.Length; i++)
        {
            if (density[i] > threshold && edit[i] <= 0)
                result[i] = 1f;
        }
        return result;
    }
}
