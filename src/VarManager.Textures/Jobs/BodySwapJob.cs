using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.NeckSeam;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "body-swap" (T9-5): the two body swap steps in one run, tone match (<see cref="ToneMatchJob"/>,
/// docs/phase2/SPEC.md 6) and then the neck seam (<see cref="NeckSeamJob"/>, SPEC 7) on the
/// tone-matched maps, in either direction. It runs the two handlers themselves, one after the other,
/// through this run's output writer: no algorithm of its own.
/// </summary>
/// <remarks>
/// <para>Directions (parameter <c>direction</c>):</para>
/// <list type="bullet">
/// <item><c>body</c> (default): the body set's body tiles are tone-matched to the look (tone-match as
/// the Body swap tab has always built it), then the look's face is leveled against the toned torso.</item>
/// <item><c>face</c>: the look's face diffuse is tone-matched to the body set's body tone
/// (tone-match <c>direction: face</c>), then the toned face is leveled against the body set's torso.
/// The body tiles are the reference: limbs and genitals are not edited, and by default the neck seam
/// puts the whole step on the face (<c>faceShare</c> 1), so the torso is not edited either. In this
/// direction <c>detailShare</c> follows <c>faceShare</c> unless the job gives it (a lower face share
/// hands the torso the same part of the detail step as of the colour step), and <c>maxDetailGain</c>
/// defaults to the boost cap (<see cref="NeckSeamOptions.DefaultMaxDetailBoost"/>, 2): with
/// <c>detailShare</c> 1 the leveler skips its boost cap, so without this the face's detail could be
/// raised up to 16×.</item>
/// </list>
/// <para>Inputs, in order: the figure .dsf and its UV set .dsf (plain files); the look's body diffuse
/// tiles (in <c>tiles</c> order, without the tiles in <c>newOnlyTiles</c>, T5-6); the body set's body diffuse tiles (same order); the look's face map
/// of each <c>maps</c> type (in <c>maps</c> order); then the body set's torso map of each <c>maps</c>
/// type other than diffuse (the torso diffuse is the body set's torso tile, given above). The layout
/// is the same whichever steps run.</para>
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>tone</c>, <c>seam</c>: run that step (both default true; at least one).</item>
/// <item><c>direction</c>: <c>body</c> or <c>face</c>, above.</item>
/// <item><c>maps</c>: the neck seam's map types (diffuse, specular, gloss, normal), comma separated,
/// default <c>diffuse</c>; diffuse is required. All maps of the face and torso tile are leveled
/// together with one seam geometry (texture rule 6). The tone step edits the diffuse only (SPEC 6:
/// specular, gloss and normal maps keep their own values); the seam step edits every map given.</item>
/// <item><c>tiles</c>: the body tiles given (default torso, limbs, genitals; the torso is required when
/// the seam runs); the tone step matches them.</item>
/// <item>Tone step: <c>newOnlyTiles</c>, <c>featureChroma</c>, <c>featureDarkness</c>, <c>featureKnee</c>,
/// <c>featureSoftness</c>, <c>featureSigma</c>, <c>saturation</c>, <c>featureColour</c> (T5-6), <c>strength</c>, <c>mode</c>,
/// <c>mix</c>, <c>spatialSigma</c>, <c>spatialSeams</c>, <c>abTransfer</c>, <c>minScale</c>,
/// <c>maxScale</c>, <c>trim</c>, <c>outlierSigma</c>, <c>feather</c>, <c>dither</c>, <c>seamCheck</c>, as
/// in tone-match.</item>
/// <item>Seam step: <c>faceShare</c>, <c>band</c>, <c>smoothing</c>, <c>falloff</c>, <c>detail</c>,
/// <c>detailShare</c>, <c>detailSigma</c>, <c>detailBand</c>, <c>maxDetailGain</c>,
/// <c>maxDetailBoost</c>, <c>normalConvention</c>, <c>strip</c>, as in neck-seam.</item>
/// <item>Both: <c>bitDepth</c>, <c>cache</c>.</item>
/// </list>
/// A step's parameters are refused when that step is off. Writes what each step writes (the toned
/// maps, <c>tone-report</c>, <c>tone-log</c>, the leveled maps, <c>neck-seam_report</c>, the strip), then
/// <c>body-swap_report</c> (.json): for each tile and map type of the result, the file to use, an
/// output of this run or an input left as it was. The neck seam reads the toned map from the file
/// the tone step wrote, so its output is the same bytes as running tone-match and then neck-seam on
/// that file.
/// </remarks>
public sealed class BodySwapJob : IJobHandler
{
    public const string TypeName = "body-swap";

    public const string DirectionBody = ToneMatchJob.DirectionBody, DirectionFace = ToneMatchJob.DirectionFace;

    /// <summary>The neck seam's face share in the face direction, unless the job gives one: the face takes the whole step.</summary>
    public const double FaceDirectionFaceShare = 1;

    /// <summary>
    /// The neck seam's detail strength ratio cap in the face direction, unless the job gives one: the
    /// boost cap, so the face's detail is never raised more than 2× (with detailShare 1 the leveler's
    /// own boost cap doesn't apply).
    /// </summary>
    public const double FaceDirectionMaxDetailGain = NeckSeamOptions.DefaultMaxDetailBoost;

    internal static readonly string[] ToneParameters =
        ["newOnlyTiles", "strength", "mode", "mix", "spatialSigma", "spatialSeams", "abTransfer", "minScale", "maxScale", "trim", "outlierSigma", "feather", "dither", "seamCheck",
            .. ToneMatchJob.FeatureParameters];

    internal static readonly string[] SeamParameters =
        ["faceShare", "band", "smoothing", "falloff", "detail", "detailShare", "detailSigma", "detailBand", "maxDetailGain", "maxDetailBoost", "normalConvention", "strip"];

    private static readonly string[] SharedParameters = ["bitDepth", "cache"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["tone", "seam", "direction", "tiles", "maps", .. ToneParameters, .. SeamParameters, .. SharedParameters];

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        var tone = p.GetBool("tone", true);
        var seam = p.GetBool("seam", true);
        if (!tone && !seam)
            throw new JobException($"{TypeName}: tone and seam are both false; nothing to do.");
        var direction = (p.GetString("direction", DirectionBody) ?? DirectionBody).ToLowerInvariant();
        if (direction is not (DirectionBody or DirectionFace))
            throw new JobException($"{TypeName}: direction is {DirectionBody} (the body set's body onto the look's tone) or {DirectionFace} (the look's face onto the body set's tone), not \"{direction}\".");
        var toFace = direction == DirectionFace;
        foreach (var (on, names, step) in new[] { (tone, ToneParameters, "tone"), (seam, SeamParameters, "seam") })
        {
            if (!on && names.FirstOrDefault(p.Has) is { } stray)
                throw new JobException($"{TypeName}: {stray} is a {step} step parameter, and {step} is false.");
        }
        var tiles = ToneMatchJob.ParseTiles(p.GetString("tiles", string.Join(",", ToneMatchJob.BodyTiles))!);
        if (seam && !tiles.Contains(NeckSeamOptions.TorsoTile))
            throw new JobException($"{TypeName}: the neck seam needs the torso among the tiles (its diffuse is the body set's torso tile).");
        var maps = Maps(p.GetString("maps", null));
        // T5-6: tiles the look has no map for (newOnlyTiles) get no look input; the body set's tile is toned all the same.
        var newOnly = tone && p.Has("newOnlyTiles") ? ToneMatchJob.ParseTiles(p.GetString("newOnlyTiles", "")!) : new List<string>();
        if (newOnly.FirstOrDefault(n => !tiles.Contains(n)) is { } strayTile)
            throw new JobException($"{TypeName}: newOnlyTiles names {strayTile}, which isn't in tiles.");
        if (toFace && newOnly.Count > 0)
            throw new JobException($"{TypeName}: newOnlyTiles means nothing with direction face (the body tiles aren't edited).");
        var paired = tiles.Where(n => !newOnly.Contains(n)).ToList();

        // The inputs, in the documented layout.
        var inputs = context.Inputs;
        var t = tiles.Count;
        var o = paired.Count;
        var expected = 2 + o + t + maps.Count + (maps.Count - 1);
        if (inputs.Count != expected || !IsDsf(inputs[0]) || !IsDsf(inputs[1]) || inputs.Skip(2).Any(IsDsf))
        {
            throw new JobException($"{TypeName}: give the figure .dsf and the UV set .dsf, the look's {o} body tile(s) ({string.Join(", ", paired)}), the body set's {t} ({string.Join(", ", tiles)}), " +
                $"the look's face {string.Join(", ", maps)} map(s), then the body set's torso {(maps.Count > 1 ? string.Join(", ", maps.Where(m => m != SeamMapKind.Diffuse)) + " map(s)" : "maps (none: maps is diffuse only)")}: " +
                $"{expected} inputs, not {inputs.Count}.");
        }
        var figure = inputs[0];
        var uvSet = inputs[1];
        var originals = inputs.Skip(2).Take(o).ToList();
        var news = inputs.Skip(2 + o).Take(t).ToList();
        var face = new Dictionary<string, JobInput>();
        var torso = new Dictionary<string, JobInput>();
        var next = 2 + o + t;
        foreach (var kind in maps)
            face[kind] = inputs[next++];
        foreach (var kind in maps)
            torso[kind] = kind == SeamMapKind.Diffuse ? news[tiles.IndexOf(NeckSeamOptions.TorsoTile)] : inputs[next++];

        // What the result is made of: each tile's maps, an input until a step writes over it.
        var result = new Dictionary<(string Tile, string Map), (JobInput? Input, string? Output)>();
        foreach (var (kind, input) in face)
            result[(NeckSeamOptions.FaceTile, kind)] = (input, null);
        for (var k = 0; k < t; k++)
            result[(tiles[k], SeamMapKind.Diffuse)] = (news[k], null);
        foreach (var (kind, input) in torso)
            result[(NeckSeamOptions.TorsoTile, kind)] = (input, null);

        if (tone)
        {
            context.Report(toFace ? "Matching the face to the body's tone" : "Matching the body to the face's tone");
            var toneInputs = new List<JobInput>([.. originals, .. news]);
            if (toFace)
                toneInputs.Add(face[SeamMapKind.Diffuse]);
            toneInputs.Add(figure);
            toneInputs.Add(uvSet);
            var parameters = Forward(p, ["tiles", .. ToneParameters]);
            if (toFace)
                parameters["direction"] = DirectionFace; // a body run is the tone-match job the tab always built
            var written = RunStep(context, new ToneMatchJob(), parameters, toneInputs, "Tone match");
            var pngs = written.Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
            if (pngs.Count != (toFace ? 1 : t))
                throw new JobException($"{TypeName}: the tone step wrote {pngs.Count} map(s); expected {(toFace ? 1 : t)}.");
            if (toFace)
            {
                result[(NeckSeamOptions.FaceTile, SeamMapKind.Diffuse)] = (null, pngs[0]);
            }
            else
            {
                for (var k = 0; k < t; k++)
                    result[(tiles[k], SeamMapKind.Diffuse)] = (null, pngs[k]);
            }
        }

        if (seam)
        {
            context.Report("Leveling the neck seam");
            var seamInputs = new List<JobInput> { figure, uvSet };
            foreach (var kind in maps)
            {
                seamInputs.Add(Current(context, result[(NeckSeamOptions.FaceTile, kind)]));
                seamInputs.Add(Current(context, result[(NeckSeamOptions.TorsoTile, kind)]));
            }
            var parameters = Forward(p, SeamParameters);
            parameters["maps"] = string.Join(",", maps);
            if (toFace)
            {
                var faceShare = p.GetDouble("faceShare", FaceDirectionFaceShare);
                parameters["faceShare"] = faceShare;
                // The detail step is split like the colour step: the torso keeps its detail at face share 1.
                if (!p.Has("detailShare"))
                    parameters["detailShare"] = faceShare;
                if (!p.Has("maxDetailGain"))
                    parameters["maxDetailGain"] = FaceDirectionMaxDetailGain;
            }
            var written = RunStep(context, new NeckSeamJob(), parameters, seamInputs, "Neck seam");
            // neck-seam writes each pair face first, then its report and the strip (named neck-seam_…).
            var pngs = written.Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(f).StartsWith("neck-seam_", StringComparison.Ordinal)).ToList();
            if (pngs.Count != 2 * maps.Count)
                throw new JobException($"{TypeName}: the seam step wrote {pngs.Count} map(s); expected {2 * maps.Count}.");
            for (var m = 0; m < maps.Count; m++)
            {
                result[(NeckSeamOptions.FaceTile, maps[m])] = (null, pngs[2 * m]);
                result[(NeckSeamOptions.TorsoTile, maps[m])] = (null, pngs[2 * m + 1]);
            }
        }

        var report = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["direction"] = direction,
            ["tone"] = tone,
            ["seam"] = seam,
            ["edited"] = toFace ? "face" : "body",
        };
        var tilesNode = new JsonObject();
        foreach (var tile in new[] { NeckSeamOptions.FaceTile }.Concat(ToneMatchJob.BodyTiles))
        {
            var entries = result.Where(r => r.Key.Tile == tile).ToList();
            if (entries.Count == 0)
                continue;
            var node = new JsonObject();
            foreach (var kind in SeamMapKind.All)
            {
                if (!result.TryGetValue((tile, kind), out var file))
                    continue;
                node[kind] = file.Output is { } output
                    ? new JsonObject { ["output"] = Path.GetFileName(output) }
                    : new JsonObject { ["input"] = file.Input!.Source };
            }
            tilesNode[tile] = node;
        }
        report["maps"] = tilesNode;
        context.Output.Write("body-swap_report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
    }

    /// <summary>Runs one step's handler in this run; returns the paths it wrote (or found identical), in order.</summary>
    private static List<string> RunStep(JobContext context, IJobHandler handler, JsonObject parameters, List<JobInput> inputs, string step)
    {
        var job = new JobFile
        {
            Type = handler.Type,
            Inputs = [.. inputs.Select(i => i.Package is { } package ? package.ToString() : i.FilePath!)],
            Parameters = parameters,
            Seed = context.Seed,
            Output = context.Output.Folder,
            Packages = context.Job.Packages,
        };
        var start = context.Output.Files.Count;
        handler.Run(context.ForStep(job, inputs, step));
        return [.. context.Output.Files.Skip(start).Select(f => f.Path)];
    }

    /// <summary>A map as the next step reads it: the input, or the file a step wrote (read back from the output folder).</summary>
    private static JobInput Current(JobContext context, (JobInput? Input, string? Output) file) =>
        file.Input ?? JobInput.Resolve(file.Output!, context.BaseFolder, null);

    /// <summary>The parameters of one step that the job gives, plus the shared ones.</summary>
    private static JsonObject Forward(JobParameters p, IEnumerable<string> names)
    {
        var forwarded = new JsonObject();
        foreach (var name in names.Concat(SharedParameters))
        {
            if (p.Find(name) is { } value)
                forwarded[name] = value.DeepClone();
        }
        return forwarded;
    }

    private static List<string> Maps(string? text)
    {
        if (text is null)
            return [SeamMapKind.Diffuse];
        var kinds = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => k.ToLowerInvariant()).ToList();
        if (kinds.FirstOrDefault(k => !SeamMapKind.All.Contains(k)) is { } unknown)
            throw new JobException($"{TypeName}: map type \"{unknown}\" isn't one of {string.Join(", ", SeamMapKind.All)}.");
        if (kinds.Distinct().Count() != kinds.Count)
            throw new JobException($"{TypeName}: a map type is named twice in \"maps\".");
        if (!kinds.Contains(SeamMapKind.Diffuse))
            throw new JobException($"{TypeName}: maps must include diffuse.");
        return kinds;
    }

    private static bool IsDsf(JobInput input) => input.Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase);
}
