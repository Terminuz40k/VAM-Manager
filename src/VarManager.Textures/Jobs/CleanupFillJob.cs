using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "cleanup-fill": fills one edit mask on all maps of a tile together (docs/phase2/SPEC.md 5.3,
/// texture rule 6) with <see cref="MultiMapFill"/>, and writes each map as
/// <c>&lt;map&gt;_clean_&lt;hash&gt;.png</c> at its own bit depth plus <c>&lt;mask&gt;_clean-report</c> (.json).
/// </summary>
/// <remarks>
/// Inputs: optionally the figure .dsf and its UV set .dsf (and the genitalia graft .dsf and its UV
/// set for the genitals tile), then the images. The .dsf files give the tile's island map and frame
/// map: donors stay on the target's island and within <c>maxAngle</c> of its frame, normal detail is
/// rotated by the frame difference, and the gutter round the edit is re-padded. Without them the
/// whole image is one island (or the connected components of a <c>valid</c> mask) and there is no
/// frame rule.
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>roles</c> (required): one role per image input, in order, comma-separated:
/// <c>diffuse</c>, <c>normal</c>, <c>specular</c>, <c>gloss</c> (at most one each, at least one map);
/// <c>mask</c> (the edit mask, exactly one); <c>edit</c> (another edit mask of the same tile) and
/// <c>exclude</c> (an exclusion mask such as face features or nails), any number, never donors;
/// <c>region</c> (a donor region, at most one); <c>valid</c> (an island mask, only without .dsf).
/// A mask is grey (times alpha) or colour (the mean of R, G and B); above 0.5 counts.</item>
/// <item><c>tile</c> and optionally <c>cache</c> (a folder for the UV map cache): with .dsf inputs.</item>
/// <item><c>diffusePolicy</c>, <c>normalPolicy</c>, <c>specularPolicy</c>, <c>glossPolicy</c>:
/// <c>replace</c> or <c>keep</c> for the base layer; default keep for normals, replace for the rest.</item>
/// <item><c>normalConvention</c>: <c>directx</c> (default, VaM) or <c>opengl</c>.</item>
/// <item><c>dilate</c>, <c>feather</c>: texels, 0 to 256; defaults 3 px × s and 4 px × s, at least 1.</item>
/// <item><c>padding</c>: gutter re-pad width round the edit, 0 to 64 texels; default 8 px × s.</item>
/// <item><c>patchSize</c>, <c>donorRadius</c>, <c>emIterations</c>, <c>searchIterations</c>,
/// <c>coarsestSize</c>, <c>baseSigma</c>, <c>tolerance</c>: as for the fill job's patchmatch method.</item>
/// <item><c>shapeSigma</c>: σ of the normal split, 0 (40 px × s) to 1024 texels.</item>
/// <item><c>maxAngle</c>: the frame angle limit in degrees, 0 to 180 (default 20).</item>
/// <item><c>rotateNormals</c>: false (default); true rotates normal detail by the frame difference
/// between donor and target. Off because patches move by UV translation and tangent-space slopes
/// follow the UV frame, so translated slopes already match the copied diffuse (SPEC 5.2).</item>
/// <item><c>baseCorrection</c>: at most this many passes of the keep-policy base correction, 0 (off) to 128 (default 32); it stops early once the base is back.</item>
/// <item><c>seamFix</c>: SPEC 5.3 step 7, the seam fix-up (<see cref="SeamFixup"/>): where the
/// edit touches an island edge with a partner in the seam table on the same tile, the step across
/// that stretch of seam is leveled on every map. Default true with .dsf inputs (it needs the seam
/// table); true without them is refused. A partner on another tile isn't in this job: those samples
/// are counted in the report (<c>crossTileSkipped</c>) and left as they are.</item>
/// <item><c>seamBand</c>, <c>seamFalloff</c>, <c>seamSmoothing</c>: texels; defaults 6, 24 and 6 px × s
/// (band depth, fade into the island, σ along the seam).</item>
/// <item><c>debug</c>: true also writes <c>_donors</c>, <c>_offsets</c> and <c>_alpha</c> maps (and <c>_seamfix</c>, the fix-up's footprint).</item>
/// </list>
/// The job's <c>seed</c> drives the random search; same job and seed, same bytes. The report holds
/// the fill's counts plus two checks made straight from the inputs: <c>donorsInMasks</c> (filled
/// texels whose donor lies in an edit or exclusion mask, must be 0) and <c>maxFrameAngle</c> (the
/// largest angle between a target's and its donor's +U or +V, from the frame map).
/// </remarks>
public sealed class CleanupFillJob : IJobHandler
{
    public const string TypeName = "cleanup-fill";

    public static readonly IReadOnlyList<string> Roles = ["diffuse", "normal", "specular", "gloss", "mask", "edit", "exclude", "region", "valid"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
    [
        "roles", "tile", "cache", "diffusePolicy", "normalPolicy", "specularPolicy", "glossPolicy", "normalConvention",
        "dilate", "feather", "padding", "patchSize", "donorRadius", "emIterations", "searchIterations", "coarsestSize",
        "baseSigma", "shapeSigma", "tolerance", "maxAngle", "rotateNormals", "baseCorrection", "debug",
        "seamFix", "seamBand", "seamFalloff", "seamSmoothing",
    ];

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
        catch (InvalidOperationException e)
        {
            // The UV cache refuses a folder that overlaps the DAZ library (texture rule 1).
            throw new JobRefusedException($"{TypeName}: {e.Message}");
        }
    }

    private static void RunChecked(JobContext context)
    {
        var p = context.Parameters;
        var dsf = context.Inputs.Where(i => IsDsf(i.Source)).ToList();
        var images = context.Inputs.Where(i => !IsDsf(i.Source)).ToList();
        if (dsf.Count is not (0 or 2 or 4))
            throw new JobException($"{TypeName}: give no .dsf, or the figure .dsf and its UV set .dsf, optionally followed by the genitalia graft .dsf and its UV set ({dsf.Count} .dsf inputs given).");
        var rolesText = p.GetString("roles", null) ?? throw new JobException($"{TypeName}: set \"roles\": one of {string.Join(", ", Roles)} per image input, in order.");
        var roles = rolesText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(r => r.ToLowerInvariant()).ToArray();
        if (roles.Length != images.Count)
            throw new JobException($"{TypeName}: \"roles\" names {roles.Length} roles for {images.Count} image inputs; give one per image, in order.");
        if (roles.FirstOrDefault(r => !Roles.Contains(r)) is { } unknown)
            throw new JobException($"{TypeName}: \"{unknown}\" isn't a role; roles are {string.Join(", ", Roles)}.");
        foreach (var single in new[] { "diffuse", "normal", "specular", "gloss", "mask", "region", "valid" })
        {
            if (roles.Count(r => r == single) > 1)
                throw new JobException($"{TypeName}: only one input may be the {single}.");
        }
        if (!roles.Contains("mask"))
            throw new JobException($"{TypeName}: one input must be the edit mask (role \"mask\").");
        if (!roles.Any(r => r is "diffuse" or "normal" or "specular" or "gloss"))
            throw new JobException($"{TypeName}: give at least one map (diffuse, normal, specular or gloss).");
        if (dsf.Count > 0 && roles.Contains("valid"))
            throw new JobException($"{TypeName}: the island map comes from the .dsf inputs; drop the \"valid\" input.");
        if (dsf.Count == 0 && (p.Has("tile") || p.Has("cache")))
            throw new JobException($"{TypeName}: \"tile\" and \"cache\" need the figure and UV set .dsf inputs.");

        var convention = (p.GetString("normalConvention", NormalDefaults.VaMName) ?? NormalDefaults.VaMName).ToLowerInvariant() switch
        {
            "opengl" => NormalConvention.OpenGL,
            "directx" => NormalConvention.DirectX,
            var other => throw new JobException($"{TypeName}: normalConvention is opengl or directx, not \"{other}\"."),
        };
        var options = Options(context);
        var maxAngle = p.GetDouble("maxAngle", DonorConstraints.DefaultMaxAngleDegrees);
        if (!double.IsFinite(maxAngle) || maxAngle is < 0 or > 180)
            throw new JobException($"{TypeName}: maxAngle is 0 to 180 degrees, not {maxAngle}.");
        var radius = p.GetDouble("donorRadius", 0);
        if (!double.IsFinite(radius) || radius < 0 || radius > 1e6)
            throw new JobException($"{TypeName}: donorRadius is 0 (10% of the width) or a positive number of texels, not {radius}.");
        var debug = p.GetBool("debug", false);
        var seamFix = p.GetBool("seamFix", dsf.Count > 0);
        if (seamFix && dsf.Count == 0)
            throw new JobException($"{TypeName}: seamFix needs the seam table: give the figure and UV set .dsf inputs, or set seamFix to false.");
        var seamOptions = new SeamFixOptions
        {
            Band = p.Has("seamBand") ? SeamRadius(p, "seamBand", 0.5) : null,
            Falloff = p.Has("seamFalloff") ? SeamRadius(p, "seamFalloff", 1) : null,
            Smoothing = p.Has("seamSmoothing") ? SeamRadius(p, "seamSmoothing", 0) : null,
            PadRadius = options.PadRadius,
        };
        if (!seamFix && (p.Has("seamBand") || p.Has("seamFalloff") || p.Has("seamSmoothing")))
            throw new JobException($"{TypeName}: seamBand, seamFalloff and seamSmoothing set the seam fix-up, which is off.");

        // The maps first: they set the size every mask must have.
        var maps = new List<(FillMap Map, JobInput Input, int BitDepth)>();
        for (var k = 0; k < images.Count; k++)
        {
            if (roles[k] is not ("diffuse" or "normal" or "specular" or "gloss"))
                continue;
            var kind = Enum.Parse<FillMapKind>(roles[k], ignoreCase: true);
            var loaded = images[k].LoadImage();
            var policy = Policy(context, roles[k] + "Policy", FillMap.DefaultPolicy(kind));
            maps.Add((new FillMap(kind, loaded.Image, policy, convention), images[k], loaded.BitDepth));
        }
        foreach (var name in new[] { "diffusePolicy", "normalPolicy", "specularPolicy", "glossPolicy" })
        {
            if (p.Has(name) && !maps.Any(m => string.Equals(m.Map.Kind + "Policy", name, StringComparison.OrdinalIgnoreCase)))
                throw new JobException($"{TypeName}: \"{name}\" is set, but there is no {name[..^"Policy".Length]} map.");
        }
        var first = maps[0].Map.Image;
        int w = first.Width, h = first.Height, n = w * h;
        foreach (var (map, input, _) in maps)
        {
            if (map.Image.Width != w || map.Image.Height != h)
                throw new JobException($"{TypeName}: \"{input.Source}\" is {map.Image.Width}×{map.Image.Height}; \"{maps[0].Input.Source}\" is {w}×{h}. The maps of one tile are the same size.");
        }

        float[] Mask(JobInput input)
        {
            var image = input.LoadImage().Image;
            if (!image.SameSize(first))
                throw new JobException($"{TypeName}: \"{input.Source}\" is {image.Width}×{image.Height}; the maps are {w}×{h}.");
            return FillJob.MaskPlane(image);
        }
        float[]? mask = null, region = null, valid = null;
        var blocked = new List<float[]>();
        for (var k = 0; k < images.Count; k++)
        {
            switch (roles[k])
            {
                case "mask": mask = Mask(images[k]); break;
                case "region": region = Mask(images[k]); break;
                case "valid": valid = Mask(images[k]); break;
                case "edit" or "exclude": blocked.Add(Mask(images[k])); break;
            }
        }
        var maskInput = images[Array.IndexOf(roles, "mask")];

        // Islands and frames: from the tile (the .dsf), else from the valid mask, else one island.
        int[]? islands = null;
        PlanarImage? frame = null;
        TileSource? tileSource = null;
        if (dsf.Count > 0)
        {
            tileSource = TileMaps(context, dsf, w, h);
            islands = tileSource.Maps.Island;
            frame = tileSource.Maps.FrameMap();
        }
        else if (valid is not null)
        {
            var labels = Filters.Morphology.Label(valid, w, h).Labels;
            islands = labels.Select(l => l - 1).ToArray();
        }

        float[]? exclusion = null;
        if (blocked.Count > 0)
        {
            exclusion = new float[n];
            foreach (var plane in blocked)
            {
                for (var i = 0; i < n; i++)
                    exclusion[i] = Math.Max(exclusion[i], plane[i]);
            }
        }
        var constraints = new DonorConstraints
        {
            Islands = islands,
            Exclusion = exclusion,
            DonorRegion = region,
            DonorRadius = (float)radius,
            Frame = frame,
            MaxAngleDegrees = (float)maxAngle,
        };

        MultiMapFillResult result;
        try
        {
            result = MultiMapFill.Fill(maps.Select(m => m.Map).ToList(), mask!, constraints, options);
        }
        catch (ArgumentException ex)
        {
            throw new JobException($"{TypeName}: {ex.Message}", ex);
        }
        if (!result.BaseConverged)
            throw new JobException($"{TypeName}: the base layer's solve stopped at residual {result.BaseStats.RelativeResidual:g3} after {result.BaseStats.Iterations} iterations, above the tolerance {options.Harmonic.Tolerance:g3}; nothing written.");
        var match = result.Match;
        var check = match.Check;
        if (check.Violations > 0)
            throw new JobException($"{TypeName}: {check.Violations} texels got a donor that breaks a donor rule; nothing written.");
        if (match.Targets == 0)
            throw new JobException($"{TypeName}: the mask covers no island texel; nothing to fill.");
        if (match.Unfilled == match.Targets)
            throw new JobException($"{TypeName}: none of the {match.Targets} masked texels has a texel that may donate to it (check the islands, the edit and exclusion masks, the donor region and donorRadius); nothing written.");

        // Checks straight from the inputs, independent of the donor rules' own bookkeeping.
        var donor = match.Correspondence.Donor;
        var donorsInMasks = 0;
        var maxFrameAngle = 0.0;
        for (var i = 0; i < n; i++)
        {
            var d = donor[i];
            if (d < 0)
                continue;
            if (blocked.Any(plane => plane[d] > 0.5f))
                donorsInMasks++;
            if (frame is not null)
                maxFrameAngle = Math.Max(maxFrameAngle, FrameAngleDegrees(frame, i, d));
        }
        if (donorsInMasks > 0)
            throw new JobException($"{TypeName}: {donorsInMasks} texels took their content from inside an edit or exclusion mask; nothing written.");
        if (frame is not null && maxFrameAngle > maxAngle + 1e-3)
            throw new JobException($"{TypeName}: a donor's frame is {maxFrameAngle:0.###} degrees from its target's, above maxAngle {maxAngle}; nothing written.");

        // SPEC 5.3 step 7: level the seams the edit touches.
        IReadOnlyList<PlanarImage> written = result.Images;
        SeamFixResult? fix = null;
        var crossTile = 0;
        if (seamFix && tileSource is not null)
        {
            var table = SeamTable(context, tileSource, w);
            var tileIndex = table.TileIndex(tileSource.Tile.Name);
            if (tileIndex < 0)
                throw new JobException($"{TypeName}: the seam table has no {tileSource.Tile.Name} tile.");
            var edited = maps.Select((m, k) => new FillMap(m.Map.Kind, result.Images[k], m.Map.Policy, m.Map.Convention)).ToList();
            try
            {
                fix = SeamFixup.Fix(table, [new SeamFixTile(tileIndex, islands!, edited, maps.Select(m => m.Map.Image).ToList(), frame)], seamOptions);
            }
            catch (ArgumentException ex)
            {
                throw new JobException($"{TypeName}: seam fix-up: {ex.Message}", ex);
            }
            written = fix.Images[0];
            crossTile = fix.SkippedSamples;
        }

        for (var k = 0; k < maps.Count; k++)
            context.Output.WritePng(maps[k].Input.Name + "_clean", written[k], maps[k].BitDepth);

        var report = new JsonObject
        {
            ["maps"] = new JsonArray(maps.Select(m => (JsonNode)new JsonObject
            {
                ["kind"] = m.Map.Kind.ToString().ToLowerInvariant(),
                ["input"] = m.Input.Source,
                ["policy"] = m.Map.Policy.ToString().ToLowerInvariant(),
            }).ToArray()),
            ["targets"] = match.Targets,
            ["filled"] = match.Targets - match.Unfilled,
            ["unfilled"] = match.Unfilled,
            ["violations"] = check.Violations,
            ["donorsInMasks"] = donorsInMasks,
            ["editAndExclusionMasks"] = blocked.Count,
            ["frameRule"] = frame is not null,
            ["maxAngle"] = maxAngle,
            ["maxFrameAngle"] = Math.Round(maxFrameAngle, 3),
            ["maxNormalRotation"] = Math.Round(result.MaxRotationDegrees, 3),
            ["normalBaseShift"] = result.NormalBaseShiftDegrees is { } shift ? Math.Round(shift, 4) : null,
            ["levels"] = match.Levels,
            ["patchSize"] = match.PatchSize,
            ["donorRadius"] = match.DonorRadius,
            ["dilate"] = result.Dilate,
            ["feather"] = result.Feather,
            ["padding"] = result.PadRadius,
            ["paddedTexels"] = result.PaddedTexels,
            ["baseSigma"] = result.BaseSigma,
            ["shapeSigma"] = result.ShapeSigma,
            ["baseIterations"] = result.BaseStats.Iterations,
            ["baseResidual"] = result.BaseStats.RelativeResidual,
            ["seamFix"] = fix is null ? null : new JsonObject
            {
                ["samples"] = fix.Samples.Length,
                ["crossTileSkipped"] = crossTile,
                ["fixedTexels"] = fix.FixedTexels,
                ["paddedTexels"] = fix.PaddedTexels,
                ["band"] = fix.Band,
                ["falloff"] = fix.Falloff,
                ["smoothing"] = fix.Smoothing,
                ["maps"] = new JsonArray(fix.Maps.Select(m => (JsonNode)new JsonObject
                {
                    ["kind"] = m.Kind.ToString().ToLowerInvariant(),
                    ["unit"] = m.Kind == FillMapKind.Normal ? "degrees" : "8-bit levels",
                    ["meanStepSource"] = Math.Round(m.MeanSource, 4),
                    ["meanStepBefore"] = Math.Round(m.MeanBefore, 4),
                    ["maxStepBefore"] = Math.Round(m.MaxBefore, 4),
                    ["meanStepAfter"] = Math.Round(m.MeanAfter, 4),
                    ["maxStepAfter"] = Math.Round(m.MaxAfter, 4),
                }).ToArray()),
            },
        };
        context.Output.Write(maskInput.Name + "_clean-report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        if (debug)
        {
            var background = maps.FirstOrDefault(m => m.Map.Kind == FillMapKind.Diffuse).Map?.Image ?? first;
            context.Output.WritePng(maskInput.Name + "_donors", DonorDebug.Render(check, w, h, background));
            context.Output.WritePng(maskInput.Name + "_offsets", DonorDebug.Offsets(match.Correspondence, match.DonorRadius, background));
            context.Output.WritePng(maskInput.Name + "_alpha", PlanarImage.FromPlanes(w, h, result.Alpha));
            if (fix is not null)
                context.Output.WritePng(maskInput.Name + "_seamfix", PlanarImage.FromPlanes(w, h, fix.Footprints[0]));
        }
    }

    /// <summary>The fill parameters shared with other jobs that run <see cref="MultiMapFill"/> (brow removal); messages name <paramref name="typeName"/>.</summary>
    internal static MultiMapFillOptions Options(JobContext context, string typeName = TypeName)
    {
        var p = context.Parameters;
        var tolerance = p.GetDouble("tolerance", HarmonicFillOptions.DefaultTolerance);
        if (!(tolerance is > 0 and < 1))
            throw new JobException($"{typeName}: tolerance is above 0 and below 1, not {tolerance}.");
        var patchSize = p.GetInt("patchSize", 0);
        if (patchSize != 0 && patchSize is < 3 or > PatchMatchOptions.MaxPatchSize)
            throw new JobException($"{typeName}: patchSize is 3 to {PatchMatchOptions.MaxPatchSize} texels, not {patchSize}.");
        var em = p.GetInt("emIterations", 4);
        var search = p.GetInt("searchIterations", 4);
        if (em is < 1 or > PatchMatchOptions.MaxIterations || search is < 1 or > PatchMatchOptions.MaxIterations)
            throw new JobException($"{typeName}: emIterations and searchIterations are 1 to {PatchMatchOptions.MaxIterations}, not {em} and {search}.");
        var coarsest = p.GetInt("coarsestSize", PatchMatchOptions.DefaultCoarsestSize);
        if (coarsest is < 4 or > 4096)
            throw new JobException($"{typeName}: coarsestSize is 4 to 4096 texels, not {coarsest}.");
        var baseSigma = Sigma(p, "baseSigma", typeName);
        var shapeSigma = Sigma(p, "shapeSigma", typeName);
        float? dilate = p.Has("dilate") ? Radius(p, "dilate", typeName) : null;
        float? feather = p.Has("feather") ? Radius(p, "feather", typeName) : null;
        int? padding = null;
        if (p.Has("padding"))
        {
            padding = p.GetInt("padding", 0);
            if (padding is < 0 or > MultiMapFillOptions.MaxPadRadius)
                throw new JobException($"{typeName}: padding is 0 to {MultiMapFillOptions.MaxPadRadius} texels, not {padding}.");
        }
        return new MultiMapFillOptions
        {
            Dilate = dilate,
            Feather = feather,
            PadRadius = padding,
            BaseSigma = baseSigma,
            ShapeSigma = shapeSigma,
            RotateNormals = p.GetBool("rotateNormals", false),
            BaseCorrectionPasses = BaseCorrection(p, typeName),
            Harmonic = new HarmonicFillOptions { Tolerance = tolerance, Cancellation = context.Cancellation },
            PatchMatch = new PatchMatchOptions
            {
                PatchSize = patchSize,
                EmIterations = em,
                SearchIterations = search,
                CoarsestSize = coarsest,
                Seed = context.Seed,
                Cancellation = context.Cancellation,
            },
        };
    }

    private static int BaseCorrection(JobParameters p, string typeName)
    {
        var passes = p.GetInt("baseCorrection", MultiMapFillOptions.DefaultBaseCorrectionPasses);
        if (passes is < 0 or > MultiMapFillOptions.MaxBaseCorrectionPasses)
            throw new JobException($"{typeName}: baseCorrection is 0 to {MultiMapFillOptions.MaxBaseCorrectionPasses} passes, not {passes}.");
        return passes;
    }

    private static float Sigma(JobParameters p, string name, string typeName)
    {
        var value = p.GetDouble(name, 0);
        if (!double.IsFinite(value) || value < 0 || value > 1024)
            throw new JobException($"{typeName}: {name} is 0 (automatic) to 1024 texels, not {value}.");
        return (float)value;
    }

    private static float Radius(JobParameters p, string name, string typeName)
    {
        var value = p.GetDouble(name, 0);
        if (!double.IsFinite(value) || value < 0 || value > MultiMapFillOptions.MaxRadius)
            throw new JobException($"{typeName}: {name} is 0 to {MultiMapFillOptions.MaxRadius} texels, not {value}.");
        return (float)value;
    }

    private static BasePolicy Policy(JobContext context, string name, BasePolicy fallback) =>
        (context.Parameters.GetString(name, null) ?? fallback.ToString()).ToLowerInvariant() switch
        {
            "replace" => BasePolicy.Replace,
            "keep" => BasePolicy.Keep,
            var other => throw new JobException($"{TypeName}: {name} is replace or keep, not \"{other}\"."),
        };

    private static float SeamRadius(JobParameters p, string name, double min)
    {
        var value = p.GetDouble(name, 0);
        if (!double.IsFinite(value) || value < min || value > SeamFixOptions.MaxRadius)
            throw new JobException($"{TypeName}: {name} is {min} to {SeamFixOptions.MaxRadius} texels, not {value}.");
        return (float)value;
    }

    private sealed record TileSource(UvTileMaps Maps, VamTile Tile, UvMapSource Figure, UvMapSource? Genitalia);

    /// <summary>The seam table of the job's UV set(s) at the maps' resolution, cached when a cache folder is given.</summary>
    private static SeamTable SeamTable(JobContext context, TileSource source, int resolution)
    {
        var cache = MaskJobInputs.Folder(context, TypeName, "cache");
        return cache is null
            ? SeamTableBuilder.Build(source.Figure.Geometry, source.Figure.UvSet, VamTileTable.Default, resolution, source.Genitalia?.Geometry, source.Genitalia?.UvSet)
            : new SeamTableCache(cache).GetOrBuild(source.Figure, VamTileTable.Default, resolution, source.Genitalia);
    }

    private static TileSource TileMaps(JobContext context, List<JobInput> dsf, int w, int h)
    {
        foreach (var input in dsf)
        {
            if (input.FilePath is null)
                throw new JobException($"{TypeName}: \"{input.Source}\": .dsf inputs must be plain files.");
        }
        if (w != h)
            throw new JobException($"{TypeName}: the maps are {w}×{h}; a tile is square.");
        if (w is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the maps are {w} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");
        var tileName = context.Parameters.GetString("tile", null) ?? throw new JobException($"{TypeName}: with .dsf inputs, set \"tile\" (face, torso, limbs or genitals).");
        VamTile tile;
        try
        {
            tile = VamTileTable.Default[tileName];
        }
        catch (KeyNotFoundException e)
        {
            throw new JobException($"{TypeName}: {e.Message}");
        }
        var figure = new UvMapSource(dsf[0].FilePath!, dsf[1].FilePath!);
        var genitalia = dsf.Count == 4 ? new UvMapSource(dsf[2].FilePath!, dsf[3].FilePath!) : null;
        var source = tile.Mesh == VamTile.GenitaliaMesh
            ? genitalia ?? throw new JobException($"{TypeName}: the genitals tile needs the genitalia graft .dsf and its UV set as the third and fourth .dsf inputs.")
            : figure;
        var cache = MaskJobInputs.Folder(context, TypeName, "cache");
        return new TileSource(MaskJobInputs.Maps(source, tile, w, cache, TypeName), tile, figure, genitalia);
    }

    /// <summary>The larger of the angles between the target's and donor's +U, and their +V, in degrees.</summary>
    internal static double FrameAngleDegrees(PlanarImage frame, int target, int donor)
    {
        static double Angle(PlanarImage f, int a, int b, int c0)
        {
            double ax = f[c0][a], ay = f[c0 + 1][a], az = f[c0 + 2][a];
            double bx = f[c0][b], by = f[c0 + 1][b], bz = f[c0 + 2][b];
            var la = Math.Sqrt(ax * ax + ay * ay + az * az) * Math.Sqrt(bx * bx + by * by + bz * bz);
            if (la <= 0)
                return 180;
            return Math.Acos(Math.Clamp((ax * bx + ay * by + az * bz) / la, -1, 1)) * 180 / Math.PI;
        }
        return Math.Max(Angle(frame, target, donor, 0), Angle(frame, target, donor, 3));
    }

    private static bool IsDsf(string source) => source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase);
}
