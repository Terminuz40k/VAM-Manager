using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Imaging;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "neck-seam": levels the colour step between the kept face tile and the new torso tile along the
/// face|torso seams (docs/phase2/SPEC.md 7.1), evens out the detail strength across them and levels
/// the normal maps' base slopes (7.2), for diffuse and, when given, specular, gloss and normal maps
/// with the same seam geometry (texture rule 6). See <see cref="NeckSeamLeveler"/>.
/// </summary>
/// <remarks>
/// Inputs, in order: the figure .dsf (Genesis2Female.dsf) and its UV set .dsf (plain files), then
/// one face map and one torso map per map type, face first. All maps are one size, square.
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>maps</c>: the map type of each pair, comma separated (diffuse, specular, gloss, normal);
/// default diffuse, then specular, gloss and normal for as many pairs as are given. One diffuse pair is required.</item>
/// <item><c>faceShare</c>: α, 0 to 1 (default 0.7): how much of the step the face takes.</item>
/// <item><c>band</c>, <c>smoothing</c>, <c>falloff</c>: texels × s (defaults 6, 20, 120).</item>
/// <item><c>detail</c>: false turns the detail leveling (SPEC 7.2) off (default true); normal maps' base slopes are leveled either way.</item>
/// <item><c>detailShare</c>: β, 0 to 1 (default 0.5): the face's detail gain is (σ_torso/σ_face)^β at the seam.</item>
/// <item><c>detailSigma</c>: σ of the coarsest detail band for diffuse, specular and gloss, texels × s
/// (default 24; finer bands at a third each); normal maps start at σ_shape (40).</item>
/// <item><c>detailBand</c>: how deep (texels × s) each seam sample measures detail strength (default
/// 16); the gain holds its full value over this band, then fades to 1 at the falloff.</item>
/// <item><c>maxDetailGain</c>: the detail strength ratio is capped at this (default 16).</item>
/// <item><c>maxDetailBoost</c>: the most either side's detail is raised (default 2); the rest of the
/// ratio attenuates the other side. Doesn't apply with detailShare 0 or 1.</item>
/// <item><c>normalConvention</c>: <c>directx</c> (default, VaM) or <c>opengl</c>.</item>
/// <item><c>bitDepth</c>: 8 or 16; default each input's own, so untouched texels survive the round trip.</item>
/// <item><c>cache</c>: a folder for the UV map and seam table caches; leaves the outputs unchanged.</item>
/// <item><c>strip</c>: true also writes the seam strip review sheet (<c>neck-seam_strip</c>; it has text, so
/// it is byte-identical only on the same machine, SPEC 11).</item>
/// </list>
/// Writes <c>&lt;input&gt;_neckseam_&lt;hash&gt;.png</c> per map and <c>neck-seam_report</c> (.json):
/// per map, the mean step along the neck before and after, measured from the texels on both sides
/// (<see cref="SeamCheck"/>, ΔE76, at 4 × s texels deep and at 1 texel), and the step on the other
/// face/torso seams within reach; for normal maps the step is the angle in degrees between the two
/// sides' mean normals. With detail leveling, also the face/torso detail strength ratio in the
/// bands before and after (the leveler's own split). Nothing is written until everything has been computed.
/// </remarks>
public sealed class NeckSeamJob : IJobHandler
{
    public const string TypeName = "neck-seam";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["maps", "faceShare", "band", "smoothing", "falloff", "detail", "detailShare", "detailSigma", "detailBand", "maxDetailGain", "maxDetailBoost", "normalConvention",
            "bitDepth", "cache", "strip"];

    public void Run(JobContext context)
    {
        try
        {
            RunChecked(context);
        }
        catch (Daz.DsfFormatException e)
        {
            throw new JobException("neck-seam: " + e.Message, e);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException("neck-seam: " + e.Message, e);
        }
        catch (ArgumentException e)
        {
            throw new JobException("neck-seam: " + e.Message, e);
        }
    }

    private static void RunChecked(JobContext context)
    {
        var inputs = context.Inputs;
        var dsf = inputs.Where(i => IsDsf(i.Source)).ToList();
        if (dsf.Count != 2 || inputs.Count < 2 || !IsDsf(inputs[0].Source) || !IsDsf(inputs[1].Source))
            throw new JobException($"neck-seam: give the figure .dsf (Genesis2Female.dsf) and its UV set .dsf first ({dsf.Count} .dsf inputs given).");
        foreach (var input in dsf)
        {
            if (input.FilePath is null)
                throw new JobException($"neck-seam: \"{input.Source}\": .dsf inputs must be plain files.");
        }
        var images = inputs.Skip(2).ToList();
        if (images.Count is 0 or > 8 || images.Count % 2 != 0)
            throw new JobException($"neck-seam: after the two .dsf files give a face map and a torso map per map type (1 to 4 pairs; {images.Count} maps given).");
        var kinds = Kinds(context.Parameters.GetString("maps", null), images.Count / 2);

        var options = new NeckSeamOptions
        {
            Cancellation = context.Cancellation,
            FaceShare = (float)context.Parameters.GetDouble("faceShare", NeckSeamOptions.DefaultFaceShare),
            BandPixels = (float)context.Parameters.GetDouble("band", NeckSeamOptions.DefaultBandPixels),
            SmoothPixels = (float)context.Parameters.GetDouble("smoothing", NeckSeamOptions.DefaultSmoothPixels),
            FalloffPixels = (float)context.Parameters.GetDouble("falloff", NeckSeamOptions.DefaultFalloffPixels),
            LevelDetail = context.Parameters.GetBool("detail", true),
            DetailShare = (float)context.Parameters.GetDouble("detailShare", NeckSeamOptions.DefaultDetailShare),
            DetailSigmaPixels = (float)context.Parameters.GetDouble("detailSigma", NeckSeamOptions.DefaultDetailSigmaPixels),
            DetailBandPixels = (float)context.Parameters.GetDouble("detailBand", NeckSeamOptions.DefaultDetailBandPixels),
            MaxDetailGain = (float)context.Parameters.GetDouble("maxDetailGain", NeckSeamOptions.DefaultMaxDetailGain),
            MaxDetailBoost = (float)context.Parameters.GetDouble("maxDetailBoost", NeckSeamOptions.DefaultMaxDetailBoost),
            NormalConvention = (context.Parameters.GetString("normalConvention", NormalDefaults.VaMName) ?? NormalDefaults.VaMName).ToLowerInvariant() switch
            {
                "opengl" => NormalConvention.OpenGL,
                "directx" => NormalConvention.DirectX,
                var other => throw new JobException($"neck-seam: normalConvention is opengl or directx, not \"{other}\"."),
            },
        };
        options.Validate();
        var bitDepthParameter = context.Parameters.Has("bitDepth") ? context.Parameters.GetInt("bitDepth", 8) : (int?)null;
        if (bitDepthParameter is { } bd && bd is not (8 or 16))
            throw new JobException($"neck-seam: bitDepth is 8 or 16, not {bd}.");
        var strip = context.Parameters.GetBool("strip", false);
        var cacheFolder = context.Parameters.GetString("cache", null) is { } cache ? Path.GetFullPath(cache, context.BaseFolder) : null;
        if (cacheFolder is not null)
            OutputRules.CheckFolder(cacheFolder, inputs.SelectMany(i => i.ProtectedFolders));

        context.Report("Reading the maps");
        var loaded = images.Select(i => (Input: i, Loaded: i.LoadImage())).ToList();
        var resolution = loaded[0].Loaded.Image.Width;
        foreach (var (input, image) in loaded)
        {
            if (image.Image.Width != resolution || image.Image.Height != resolution)
                throw new JobException($"neck-seam: \"{input.Source}\" is {image.Image.Width}x{image.Image.Height}; every map must be {resolution}x{resolution}.");
        }
        if (resolution is < 16 or > 16384)
            throw new JobException($"neck-seam: the maps are {resolution} texels wide; 16 to 16384 are supported.");

        var figure = new UvMapSource(dsf[0].FilePath!, dsf[1].FilePath!);
        if (cacheFolder is not null)
        {
            try
            {
                // The UV caches refuse a folder that overlaps the DAZ library (texture rule 1).
                CacheFile.CheckFolder(cacheFolder, [figure.GeometryPath, figure.UvSetPath]);
            }
            catch (InvalidOperationException e)
            {
                throw new JobRefusedException("neck-seam: " + e.Message);
            }
        }
        context.Report("Building the UV maps and seam table");
        var tiles = VamTileTable.Default;
        UvTileMaps faceMaps, torsoMaps;
        SeamTable table;
        if (cacheFolder is null)
        {
            faceMaps = UvTileMapBuilder.Build(figure.Geometry, figure.UvSet, tiles[NeckSeamOptions.FaceTile], resolution);
            torsoMaps = UvTileMapBuilder.Build(figure.Geometry, figure.UvSet, tiles[NeckSeamOptions.TorsoTile], resolution);
            table = SeamTableBuilder.Build(figure.Geometry, figure.UvSet, tiles, resolution);
        }
        else
        {
            var uvCache = new UvMapCache(cacheFolder);
            faceMaps = uvCache.GetOrBuild(figure, tiles[NeckSeamOptions.FaceTile], resolution);
            torsoMaps = uvCache.GetOrBuild(figure, tiles[NeckSeamOptions.TorsoTile], resolution);
            table = new SeamTableCache(cacheFolder).GetOrBuild(figure, tiles, resolution);
        }

        var pairs = new List<SeamMapPair>();
        for (var p = 0; p < kinds.Length; p++)
            pairs.Add(new SeamMapPair(kinds[p], loaded[2 * p].Loaded.Image, loaded[2 * p + 1].Loaded.Image));
        context.Report("Leveling the neck seam");
        var result = NeckSeamLeveler.Level(table, faceMaps, torsoMaps, pairs, options);

        var report = new JsonObject
        {
            ["samples"] = result.Samples.Length,
            ["measuredSamples"] = result.MeasuredSamples().Length,
            ["measuredPart"] = NeckSeamOptions.MeasuredPart,
            ["faceShare"] = options.FaceShare,
            ["band"] = options.BandPixels,
            ["smoothing"] = options.SmoothPixels,
            ["falloff"] = options.FalloffPixels,
            ["detail"] = options.LevelDetail,
            ["detailShare"] = options.DetailShare,
            ["detailSigma"] = options.DetailSigmaPixels,
            ["detailBand"] = options.DetailBandPixels,
            ["maxDetailBoost"] = options.MaxDetailBoost,
            ["normalConvention"] = options.NormalConvention == NormalConvention.DirectX ? "directx" : "opengl",
            ["smoothingSigmaMm"] = Math.Round(result.SmoothSigmaMm, 4),
        };
        // Everything is computed and encoded before the first file is written, so a failure writes nothing.
        var files = new List<(string Name, string Extension, byte[] Bytes)>();
        var perMap = new JsonObject();
        var depth = SeamCheck.DefaultDepth(resolution);
        for (var p = 0; p < kinds.Length; p++)
        {
            var leveled = result.Maps[p];
            var faceDepth = bitDepthParameter ?? loaded[2 * p].Loaded.BitDepth;
            var torsoDepth = bitDepthParameter ?? loaded[2 * p + 1].Loaded.BitDepth;
            files.Add((loaded[2 * p].Input.Name + "_neckseam", ".png", ImageIO.EncodePng(leveled.Face, faceDepth)));
            files.Add((loaded[2 * p + 1].Input.Name + "_neckseam", ".png", ImageIO.EncodePng(leveled.Torso, torsoDepth)));
            var normal = leveled.Kind == SeamMapKind.Normal;
            var texelBefore = normal
                ? NeckSeamLeveler.NormalStep(result, pairs[p].Face, pairs[p].Torso, 1)
                : SeamCheck.DeltaE(result.Face.Placement, pairs[p].Face, result.Torso.Placement, pairs[p].Torso, 1);
            var texelAfter = normal
                ? NeckSeamLeveler.NormalStep(result, leveled.Face, leveled.Torso, 1)
                : SeamCheck.DeltaE(result.Face.Placement, leveled.Face, result.Torso.Placement, leveled.Torso, 1);
            var others = NeckSeamLeveler.OtherSeams(result, pairs[p]);
            perMap[leveled.Kind] = new JsonObject
            {
                ["unit"] = normal
                    ? "degrees between the mean normals on both sides of each seam sample (slopes through each tile's 3D frame)"
                    : "deltaE76 from the texels on both sides of each seam sample",
                ["detailRatioBefore"] = Round(leveled.DetailRatioFaceOverTorso(after: false, result.Measured)),
                ["detailRatioAfter"] = Round(leveled.DetailRatioFaceOverTorso(after: true, result.Measured)),
                ["depth"] = depth,
                ["meanStepBefore"] = Round(result.MeanStep(leveled.Kind, after: false)),
                ["meanStepAfter"] = Round(result.MeanStep(leveled.Kind, after: true)),
                ["meanStepBeforeOneTexel"] = Round(SeamCheck.Mean(texelBefore, result.Measured)),
                ["meanStepAfterOneTexel"] = Round(SeamCheck.Mean(texelAfter, result.Measured)),
                ["meanStepBeforeAllParts"] = Round(result.MeanStep(leveled.Kind, after: false, measuredOnly: false)),
                ["meanStepAfterAllParts"] = Round(result.MeanStep(leveled.Kind, after: true, measuredOnly: false)),
                ["otherSeams"] = new JsonArray(others.Select(o => (JsonNode)new JsonObject
                {
                    ["seam"] = o.Label,
                    ["samples"] = o.Samples,
                    ["meanBefore"] = Round(o.MeanBefore),
                    ["meanAfter"] = Round(o.MeanAfter),
                    ["maxAdded"] = Round(o.MaxAdded),
                }).ToArray()),
            };
        }
        report["maps"] = perMap;
        files.Add(("neck-seam_report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }))));
        if (strip)
            files.Add(("neck-seam_strip", ".png", ImageIO.EncodePng(SeamStrip.Render("neck seam strip", result, pairs))));
        foreach (var (name, extension, bytes) in files)
            context.Output.Write(name, extension, bytes);
    }

    private static JsonNode? Round(double value) => double.IsFinite(value) ? JsonValue.Create(Math.Round(value, 4)) : null;

    private static string[] Kinds(string? maps, int pairs)
    {
        if (maps is null)
            return SeamMapKind.All.Take(pairs).ToArray();
        var kinds = maps.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(k => k.ToLowerInvariant()).ToArray();
        if (kinds.Length != pairs)
            throw new JobException($"neck-seam: \"maps\" names {kinds.Length} map type(s); {pairs} pair(s) of maps are given.");
        if (kinds.FirstOrDefault(k => !SeamMapKind.All.Contains(k)) is { } unknown)
            throw new JobException($"neck-seam: map type \"{unknown}\" isn't one of {string.Join(", ", SeamMapKind.All)}.");
        if (kinds.Distinct().Count() != kinds.Length)
            throw new JobException("neck-seam: a map type is named twice in \"maps\".");
        if (!kinds.Contains(SeamMapKind.Diffuse))
            throw new JobException("neck-seam: one pair must be the diffuse maps.");
        return kinds;
    }

    private static bool IsDsf(string source) => source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase);
}
