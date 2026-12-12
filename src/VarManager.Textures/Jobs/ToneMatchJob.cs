using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "tone-match": tone match of a new body set onto the original character's skin tone, global
/// (docs/phase2/SPEC.md 6.1), spatial (6.2) or a mix of the two. Writes <c>&lt;new tile&gt;_tone_&lt;hash&gt;.png</c> per body tile and
/// <c>tone-report_&lt;hash&gt;.json</c>, plus the job log <c>tone-log_&lt;hash&gt;.txt</c>. With <c>direction: face</c>
/// (T9-5) it goes the other way: the look's face diffuse is moved onto the new set's body tone and
/// written as <c>&lt;face&gt;_tone_&lt;hash&gt;.png</c>; the body tiles are only read.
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
/// <para>Direction (T9-5, parameter <c>direction</c>): <c>body</c> (the default, and everything above)
/// edits the new set's body tiles toward the original's tone. <c>face</c> edits the original's face
/// tile instead: give the face diffuse after the new set's tiles (before the .dsf files). The
/// statistics are still the two sets' body tiles, and the face gets the transform that moves the
/// original's body tone onto the new set's (<c>Fit(new, original)</c>, the inverse direction of the
/// body mode), so the face keeps its own relation to the body it was made with (a face a little
/// redder than its body stays a little redder). The face tile's gutter beyond the pad stays
/// bit-identical; it has no nails. Global only: the spatial mode carries one set's tone map onto the
/// same tile of the other set, and the body set's face isn't used. The inter-tile seam check doesn't
/// apply (no body tile is edited); the face|torso seam is the neck-seam job's.</para>
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>direction</c>: <c>body</c> (default) or <c>face</c>, see above.</item>
/// <item><c>tiles</c>: comma-separated body tiles, default <c>torso,limbs,genitals</c>.</item>
/// <item><c>newOnlyTiles</c> (T5-6): tiles of <c>tiles</c> the original has no map for (a look without a
/// genitals diffuse). Give no original input for them (the original's inputs are the other tiles, in
/// <c>tiles</c> order; the new set's are all of <c>tiles</c>). The statistics are measured on the tiles
/// both sets have, and a new-only tile gets the same transform, so it doesn't stay at the new set's tone.
/// In the spatial mode it gets the global transform only. Not with direction face. Default none.</item>
/// <item><c>strength</c>: 0 (the new set unchanged, bit-identical) to 1 (default).</item>
/// <item><c>mode</c>: <c>global</c> (default) or <c>spatial</c>. Spatial is <c>base(O) + detail(N)</c>:
/// each island's masked low-pass in Lab from the original, its detail from the new set, so the
/// original's tone map (blush, tan lines or none) carries across. Needs O and N tiles of one size.</item>
/// <item><c>mix</c>: 0 (global output, byte-identical to the global mode) to 1 (spatial output),
/// blended in Lab; default 0 in global mode and 1 in spatial mode.</item>
/// <item><c>spatialSigma</c>: σ_tone of the low-pass in texels at 4096, scaled with the tile (default 60).</item>
/// <item><c>spatialSeams</c>: <c>stitch</c> (default, T5-4) continues each island's low-pass across its
/// seams in the UV set's seam table (<see cref="ToneSeamStitch"/>), so the base doesn't step at a seam;
/// <c>island</c> blurs each island on its own (as T5-2 built it). Needs the UV set; without it, or for a
/// tile without UV data, islands are blurred on their own.</item>
/// <item><c>abTransfer</c>: <c>chroma</c> (default since T5-5: polar; every texel's chroma scaled by the
/// ratio of the sets' mean chroma, and its hue moved onto the original's circular mean hue with the hue
/// spread matched; no a/b offset, so less saturated parts such as palms and knees keep their share of
/// colour and don't go grey), <c>separate</c> (one scale and offset per channel, the T5-1 default; gives the T5-1 bytes)
/// or <c>joint</c> (Monge–Kantorovich linear map on a and b). L is matched per channel in all three.
/// It shapes the global transform: in the spatial mode it applies to the global part of a mix and to
/// the global fallbacks; the spatial part itself, <c>base(O) + detail(N)</c>, carries the original's
/// local colour as it is. With direction face the default stays <c>separate</c> (chroma there has no
/// checked review sheet yet); <c>chroma</c> may be asked for and runs the same fit the other way.</item>
/// <item><c>minScale</c>, <c>maxScale</c>: the clamp on σO/σN, default 0.7 and 1.3.</item>
/// <item>Feature keep (T5-6, <see cref="ToneFeatureKeep"/>; all off by default, so a job without them
/// writes the bytes it wrote before): <c>featureChroma</c> 0 to 1 gives texels whose chroma in the new set
/// lies clearly above the skin's (above its skin chroma at the <c>featureKnee</c> percentile, or more than
/// a spread above the ordinary skin around them) that share of the chroma the transform took from the
/// excess back, through a soft knee; ordinary skin keeps the transform's result exactly.
/// <c>featureDarkness</c> 0 to 1 does the same on L for texels more than a spread darker than the ordinary
/// skin around them, against the L scale (only when it is below 1). <c>featureKnee</c>: the global knee
/// percentile, 50 to 99, default 95. <c>featureSoftness</c>: the knees' width in skin spreads, default 1.
/// <c>featureSigma</c>: the σ of the local ordinary skin level in texels at 4096, default 100. On a tile
/// with UV data the keep fades out toward the island edges (from 1σ to 0.25σ from the gutter), so every
/// seam keeps its T5-5 step. <c>saturation</c> −0.5 to 1: a whole-body chroma change after the match (a
/// comparison variant: it changes ordinary skin too, and with it the neck seam; the seam check's capped
/// fallback drops it, like any chroma raise). The selection comes from
/// colour statistics only, never from region masks. They shape the global transform, like abTransfer.</item>
/// <item><c>featureColour</c> (T5-6, <see cref="ToneFeatureColour"/>): the colour of nipples, areolas and the
/// genitals' mucosa after the match. <c>skin</c> (default): as the transform and the feature keep made them;
/// the bytes are those of a job without it. <c>natural</c> and <c>vibrant</c>: moved to that choice's target
/// colours for the toned skin (<see cref="ToneFeatureStyle"/>), only when the body becomes clearly lighter and
/// pale. <c>look</c>: the original's own nipple colour, and its own mucosa colour when it has a genitals
/// tile (natural where they can't be measured). Found with the figure's areola region and the set's own
/// colours, so it needs the UV set; not with direction face. It is applied last, also after a spatial mix.</item>
/// <item><c>trim</c>: trimmed-mean cut per end, default 0.05. <c>outlierSigma</c>: default 2.5.</item>
/// <item><c>feather</c>: the nail feather in texels at 4096, scaled with the tile (default 4).</item>
/// <item><c>dither</c>: triangular dither on edited texels, default true; the job's seed drives it.</item>
/// <item><c>bitDepth</c>: 8 or 16; default each new tile's own.</item>
/// <item><c>cache</c>: a folder for the UV map and region mask caches; it doesn't change the result.</item>
/// <item><c>withoutUvSet</c>: true runs without the .dsf inputs: no nail protection, no island
/// map, no padding (the default refuses that, because nails would be tone-matched too).</item>
/// </list>
/// <para>Seam check (SPEC 6.3): with the UV set, the mean ΔE across the <c>torso|limbs</c> and
/// <c>torso|genitals</c> seams is measured in the new set and in the output (<see cref="ToneSeamCheck"/>).
/// When the output is worse than the new set (mean or any part by more than ΔE 0.5, or the 90th
/// percentile of the per-sample increase above 0.75) on either, the job falls back: a
/// spatial or mixed run to the global mode, then the global mode with the spread scales capped at 1.
/// When that fails too, only the job log is written. The result goes into the job log and the report's
/// <c>seamCheck</c>. torso|genitals isn't measured while the genitals tile has no UV data (O7).
/// Parameter <c>seamCheck</c>: <c>fallback</c> (default, as above) or <c>warn</c> (write the output as
/// asked and put a warning in the log and the report: an explicit opt-out, for review or for a seam
/// leveled afterwards).</para>
/// </remarks>
public sealed class ToneMatchJob : IJobHandler
{
    public const string TypeName = "tone-match";

    public static readonly IReadOnlyList<string> BodyTiles = ["torso", "limbs", "genitals"];

    /// <summary>The <c>direction</c> values (T9-5): the body onto the face's tone (default), or the face onto the body's.</summary>
    public const string DirectionBody = "body", DirectionFace = "face";

    /// <summary>The tile edited with <c>direction: face</c>.</summary>
    public const string FaceTile = "face";

    /// <summary>The a/b transfer when the job gives none (T5-5; before it, <c>separate</c>).</summary>
    public const string DefaultAbTransfer = "chroma";

    /// <summary>
    /// The a/b transfer for <c>direction: face</c> when the job gives none: still <c>separate</c>, until the
    /// chroma transfer has a checked review sheet in that direction (T5-5).
    /// </summary>
    public const string DefaultFaceAbTransfer = "separate";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["direction", "tiles", "newOnlyTiles", "strength", "mode", "mix", "spatialSigma", "spatialSeams", "abTransfer", "minScale", "maxScale", "trim", "outlierSigma", "feather", "dither", "bitDepth", "cache", "withoutUvSet", "seamCheck",
            .. FeatureParameters];

    /// <summary>The T5-6 feature keep's parameters (all off by default, so a job without them writes the T5-5 bytes).</summary>
    public static readonly string[] FeatureParameters = ["featureColour", "featureChroma", "featureDarkness", "featureKnee", "featureSoftness", "featureSigma", "saturation"];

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
        var direction = (p.GetString("direction", DirectionBody) ?? DirectionBody).ToLowerInvariant();
        if (direction is not (DirectionBody or DirectionFace))
            throw new JobException($"{TypeName}: direction is {DirectionBody} (the new body onto the original's tone) or {DirectionFace} (the original's face onto the new body's tone), not \"{direction}\".");
        var toFace = direction == DirectionFace;
        var newOnly = p.Has("newOnlyTiles") ? ParseTiles(p.GetString("newOnlyTiles", "")!) : new List<string>();
        if (newOnly.FirstOrDefault(t => !tiles.Contains(t)) is { } strayTile)
            throw new JobException($"{TypeName}: newOnlyTiles names {strayTile}, which isn't in tiles ({string.Join(", ", tiles)}).");
        if (newOnly.Count >= tiles.Count)
            throw new JobException($"{TypeName}: newOnlyTiles leaves no tile both sets have; the tone is measured on those.");
        if (toFace && newOnly.Count > 0)
            throw new JobException($"{TypeName}: newOnlyTiles means nothing with direction face (no body tile is edited).");
        // The tiles the original has (the statistics are measured on these, in both sets), and each tile's
        // original input (-1 for a new-only tile).
        var paired = tiles.Where(t => !newOnly.Contains(t)).ToList();
        int OriginalInput(string tile) => paired.IndexOf(tile);
        var abDefault = toFace ? DefaultFaceAbTransfer : DefaultAbTransfer;
        var abMode = (p.GetString("abTransfer", abDefault) ?? abDefault).ToLowerInvariant();
        if (abMode is not ("separate" or "joint" or "chroma"))
            throw new JobException($"{TypeName}: abTransfer is chroma (the default for direction body), separate (the default for direction face) or joint, not \"{abMode}\".");
        var transformOptions = new ToneTransformOptions
        {
            Strength = p.GetDouble("strength", 1),
            MinScale = p.GetDouble("minScale", ToneTransformOptions.DefaultMinScale),
            MaxScale = p.GetDouble("maxScale", ToneTransformOptions.DefaultMaxScale),
            JointAb = abMode == "joint",
            ChromaAb = abMode == "chroma",
            FeatureChroma = p.GetDouble("featureChroma", 0),
            FeatureDarkness = p.GetDouble("featureDarkness", 0),
            FeatureKnee = p.GetDouble("featureKnee", ToneTransformOptions.DefaultFeatureKnee),
            FeatureSoftness = p.GetDouble("featureSoftness", ToneTransformOptions.DefaultFeatureSoftness),
            FeatureSigma = p.GetDouble("featureSigma", ToneTransformOptions.DefaultFeatureSigma),
            Saturation = p.GetDouble("saturation", 0),
        };
        var featureColour = (p.GetString("featureColour", ToneFeatureStyle.Skin) ?? ToneFeatureStyle.Skin).ToLowerInvariant();
        if (!ToneFeatureStyle.Names.Contains(featureColour))
            throw new JobException($"{TypeName}: featureColour is {string.Join(", ", ToneFeatureStyle.Names)}, not \"{featureColour}\".");
        var coloursFeatures = featureColour != ToneFeatureStyle.Skin;
        if (coloursFeatures && toFace)
            throw new JobException($"{TypeName}: featureColour means nothing with direction face (no body tile is edited).");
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
        if (toFace && mix > 0)
            throw new JobException($"{TypeName}: direction face is global only (the spatial mode carries a tone map onto the same tile of the other set, and the face has none there); use mode global.");
        if (toFace && p.Has("seamCheck"))
            throw new JobException($"{TypeName}: seamCheck means nothing with direction face: no body tile is edited, so no body seam can change.");
        var spatialSigma = p.GetDouble("spatialSigma", ToneSpatial.DefaultSigma);
        if (!(spatialSigma is >= 4 and <= 512))
            throw new JobException($"{TypeName}: spatialSigma is 4 to 512 texels (at 4096), not {spatialSigma}.");
        if (mix == 0 && p.Has("spatialSigma"))
            throw new JobException($"{TypeName}: spatialSigma means nothing in the global mode (mix 0).");
        var spatialSeams = (p.GetString("spatialSeams", "stitch") ?? "stitch").ToLowerInvariant();
        if (spatialSeams is not ("stitch" or "island"))
            throw new JobException($"{TypeName}: spatialSeams is stitch or island, not \"{spatialSeams}\".");
        if (mix == 0 && p.Has("spatialSeams"))
            throw new JobException($"{TypeName}: spatialSeams means nothing in the global mode (mix 0).");
        var seamCheckMode = (p.GetString("seamCheck", "fallback") ?? "fallback").ToLowerInvariant();
        if (seamCheckMode is not ("fallback" or "warn"))
            throw new JobException($"{TypeName}: seamCheck is fallback or warn, not \"{seamCheckMode}\".");
        var dither = p.GetBool("dither", true);
        int? bitDepth = p.Has("bitDepth") ? p.GetInt("bitDepth", 8) : null;
        if (bitDepth is not (null or 8 or 16))
            throw new JobException($"{TypeName}: bitDepth is 8 or 16, not {bitDepth}.");

        var inputs = context.Inputs;
        var withoutUv = p.GetBool("withoutUvSet", false);
        if (coloursFeatures && withoutUv)
            throw new JobException($"{TypeName}: featureColour {featureColour} needs the UV set: the nipples' place comes from the figure.");
        var images = paired.Count + tiles.Count + (toFace ? 1 : 0);
        var dsfCount = inputs.Count(i => i.Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase));
        if (withoutUv ? inputs.Count != images || dsfCount != 0 : inputs.Count != images + 2 || dsfCount != 2
            || !inputs[images].Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase) || !inputs[images + 1].Source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase))
        {
            var face = toFace ? ", then the original's face diffuse" : "";
            var news = newOnly.Count > 0 ? $"the new set's {tiles.Count} ({string.Join(", ", tiles)})" : "the new set's";
            throw new JobException(withoutUv
                ? $"{TypeName}: give the original's {paired.Count} tile(s) ({string.Join(", ", paired)}), then {news}{face}, and no .dsf files (withoutUvSet is true)."
                : $"{TypeName}: give the original's {paired.Count} tile(s) ({string.Join(", ", paired)}), then {news}{face}, then the figure .dsf and the UV set .dsf " +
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
        var newWidths = new Dictionary<string, int>();
        var newMasks = new Dictionary<string, TileMasks>();
        // T5-6: a new-only tile (newOnlyTiles: the original has no map for it) isn't measured, so both
        // sets' statistics cover the same tiles; it gets the same transform as the others.
        for (var k = 0; k < tiles.Count; k++)
        {
            context.Report($"Measuring the {tiles[k]} tone");
            var n = Load(inputs[paired.Count + k], tiles[k], "new set");
            var nm = masks.For(tiles[k], n.Image, notes);
            newWidths[tiles[k]] = n.Image.Width;
            newMasks[tiles[k]] = nm;
            var ok = OriginalInput(tiles[k]);
            if (ok < 0)
                continue;
            var o = Load(inputs[ok], tiles[k], "original");
            var om = masks.For(tiles[k], o.Image, notes);
            original.Add(o.Image, om.Stats);
            incoming.Add(n.Image, nm.Stats);
        }
        if (newOnly.Count > 0)
            notes.Add($"newOnlyTiles (T5-6): the original has no {string.Join(", ", newOnly)} map; the tone was measured on {string.Join(", ", paired)} in both sets, and {string.Join(", ", newOnly)} got the same transform.");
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
        // Body: the new set onto the original's tone. Face: the original's tone onto the new set's,
        // applied to the original's face (the same fit with the roles swapped).
        var (target, from) = toFace ? (statsN, statsO) : (statsO, statsN);
        var transform = ToneTransform.Fit(target, from, transformOptions);
        if (transform.JointFellBack)
            notes.Add("abTransfer joint: a covariance was degenerate (no spread in a or b, or a and b fully correlated), so separate per-channel scales were used.");

        // T5-6: the target colours of nipples and mucosa; none when the figure has no areola region.
        var centres = coloursFeatures ? masks.NippleCentres(notes) : null;
        var style = centres is null ? null : featureColour switch
        {
            ToneFeatureStyle.Vibrant => ToneFeatureStyle.VibrantStyle,
            ToneFeatureStyle.Look => LookStyle(centres),
            _ => ToneFeatureStyle.NaturalStyle,
        };

        // The inter-tile seam check (SPEC 6.3) reads the UV set's seam table, built at the largest
        // figure tile of the new set (its samples are about one texel apart there).
        var (seamTable, noTable) = toFace
            ? (null, "direction face: no body tile is edited, so no body seam can change")
            : SeamTableFor(source, tiles, newWidths, cacheFolder);
        var seamDepth = SeamCheck.DefaultDepth(seamTable?.Resolution ?? 4096);
        var seamWindow = new ToneSeamCheck(seamTable, tiles, seamDepth, noTable).Window;

        // T5-4: the spatial base continued across the seams (every seam of the table between two job
        // tiles with UV data). Links come from the region maps; the colours are read here, one tile at
        // a time, before any output is made.
        ToneSeamStitch? stitch = null;
        var stitchIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (mix > 0 && transformOptions.Strength == 0 && spatialSeams == "stitch")
            notes.Add("spatialSeams stitch: not built at strength 0 (nothing is edited).");
        if (mix > 0 && transformOptions.Strength > 0 && spatialSeams == "stitch")
        {
            var stitched = paired.Where(t => newMasks[t].Maps is not null).ToList();
            if (seamTable is null || stitched.Count == 0)
            {
                notes.Add($"spatialSeams stitch: {noTable ?? "no seam table"}; each island's base was blurred on its own.");
            }
            else
            {
                var stitchTiles = stitched.Select(t => new ToneStitchTile(t, newWidths[t], newWidths[t], newMasks[t].Regions,
                    ToneMasks.Scaled((float)spatialSigma, newWidths[t]))).ToList();
                stitch = ToneSeamStitch.FromSeamTable(seamTable, stitchTiles);
                for (var j = 0; j < stitched.Count; j++)
                {
                    var t = stitched[j];
                    context.Report($"Stitching the {t} seams");
                    stitchIndex[t] = j;
                    var o = Load(inputs[OriginalInput(t)], t, "original");
                    var n = Load(inputs[paired.Count + tiles.IndexOf(t)], t, "new set");
                    if (!o.Image.SameSize(n.Image))
                        throw new JobException($"{TypeName}: the spatial mode needs the original's and the new set's {t} tile at one size " +
                            $"({o.Image.Width}×{o.Image.Height} and {n.Image.Width}×{n.Image.Height}); resize one first, or use mode global.");
                    stitch.Gather(j, o.Image, n.Image);
                }
                var counts = string.Join(", ", stitched.Select((t, j) => $"{t} {stitch.LinkCount(j)}"));
                notes.Add($"spatialSeams stitch (T5-4): each island's base continues across its seams ({stitch.Samples} seam samples on {string.Join(", ", stitched)}; apron texels {counts}).");
            }
        }

        // What to try, in order, until the seams pass: the job as asked; then, for a spatial or mixed
        // run, the global mode (one transform for every tile keeps the new set's seams); then the
        // global mode with the spread scales capped at 1 (an affine Lab map with no scale above 1
        // can't widen a step). When every attempt fails, nothing is written.
        var attempts = new List<Attempt> { new(mix, transform, transformOptions.MaxScale) };
        if (seamTable is not null && seamCheckMode == "fallback")
        {
            if (mix > 0)
                attempts.Add(new(0, transform, transformOptions.MaxScale));
            if (transformOptions.MaxScale > 1 || transformOptions.ChromaAb)
            {
                var capped = ToneTransform.Fit(target, from, new ToneTransformOptions
                {
                    Strength = transformOptions.Strength,
                    MinScale = transformOptions.MinScale,
                    MaxScale = 1,
                    JointAb = transformOptions.JointAb,
                    ChromaAb = transformOptions.ChromaAb,
                    MaxChromaRatio = 1, // nor may the chroma be raised
                    FeatureChroma = transformOptions.FeatureChroma,
                    FeatureDarkness = transformOptions.FeatureDarkness,
                    FeatureKnee = transformOptions.FeatureKnee,
                    FeatureSoftness = transformOptions.FeatureSoftness,
                    FeatureSigma = transformOptions.FeatureSigma,
                    // No saturation boost either (T5-6): the fallback exists to keep the seams, and a whole-body
                    // chroma raise is what MaxChromaRatio 1 rules out.
                });
                if (!capped.Matrix.SequenceEqual(transform.Matrix) || !capped.Offset.SequenceEqual(transform.Offset) || !Equals(capped.Chroma, transform.Chroma)
                    || !Equals(capped.Features, transform.Features))
                    attempts.Add(new(0, capped, 1));
            }
        }

        // What is edited: the new set's body tiles, or (direction face) the original's face. K is the
        // original's input of the tile (for the spatial mode), −1 for the face and a new-only tile.
        List<(string Tile, int K, int Input)> edited = toFace
            ? [(FaceTile, -1, images - 1)]
            : [.. tiles.Select((t, k) => (t, OriginalInput(t), paired.Count + k))];
        Produced? produced = null;
        var tried = new List<(Attempt Attempt, IReadOnlyList<ToneSeamResult> Seams)>();
        // T5-6: each tile's local ordinary skin level, kept across the attempts (it depends only on the
        // tile and the knees, not on the attempt's transform); only when there is more than one attempt.
        var levelCache = attempts.Count > 1 ? new Dictionary<(string Tile, double Chroma, double L, double Sigma), float[][]?>() : null;
        foreach (var attempt in attempts)
        {
            context.Report(tried.Count == 0 ? "Matching the tone" : "Matching the tone again (seam check fallback)");
            var run = Produce(attempt);
            tried.Add((attempt, run.Seams));
            if (run.Seams.All(s => s.Passed) || seamCheckMode == "warn")
            {
                produced = run;
                break;
            }
        }
        var requested = attempts[0];
        if (produced is null)
        {
            // Only the log is written (no image, no report): it says what was tried and why it failed.
            WriteLog(null);
            throw new JobException($"{TypeName}: every attempt makes an inter-tile seam worse than the new set by more than dE {ToneSeamCheck.MaxAdded.ToString("0.0", CultureInfo.InvariantCulture)} " +
                $"(SPEC 6.3), so nothing was written. {string.Join(" ", tried.Select(t => $"{t.Attempt.Describe()}: {string.Join("; ", t.Seams.Where(s => s.Measured).Select(s => s.Describe()))}."))} " +
                "Try a lower strength. The job log (tone-log) has the details.");
        }
        var final = produced.Attempt;
        var warned = !produced.Seams.All(s => s.Passed);
        if (warned)
        {
            notes.Add($"WARNING (seamCheck warn): {string.Join(" and ", produced.Seams.Where(s => !s.Passed).Select(s => s.Name))} is worse than the new set " +
                $"({string.Join("; ", produced.Seams.SelectMany(s => s.Failures))}, SPEC 6.3); written as asked. The default, seamCheck fallback, would not have written this.");
        }
        if (tried.Count > 1)
        {
            notes.Add($"Seam check (SPEC 6.3): {tried[0].Attempt.Describe()} made {string.Join(" and ", tried[0].Seams.Where(s => !s.Passed).Select(s => s.Name))} worse " +
                $"than the new set ({string.Join("; ", tried[0].Seams.SelectMany(s => s.Failures))}); the output is {final.Describe()} instead.");
        }

        var finalMix = final.Mix;
        var report = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["mode"] = ModeName(finalMix),
            ["requestedMode"] = ModeName(requested.Mix),
            ["abTransfer"] = abMode,
            ["strength"] = transformOptions.Strength,
            ["tiles"] = produced.TileRecords,
            ["original"] = Stats(statsO),
            ["new"] = Stats(statsN),
            ["result"] = Stats(produced.Stats),
            ["meanDeltaE"] = new JsonObject
            {
                ["newToOriginal"] = Round(ColorSpace.DeltaE76(statsN.MeanLab, statsO.MeanLab)),
                ["resultToOriginal"] = Round(ColorSpace.DeltaE76(produced.Stats.MeanLab, statsO.MeanLab)),
            },
            ["transform"] = new JsonObject
            {
                ["matrix"] = Numbers(final.Transform.Matrix),
                ["offset"] = Numbers(final.Transform.Offset),
                ["rawScales"] = Numbers(final.Transform.RawScales),
                ["clamped"] = new JsonArray(final.Transform.Clamped.Select(c => (JsonNode)c).ToArray()),
            },
            ["notes"] = new JsonArray(notes.Distinct().Select(n => (JsonNode)n).ToArray()),
        };
        if (toFace)
            report.Insert(1, "direction", DirectionFace); // only then, so a body run's report stays as it was
        if (final.Transform.Chroma is { } chromaFit)
        {
            // T5-5, only in chroma mode, so a separate or joint run's report stays as T5-1 wrote it.
            // "from" is the set the transform is fitted from (the new set; the original with direction face).
            report["chroma"] = new JsonObject
            {
                ["ratio"] = Round(chromaFit.Ratio),
                ["rawRatio"] = Round(chromaFit.RawRatio),
                ["hueShift"] = Round(chromaFit.HueShift),
                ["rawHueShift"] = Round(chromaFit.RawHueShift),
                ["ratioClamped"] = chromaFit.RatioClamped,
                ["hueClamped"] = chromaFit.HueClamped,
                ["hueSpreadScale"] = Round(chromaFit.HueScale),
                ["rawHueSpreadScale"] = Round(chromaFit.RawHueScale),
                ["hueSpreadScaleClamped"] = chromaFit.HueScaleClamped,
                ["meanChroma"] = new JsonObject
                {
                    ["original"] = RoundOrNull(statsO.MeanChroma),
                    ["new"] = RoundOrNull(statsN.MeanChroma),
                    ["result"] = RoundOrNull(produced.Stats.MeanChroma),
                },
                ["meanHue"] = new JsonObject
                {
                    ["original"] = RoundOrNull(statsO.MeanHue),
                    ["new"] = RoundOrNull(statsN.MeanHue),
                    ["result"] = RoundOrNull(produced.Stats.MeanHue),
                },
            };
        }
        if (final.Transform.Features is { } features)
        {
            // T5-6, only when a feature option is on, so a run without them keeps the T5-5 report.
            report["features"] = new JsonObject
            {
                ["featureChroma"] = transformOptions.FeatureChroma,
                ["featureDarkness"] = transformOptions.FeatureDarkness,
                ["featureKnee"] = transformOptions.FeatureKnee,
                ["featureSoftness"] = transformOptions.FeatureSoftness,
                ["featureSigma"] = transformOptions.FeatureSigma,
                ["saturation"] = transformOptions.Saturation,
                ["chromaKnee"] = Round(features.ChromaKnee),
                ["chromaSpread"] = Round(features.ChromaSpread),
                ["darkKnee"] = Round(features.DarkKnee),
                ["lightSpread"] = Round(features.LightSpread),
                ["ordinaryChroma"] = Round(features.OrdinaryChroma),
                ["ordinaryL"] = Round(features.OrdinaryL),
            };
        }
        if (coloursFeatures)
        {
            report["featureColour"] = new JsonObject
            {
                ["style"] = featureColour,
                ["nipple"] = style is null ? null : Target(style.Nipple),
                ["mucosa"] = style is null ? null : Target(style.Mucosa),
                ["amount"] = Round(produced.FeatureAmount),
                ["areas"] = new JsonArray(produced.Features.Select(f => (JsonNode)new JsonObject
                {
                    ["area"] = f.Area,
                    ["texels"] = f.Texels,
                    ["skin"] = Numbers([f.Skin.L, f.Skin.A, f.Skin.B]),
                    ["before"] = Numbers([f.Before.L, f.Before.A, f.Before.B]),
                    ["after"] = Numbers([f.After.L, f.After.A, f.After.B]),
                }).ToArray()),
            };
        }
        if (newOnly.Count > 0)
            report["newOnlyTiles"] = new JsonArray(newOnly.Select(t => (JsonNode)t).ToArray());
        if (toFace && produced.Before is { } faceBefore)
        {
            // The face before and after: how far it moved (result above is the face after).
            report["faceBefore"] = Stats(faceBefore);
            report["meanDeltaE"]!["faceMoved"] = Round(ColorSpace.DeltaE76(faceBefore.MeanLab, produced.Stats.MeanLab));
        }
        if (finalMix > 0)
        {
            // Added only for the spatial mode, so a global run's report stays as T5-1 wrote it.
            report["mix"] = finalMix;
            report["spatialSigma"] = spatialSigma;
            // As asked; spatialSeamsBuilt says whether the stitch ran (not without a seam table, or at strength 0).
            report["spatialSeams"] = spatialSeams;
            report["spatialSeamsBuilt"] = stitch is not null;
        }
        report["seamCheck"] = new JsonObject
        {
            ["maxAdded"] = ToneSeamCheck.MaxAdded,
            ["depth"] = seamDepth,
            ["window"] = seamWindow,
            ["fellBack"] = tried.Count > 1,
            ["onFailure"] = seamCheckMode,
            ["passed"] = !warned,
            ["seams"] = SeamRecords(produced.Seams),
            ["attempts"] = new JsonArray(tried.Select(t => (JsonNode)new JsonObject
            {
                ["mode"] = ModeName(t.Attempt.Mix),
                ["mix"] = t.Attempt.Mix,
                ["maxScale"] = t.Attempt.MaxScale,
                ["passed"] = t.Seams.All(s => s.Passed),
                ["seams"] = SeamRecords(t.Seams),
            }).ToArray()),
        };

        foreach (var (name, bytes) in produced.Pending)
            context.Output.Write(name, ".png", bytes);
        context.Output.Write("tone-report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        WriteLog(produced);

        // The job log: what was asked, what was written, and every attempt's seam check (SPEC 6.3).
        void WriteLog(Produced? written)
        {
            var warnedHere = written is not null && !written.Seams.All(s => s.Passed);
            var log = new StringBuilder();
            var outcome = written is null ? "nothing written: every attempt failed the seam check" : $"written {written.Attempt.Describe()}";
            log.AppendLine(Invariant($"tone-match: asked {requested.Describe()}, {outcome}; strength {transformOptions.Strength}, abTransfer {abMode}, tiles {string.Join(",", tiles)}"));
            if (transformOptions.KeepsFeatures)
                log.AppendLine(Invariant($"feature keep (T5-6): featureChroma {transformOptions.FeatureChroma}, featureDarkness {transformOptions.FeatureDarkness}, featureKnee {transformOptions.FeatureKnee}, featureSoftness {transformOptions.FeatureSoftness}, featureSigma {transformOptions.FeatureSigma}, saturation {transformOptions.Saturation}"));
            if (coloursFeatures)
                log.AppendLine(Invariant($"feature colour (T5-6): {featureColour}{(written is null ? "" : Invariant($", amount {written.FeatureAmount:0.00}, {written.Features.Count} area(s) coloured"))}"));
            if (toFace)
                log.AppendLine("direction face: the original's face onto the new set's body tone (statistics from the body tiles of both sets); the body tiles are not edited");
            if (written is not null && toFace && written.Before is { } before)
                log.AppendLine(Invariant($"mean dE between the bodies: {ColorSpace.DeltaE76(statsN.MeanLab, statsO.MeanLab):0.00}; the face moved by {ColorSpace.DeltaE76(before.MeanLab, written.Stats.MeanLab):0.00}"));
            else if (written is not null)
                log.AppendLine(Invariant($"mean dE to the original: new set {ColorSpace.DeltaE76(statsN.MeanLab, statsO.MeanLab):0.00}, output {ColorSpace.DeltaE76(written.Stats.MeanLab, statsO.MeanLab):0.00}"));
            log.AppendLine(Invariant($"seam check (SPEC 6.3; mean dE76 across the seam, {seamDepth} texel(s) deep on each side after the first, averaged over {seamWindow} samples either way along it; the output may be worse than the new set by at most {ToneSeamCheck.MaxAdded:0.0} on the seam's mean and on each part's, and by at most {ToneSeamCheck.MaxLocalAdded:0.00} at the 90th percentile of the samples):"));
            foreach (var (attempt, seams) in tried)
            {
                log.AppendLine($"  {attempt.Describe()}: {(seams.All(s => s.Passed) ? "passed" : warnedHere ? "FAILED (written anyway: seamCheck warn)" : "FAILED")}");
                foreach (var seam in seams)
                {
                    log.AppendLine("    " + seam.Describe());
                    foreach (var part in seam.Parts)
                        log.AppendLine(Invariant($"      {part.Label}: {part.MeanBefore:0.00} -> {part.MeanAfter:0.00} ({part.Added:+0.000;-0.000;+0.000}), {part.Samples} samples"));
                }
            }
            foreach (var note in notes.Distinct())
                log.AppendLine("note: " + note);
            context.Output.Write("tone-log", ".txt", new UTF8Encoding(false).GetBytes(log.ToString().Replace("\r\n", "\n")));
        }

        // One transform for every texel of every tile; nails kept; islands re-padded. Outputs are
        // encoded here and written only once every tile, the result statistics and the seam check
        // succeeded, so a failure leaves nothing behind.
        float[][]? LevelFor(string tile, ToneFeatureKeep? features, PlanarImage image, TileMasks tileMasks)
        {
            if (features is null || !features.NeedsLocalLevel)
                return null;
            var key = (tile, features.OrdinaryChroma, features.OrdinaryL, features.Sigma);
            if (levelCache is not null && levelCache.TryGetValue(key, out var cached))
                return cached;
            var level = features.LocalLevel(image, tileMasks.Regions, fadeEdges: tileMasks.Island is not null);
            if (levelCache is not null)
                levelCache[key] = level;
            return level;
        }

        // T5-6, featureColour look: the original's own nipple and mucosa colours, read from its maps.
        ToneFeatureStyle LookStyle((double X, double Y)[] at)
        {
            var natural = ToneFeatureStyle.NaturalStyle;
            ToneFeatureTarget? nipple = null, mucosa = null;
            if (paired.Contains("torso"))
                nipple = ToneFeatureColour.MeasureNipples(Load(inputs[OriginalInput("torso")], "torso", "original").Image, at);
            if (paired.Contains("genitals"))
            {
                var o = Load(inputs[OriginalInput("genitals")], "genitals", "original").Image;
                if (o.Width == o.Height)
                    mucosa = ToneFeatureColour.MeasureMucosa(o, ToneFeatureColour.PlacesFrom(at, o.Width), masks.For("genitals", o, notes).Keep, MedianLab(statsO));
            }
            if (nipple is null)
                notes.Add("featureColour look: the original's nipples couldn't be measured; the natural colour was used for them.");
            if (mucosa is null)
                notes.Add("featureColour look: the original has no genitals map whose mucosa could be measured; the natural colour was used for it.");
            return new ToneFeatureStyle(nipple ?? natural.Nipple, mucosa ?? natural.Mucosa);
        }

        static Lab MedianLab(ToneStats s) => new(s.Median[0], s.Median[1], s.Median[2]);

        Produced Produce(Attempt attempt)
        {
            // The body's typical skin before and after this attempt's match decides how much of the feature
            // colour step applies (T5-6).
            var coloured = new List<ToneFeatureColourResult>();
            var skinIn = MedianLab(statsN);
            var skinOut = attempt.Transform.Apply(skinIn);
            if (attempt.Mix > 0)
            {
                // The spatial part gives the original's base colour, as far as its strength goes.
                double s = transformOptions.Strength, m = attempt.Mix;
                var o = MedianLab(statsO);
                skinOut = new Lab(
                    skinOut.L + m * (skinIn.L + s * (o.L - skinIn.L) - skinOut.L),
                    skinOut.A + m * (skinIn.A + s * (o.A - skinIn.A) - skinOut.A),
                    skinOut.B + m * (skinIn.B + s * (o.B - skinIn.B) - skinOut.B));
            }
            var featureAmount = style is null ? 0 : ToneFeatureColour.Amount(skinIn, skinOut, anySkin: featureColour == ToneFeatureStyle.Look);
            var pending = new List<(string Name, byte[] Bytes)>();
            var records = new JsonArray();
            var result = new ToneSampler(statsOptions);
            var before = toFace ? new ToneSampler(statsOptions) : null;
            var check = new ToneSeamCheck(seamTable, tiles, seamDepth, noTable);
            foreach (var (tile, k, inputIndex) in edited)
            {
                context.Report($"Transferring the {tile} tone");
                var input = inputs[inputIndex];
                var loaded = Load(input, tile, toFace ? "original" : "new set");
                var tileMasks = masks.For(tile, loaded.Image, notes);
                before?.Add(loaded.Image, tileMasks.Stats);
                var depth = bitDepth ?? loaded.BitDepth;
                float[][]? shift = null;
                if (attempt.Mix > 0 && transformOptions.Strength > 0 && k < 0 && !toFace)
                    notes.Add($"{tile}: the original has no map for it (newOnlyTiles), so it got the global transform only.");
                if (attempt.Mix > 0 && transformOptions.Strength > 0 && k >= 0)
                {
                    // Spatial (SPEC 6.2): base(O) − base(N) per island, the gutter, nails and any flat
                    // background taking no part. The original is read again here, one tile at a time.
                    var o = Load(inputs[k], tile, "original");
                    if (!o.Image.SameSize(loaded.Image))
                        throw new JobException($"{TypeName}: the spatial mode needs the original's and the new set's {tile} tile at one size " +
                            $"({o.Image.Width}×{o.Image.Height} and {loaded.Image.Width}×{loaded.Image.Height}); resize one first, or use mode global.");
                    var om = masks.For(tile, o.Image, notes);
                    ToneRegionApron? apronO = null, apronN = null;
                    if (stitch is not null && stitchIndex.TryGetValue(tile, out var at))
                    {
                        apronO = stitch.Apron(at, original: true);
                        apronN = stitch.Apron(at, original: false);
                    }
                    shift = ToneSpatial.BaseShift(o.Image, om.Regions, loaded.Image, tileMasks.Regions, ToneMasks.Scaled((float)spatialSigma, loaded.Image.Width), apronO, apronN);
                }
                var applyOptions = new ToneApplyOptions
                {
                    Dither = dither, BitDepth = depth, Seed = context.Seed, Stream = DitherStream(tile),
                    SpatialShift = shift, Mix = attempt.Mix, SpatialStrength = transformOptions.Strength,
                    FeatureLevel = LevelFor(tile, attempt.Transform.Features, loaded.Image, tileMasks),
                };
                var output = ToneApply.Apply(loaded.Image, attempt.Transform, tileMasks.Keep, applyOptions);
                if (featureAmount > 0 && tile == "torso")
                {
                    coloured.AddRange(ToneFeatureColour.ApplyNipples(loaded.Image, output, centres!, style!.Nipple, featureAmount));
                }
                else if (featureAmount > 0 && tile == "genitals" && output.Width == output.Height)
                {
                    var mucosa = ToneFeatureColour.ApplyMucosa(loaded.Image, output, ToneFeatureColour.PlacesFrom(centres!, output.Width), tileMasks.Keep,
                        skinIn, skinOut, style!.Mucosa, featureAmount, out var mucosaWeight);
                    if (mucosa is not null)
                        coloured.Add(mucosa);
                    if (mucosaWeight is not null && tileMasks.Keep is { } flat)
                        ToneFeatureColour.PadMucosa(output, mucosaWeight, flat);
                }
                if (tileMasks.Island is { } island && !ToneApply.IsUnchanged(attempt.Transform, applyOptions))
                    EdgePadding.Apply(output, island);
                result.Add(output, tileMasks.Stats);
                if (!toFace && tileMasks.Maps is { } tileMaps)
                    check.Add(tile, tileMaps, loaded.Image, Quantized(output, depth));
                var bytes = ImageIO.EncodePng(output, depth);
                pending.Add((input.Name + "_tone", bytes));
                var record = new JsonObject
                {
                    ["tile"] = tile,
                    ["output"] = OutputRules.HashedName(input.Name + "_tone", ".png", bytes),
                    ["width"] = loaded.Image.Width,
                    ["height"] = loaded.Image.Height,
                    ["bitDepth"] = depth,
                    ["uvData"] = tileMasks.Island is not null,
                    ["nailTexels"] = tileMasks.NailTexels,
                    ["gutterTexels"] = tileMasks.BackgroundTexels,
                    ["statsTexels"] = tileMasks.Stats.Count(v => v > 0.5f),
                };
                if (toFace)
                {
                    record.Insert(1, "face", input.Source);
                }
                else if (k >= 0)
                {
                    record.Insert(1, "original", inputs[k].Source);
                    record.Insert(2, "new", input.Source);
                }
                else
                {
                    record.Insert(1, "new", input.Source);
                    record.Insert(2, "newOnly", true);
                }
                records.Add(record);
            }
            ToneStats statsOut;
            ToneStats? statsBefore;
            try
            {
                statsOut = result.Compute();
                statsBefore = before?.Compute();
            }
            catch (InvalidOperationException e)
            {
                throw new JobException($"{TypeName}: the result's statistics: {e.Message}", e);
            }
            return new Produced(attempt, pending, records, statsOut, check.Results(), statsBefore) { Features = coloured, FeatureAmount = featureAmount };
        }
    }

    /// <summary>One way of producing the output: the mix and the transform (and the spread cap it was fitted with).</summary>
    private sealed record Attempt(double Mix, ToneTransform Transform, double MaxScale)
    {
        public string Describe() => Invariant($"mode {ModeName(Mix)}{(Mix is > 0 and < 1 ? $" (mix {Mix})" : "")}{(MaxScale == 1 && Mix == 0 ? " with the spread scales capped at 1" : "")}");
    }

    private sealed record Produced(Attempt Attempt, List<(string Name, byte[] Bytes)> Pending, JsonArray TileRecords, ToneStats Stats, IReadOnlyList<ToneSeamResult> Seams,
        ToneStats? Before = null)
    {
        /// <summary>The feature areas the colour step moved (T5-6), and how much of the step applied.</summary>
        public IReadOnlyList<ToneFeatureColourResult> Features { get; init; } = [];

        public double FeatureAmount { get; init; }
    }

    private static string ModeName(double mix) => mix == 0 ? "global" : mix == 1 ? "spatial" : "mix";

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The seam table for the seam check, or null and why not: no UV set, or fewer than two figure
    /// tiles with torso among them (the genitals tile has no UV data yet, O7).
    /// </summary>
    private static (SeamTable? Table, string? Why) SeamTableFor(UvMapSource? source, List<string> tiles, Dictionary<string, int> widths, string? cacheFolder)
    {
        if (source is null)
            return (null, "no UV set (withoutUvSet), so there is no seam table");
        var figureTiles = tiles.Where(t => VamTileTable.Default[t].Mesh == VamTile.FigureMesh).ToList();
        if (!figureTiles.Contains("torso") || figureTiles.Count < 2)
            return (null, "the job has fewer than two tiles with UV data, so no seam between them can be measured");
        var resolution = figureTiles.Max(t => widths[t]);
        try
        {
            return (cacheFolder is null
                ? SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, resolution)
                : new SeamTableCache(cacheFolder).GetOrBuild(source, VamTileTable.Default, resolution), null);
        }
        catch (Daz.DsfFormatException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    private static JsonArray SeamRecords(IReadOnlyList<ToneSeamResult> seams) => new(seams.Select(s => (JsonNode)(s.Measured
        ? new JsonObject
        {
            ["name"] = s.Name,
            ["samples"] = s.Samples,
            ["meanBefore"] = Round(s.MeanBefore),
            ["meanAfter"] = Round(s.MeanAfter),
            ["added"] = Round(s.Added),
            ["addedP90"] = Round(s.AddedP90),
            ["passed"] = s.Passed,
            ["failures"] = new JsonArray(s.Failures.Select(f => (JsonNode)f).ToArray()),
            ["parts"] = new JsonArray(s.Parts.Select(p => (JsonNode)new JsonObject
            {
                ["label"] = p.Label,
                ["samples"] = p.Samples,
                ["meanBefore"] = Round(p.MeanBefore),
                ["meanAfter"] = Round(p.MeanAfter),
            }).ToArray()),
        }
        : new JsonObject { ["name"] = s.Name, ["notMeasured"] = s.NotMeasured })).ToArray());

    /// <summary>The image as it will be written: each colour channel quantized to the output bit depth.</summary>
    private static PlanarImage Quantized(PlanarImage image, int bitDepth)
    {
        var copy = image.Clone();
        for (var c = 0; c < Math.Min(3, copy.Channels); c++)
        {
            var plane = copy[c];
            for (var i = 0; i < plane.Length; i++)
                plane[i] = bitDepth == 16 ? ImageIO.Quantize16(plane[i]) / 65535f : ImageIO.Quantize8(plane[i]) / 255f;
        }
        return copy;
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

    internal static List<string> ParseTiles(string text)
    {
        var tiles = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant()).ToList();
        if (tiles.Count == 0)
            throw new JobException($"{TypeName}: tiles names at least one of {string.Join(", ", BodyTiles)}.");
        foreach (var tile in tiles)
        {
            if (!BodyTiles.Contains(tile))
                throw new JobException($"{TypeName}: \"{tile}\" isn't a body tile; tiles are {string.Join(", ", BodyTiles)} (the face is edited with direction face, never listed in tiles).");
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

    private static JsonObject Target(ToneFeatureTarget t) => new() { ["darker"] = Round(t.Darker), ["moreChroma"] = Round(t.MoreChroma), ["hue"] = Round(t.Hue) };

    private static JsonArray Numbers(IEnumerable<double> values) => new(values.Select(v => (JsonNode)Round(v)).ToArray());

    private static double Round(double v) => Math.Round(v, 6);

    /// <summary>A rounded number, or null for NaN (JSON has no NaN): a hue that no texel has.</summary>
    private static JsonNode? RoundOrNull(double v) => double.IsNaN(v) ? null : Round(v);

    /// <summary>
    /// The masks of one tile image. <c>Keep</c> is 1 where the texel is left exactly as in the new set
    /// (gutter or flat background, nails), feathered round the nails, 0 where the transform applies.
    /// <c>Regions</c> is the spatial mode's region map: the island id, or −1 on the gutter, nail
    /// surfaces and a flat background (one region for a tile without UV data).
    /// </summary>
    private sealed record TileMasks(int[]? Island, float[]? Keep, float[] Stats, int NailTexels, int BackgroundTexels, int[] Regions, UvTileMaps? Maps = null);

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
            var masks = new TileMasks(maps.Island, keep, stats, kept.Count(v => v > 0.5f), maps.Island.Count(i => i < 0), islandRegions, maps);
            _built[(tile, w, h)] = masks;
            return masks;
        }

        /// <summary>The size the nipples' places are worked out at; as shares of the tile they hold for every size.</summary>
        private const int CentreResolution = 1024;

        /// <summary>The nipples' places on the torso tile (T5-6), or null with a note.</summary>
        public (double X, double Y)[]? NippleCentres(List<string> notes)
        {
            var torso = VamTileTable.Default["torso"];
            var areola = Areola(MaskJobInputs.Maps(source!, torso, CentreResolution, cache, TypeName), torso, notes);
            var centres = areola is null ? null : ToneFeatureColour.NippleCentres(areola, CentreResolution);
            if (centres is null)
                notes.Add("featureColour: the nipples' places weren't found on this figure, so nipples and genitals kept the colour the tone match gave them.");
            return centres;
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
