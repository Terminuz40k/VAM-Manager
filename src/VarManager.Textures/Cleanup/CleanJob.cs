using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Cleanup;

/// <summary>
/// "clean": the cleanup command (docs/phase2/SPEC.md 8, backlog T7-4). Finds blemishes (SPEC 8.2,
/// 8.3) and pubic hair (8.4) on one tile, merges the candidates that are switched on with the user's
/// fix masks, and fills every map of the tile together (diffuse, normal, specular, gloss; texture
/// rule 6) with <see cref="MultiMapFill"/>, one pass per task with that task's fill policies, then
/// levels the seams the edit touched (<see cref="SeamFixup"/>). Texels under the protect mask are
/// copied bit-identical on every map, whatever detection, fix masks or region masks say.
/// </summary>
/// <remarks>
/// Inputs: the figure .dsf, the UV set .dsf, then the tile's images in the order <c>roles</c> names
/// them. All images are square and the same size (the tile resolution).
/// <para>
/// The genitals tile (T7-8) has no UV table: its inputs are the genitals UV template, then the images,
/// with <c>femaleBase</c> naming VaM's FemaleBase folder (or the template, VaM's torsoD and genitalsD,
/// then the images). Its islands and regions come from the T11-8a masks (<see cref="GenitalCleanLayout"/>).
/// </para>
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>roles</c> (required): one per image input, comma-separated: <c>diffuse</c>, <c>normal</c>,
/// <c>specular</c>, <c>gloss</c> (at most one each, at least one map); <c>fix</c> (a user mask cleaned
/// as a blemish or scar, SPEC 8.5), <c>hair</c> (a user mask cleaned as hair, as painted),
/// <c>hairArea</c> (T7-6: an area where the hair strands are found and filled, never the skin between
/// them; the Cleanup tab sends a hair layer's generated region as one), <c>protect</c> (never
/// changed), <c>exclude</c> (never donates), any number of each; <c>region</c> (the donor region, at
/// most one); <c>torso</c> (genitals tile only: the look's torso diffuse, read but never changed: hair that
/// crosses the border is found on both sides, and the report gives the colour step at the border before
/// and after). A mask is grey (times alpha) or colour (the mean of R, G and B); above 0.5 counts.</item>
/// <item><c>tile</c> (required): face, torso, limbs or genitals.</item>
/// <item><c>femaleBase</c> (genitals tile): VaM's FemaleBase folder, read in place.</item>
/// <item><c>detect</c>: <c>blemish</c>, <c>pubic</c> (torso and genitals), both comma-separated, or
/// <c>none</c>; default <c>blemish</c>, plus <c>pubic</c> on the torso and the genitals. Detection needs the diffuse.
/// With a normal map the blemish search also runs on it (SPEC 8.3).</item>
/// <item><c>blemish</c>: an object of <c>blemish-detect</c> parameters (<c>deltaL</c>, <c>exclude</c>,
/// <c>normalThreshold</c>, …); <c>pubic</c>: an object of <c>pubic-detect</c> parameters
/// (<c>threshold</c>, <c>search</c>, <c>exclude</c>, <c>seams</c>, …). Defaults as in those jobs.</item>
/// <item><c>disable</c>: candidate ids switched off, comma-separated (<c>torso-d0003</c> blemish,
/// <c>torso-n0001</c> normal-map blemish, <c>torso-p0001</c> pubic hair region; the ids are those of the
/// candidate list, the same as <c>blemish-detect</c> gives). A switched-off candidate's texels are
/// protected (kept bit-identical on every map) except where the user's own fix or hair masks cover
/// them. An id this run didn't find is refused, so a stale list can't silently clean a spot.</item>
/// <item><c>detectOnly</c>: true writes the candidate list and the overlay and no maps.</item>
/// <item><c>fixRegions</c>, <c>hairRegions</c>, <c>protectRegions</c>: region mask names (comma-separated)
/// added to the fix, hair and protect masks.</item>
/// <item><c>blemishPolicies</c>, <c>hairPolicies</c>: the base-layer fill policy per map, written
/// <c>normal=keep,gloss=replace</c>. Blemishes (detected, <c>fix</c>): every map <c>replace</c> (a mole
/// is a local bump, SPEC 8.3). Hair (detected, <c>hair</c>): diffuse, specular and gloss
/// <c>replace</c>, normal <c>keep</c> (the mons stays, SPEC 8.4).</item>
/// <item><c>hairFill</c> (T7-6): <c>strands</c> (default) fills only the strands
/// (<see cref="PubicHairStrands"/>) inside the switched-on hair regions and the <c>hairArea</c> masks;
/// <c>region</c> fills them whole, as T7-4 did. <c>hair</c> masks are filled as given either way.</item>
/// <item><c>hairKeep</c> (T7-6): region masks never changed unless the user's own <c>fix</c> or
/// <c>hair</c> mask covers them, and left out of pubic detection; default <c>vulva</c> on the torso
/// (when the rules have it), <c>none</c> for nothing. On the genitals tile the default is the inner
/// islands, the labia and the anus (<see cref="GenitalCleanLayout.DefaultKeep"/>), and it holds for
/// blemishes too. Pink or red mucosa next to the hair (a* above the
/// skin's) is kept the same way. <c>strandDeltaL</c>, <c>strandLowDeltaL</c>, <c>strandNoiseFactor</c>,
/// <c>strandGrowPx</c>, <c>strandMinAreaPx</c>, <c>mucosaDeltaA</c>, <c>mucosaGrowPx</c>, <c>strandDenseDeltaL</c>, <c>strandCoreDetail</c> (T7-8: both
/// off on the torso, on for the genitals): see
/// <see cref="PubicStrandOptions"/>.</item>
/// <item><c>sensitivity</c> (T7-7): 0 to 1; keeps only the blemishes (diffuse and normal map) whose
/// strength (<see cref="SpotStrength"/>: contrast, how unlike the skin round them, size, crowding) reaches
/// <see cref="SpotStrength.Cutoff"/>, and leaves out spots on the feature folds of the normal pass
/// (<c>normal_features</c>: the navel, lid folds, nail folds) below 1. Missing: every spot found, as
/// before T7-7 (the same bytes); 1 keeps every spot too. Hair regions are never filtered. The ids stay
/// the detection's, so a spot left out is an id this run didn't find.</item>
/// <item><c>blemishGrowPx</c>: growth of the detected blemish footprints, px × s (default 2), so the
/// spot's soft rim is filled too.</item>
/// <item>The fill: <c>dilate</c>, <c>feather</c>, <c>padding</c>, <c>patchSize</c>, <c>donorRadius</c>,
/// <c>emIterations</c>, <c>searchIterations</c>, <c>coarsestSize</c>, <c>baseSigma</c>, <c>shapeSigma</c>,
/// <c>tolerance</c>, <c>maxAngle</c>, <c>rotateNormals</c>, <c>baseCorrection</c>, as for <c>cleanup-fill</c>.</item>
/// <item><c>seamFix</c> (default true), <c>seamBand</c>, <c>seamFalloff</c>, <c>seamSmoothing</c>: as for <c>cleanup-fill</c>.</item>
/// <item><c>normalConvention</c>, <c>rules</c>, <c>cache</c>: as for the detection jobs.</item>
/// <item><c>review</c>: true (default) writes the review sheets; <c>debug</c>: the fill's footprint per pass.</item>
/// </list>
/// Writes <c>&lt;tile&gt;_clean_candidates.json</c> and <c>&lt;tile&gt;_clean_overlay</c> (and
/// <c>&lt;tile&gt;_clean_normal_overlay</c> with a normal map) always; a clean run also writes each map
/// as <c>&lt;map&gt;_clean</c> at its own bit depth, <c>&lt;tile&gt;_clean_edit</c> (every texel that
/// changed on any map), <c>&lt;tile&gt;_clean-report.json</c> and, with <c>review</c>,
/// <c>&lt;tile&gt;_clean_review</c> (before/after crops with heatmaps) and
/// <c>&lt;tile&gt;_clean_relit</c> (the largest edits relit from four sides, before and after). The
/// job's <c>seed</c> drives the fill: same job and seed, same bytes (the sheets carry text and are
/// byte-identical only on the same machine, SPEC 11).
/// </remarks>
public sealed class CleanJob : IJobHandler
{
    public const string TypeName = "clean";

    public const string DetectBlemish = "blemish";
    public const string DetectPubic = "pubic";
    public const string BlemishTask = "blemish";
    public const string HairTask = "hair";

    public static readonly IReadOnlyList<string> Roles = ["diffuse", "normal", "specular", "gloss", "fix", "hair", "hairarea", "protect", "exclude", "region", TorsoRole];

    /// <summary>The role of the look's torso diffuse on a genitals tile job (T7-8): read for the border, never changed.</summary>
    public const string TorsoRole = "torso";

    /// <summary><c>hairFill</c>: fill only the strands found inside the hair regions and hair areas (T7-6, default).</summary>
    public const string HairFillStrands = "strands";

    /// <summary><c>hairFill</c>: fill the detected hair regions and hair areas whole (the T7-4 behaviour).</summary>
    public const string HairFillRegion = "region";

    /// <summary>The region masks kept out of the hair by default (T7-6): the vulva drawn on the torso tile.</summary>
    public const string DefaultHairKeep = "vulva";

    private static readonly string[] StrandParameters =
    [
        "strandDeltaL", "strandLowDeltaL", "strandNoiseFactor", "strandGrowPx", "strandMinAreaPx", "mucosaDeltaA", "mucosaGrowPx",
        "strandDenseDeltaL", "strandCoreDetail",
    ];

    /// <summary>The largest tile this job takes (blemish detection holds about 25 float planes of the tile).</summary>
    public const int MaxResolution = 8192;

    /// <summary>Default growth of a detected blemish footprint before the fill, px at 4096.</summary>
    public const float DefaultBlemishGrowPx = 2f;

    /// <summary>The smallest hair region on the genitals tile, px² at 4096: twice the torso's, as the skin lines beside the cleft read as a small patch of hair (T7-8).</summary>
    public const float GenitalMinHairAreaPx = 4000f;

    private static readonly string[] FillParameters =
    [
        "dilate", "feather", "padding", "patchSize", "donorRadius", "emIterations", "searchIterations", "coarsestSize",
        "baseSigma", "shapeSigma", "tolerance", "maxAngle", "rotateNormals", "baseCorrection",
        "seamFix", "seamBand", "seamFalloff", "seamSmoothing",
    ];

    /// <summary>The names the <c>blemish</c> object may hold: <c>blemish-detect</c>'s, less those the clean job sets itself.</summary>
    public static readonly IReadOnlyList<string> BlemishParameters =
        new BlemishDetectJob().ParameterNames!.Except(["tile", "rules", "cache", "normalConvention"], StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The names the <c>pubic</c> object may hold: <c>pubic-detect</c>'s, less those the clean job sets itself.</summary>
    public static readonly IReadOnlyList<string> PubicParameters =
        new PubicHairDetectJob().ParameterNames!.Except(["tiles", "rules", "cache", "normalConvention"], StringComparer.OrdinalIgnoreCase).ToList();

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
    [
        "roles", "tile", "detect", "blemish", "pubic", "disable", "detectOnly", "fixRegions", "hairRegions", "protectRegions",
        "blemishPolicies", "hairPolicies", "blemishGrowPx", "normalConvention", "rules", "cache", "review", "debug",
        "hairFill", "hairKeep", "sensitivity", "femaleBase",
        .. StrandParameters,
        .. FillParameters,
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
    }

    /// <summary>A candidate of this run: a blemish (with the normal-map candidates it matched) or a hair region.</summary>
    private sealed record Candidate(string Id, string Task, string Source, IReadOnlyList<string> Aliases, int[] Texels,
        float X, float Y, (int X, int Y, int Width, int Height) Box, float RadiusPx, float Score, string? Channel, string? Relief)
    {
        public bool Enabled { get; set; } = true;

        /// <summary>T7-7: the base strength (<see cref="SpotStrength"/>) before size and crowding; then the strength.</summary>
        public float Strength { get; set; }
    }

    /// <summary>T7-7: what the sensitivity left out, for the candidate list.</summary>
    private sealed record SensitivityRecord(float Value, float Cutoff, int Found, int Kept, int Faint, int Feature, IReadOnlyList<string> Features);

    /// <summary>Texel counts of the masks, for the candidate list.</summary>
    private sealed record MaskCounts(int Fix, int Hair, int Protect, int BlemishEdit, int HairEdit);

    private sealed record MapInput(FillMapKind Kind, JobInput Input, PlanarImage Image, int BitDepth);

    private static void RunChecked(JobContext context)
    {
        var p = context.Parameters;
        // T7-8: the genitals tile has no UV table; its layout comes from the template and VaM's own maps.
        var onGenitals = string.Equals(p.GetString("tile", null), GenitalCleanLayout.TileName, StringComparison.OrdinalIgnoreCase);
        if (!onGenitals && context.Inputs.Count < 3)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf, then the tile's images in the order \"roles\" names them.");
        if (!onGenitals && p.Has("femaleBase"))
            throw new JobException($"{TypeName}: femaleBase is for the genitals tile.");
        var source = onGenitals ? null : MaskJobInputs.Source(context, TypeName);
        var tile = onGenitals ? null : MaskJobInputs.Tile(context, TypeName);
        var genitalSources = onGenitals ? GenitalSources(context) : null;
        var tileName = tile?.Name ?? GenitalCleanLayout.TileName;
        var images = context.Inputs.Skip(genitalSources?.Count ?? 2).ToList();
        var roles = ParseRoles(p, images.Count);
        if (!onGenitals && roles.Contains(TorsoRole))
            throw new JobException($"{TypeName}: the role {TorsoRole} is for the genitals tile; the torso tile's own diffuse is the role diffuse.");
        var convention = (p.GetString("normalConvention", NormalDefaults.VaMName) ?? NormalDefaults.VaMName).ToLowerInvariant() switch
        {
            "opengl" => NormalConvention.OpenGL,
            "directx" => NormalConvention.DirectX,
            var other => throw new JobException($"{TypeName}: normalConvention is opengl or directx, not \"{other}\"."),
        };
        var detect = DetectList(p, tileName);
        var detectOnly = p.GetBool("detectOnly", false);
        var review = p.GetBool("review", true);
        var debug = p.GetBool("debug", false);
        var disable = List(p.GetString("disable", null)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var blemishParams = Nested(context, "blemish", BlemishParameters);
        var pubicParams = Nested(context, "pubic", PubicParameters);
        // Checked whatever "detect" says, so a job with a bad value fails whatever it runs.
        var blemishOptions = BlemishDetectJob.Options(blemishParams);
        var normalOptions = BlemishDetectJob.NormalOptions(blemishParams);
        var pubicOptions = PubicHairDetectJob.Options(pubicParams);
        if (onGenitals)
            pubicOptions = pubicOptions.ForGenitals(pubicParams.Has("minAreaPx") ? null : GenitalMinHairAreaPx);
        var policies = new Dictionary<string, Dictionary<FillMapKind, BasePolicy>>
        {
            [BlemishTask] = Policies(p, "blemishPolicies", hair: false),
            [HairTask] = Policies(p, "hairPolicies", hair: true),
        };
        var hairFill = (p.GetString("hairFill", HairFillStrands) ?? HairFillStrands).Trim().ToLowerInvariant();
        if (hairFill is not (HairFillStrands or HairFillRegion))
            throw new JobException($"{TypeName}: hairFill is {HairFillStrands} or {HairFillRegion}, not \"{hairFill}\".");
        var strandOptions = StrandOptions(p, onGenitals);
        float? sensitivity = null;
        if (p.Has("sensitivity"))
        {
            var value = p.GetDouble("sensitivity", 1);
            if (!double.IsFinite(value) || value is < 0 or > 1)
                throw new JobException($"{TypeName}: sensitivity is 0 (clear blemishes only) to 1 (every spot found), not {value}.");
            sensitivity = (float)value;
        }
        var growPx = p.GetDouble("blemishGrowPx", DefaultBlemishGrowPx);
        if (!double.IsFinite(growPx) || growPx is < 0 or > 64)
            throw new JobException($"{TypeName}: blemishGrowPx is 0 to 64 px, not {growPx}.");
        var fillOptions = CleanupFillJob.Options(context, TypeName);
        var maxAngle = p.GetDouble("maxAngle", DonorConstraints.DefaultMaxAngleDegrees);
        if (!double.IsFinite(maxAngle) || maxAngle is < 0 or > 180)
            throw new JobException($"{TypeName}: maxAngle is 0 to 180 degrees, not {maxAngle}.");
        var donorRadius = p.GetDouble("donorRadius", 0);
        if (!double.IsFinite(donorRadius) || donorRadius < 0 || donorRadius > 1e6)
            throw new JobException($"{TypeName}: donorRadius is 0 (10% of the width) or a positive number of texels, not {donorRadius}.");
        var seamFix = p.GetBool("seamFix", true);
        if (!seamFix && (p.Has("seamBand") || p.Has("seamFalloff") || p.Has("seamSmoothing")))
            throw new JobException($"{TypeName}: seamBand, seamFalloff and seamSmoothing set the seam fix-up, which is off.");
        var seamOptions = new SeamFixOptions
        {
            Band = p.Has("seamBand") ? SeamRadius(p, "seamBand", 0.5) : null,
            Falloff = p.Has("seamFalloff") ? SeamRadius(p, "seamFalloff", 1) : null,
            Smoothing = p.Has("seamSmoothing") ? SeamRadius(p, "seamSmoothing", 0) : null,
            PadRadius = fillOptions.PadRadius,
        };

        var rules = Rules(context);
        var fixRegions = List(p.GetString("fixRegions", null));
        var hairRegions = List(p.GetString("hairRegions", null));
        var protectRegions = List(p.GetString("protectRegions", null));
        void Check(string name, string what)
        {
            if (!onGenitals)
                CheckMask(rules, name, tileName, what);
            else if (!GenitalCleanLayout.RegionNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"{TypeName}: {what} mask {name} isn't on the genitals tile; it has {string.Join(", ", GenitalCleanLayout.RegionNames)}.");
        }
        foreach (var name in fixRegions.Concat(hairRegions).Concat(protectRegions))
            Check(name, "region");
        var blemishExclusions = Exclusions(blemishParams.GetString("exclude", null), onGenitals ? GenitalKeep(p) : BlemishDetectJob.DefaultExclusions(tileName));
        var normalExclusions = blemishParams.GetString("normalExclude", null) is { } normalExcludeText
            ? Exclusions(normalExcludeText, [])
            : onGenitals ? blemishExclusions : DefaultNormalExclusions(rules, tileName, blemishExclusions);
        var pubicSearch = pubicParams.GetString("search", PubicHairDetectJob.DefaultSearch)!;
        // hairKeep: given, or the default where the rules have it for the tile (a rule file of its own may not).
        var hairKeep = p.GetString("hairKeep", null) is { } keepText
            ? Exclusions(keepText, [])
            : onGenitals ? GenitalCleanLayout.DefaultKeep
            : rules.Masks.Any(m => m.Name.Equals(DefaultHairKeep, StringComparison.OrdinalIgnoreCase) && m.Skip is null
                && m.Tiles.Contains(tileName, StringComparer.OrdinalIgnoreCase)) ? [DefaultHairKeep] : [];
        foreach (var name in hairKeep)
            Check(name, "hairKeep");
        // The kept regions are never hair: detection leaves them out too (T7-6).
        var pubicExclusions = Exclusions(pubicParams.GetString("exclude", null), []).Concat(hairKeep).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (detect.Contains(DetectBlemish))
        {
            foreach (var name in blemishExclusions.Concat(normalExclusions))
                Check(name, "exclusion");
        }
        if (detect.Contains(DetectPubic))
        {
            Check(pubicSearch, "search");
            foreach (var name in pubicExclusions)
                Check(name, "exclusion");
        }
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");

        // The maps: they set the size every mask must have.
        context.Report("Reading the maps");
        var maps = new List<MapInput>();
        for (var k = 0; k < images.Count; k++)
        {
            if (roles[k] is not ("diffuse" or "normal" or "specular" or "gloss"))
                continue;
            var loaded = images[k].LoadImage();
            maps.Add(new MapInput(Enum.Parse<FillMapKind>(roles[k], ignoreCase: true), images[k], loaded.Image, loaded.BitDepth));
        }
        var first = maps[0];
        int w = first.Image.Width, h = first.Image.Height, n = w * h;
        if (w != h)
            throw new JobException($"{TypeName}: \"{first.Input.Source}\" is {w}x{h}; a tile is square.");
        if (w is < MaskJobInputs.MinResolution or > MaxResolution)
            throw new JobException($"{TypeName}: the maps are {w} px; this job takes tiles of {MaskJobInputs.MinResolution} to {MaxResolution} px (detection holds about 25 float planes of the tile; scale a larger one down first).");
        foreach (var map in maps)
        {
            if (!map.Image.SameSize(first.Image))
                throw new JobException($"{TypeName}: \"{map.Input.Source}\" is {map.Image.Width}x{map.Image.Height}; \"{first.Input.Source}\" is {w}x{h}. The maps of one tile are cleaned together and must be the same size.");
            if (map.Kind == FillMapKind.Normal && map.Image.Channels < 3)
                throw new JobException($"{TypeName}: the normal map \"{map.Input.Source}\" has {map.Image.Channels} channel(s); a normal map has 3 or 4.");
        }
        var diffuse = maps.FirstOrDefault(m => m.Kind == FillMapKind.Diffuse);
        var normal = maps.FirstOrDefault(m => m.Kind == FillMapKind.Normal);
        if (detect.Count > 0 && diffuse is null)
            throw new JobException($"{TypeName}: detection ({string.Join(", ", detect)}) needs the diffuse; give it, or set \"detect\": \"none\" and clean with fix masks only.");

        float[] Mask(JobInput input)
        {
            var image = input.LoadImage().Image;
            if (!image.SameSize(first.Image))
                throw new JobException($"{TypeName}: the mask \"{input.Source}\" is {image.Width}x{image.Height}; the maps are {w}x{h}.");
            return FillJob.MaskPlane(image);
        }
        float[] Union(string role)
        {
            var union = new float[n];
            for (var k = 0; k < images.Count; k++)
            {
                if (roles[k] != role)
                    continue;
                var plane = Mask(images[k]);
                for (var i = 0; i < n; i++)
                    union[i] = Math.Max(union[i], plane[i]);
            }
            return union;
        }
        var userFix = Union("fix");
        var userHair = Union("hair");
        var hairArea = Union("hairarea");
        var protect = Union("protect");
        var exclude = Union("exclude");
        var regionIndex = Array.IndexOf(roles, "region");
        var donorRegion = regionIndex >= 0 ? Mask(images[regionIndex]) : null;

        context.Report(onGenitals ? "Building the genital masks" : "Building the UV maps and masks");
        var tileMaps = onGenitals ? null : MaskJobInputs.Maps(source!, tile!, w, cacheFolder, TypeName);
        var genitalLayout = onGenitals ? GenitalLayout(genitalSources!, w, cacheFolder) : null;
        var islands = genitalLayout?.Islands ?? tileMaps!.Island;
        var island = genitalLayout?.Island ?? tileMaps!.IslandMask()[0];
        var regionMasks = onGenitals ? null : new RegionMasks(source!, tile!, tileMaps!, rules, cacheFolder);
        float[] Regions(IReadOnlyList<string> names) => genitalLayout?.Union(names) ?? regionMasks!.Union(names);
        Max(userFix, Regions(fixRegions));
        Max(userHair, Regions(hairRegions));
        Max(protect, Regions(protectRegions));
        var torsoIndex = Array.IndexOf(roles, TorsoRole);
        PlanarImage? torso = null;
        GenitalBorder? border = null;
        if (torsoIndex >= 0)
        {
            // A greyscale torso has no colour to compare and no skin to find: the job runs without it.
            var given = images[torsoIndex].LoadImage().Image;
            torso = given.Channels < 3 ? null : given;
            try
            {
                border = torso is null ? null : GenitalBorder.Build(genitalLayout!, torso);
            }
            catch (ArgumentException e)
            {
                throw new JobException($"{TypeName}: \"{images[torsoIndex].Source}\": {e.Message}", e);
            }
        }
        SeamTable? seamTable = null;
        SeamTable Seams() => seamTable ??= cacheFolder is null
            ? SeamTableBuilder.Build(source!.Geometry, source.UvSet, VamTileTable.Default, w)
            : new SeamTableCache(cacheFolder).GetOrBuild(source!, VamTileTable.Default, w);

        // Detection (SPEC 8.2–8.4): every candidate gets the id the detection jobs give it.
        var candidates = new List<Candidate>();
        var scale = w / (float)BlemishOptions.ReferenceResolution;
        PlanarImage? slopes = normal is null ? null : NormalSlopes.Decode(Sanitized(normal.Image), convention);
        // Pubic hair (SPEC 8.4). On the genitals tile with the torso given, the torso next to the graft is a
        // second tile of the search, linked across the border; only the genitals part is this job's.
        PubicHairDetection FindPubicHair()
        {
            var tiles = new List<PubicHairTile>
            {
                new()
                {
                    Name = tileName,
                    Diffuse = diffuse!.Image,
                    NormalSlopes = slopes,
                    Island = island,
                    Search = Regions([pubicSearch]),
                    Exclude = pubicExclusions.Count == 0 ? null : WithLines(Regions(pubicExclusions)),
                },
            };
            List<PubicHairSeamLink> links = [];
            if (pubicParams.GetBool("seams", true))
            {
                if (!onGenitals)
                {
                    links = PubicHairDetector.LinksFromSeamTable(Seams(), [tileName], [w]);
                }
                else if (border is not null && border.TorsoSearch.Any(v => v > 0.5f))
                {
                    tiles.Add(new PubicHairTile { Name = "torso", Diffuse = torso!, Island = border.TorsoIsland, Search = border.TorsoSearch });
                    links = border.Links(0, 1);
                }
            }
            try
            {
                return PubicHairDetector.Detect(tiles, links, pubicOptions);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
        }
        // T7-8: labia drawn higher or larger than the template are kept as the zone is.
        var lines = onGenitals && diffuse is not null && hairKeep.Contains(GenitalCleanLayout.Vulva, StringComparer.OrdinalIgnoreCase)
            ? GenitalLines.Find(diffuse.Image, genitalLayout!, Regions(hairKeep)) : null;
        float[] WithLines(float[] mask)
        {
            if (lines is not null)
                Max(mask, lines);
            return mask;
        }
        PubicHairDetection? pubic = null;
        float[]? hairFound = null;
        if (onGenitals && detect.Contains(DetectPubic))
        {
            // The whole ring is hair search, so it can't be left out of the blemish search as on the torso:
            // the hair is found first and only what was found is left out.
            context.Report("Finding pubic hair");
            pubic = FindPubicHair();
            hairFound = Morphology.Dilate(pubic.Tiles[0].Mask, w, h, MathF.Max(1f, 4f * scale));
        }
        float[] BlemishExclusion(IReadOnlyList<string> names)
        {
            var mask = WithLines(Regions(names));
            if (hairFound is not null)
                Max(mask, hairFound);
            return mask;
        }
        if (detect.Contains(DetectBlemish))
        {
            context.Report("Finding blemishes on the diffuse");
            var detection = BlemishDetector.Detect(diffuse!.Image, island, BlemishExclusion(blemishExclusions), blemishOptions);
            BlemishCrossReference? cross = null;
            if (slopes is not null)
            {
                context.Report("Finding blemishes on the normal map");
                var normalDetection = NormalBlemishDetector.DetectSlopes(slopes, island, BlemishExclusion(normalExclusions), normalOptions);
                cross = BlemishCrossReference.Build(detection, normalDetection, normalOptions.CrossRadiusPx);
            }
            for (var k = 0; k < detection.Candidates.Count; k++)
            {
                var c = detection.Candidates[k];
                var matched = cross?.Matches[k] ?? [];
                var texels = matched.Count == 0 ? c.Texels : c.Texels.Concat(matched.SelectMany(m => m.Texels)).Distinct().Order().ToArray();
                var strength = SpotStrength.Diffuse(c, blemishOptions);
                if (matched.Count > 0)
                    strength = Math.Max(strength, matched.Max(SpotStrength.Normal)) * SpotStrength.BothBoost;
                candidates.Add(new Candidate($"{tileName}-d{c.Index:D4}", BlemishTask, cross?.SourceOf(k) ?? BlemishSource.Diffuse,
                    matched.Select(m => BlemishDetectJob.NormalId(tileName, m)).ToList(), texels, c.X, c.Y,
                    (c.BoxX, c.BoxY, c.BoxWidth, c.BoxHeight), c.RadiusPx, c.Score, c.Channel, null) { Strength = strength });
            }
            foreach (var c in cross?.NormalOnly ?? [])
            {
                candidates.Add(new Candidate(BlemishDetectJob.NormalId(tileName, c), BlemishTask, BlemishSource.Normal, [], c.Texels, c.X, c.Y,
                    (c.BoxX, c.BoxY, c.BoxWidth, c.BoxHeight), c.RadiusPx, c.Score, BlemishSource.Normal, c.Relief) { Strength = SpotStrength.Normal(c) });
            }
            detection = null!;
            cross = null;
        }
        SensitivityRecord? sensitivityRecord = null;
        if (sensitivity is { } level)
        {
            // T7-7: rank the blemishes and keep the clear ones; the feature folds count only at 1.
            var features = normalExclusions.Except(blemishExclusions, StringComparer.OrdinalIgnoreCase).ToList();
            var featureMask = level < 1f && features.Count > 0 && candidates.Count > 0 ? Regions(features) : null;
            var ranked = SpotStrength.Rank(candidates.Select(c => c.Strength).ToList(), candidates.Select(c => c.Texels.Length).ToList(),
                candidates.Select(c => (c.X, c.Y)).ToList(), w);
            var cutoff = SpotStrength.Cutoff(level);
            int found = candidates.Count, faint = 0, onFeature = 0;
            var kept = new List<Candidate>();
            for (var k = 0; k < candidates.Count; k++)
            {
                var c = candidates[k];
                c.Strength = ranked[k];
                var centre = Math.Clamp((int)c.Y, 0, h - 1) * w + Math.Clamp((int)c.X, 0, w - 1);
                if (featureMask is not null && featureMask[centre] > 0.5f)
                    onFeature++;
                else if (c.Strength < cutoff)
                    faint++;
                else
                    kept.Add(c);
            }
            candidates = kept;
            sensitivityRecord = new SensitivityRecord(level, cutoff, found, kept.Count, faint, onFeature, featureMask is null ? [] : features);
        }
        if (detect.Contains(DetectPubic))
        {
            if (!onGenitals)
                context.Report("Finding pubic hair");
            pubic ??= FindPubicHair();
            var ids = pubic.Tiles[0].RegionIds;
            var texelsOf = new Dictionary<int, List<int>>();
            for (var i = 0; i < n; i++)
            {
                if (ids[i] > 0)
                {
                    if (!texelsOf.TryGetValue(ids[i], out var list))
                        texelsOf[ids[i]] = list = [];
                    list.Add(i);
                }
            }
            foreach (var region in pubic.Regions)
            {
                var texels = texelsOf.TryGetValue(region.Id, out var list) ? list.ToArray() : [];
                if (texels.Length == 0)
                    continue;
                var box = region.Boxes[0] ?? (0, 0, 0, 0);
                candidates.Add(new Candidate($"{tileName}-p{region.Id:D4}", HairTask, "diffuse", [], texels,
                    (float)texels.Average(i => i % w), (float)texels.Average(i => i / w), box,
                    MathF.Sqrt(texels.Length / MathF.PI), region.AreaPx, null, null));
            }
            ids = null!;
            texelsOf = null!;
            pubic = null;
        }
        slopes = null;
        // T7-6: the kept regions matter to the hair task only, so they are made only when hair is
        // filled (pubic detection, hair areas, hair regions); a blemish or fix job never needs them.
        // On the genitals tile they hold for blemishes too.
        var hairActive = onGenitals || detect.Contains(DetectPubic) || hairRegions.Count > 0 || hairArea.Any(v => v > 0.5f);
        var keepZone = hairActive && hairKeep.Count > 0 ? WithLines(Regions(hairKeep)) : null;
        regionMasks = null;
        hairFound = null;

        // Switch off by id: a candidate's own id or one of its aliases (a matched normal-map id).
        var known = new HashSet<string>(candidates.SelectMany(c => c.Aliases.Prepend(c.Id)), StringComparer.OrdinalIgnoreCase);
        var unknown = disable.Where(id => !known.Contains(id)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0)
            throw new JobException($"{TypeName}: \"disable\" names {string.Join(", ", unknown)}, which this run didn't find; run with detectOnly for the current candidate list (detection parameters change the list).");
        foreach (var c in candidates)
            c.Enabled = !disable.Contains(c.Id) && !c.Aliases.Any(disable.Contains);

        // The masks. Protect: the protect masks, plus switched-off candidates where the user's own
        // fix and hair masks (and hair areas) don't cover them.
        var protectAll = (float[])protect.Clone();
        foreach (var c in candidates.Where(c => !c.Enabled))
        {
            foreach (var i in c.Texels)
            {
                if (userFix[i] <= 0.5f && userHair[i] <= 0.5f && hairArea[i] <= 0.5f)
                    protectAll[i] = 1f;
            }
        }

        // T7-6: the hair task never changes the kept regions (the vulva zone) or pink or red mucosa
        // unless the user's own fix or hair paint covers them; with hairFill strands, only the
        // strands inside the enabled hair regions and the hair areas are hair.
        var hairBound = new float[n];
        foreach (var c in candidates.Where(c => c.Enabled && c.Task == HairTask))
        {
            foreach (var i in c.Texels)
                hairBound[i] = 1f;
        }
        Max(hairBound, hairArea);
        PubicStrandResult? strands = null;
        if (hairFill == HairFillStrands && hairBound.Any(v => v > 0.5f))
        {
            if (diffuse is null)
                throw new JobException($"{TypeName}: hairFill {HairFillStrands} finds the strands on the diffuse; give it, or set \"hairFill\": \"{HairFillRegion}\".");
            context.Report("Finding the hair strands");
            try
            {
                strands = PubicHairStrands.Find(diffuse.Image, island, hairBound, keepZone, strandOptions);
            }
            catch (ArgumentException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
        }
        // Kept from the hair task: never a hair target, never a donor or base texel of the hair
        // fill, and copied back after the hair pass (the fill's own growth would reach into them).
        float[]? hairKept = null;
        var keptTexels = 0;
        if (keepZone is not null || strands is not null)
        {
            hairKept = new float[n];
            for (var i = 0; i < n; i++)
            {
                var keep = (keepZone is not null && keepZone[i] > 0.5f) || (strands is not null && strands.Mucosa[i] > 0.5f);
                if (keep && userFix[i] <= 0.5f && userHair[i] <= 0.5f && protectAll[i] <= 0.5f)
                {
                    hairKept[i] = 1f;
                    keptTexels++;
                }
            }
            if (keptTexels == 0)
                hairKept = null;
        }
        // Genitals (T7-8): a blemish fill keeps the labia, the mucosa and the anus as the hair fill does.
        float[]? blemishKept = null;
        if (onGenitals && keepZone is not null)
        {
            blemishKept = new float[n];
            for (var i = 0; i < n; i++)
                blemishKept[i] = keepZone[i] > 0.5f && userFix[i] <= 0.5f && userHair[i] <= 0.5f && protectAll[i] <= 0.5f ? 1f : 0f;
        }
        var detectedBlemish = new float[n];
        foreach (var c in candidates.Where(c => c.Enabled && c.Task == BlemishTask))
        {
            foreach (var i in c.Texels)
                detectedBlemish[i] = 1f;
        }
        var grow = (float)growPx * scale;
        if (grow > 0 && candidates.Any(c => c.Enabled && c.Task == BlemishTask))
            detectedBlemish = Morphology.Dilate(detectedBlemish, w, h, grow);
        var blemishMask = new float[n];
        // The hair: the strands (T7-6), or with hairFill region the regions and hair areas whole.
        var hairMask = strands is not null ? (float[])strands.Strands.Clone() : hairFill == HairFillRegion ? (float[])hairBound.Clone() : new float[n];
        for (var i = 0; i < n; i++)
        {
            var isProtected = protectAll[i] > 0.5f;
            blemishMask[i] = !isProtected && (detectedBlemish[i] > 0.5f || userFix[i] > 0.5f) && !(blemishKept is not null && blemishKept[i] > 0.5f) ? 1f : 0f;
            hairMask[i] = !isProtected && (hairMask[i] > 0.5f || userHair[i] > 0.5f) && !(hairKept is not null && hairKept[i] > 0.5f) ? 1f : 0f;
        }
        detectedBlemish = null!;

        var userAny = new float[n];
        for (var i = 0; i < n; i++)
            userAny[i] = Math.Max(userFix[i], userHair[i]);
        var maskCounts = new MaskCounts(userFix.Count(v => v > 0.5f), userHair.Count(v => v > 0.5f), protectAll.Count(v => v > 0.5f),
            blemishMask.Count(v => v > 0.5f), hairMask.Count(v => v > 0.5f));
        userFix = null!;
        userHair = null!;
        hairArea = null!;
        var files = new Dictionary<string, string>();
        var hairRecord = HairRecord(hairFill, hairKeep, strands, keptTexels, strandOptions);
        if (strands is not null)
            files["hairMask"] = Name(context.Output.WritePng($"{tileName}_clean_hair_mask", PlanarImage.FromPlanes(w, h, strands.Strands)));
        context.Report("Drawing the overlay");
        var marks = candidates.Select(c => new CleanOverlay.Mark(
            strands is not null && c.Enabled && c.Task == HairTask ? c.Texels.Where(i => strands.Strands[i] > 0.5f).ToArray() : c.Texels, c.X, c.Y, c.RadiusPx,
            c.Source switch
            {
                BlemishSource.Normal => BlemishOverlay.NormalColor,
                _ => BlemishOverlay.ColorOf(c.Channel ?? BlemishChannel.Dark),
            }, c.Task == HairTask, c.Enabled)).ToList();
        var background = diffuse?.Image ?? first.Image;
        // The overlay shows what the hair task keeps with the protected texels (green).
        var shownProtect = protectAll;
        if (hairKept is not null)
        {
            shownProtect = (float[])protectAll.Clone();
            Max(shownProtect, hairKept);
        }
        files["overlay"] = Name(context.Output.WritePng($"{tileName}_clean_overlay", CleanOverlay.Render(background, marks, userAny, shownProtect)));
        if (normal is not null)
        {
            var relit = Relight.Render(NormalSlopes.Decode(Sanitized(normal.Image), convention), Relight.CompareAzimuth);
            files["normalOverlay"] = Name(context.Output.WritePng($"{tileName}_clean_normal_overlay", CleanOverlay.Render(relit, marks, userAny, shownProtect)));
        }

        if (detectOnly)
        {
            context.Output.Write($"{tileName}_clean_candidates", ".json",
                CandidateRecord(context, tileName, w, detect, disable, candidates, protectAll, maskCounts, files, true, hairRecord, sensitivityRecord));
            return;
        }

        if (!blemishMask.Where((v, i) => v > 0.5f && islands[i] >= 0).Any() && !hairMask.Where((v, i) => v > 0.5f && islands[i] >= 0).Any())
            throw new JobException($"{TypeName}: nothing to clean: no candidate is switched on and no fix or hair mask covers an island texel outside the protect mask; nothing written.");

        // The fills: hair first (its own policies), then blemishes over the result. While one task is
        // filled, the other task's texels and every protected or excluded texel never donate.
        // Without a UV table there is no frame: the fill takes patches as they lie on the tile.
        var frame = tileMaps?.FrameMap();
        var current = maps.Select(m => m.Image).ToList();
        var blockedBase = new float[n];
        for (var i = 0; i < n; i++)
            blockedBase[i] = Math.Max(exclude[i], protectAll[i]);
        var passes = new JsonArray();
        foreach (var (task, mask, other) in new[] { (HairTask, hairMask, blemishMask), (BlemishTask, blemishMask, (float[]?)null) })
        {
            if (!mask.Where((v, i) => v > 0.5f && islands[i] >= 0).Any())
                continue;
            context.Report(task == HairTask ? "Filling the hair" : "Filling the blemishes");
            var blocked = (float[])blockedBase.Clone();
            if (other is not null)
                Max(blocked, other);
            // On the genitals tile the kept labia still set the fill's base tone (they never donate), so the
            // fill runs on into their shading instead of stopping at their edge.
            var baseBlocked = onGenitals ? (float[])blocked.Clone() : blocked;
            var keptHere = task == HairTask ? hairKept : blemishKept;
            if (keptHere is not null)
                Max(blocked, keptHere);
            var beforePass = current;
            var constraints = new DonorConstraints
            {
                Islands = islands,
                Exclusion = blocked,
                DonorRegion = donorRegion,
                DonorRadius = (float)donorRadius,
                Frame = frame,
                MaxAngleDegrees = (float)maxAngle,
            };
            var fillMaps = maps.Select((m, k) => new FillMap(m.Kind, current[k], policies[task][m.Kind], convention)).ToList();
            MultiMapFillResult result;
            try
            {
                result = MultiMapFill.Fill(fillMaps, mask, constraints, fillOptions with { BaseExclusion = baseBlocked });
            }
            catch (ArgumentException ex)
            {
                throw new JobException($"{TypeName}: {ex.Message}", ex);
            }
            passes.Add(CheckPass(task, result, fillMaps, blocked, frame, maxAngle, fillOptions));
            current = [.. result.Images];
            if (keptHere is not null)
                CopyBack(beforePass, current, keptHere);
            if (debug)
                context.Output.WritePng($"{tileName}_clean_{task}_footprint", PlanarImage.FromPlanes(w, h, result.Footprint));
            result = null!;
            fillMaps = null!;
        }

        // Protect, first time: before the seam fix-up, so a filled value in a protected texel never
        // reaches the seam's band means and is never carried across the seam.
        context.Report("Restoring the protected texels");
        var restored = Restore(maps, current, protectAll, null);

        // SPEC 5.3 step 7: level the seams the edit touched, against the untouched source.
        JsonObject? seamReport = null;
        if (seamFix && !onGenitals)
        {
            context.Report("Levelling the seams");
            var table = Seams();
            var tileIndex = table.TileIndex(tileName);
            if (tileIndex < 0)
                throw new JobException($"{TypeName}: the seam table has no {tileName} tile.");
            var edited = maps.Select((m, k) => new FillMap(m.Kind, current[k], BasePolicy.Replace, convention)).ToList();
            SeamFixResult fix;
            try
            {
                fix = SeamFixup.Fix(table, [new SeamFixTile(tileIndex, islands, edited, maps.Select(m => m.Image).ToList(), frame)], seamOptions);
            }
            catch (ArgumentException ex)
            {
                throw new JobException($"{TypeName}: seam fix-up: {ex.Message}", ex);
            }
            current = [.. fix.Images[0]];
            seamReport = new JsonObject
            {
                ["samples"] = fix.Samples.Length,
                ["crossTileSkipped"] = fix.SkippedSamples,
                ["fixedTexels"] = fix.FixedTexels,
                ["paddedTexels"] = fix.PaddedTexels,
                ["band"] = fix.Band,
                ["falloff"] = fix.Falloff,
                ["smoothing"] = fix.Smoothing,
            };
        }

        // Protect, again: bit-identical on every map, whatever the fills and the seam fix-up did.
        var changed = new float[n];
        var restoredTexels = new float[n];
        restored += Restore(maps, current, protectAll, restoredTexels);

        // Texture rule 4: gutter texels within the padding width of a restored island texel that
        // still hold padding made from filled values are padded again from the islands as written.
        var repadded = 0;
        var padRadius = fillOptions.PadRadius ?? EdgePadding.RadiusFor(w);
        if (padRadius > 0 && restoredTexels.Any(v => v > 0))
        {
            for (var i = 0; i < n; i++)
            {
                if (islands[i] < 0)
                    restoredTexels[i] = 0f;
            }
            var reach = Morphology.Dilate(restoredTexels, w, h, padRadius, StructuringElement.Square);
            var ring = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if (islands[i] < 0 && reach[i] > 0.5f && protectAll[i] <= 0.5f && Differs(maps, current, i))
                    ring.Add(i);
            }
            if (ring.Count > 0)
            {
                var plan = EdgePadding.Plan(islands, w, h, padRadius);
                foreach (var image in current)
                {
                    foreach (var plane in image.Planes)
                    {
                        var full = (float[])plane.Clone();
                        plan.Fill(full);
                        foreach (var i in ring)
                            plane[i] = full[i];
                    }
                }
                repadded = ring.Count;
            }
        }
        for (var i = 0; i < n; i++)
        {
            if (Differs(maps, current, i))
                changed[i] = 1f;
        }

        context.Report("Writing the maps");
        for (var k = 0; k < maps.Count; k++)
            context.Output.WritePng(maps[k].Input.Name + "_clean", current[k], maps[k].BitDepth);
        files["edit"] = Name(context.Output.WritePng($"{tileName}_clean_edit", PlanarImage.FromPlanes(w, h, changed)));

        if (review)
        {
            context.Report("Drawing the review sheets");
            WriteSheets(context, tileName, maps, current, convention, candidates, userAny, changed, files);
        }

        var report = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["tile"] = tileName,
            ["resolution"] = w,
            ["maps"] = new JsonArray(maps.Select(m => (JsonNode)new JsonObject
            {
                ["kind"] = KindName(m.Kind),
                ["input"] = m.Input.Source,
                ["bitDepth"] = m.BitDepth,
            }).ToArray()),
            ["policies"] = new JsonObject
            {
                [BlemishTask] = PolicyNode(policies[BlemishTask], maps),
                [HairTask] = PolicyNode(policies[HairTask], maps),
            },
            ["passes"] = passes,
            ["seamFix"] = seamReport,
            ["protectedTexels"] = protectAll.Count(v => v > 0.5f),
            ["protectRestoredValues"] = restored,
            ["protectRepaddedTexels"] = repadded,
            ["changedTexels"] = changed.Count(v => v > 0),
            ["hair"] = hairRecord.DeepClone(),
            ["files"] = new JsonObject(files.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))),
        };
        if (border is not null && diffuse is { Image.Channels: >= 3 })
        {
            // T7-8: the step where the genitals mesh meets the torso, with the torso as given.
            var after = current[maps.IndexOf(diffuse)];
            report["border"] = BorderNode(border.Steps(diffuse.Image, torso!), border.Steps(after, torso!));
        }
        context.Output.Write($"{tileName}_clean-report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        context.Output.Write($"{tileName}_clean_candidates", ".json",
            CandidateRecord(context, tileName, w, detect, disable, candidates, protectAll, maskCounts, files, false, hairRecord, sensitivityRecord));
    }

    /// <summary>The fill's own checks, as cleanup-fill makes them; the pass's report entry.</summary>
    private static JsonObject CheckPass(string task, MultiMapFillResult result, List<FillMap> maps, float[] blocked, PlanarImage? frame, double maxAngle, MultiMapFillOptions options)
    {
        if (!result.BaseConverged)
            throw new JobException($"{TypeName}: {task}: the base layer's solve stopped at residual {result.BaseStats.RelativeResidual:g3} after {result.BaseStats.Iterations} iterations, above the tolerance {options.Harmonic.Tolerance:g3}; nothing written.");
        var match = result.Match;
        if (match.Check.Violations > 0)
            throw new JobException($"{TypeName}: {task}: {match.Check.Violations} texels got a donor that breaks a donor rule; nothing written.");
        if (match.Targets > 0 && match.Unfilled == match.Targets)
            throw new JobException($"{TypeName}: {task}: none of the {match.Targets} masked texels has a texel that may donate to it (check the protect, exclusion and fix masks, the donor region and donorRadius); nothing written.");
        var donor = match.Correspondence.Donor;
        var donorsInMasks = 0;
        var maxFrameAngle = 0.0;
        for (var i = 0; i < donor.Length; i++)
        {
            var d = donor[i];
            if (d < 0)
                continue;
            if (blocked[d] > 0.5f)
                donorsInMasks++;
            if (frame is not null)
                maxFrameAngle = Math.Max(maxFrameAngle, CleanupFillJob.FrameAngleDegrees(frame, i, d));
        }
        if (donorsInMasks > 0)
            throw new JobException($"{TypeName}: {task}: {donorsInMasks} texels took their content from a protected, excluded or other task's texel; nothing written.");
        if (maxFrameAngle > maxAngle + 1e-3)
            throw new JobException($"{TypeName}: {task}: a donor's frame is {maxFrameAngle:0.###} degrees from its target's, above maxAngle {maxAngle}; nothing written.");
        return new JsonObject
        {
            ["task"] = task,
            ["policies"] = new JsonObject(maps.Select(m => KeyValuePair.Create(KindName(m.Kind), (JsonNode?)PolicyName(m.Policy)))),
            ["targets"] = match.Targets,
            ["filled"] = match.Targets - match.Unfilled,
            ["unfilled"] = match.Unfilled,
            ["violations"] = match.Check.Violations,
            ["donorsInMasks"] = donorsInMasks,
            ["maxFrameAngle"] = Math.Round(maxFrameAngle, 3),
            ["normalBaseShift"] = result.NormalBaseShiftDegrees is { } shift ? Math.Round(shift, 4) : null,
            ["levels"] = match.Levels,
            ["patchSize"] = match.PatchSize,
            ["donorRadius"] = match.DonorRadius,
            ["dilate"] = result.Dilate,
            ["feather"] = result.Feather,
            ["padding"] = result.PadRadius,
            ["paddedTexels"] = result.PaddedTexels,
            ["baseIterations"] = result.BaseStats.Iterations,
            ["baseResidual"] = result.BaseStats.RelativeResidual,
        };
    }

    /// <summary>
    /// The review sheets: <c>_clean_review</c>, a comparison (diffuse with ΔE, normal relit with the
    /// angle) of up to 40 edits, largest hair regions and fix masks first, then blemishes by score;
    /// <c>_clean_relit</c>, with a normal map, the six largest edits lit from four sides before and
    /// after (SPEC 11), to look for bald-but-bumpy skin.
    /// </summary>
    private static void WriteSheets(JobContext context, string tile, List<MapInput> maps, List<PlanarImage> after, NormalConvention convention,
        List<Candidate> candidates, float[] userAny, float[] changed, Dictionary<string, string> files)
    {
        var first = maps[0].Image;
        int w = first.Width, h = first.Height;
        var scale = w / (float)BlemishOptions.ReferenceResolution;
        var minCrop = Math.Max(24, (int)(96 * scale));
        ReviewRegion Around(string name, int x, int y, int bw, int bh)
        {
            var size = Math.Min(Math.Min(w, h), Math.Max(minCrop, (int)(1.5f * Math.Max(bw, bh)) + 2 * minCrop / 3));
            int cx = x + bw / 2, cy = y + bh / 2;
            return new ReviewRegion(name, Math.Clamp(cx - size / 2, 0, w - size), Math.Clamp(cy - size / 2, 0, h - size), size, size);
        }
        var regions = new List<(ReviewRegion Region, long Area)>();
        foreach (var c in candidates.Where(c => c.Enabled && c.Task == HairTask))
            regions.Add((Around(c.Id, c.Box.X, c.Box.Y, c.Box.Width, c.Box.Height), c.Texels.Length));
        var components = Morphology.Label(userAny, w, h);
        if (components.Count > 0)
        {
            var boxes = new Dictionary<int, (int X0, int Y0, int X1, int Y1, long Area)>();
            for (var i = 0; i < components.Labels.Length; i++)
            {
                var label = components.Labels[i];
                if (label == 0)
                    continue;
                int x = i % w, y = i / w;
                boxes[label] = boxes.TryGetValue(label, out var b)
                    ? (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y), b.Area + 1)
                    : (x, y, x, y, 1);
            }
            foreach (var (label, b) in boxes.OrderByDescending(b => b.Value.Area).ThenBy(b => b.Key).Take(12))
                regions.Add((Around($"user mask {label}", b.X0, b.Y0, b.X1 - b.X0 + 1, b.Y1 - b.Y0 + 1), b.Area));
        }
        var ordered = regions.OrderByDescending(r => r.Area).Select(r => r.Region).ToList();
        foreach (var c in candidates.Where(c => c.Enabled && c.Task == BlemishTask).OrderByDescending(c => c.Score).ThenBy(c => c.Id, StringComparer.Ordinal))
        {
            if (ordered.Count >= ReviewSheets.MaxRegions)
                break;
            ordered.Add(Around(c.Id, c.Box.X, c.Box.Y, c.Box.Width, c.Box.Height));
        }
        if (ordered.Count > ReviewSheets.MaxRegions)
            ordered = ordered.Take(ReviewSheets.MaxRegions).ToList();
        if (ordered.Count == 0)
            return;

        int D(FillMapKind kind) => maps.FindIndex(m => m.Kind == kind);
        var di = D(FillMapKind.Diffuse);
        var ni = D(FillMapKind.Normal);
        var beforeSlopes = ni >= 0 ? NormalSlopes.Decode(Sanitized(maps[ni].Image), convention) : null;
        var afterSlopes = ni >= 0 ? NormalSlopes.Decode(Sanitized(after[ni]), convention) : null;
        var pair = new ComparePair
        {
            BeforeDiffuse = di >= 0 ? maps[di].Image : null,
            AfterDiffuse = di >= 0 ? after[di] : null,
            BeforeSlopes = beforeSlopes,
            AfterSlopes = afterSlopes,
        };
        if (di >= 0 || ni >= 0)
        {
            var sheet = ReviewSheets.Compare($"clean {tile}: {ordered.Count} edits, {changed.Count(v => v > 0)} texels changed", pair, ordered, cellSize: 256);
            files["review"] = Name(context.Output.WritePng($"{tile}_clean_review", sheet));
        }
        if (beforeSlopes is not null && afterSlopes is not null)
        {
            var relit = new ReviewSheet($"clean {tile}: the largest edits, normal map relit from four sides, before and after", 1 + Relight.SheetAzimuths.Count, 256);
            foreach (var region in ordered.Take(6))
            {
                foreach (var (label, slopes, albedo) in new[] { ("before", beforeSlopes, pair.BeforeDiffuse), ("after", afterSlopes, pair.AfterDiffuse) })
                {
                    var crop = SheetImages.Crop(slopes, region.X, region.Y, region.Width, region.Height);
                    if (albedo is not null)
                        relit.Add($"{region.Name} {label}: diffuse", SheetImages.Crop(albedo, region.X, region.Y, region.Width, region.Height));
                    else
                        relit.AddEmpty($"{region.Name} {label}");
                    foreach (var azimuth in Relight.SheetAzimuths)
                        relit.Add($"{label}: {Relight.Describe(azimuth)}", Relight.Render(crop, azimuth));
                }
            }
            files["relit"] = Name(context.Output.WritePng($"{tile}_clean_relit", relit.Render()));
        }
    }

    private static byte[] CandidateRecord(JobContext context, string tile, int resolution, IReadOnlyList<string> detect, HashSet<string> disable,
        List<Candidate> candidates, float[] protect, MaskCounts counts, Dictionary<string, string> files, bool detectOnly, JsonObject hair,
        SensitivityRecord? sensitivity)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("tile", tile);
            json.WriteNumber("resolution", resolution);
            json.WriteBoolean("detectOnly", detectOnly);
            json.WriteString("coordinates", "texels: texel (x, y) is at (x, y), row 0 at the top");
            json.WriteStartArray("detect");
            foreach (var d in detect)
                json.WriteStringValue(d);
            json.WriteEndArray();
            json.WriteStartArray("disabled");
            foreach (var id in disable.Order(StringComparer.OrdinalIgnoreCase))
                json.WriteStringValue(id);
            json.WriteEndArray();
            json.WriteStartObject("counts");
            json.WriteNumber("blemish", candidates.Count(c => c.Task == BlemishTask));
            json.WriteNumber("hair", candidates.Count(c => c.Task == HairTask));
            json.WriteNumber("enabled", candidates.Count(c => c.Enabled));
            json.WriteNumber("disabled", candidates.Count(c => !c.Enabled));
            json.WriteEndObject();
            json.WriteStartObject("masks");
            json.WriteNumber("fixTexels", counts.Fix);
            json.WriteNumber("hairTexels", counts.Hair);
            json.WriteNumber("protectTexels", counts.Protect);
            json.WriteNumber("blemishEditTexels", counts.BlemishEdit);
            json.WriteNumber("hairEditTexels", counts.HairEdit);
            json.WriteEndObject();
            json.WriteStartObject("detection");
            json.WritePropertyName("blemish");
            (Find(context.Job.Parameters, "blemish") ?? new JsonObject()).WriteTo(json);
            json.WritePropertyName("pubic");
            (Find(context.Job.Parameters, "pubic") ?? new JsonObject()).WriteTo(json);
            json.WriteEndObject();
            json.WritePropertyName("hair");
            hair.WriteTo(json);
            if (sensitivity is not null)
            {
                // T7-7, additive: what the sensitivity kept and left out.
                json.WriteStartObject("sensitivity");
                json.WriteNumber("value", Round(sensitivity.Value, 3));
                json.WriteNumber("cutoff", Round(sensitivity.Cutoff, 3));
                json.WriteNumber("found", sensitivity.Found);
                json.WriteNumber("kept", sensitivity.Kept);
                json.WriteNumber("faint", sensitivity.Faint);
                json.WriteNumber("onFeatures", sensitivity.Feature);
                json.WriteStartArray("features");
                foreach (var name in sensitivity.Features)
                    json.WriteStringValue(name);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteStartObject("files");
            foreach (var (key, value) in files)
                json.WriteString(key, value);
            json.WriteEndObject();
            json.WriteStartArray("candidates");
            foreach (var c in candidates)
            {
                json.WriteStartObject();
                json.WriteString("id", c.Id);
                if (c.Aliases.Count > 0)
                {
                    json.WriteStartArray("normal");
                    foreach (var alias in c.Aliases)
                        json.WriteStringValue(alias);
                    json.WriteEndArray();
                }
                json.WriteString("task", c.Task);
                json.WriteString("source", c.Source);
                if (c.Channel is not null)
                    json.WriteString("channel", c.Channel);
                if (c.Relief is not null)
                    json.WriteString("relief", c.Relief);
                json.WriteBoolean("enabled", c.Enabled);
                json.WriteNumber("score", Round(c.Score, 3));
                if (sensitivity is not null && c.Task == BlemishTask)
                    json.WriteNumber("strength", Round(c.Strength, 3));
                json.WriteNumber("x", Round(c.X, 2));
                json.WriteNumber("y", Round(c.Y, 2));
                json.WriteStartObject("box");
                json.WriteNumber("x", c.Box.X);
                json.WriteNumber("y", c.Box.Y);
                json.WriteNumber("width", c.Box.Width);
                json.WriteNumber("height", c.Box.Height);
                json.WriteEndObject();
                json.WriteNumber("areaPx", c.Texels.Length);
                json.WriteNumber("radiusPx", Round(c.RadiusPx, 2));
                json.WriteNumber("protectedTexels", c.Texels.Count(i => protect[i] > 0.5f));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// <summary>The border's colour steps (<see cref="GenitalBorder.Steps"/>) before and after, over its stretches.</summary>
    private static JsonObject BorderNode(double[] before, double[] after)
    {
        static JsonNode? Value(IEnumerable<double> values, Func<IEnumerable<double>, double> of) => values.Any() ? Round(of(values), 3) : null;
        static double P95(IEnumerable<double> values)
        {
            var sorted = values.Order().ToList();
            return sorted[(int)(0.95 * (sorted.Count - 1))];
        }
        var added = after.Zip(before, (a, b) => a - b).ToList();
        return new JsonObject
        {
            ["stretches"] = before.Length,
            ["meanBefore"] = Value(before, v => v.Average()),
            ["meanAfter"] = Value(after, v => v.Average()),
            ["p95Before"] = Value(before, P95),
            ["p95After"] = Value(after, P95),
            ["maxBefore"] = Value(before, v => v.Max()),
            ["maxAfter"] = Value(after, v => v.Max()),
            ["maxAdded"] = Value(added, v => v.Max()),
        };
    }

    // Genitals tile (T7-8) --------------------------------------------------------------------

    private static IReadOnlyList<string> GenitalKeep(JobParameters p) =>
        p.GetString("hairKeep", null) is { } text ? Exclusions(text, []) : GenitalCleanLayout.DefaultKeep;

    /// <summary>The mask sources of a genitals job, their names for messages, and how many inputs they take before the images.</summary>
    private sealed record GenitalFiles(GenitalMaskSources Sources, (string Template, string Torso, string Genitals) Names, int Count);

    private static GenitalFiles GenitalSources(JobContext context)
    {
        static string Hash(JobInput input)
        {
            using var stream = input.OpenRead();
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        }
        var inputs = context.Inputs;
        if (context.Parameters.GetString("femaleBase", null) is not { } femaleBase)
        {
            if (inputs.Count < 4)
                throw new JobException($"{TypeName}: for the genitals tile the inputs are the genitals UV template, then the tile's images in the order \"roles\" names them, with \"femaleBase\" (VaM's FemaleBase folder); or the template, VaM's torsoD and genitalsD, then the images.");
            JobInput a = inputs[0], b = inputs[1], c = inputs[2];
            return new GenitalFiles(new GenitalMaskSources(Hash(a), Hash(b), Hash(c), () => a.LoadImage().Image, () => b.LoadImage().Image, () => c.LoadImage().Image), (a.Source, b.Source, c.Source), 3);
        }
        if (inputs.Count < 2)
            throw new JobException($"{TypeName}: for the genitals tile the inputs are the genitals UV template, then the tile's images in the order \"roles\" names them.");
        var folder = Path.GetFullPath(femaleBase, context.BaseFolder);
        // VaM's folder is an input folder too: nothing is written there (texture rule 1).
        foreach (var written in new[] { context.Output.Folder, MaskJobInputs.Folder(context, TypeName, "cache") }.OfType<string>())
        {
            if (OutputGuard.IsInside(written, folder) || OutputGuard.IsInside(folder, written))
                throw new JobRefusedException($"{TypeName}: the folder {written} overlaps VaM's {folder}; nothing is written next to the inputs (texture rule 1).");
        }
        try
        {
            var (torsoPath, genitalsPath) = FemaleBaseMaps.Find(folder);
            var template = inputs[0];
            return new GenitalFiles(new GenitalMaskSources(Hash(template), GenitalMaskSources.HashFile(torsoPath), GenitalMaskSources.HashFile(genitalsPath),
                () => template.LoadImage().Image, () => ImageIO.Load(torsoPath).Image, () => ImageIO.Load(genitalsPath).Image),
                (template.Source, torsoPath, genitalsPath), 1);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    private static GenitalCleanLayout GenitalLayout(GenitalFiles files, int resolution, string? cacheFolder)
    {
        try
        {
            return GenitalCleanLayout.Open(files.Sources, files.Names, resolution, cacheFolder);
        }
        catch (InvalidDataException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
    }

    // Parameters --------------------------------------------------------------------------------

    private static string[] ParseRoles(JobParameters p, int count)
    {
        var text = p.GetString("roles", null) ?? throw new JobException($"{TypeName}: set \"roles\": one of {string.Join(", ", Roles)} per image input, in order.");
        var roles = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(r => r.ToLowerInvariant()).ToArray();
        if (roles.Length != count)
            throw new JobException($"{TypeName}: \"roles\" names {roles.Length} roles for {count} image inputs; give one per image, in order.");
        if (roles.FirstOrDefault(r => !Roles.Contains(r)) is { } unknown)
            throw new JobException($"{TypeName}: \"{unknown}\" isn't a role; roles are {string.Join(", ", Roles)}.");
        foreach (var single in new[] { "diffuse", "normal", "specular", "gloss", "region", TorsoRole })
        {
            if (roles.Count(r => r == single) > 1)
                throw new JobException($"{TypeName}: only one input may be the {single}.");
        }
        if (!roles.Any(r => r is "diffuse" or "normal" or "specular" or "gloss"))
            throw new JobException($"{TypeName}: give at least one map (diffuse, normal, specular or gloss).");
        return roles;
    }

    /// <summary><c>detect</c>: blemish and/or pubic, or none; default blemish, plus pubic on the torso.</summary>
    private static List<string> DetectList(JobParameters p, string tile)
    {
        if (p.GetString("detect", null) is not { } text)
            return tile.Equals("torso", StringComparison.OrdinalIgnoreCase) || tile.Equals(GenitalCleanLayout.TileName, StringComparison.OrdinalIgnoreCase) ? [DetectBlemish, DetectPubic] : [DetectBlemish];
        if (text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return [];
        var list = List(text).Select(t => t.ToLowerInvariant()).Distinct().ToList();
        if (list.FirstOrDefault(t => t is not (DetectBlemish or DetectPubic)) is { } bad)
            throw new JobException($"{TypeName}: \"detect\" takes {DetectBlemish}, {DetectPubic} or none, not \"{bad}\".");
        // A fixed order, so the candidate list doesn't depend on how the job spelt it.
        return new[] { DetectBlemish, DetectPubic }.Where(list.Contains).ToList();
    }

    private static List<string> List(string? text) =>
        text is null ? [] : text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static IReadOnlyList<string> Exclusions(string? text, IReadOnlyList<string> fallback)
    {
        if (text is null)
            return fallback;
        if (text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return [];
        return List(text);
    }

    /// <summary>As blemish-detect: the diffuse exclusions plus <c>normal_features</c> when the rules have it for the tile.</summary>
    private static IReadOnlyList<string> DefaultNormalExclusions(MaskRuleSet rules, string tile, IReadOnlyList<string> diffuseExclusions)
    {
        var list = diffuseExclusions.ToList();
        if (rules.Masks.FirstOrDefault(m => m.Name.Equals(BlemishDetectJob.NormalFeaturesMask, StringComparison.OrdinalIgnoreCase)) is { } rule
            && rule.Tiles.Contains(tile, StringComparer.OrdinalIgnoreCase)
            && !list.Contains(BlemishDetectJob.NormalFeaturesMask, StringComparer.OrdinalIgnoreCase))
            list.Add(BlemishDetectJob.NormalFeaturesMask);
        return list;
    }

    /// <summary>A nested parameter object (<c>blemish</c>, <c>pubic</c>), its names checked against <paramref name="allowed"/>.</summary>
    private static JobParameters Nested(JobContext context, string name, IReadOnlyList<string> allowed)
    {
        var node = Find(context.Job.Parameters, name);
        if (node is null)
            return new JobParameters(new JsonObject());
        if (node is not JsonObject obj)
            throw new JobException($"{TypeName}: \"{name}\" is an object of detection parameters, such as {{ \"{allowed[0]}\": … }}, not {node.ToJsonString()}.");
        foreach (var (key, _) in obj)
        {
            if (!allowed.Contains(key, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"{TypeName}: \"{name}\" has no parameter \"{key}\"; it takes {string.Join(", ", allowed)}.");
        }
        return new JobParameters(obj);
    }

    private static JsonNode? Find(JsonObject parameters, string name) =>
        parameters.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>
    /// The base-layer policies of one task: every map <c>replace</c>, except a hair task's normal map
    /// (<c>keep</c>, SPEC 8.4); then the job's <c>map=policy</c> list.
    /// </summary>
    private static Dictionary<FillMapKind, BasePolicy> Policies(JobParameters p, string name, bool hair)
    {
        var result = new Dictionary<FillMapKind, BasePolicy>
        {
            [FillMapKind.Diffuse] = BasePolicy.Replace,
            [FillMapKind.Normal] = hair ? BasePolicy.Keep : BasePolicy.Replace,
            [FillMapKind.Specular] = BasePolicy.Replace,
            [FillMapKind.Gloss] = BasePolicy.Replace,
        };
        foreach (var item in List(p.GetString(name, null)))
        {
            var parts = item.Split('=', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !Enum.TryParse<FillMapKind>(parts[0], ignoreCase: true, out var kind) || int.TryParse(parts[0], out _))
                throw new JobException($"{TypeName}: {name} is a list such as \"normal=keep,gloss=replace\" (maps diffuse, normal, specular, gloss), not \"{item}\".");
            result[kind] = parts[1].ToLowerInvariant() switch
            {
                "replace" => BasePolicy.Replace,
                "keep" => BasePolicy.Keep,
                var other => throw new JobException($"{TypeName}: {name}: a policy is replace or keep, not \"{other}\"."),
            };
        }
        return result;
    }

    /// <summary>The strand settings from the job's <c>strand…</c> and <c>mucosa…</c> parameters (T7-6).</summary>
    private static PubicStrandOptions StrandOptions(JobParameters p, bool onGenitals)
    {
        var d = onGenitals ? PubicStrandOptions.Genitals : PubicStrandOptions.Default;
        var options = d with
        {
            DeltaL = (float)p.GetDouble("strandDeltaL", d.DeltaL),
            LowDeltaL = (float)p.GetDouble("strandLowDeltaL", d.LowDeltaL),
            NoiseFactor = (float)p.GetDouble("strandNoiseFactor", d.NoiseFactor),
            GrowPx = (float)p.GetDouble("strandGrowPx", d.GrowPx),
            MinAreaPx = (float)p.GetDouble("strandMinAreaPx", d.MinAreaPx),
            MucosaDeltaA = (float)p.GetDouble("mucosaDeltaA", d.MucosaDeltaA),
            MucosaGrowPx = (float)p.GetDouble("mucosaGrowPx", d.MucosaGrowPx),
            DenseDeltaL = (float)p.GetDouble("strandDenseDeltaL", d.DenseDeltaL),
            CoreDetail = (float)p.GetDouble("strandCoreDetail", d.CoreDetail),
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

    /// <summary>
    /// The hair item of the candidate list and the report (T7-6): how the hair is filled, what is
    /// kept, the strand levels and counts, so a caller can show the hair apart from the spots.
    /// </summary>
    private static JsonObject HairRecord(string hairFill, IReadOnlyList<string> keep, PubicStrandResult? strands, int keptTexels, PubicStrandOptions options) => new()
    {
        ["fill"] = hairFill,
        ["keep"] = new JsonArray(keep.Select(k => (JsonNode)JsonValue.Create(k)!).ToArray()),
        ["keptTexels"] = keptTexels,
        ["strandTexels"] = strands?.StrandTexels ?? 0,
        ["strongTexels"] = strands?.StrongTexels ?? 0,
        ["mucosaTexels"] = strands?.MucosaTexels ?? 0,
        ["darknessSpread"] = strands is null ? 0 : Round(strands.Spread, 3),
        ["strandDeltaL"] = strands is null ? options.DeltaL : Round(strands.High, 3),
        ["strandLowDeltaL"] = strands is null ? options.LowDeltaL : Round(strands.Low, 3),
        ["mucosaDeltaA"] = options.MucosaDeltaA,
    };

    private static float SeamRadius(JobParameters p, string name, double min)
    {
        var value = p.GetDouble(name, 0);
        if (!double.IsFinite(value) || value < min || value > SeamFixOptions.MaxRadius)
            throw new JobException($"{TypeName}: {name} is {min} to {SeamFixOptions.MaxRadius} texels, not {value}.");
        return (float)value;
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

    /// <summary>Region masks for one tile, generated (or read from the cache) once each.</summary>
    private sealed class RegionMasks(UvMapSource source, VamTile tile, UvTileMaps maps, MaskRuleSet rules, string? cacheFolder)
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
                    Max(union, mask);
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

    // Helpers -----------------------------------------------------------------------------------

    /// <summary>
    /// Copies every protected texel back from the source on every map; returns the channel values
    /// put back and, with <paramref name="restoredTexels"/>, marks the texels.
    /// </summary>
    private static long Restore(List<MapInput> maps, List<PlanarImage> current, float[] protect, float[]? restoredTexels)
    {
        var restored = 0L;
        for (var k = 0; k < maps.Count; k++)
        {
            var before = maps[k].Image;
            var after = current[k];
            if (ReferenceEquals(before, after))
                continue;
            for (var c = 0; c < before.Channels; c++)
            {
                float[] src = before[c], dst = after[c];
                if (ReferenceEquals(src, dst))
                    continue;
                for (var i = 0; i < src.Length; i++)
                {
                    if (protect[i] > 0.5f && BitConverter.SingleToInt32Bits(src[i]) != BitConverter.SingleToInt32Bits(dst[i]))
                    {
                        dst[i] = src[i];
                        restored++;
                        if (restoredTexels is not null)
                            restoredTexels[i] = 1f;
                    }
                }
            }
        }
        return restored;
    }

    /// <summary>Copies the texels under <paramref name="mask"/> back from <paramref name="from"/> into <paramref name="to"/>, every map and channel.</summary>
    private static void CopyBack(List<PlanarImage> from, List<PlanarImage> to, float[] mask)
    {
        for (var k = 0; k < from.Count; k++)
        {
            if (ReferenceEquals(from[k], to[k]))
                continue;
            for (var c = 0; c < from[k].Channels; c++)
            {
                float[] src = from[k][c], dst = to[k][c];
                if (ReferenceEquals(src, dst))
                    continue;
                for (var i = 0; i < src.Length; i++)
                {
                    if (mask[i] > 0.5f)
                        dst[i] = src[i];
                }
            }
        }
    }

    /// <summary>Whether texel <paramref name="i"/> differs from the source on any map and channel.</summary>
    private static bool Differs(List<MapInput> maps, List<PlanarImage> current, int i)
    {
        for (var k = 0; k < maps.Count; k++)
        {
            var before = maps[k].Image;
            var after = current[k];
            if (ReferenceEquals(before, after))
                continue;
            for (var c = 0; c < before.Channels; c++)
            {
                if (BitConverter.SingleToInt32Bits(before[c][i]) != BitConverter.SingleToInt32Bits(after[c][i]))
                    return true;
            }
        }
        return false;
    }

    private static void Max(float[] target, float[] other)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] = Math.Max(target[i], other[i]);
    }

    /// <summary>A copy of a normal map with NaN and infinity made flat and values clamped to 0..1, for decoding.</summary>
    private static PlanarImage Sanitized(PlanarImage image)
    {
        var copy = new PlanarImage(image.Width, image.Height, 3);
        for (var c = 0; c < 3; c++)
        {
            float[] src = image[c], dst = copy[c];
            var flat = c == 2 ? 1f : 0.5f;
            for (var i = 0; i < src.Length; i++)
                dst[i] = float.IsFinite(src[i]) ? Math.Clamp(src[i], 0f, 1f) : flat;
        }
        return copy;
    }

    private static JsonObject PolicyNode(Dictionary<FillMapKind, BasePolicy> policies, List<MapInput> maps) =>
        new(maps.Select(m => KeyValuePair.Create(KindName(m.Kind), (JsonNode?)PolicyName(policies[m.Kind]))));

    private static string KindName(FillMapKind kind) => kind.ToString().ToLowerInvariant();

    private static string PolicyName(BasePolicy policy) => policy.ToString().ToLowerInvariant();

    private static string Name(JobOutputFile file) => Path.GetFileName(file.Path);

    private static double Round(double value, int digits) =>
        double.IsFinite(value) ? Math.Round(value, digits, MidpointRounding.ToEven) : 0;
}
