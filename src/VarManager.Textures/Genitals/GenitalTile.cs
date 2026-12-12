using System.Globalization;
using VarManager.Textures.Color;
using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Tone;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Genitals;

/// <summary>The tuning of <see cref="GenitalTileBuilder"/> (docs/phase2/T11-8-genitals-tile.md 3.3).</summary>
public sealed record GenitalTileOptions
{
    public static readonly GenitalTileOptions Default = new();

    /// <summary>
    /// Mucosa (inner labia, canal) is a donor texel whose a* lies more than this above the median a* of
    /// the donor's ring skin: the same rule the donor check (T11-8b) uses to leave mucosa out of the
    /// hair search.
    /// </summary>
    public double MucosaRedness { get; init; } = 8;

    /// <summary>The mucosa weight ramps from 0 to 1 over this many a* units, centred on the threshold, so there is no hard edge.</summary>
    public double MucosaSoftness { get; init; } = 4;

    /// <summary>
    /// The T5-6 selective re-saturation for mucosa (<see cref="ToneTransformOptions.FeatureChroma"/>):
    /// mucosa gets this share of the chroma the transfer took from its excess back.
    /// </summary>
    public double FeatureChroma { get; init; } = 1;

    /// <summary>The T5-6 darkness keep for mucosa (<see cref="ToneTransformOptions.FeatureDarkness"/>).</summary>
    public double FeatureDarkness { get; init; } = 1;

    /// <summary>
    /// The share of the transfer's hue turn that mucosa takes (0 keeps the donor's mucosa hue, 1 turns it
    /// like the skin). Mucosa sits about 20 to 30° of hue below its skin on every donor sample, but on a pink
    /// torso (hue near 10° against the donors' 45 to 50°) the full turn of about −35° took the donor's mucosa
    /// to −12°, past the pink creators' own mucosa (about −2°) into mauve. Lightness and chroma still follow
    /// the reduced rule; only the turn is shared. On torsos near the donor's hue (turns within ±10°) it
    /// changes the mucosa by a few degrees at most.
    /// </summary>
    public double MucosaHueShift { get; init; } = 0.5;

    /// <summary>
    /// The transfer's spread ratio clamp (T5). Narrower than the tone match's 0.7 to 1.3: the ring's
    /// spread holds the torso's broad shading round the crotch (and any stubble), not only its skin
    /// texture, so on every converted torso the L scale hit 1.3 and the donor's folds came out too
    /// contrasty. The local match below takes care of the broad shading.
    /// </summary>
    public double MinScale { get; init; } = 0.9;

    public double MaxScale { get; init; } = 1.1;

    /// <summary>
    /// The local level match: after the global transfer, the torso-minus-donor difference on the ring
    /// skin round the opening zone (smoothed, <see cref="LocalSigma"/>) is carried into the zone by a
    /// membrane fill and added to the pasted texels, so the paste meets the torso's local level at the
    /// graft edge (the torso's crotch is darker and redder than its ring's mean). The inner islands get
    /// the mean of that offset along the ring's inner border, where they meet the ring on the mesh.
    /// </summary>
    public bool LocalMatch { get; init; } = true;

    /// <summary>The local match's smoothing σ in texels at 4096 (scaled with the tile).</summary>
    public double LocalSigma { get; init; } = 16;

    /// <summary>The ring's inner border, where the inner islands meet it on the mesh (px × s at 4096), for their offset.</summary>
    public double InnerBorder { get; init; } = 24;

    /// <summary>
    /// The graft's outer seam: ring texels within this many texels (× s, at 4096) of the graft's outer
    /// border (not the vulva hole) are where the graft is welded to the body on the mesh. Where the opening
    /// zone runs past that border into the gutter (round the anus patch and the vulva's lower sides) the
    /// feather lies off the mesh and the paste is at full strength up to the seam, so the local match also
    /// reads the torso there and the toned donor meets the torso's local level at the seam. 0 turns it off.
    /// </summary>
    public double SeamBand { get; init; } = 8;

    /// <summary>
    /// Torso gaps: on the graft inside the opening zone's feather, a torso texel that isn't skin (a torso
    /// made for VaM's own layout has gutter grey and its white border line where the genitals mesh has the
    /// anus patch and the vulva's sides) is not blended in: the donor's weight there is raised towards 1 by
    /// how far the texel lies from the torso's ring skin, in units of the ring skin's spread (the larger of
    /// the L and chroma distances), ramping from <see cref="GapFrom"/> to <see cref="GapTo"/>.
    /// </summary>
    public bool FillTorsoGaps { get; init; } = true;

    public double GapFrom { get; init; } = 3;

    public double GapTo { get; init; } = 5;

    /// <summary>
    /// Placeholder paint: many torso maps leave the area the genitals tile replaces unpainted, with a flat
    /// block (often grey-blue) on the mons and on the hip-crease patches and the skin round it smeared
    /// outwards by the creator's padding. Those texels are on the genitals mesh, so a copy would show them.
    /// A torso texel on the ring is placeholder paint when it isn't skin-coloured (<see cref="GenitalTileBuilder.IsTorsoSkin"/>)
    /// or is flat (the spread of its Lab values over a 7 × 7 px × s window under <see cref="FlatSpread"/>).
    /// Placeholder texels never count in the torso's statistics or the local match; a ring island (the fan
    /// with the anus patch, or a hip-crease patch) where at least <see cref="PlaceholderShare"/> of the texels
    /// outside the opening zone are placeholder paint is taken whole from the toned donor (its smeared skin
    /// can't be told from real skin texel by texel), meeting the torso at the graft's outer seam.
    /// </summary>
    public bool ReplacePlaceholders { get; init; } = true;

    /// <summary>The share of a ring island's texels outside the opening zone that marks it as placeholder paint.</summary>
    public double PlaceholderShare { get; init; } = 0.05;

    /// <summary>The Lab spread (root of the summed variances over the window) below which a torso texel is flat paint.</summary>
    public double FlatSpread { get; init; } = 0.2;

    /// <summary>
    /// T5-6: the colour of the mucosa after the transfer (<see cref="ToneFeatureStyle"/>): <c>skin</c> (default:
    /// the reduced rule above, unchanged bytes), <c>natural</c> or <c>vibrant</c>. The mucosa (the inner
    /// islands whole, and what is red or dark in the opening zone) moves to that choice's target for the torso's
    /// skin, as far as the torso is clearly paler than the donor (<see cref="ToneFeatureColour.Amount"/>).
    /// </summary>
    public string FeatureColour { get; init; } = ToneFeatureStyle.Skin;

    /// <summary>Light triangular dither on the toned diffuse texels before quantizing (SPEC 3).</summary>
    public bool Dither { get; init; } = true;

    /// <summary>The edge padding width round the pasted islands; null is <see cref="EdgePadding.RadiusFor"/> the tile.</summary>
    public int? PadRadius { get; init; }

    public string Signature => string.Create(CultureInfo.InvariantCulture,
        $"mucosa={MucosaRedness:R}/{MucosaSoftness:R};featureChroma={FeatureChroma:R};featureDarkness={FeatureDarkness:R};mucosaHue={MucosaHueShift:R};scale={MinScale:R}-{MaxScale:R};" +
        $"local={LocalMatch}/{LocalSigma:R}/{InnerBorder:R}/{SeamBand:R};gaps={FillTorsoGaps}/{GapFrom:R}-{GapTo:R};" +
        $"placeholders={ReplacePlaceholders}/{PlaceholderShare:R}/{FlatSpread:R};dither={Dither};pad={PadRadius?.ToString(CultureInfo.InvariantCulture) ?? "auto"}")
        + (FeatureColour == ToneFeatureStyle.Skin ? "" : ";featureColour=" + FeatureColour);

    public void Validate()
    {
        static void Check(bool ok, string message)
        {
            if (!ok)
                throw new ArgumentException(message);
        }
        Check(MucosaRedness is >= 0 and <= 60, $"mucosaRedness {MucosaRedness} must be 0 to 60.");
        Check(MucosaSoftness is >= 0 and <= 30, $"mucosaSoftness {MucosaSoftness} must be 0 to 30.");
        Check(FeatureChroma is >= 0 and <= 1, $"featureChroma {FeatureChroma} must be 0 to 1.");
        Check(FeatureDarkness is >= 0 and <= 1, $"featureDarkness {FeatureDarkness} must be 0 to 1.");
        Check(MucosaHueShift is >= 0 and <= 1, $"mucosaHueShift {MucosaHueShift} must be 0 to 1.");
        Check(FeatureColour is ToneFeatureStyle.Skin or ToneFeatureStyle.Natural or ToneFeatureStyle.Vibrant,
            $"featureColour is {ToneFeatureStyle.Skin}, {ToneFeatureStyle.Natural} or {ToneFeatureStyle.Vibrant}, not \"{FeatureColour}\".");
        Check(MinScale is >= 0.1 and <= 1, $"minScale {MinScale} must be 0.1 to 1.");
        Check(MaxScale is >= 1 and <= 10, $"maxScale {MaxScale} must be 1 to 10.");
        Check(PadRadius is null or (>= 0 and <= 64), $"padRadius {PadRadius} must be 0 to 64.");
        Check(LocalSigma is >= 2 and <= 256, $"localSigma {LocalSigma} must be 2 to 256.");
        Check(InnerBorder is >= 1 and <= 256, $"innerBorder {InnerBorder} must be 1 to 256.");
        Check(SeamBand is >= 0 and <= 128, $"seamBand {SeamBand} must be 0 to 128.");
        Check(PlaceholderShare is > 0 and <= 1, $"placeholderShare {PlaceholderShare} must be above 0 and at most 1.");
        Check(FlatSpread is >= 0 and <= 10, $"flatSpread {FlatSpread} must be 0 to 10.");
        Check(GapFrom is >= 1 and <= 20 && GapTo > GapFrom && GapTo <= 40, $"gapFrom {GapFrom} and gapTo {GapTo} must be 1 to 20 and up to 40, gapTo above gapFrom.");
    }
}

/// <summary>
/// Where the donor goes in a genitals tile, shared by all its maps (texture rule 6): the paste weight
/// per texel (1 on the inner islands, not feathered; the opening zone's feathered weight on the ring;
/// 0 elsewhere, where the tile is the torso map) and the edge padding round the pasted texels.
/// </summary>
public sealed class GenitalTileLayout
{
    private readonly int[] _island;

    private GenitalTileLayout(int resolution, float[] alpha, PaddingPlan pad, bool[] padKeep, int padRadius, int[] island)
    {
        _island = island;
        Resolution = resolution;
        Alpha = alpha;
        Pad = pad;
        PadKeep = padKeep;
        PadRadius = padRadius;
    }

    public int Resolution { get; }

    /// <summary>The donor's weight per texel: 1 on the inner islands, the opening zone's feather on the ring, else 0 (the gutter among it).</summary>
    public float[] Alpha { get; }

    /// <summary>The padding order over the graft islands and the pasted texels.</summary>
    public PaddingPlan Pad { get; }

    /// <summary>
    /// The gutter texels the padding may change: those within the pad of a pasted graft texel. Every other
    /// gutter texel keeps the torso's value (the donor is pasted on the graft only).
    /// </summary>
    public bool[] PadKeep { get; }

    public int PadRadius { get; }

    /// <summary>The layout for the masks' resolution.</summary>
    public static GenitalTileLayout For(GenitalMaskSet masks, int? padRadius = null)
    {
        var n = masks.Resolution;
        var alpha = new float[n * n];
        var island = new int[n * n];
        var pasted = new bool[n * n];
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                // Graft texels are never written by the padding; the rest (the vulva opening and the zone's
                // dilation beyond the ring among them) is gutter, padded from the graft next to it. The donor
                // is pasted on the graft only, so its own gutter paint (FemaleBase's white lines) never comes in.
                var graft = masks.Graft[i] > 0.5f || masks.Inner[i] > 0.5f;
                island[i] = graft ? 0 : -1;
                var a = !graft ? 0f : masks.Inner[i] > 0.5f ? 1f : Math.Clamp(masks.Opening[i], 0f, 1f);
                alpha[i] = a;
                pasted[i] = a > 0f;
            }
        });
        var radius = padRadius ?? EdgePadding.RadiusFor(n);
        var plan = EdgePadding.Plan(island, n, n, radius);
        return new GenitalTileLayout(n, alpha, plan, Keep(island, pasted, n, radius), radius, island);
    }

    /// <summary>
    /// The same layout with other donor weights (<see cref="GenitalDiffuseResult.Alpha"/>): when they paste
    /// texels the layout's don't (ring islands taken from the donor over placeholder paint), the gutter
    /// round those is padded too. Itself when the pasted texels are the same.
    /// </summary>
    public GenitalTileLayout WithAlpha(float[] alpha)
    {
        if (alpha.Length != Alpha.Length)
            throw new ArgumentException("The donor weights don't match the layout.");
        var same = true;
        var pasted = new bool[alpha.Length];
        for (var i = 0; i < alpha.Length; i++)
        {
            pasted[i] = alpha[i] > 0f;
            same &= pasted[i] == Alpha[i] > 0f;
        }
        return same ? this : new GenitalTileLayout(Resolution, alpha, Pad, Keep(_island, pasted, Resolution, PadRadius), PadRadius, _island);
    }

    /// <summary>Gutter texels within the pad's reach of a pasted texel.</summary>
    private static bool[] Keep(int[] island, bool[] pasted, int n, int radius)
    {
        var distance = DistanceTransform.Compute(pasted, n, n).Distance;
        // The pad counts 8-connected rings (Chebyshev); the Euclidean reach of ring k is up to k·√2.
        var reach = radius * MathF.Sqrt(2f) + 0.5f;
        var keep = new bool[n * n];
        for (var i = 0; i < keep.Length; i++)
            keep[i] = island[i] < 0 && distance[i] <= reach;
        return keep;
    }

    /// <summary>
    /// Pads the gutter round the pasted texels in place, plane by plane; gutter texels outside the pad's
    /// reach of a pasted texel keep their value (the torso's).
    /// </summary>
    public void PadInPlace(PlanarImage image)
    {
        if (image.Width != Resolution || image.Height != Resolution)
            throw new ArgumentException($"The map is {image.Width}x{image.Height}; the layout is {Resolution}x{Resolution}.");
        foreach (var plane in image.Planes)
        {
            var before = (float[])plane.Clone();
            Pad.Fill(plane);
            Parallel.For(0, Resolution, y =>
            {
                for (int i = y * Resolution, end = i + Resolution; i < end; i++)
                {
                    if (!PadKeep[i])
                        plane[i] = before[i];
                }
            });
        }
    }
}

/// <summary>What the diffuse tone match of a genitals tile did, with the measurements the review needs (CIE76 ΔE).</summary>
public sealed class GenitalToneReport
{
    /// <summary>Trimmed mean Lab of the torso's ring skin outside the opening zone: the target.</summary>
    public required double[] TorsoSkin { get; init; }

    /// <summary>Trimmed mean Lab of the donor's ring skin outside the opening zone, before the transfer.</summary>
    public required double[] DonorSkin { get; init; }

    /// <summary>The same donor texels after the transfer.</summary>
    public required double[] TonedSkin { get; init; }

    /// <summary>ΔE between the donor's ring skin and the torso's, before the transfer.</summary>
    public double DeltaEBefore => ColorSpace.DeltaE76(Lab(DonorSkin), Lab(TorsoSkin));

    /// <summary>ΔE between the toned donor's ring skin and the torso's: the acceptance measure (under 3).</summary>
    public double DeltaE => ColorSpace.DeltaE76(Lab(TonedSkin), Lab(TorsoSkin));

    /// <summary>At the graft edge (the opening zone's feather on the ring): ΔE between the mean donor and the mean torso there, before the transfer.</summary>
    public double EdgeDeltaEBefore { get; init; } = double.NaN;

    /// <summary>The same after the transfer: how well the toned donor meets the torso where the feather blends them.</summary>
    public double EdgeDeltaE { get; init; } = double.NaN;

    /// <summary>Texels in the feather band the edge measures use.</summary>
    public long EdgeTexels { get; init; }

    /// <summary>
    /// At the graft's outer seam inside the zone (pasted ring texels within 3 px × s of the graft's outer
    /// border, where the graft meets the body on the mesh, and where the torso is skin): ΔE between the mean
    /// donor and the mean torso there, before the transfer. NaN when there are no such texels.
    /// </summary>
    public double SeamDeltaEBefore { get; init; } = double.NaN;

    /// <summary>The same for the tile as built: how well the paste meets the body at the seam.</summary>
    public double SeamDeltaE { get; init; } = double.NaN;

    /// <summary>Texels the seam measures use.</summary>
    public long SeamTexels { get; init; }

    /// <summary>The donor's ring skin median a* plus the mucosa redness: where the mucosa weight reaches 0.5.</summary>
    public double MucosaThreshold { get; init; }

    /// <summary>Pasted texels counted as mucosa (weight at least 0.5) and as skin-like.</summary>
    public long MucosaTexels { get; init; }

    public long SkinTexels { get; init; }

    /// <summary>The transfer: L spread scale, chroma ratio k and hue turn (degrees), as applied.</summary>
    public double LScale { get; init; }

    public double ChromaRatio { get; init; } = 1;

    public double HueShift { get; init; }

    /// <summary>Torso gap texels in the feather (not skin) where the donor's weight was raised (<see cref="GenitalTileOptions.FillTorsoGaps"/>).</summary>
    public long GapTexels { get; init; }

    /// <summary>Graft texels outside the opening zone where the torso isn't skin: they stay the torso's (its copy), so they show on the mesh.</summary>
    public long GapTexelsOutside { get; init; }

    /// <summary>Torso texels on the ring that are placeholder paint (not skin-coloured, or flat; <see cref="GenitalTileOptions.ReplacePlaceholders"/>).</summary>
    public long PlaceholderTexels { get; init; }

    /// <summary>Ring islands taken whole from the toned donor because the torso has placeholder paint there.</summary>
    public int ReplacedIslands { get; init; }

    private static Lab Lab(double[] v) => new(v[0], v[1], v[2]);

    /// <summary>
    /// Why the graft edge wasn't measured (<see cref="EdgeTexels"/> 0): the feather lies on ring islands taken
    /// from the donor (where the paste meets the body at the outer seam instead), or the torso has no skin there.
    /// </summary>
    public string NoEdgeReason => ReplacedIslands > 0
        ? "the opening zone's feather lies on ring islands taken from the donor; the paste meets the torso at the outer seam"
        : "no torso skin in the opening zone's feather";

    /// <summary>The graft edge for a one-line summary: "before -> after", or "n/a" when it wasn't measured.</summary>
    public string EdgeSummary => EdgeTexels > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{EdgeDeltaEBefore:0.0} -> {EdgeDeltaE:0.0}")
        : "n/a";

    /// <summary>The outer seam for a one-line summary: "before -> after", or "n/a" when it wasn't measured.</summary>
    public string SeamSummary => SeamTexels > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{SeamDeltaEBefore:0.0} -> {SeamDeltaE:0.00}")
        : "n/a";

    public IEnumerable<string> Lines()
    {
        static string F(double[] v) => string.Create(CultureInfo.InvariantCulture, $"L {v[0]:0.00} a {v[1]:0.00} b {v[2]:0.00}");
        yield return "torso ring skin: " + F(TorsoSkin);
        yield return "donor ring skin: " + F(DonorSkin);
        yield return "toned donor ring skin: " + F(TonedSkin);
        yield return string.Create(CultureInfo.InvariantCulture, $"ring skin dE: {DeltaEBefore:0.00} before, {DeltaE:0.00} after");
        yield return EdgeTexels > 0
            ? string.Create(CultureInfo.InvariantCulture, $"graft edge dE (feather band, {EdgeTexels} texels): {EdgeDeltaEBefore:0.00} before, {EdgeDeltaE:0.00} after")
            : "graft edge dE: n/a (" + NoEdgeReason + ")";
        yield return SeamTexels > 0
            ? string.Create(CultureInfo.InvariantCulture, $"outer seam dE (graft border in the zone, {SeamTexels} texels): {SeamDeltaEBefore:0.00} before, {SeamDeltaE:0.00} after")
            : "outer seam dE: n/a (no pasted ring texels next to the graft's outer border where the torso is skin)";
        yield return string.Create(CultureInfo.InvariantCulture, $"transfer: L scale {LScale:0.000}, chroma ratio {ChromaRatio:0.000}, hue shift {HueShift:0.00} deg");
        yield return string.Create(CultureInfo.InvariantCulture, $"mucosa: a* above {MucosaThreshold:0.00}: {MucosaTexels} texels; skin-like {SkinTexels} texels");
        yield return string.Create(CultureInfo.InvariantCulture, $"torso gaps on the graft: {GapTexels} filled in the feather, {GapTexelsOutside} outside the zone (kept)");
        yield return string.Create(CultureInfo.InvariantCulture, $"torso placeholder paint on the ring: {PlaceholderTexels} texels; ring islands taken from the donor: {ReplacedIslands}");
    }
}

/// <summary>
/// The diffuse of a genitals tile, its tone report, the mucosa weight per texel (for the review sheet),
/// and the donor's weight per texel as used: the layout's, raised over torso gaps (pass it to
/// <see cref="GenitalTileBuilder.BuildOther"/> so every map pastes alike, texture rule 6).
/// </summary>
public sealed record GenitalDiffuseResult(PlanarImage Image, GenitalToneReport Report, float[] Mucosa, float[] Alpha);

/// <summary>
/// Builds the genitals tile (docs/phase2/T11-8-genitals-tile.md 3.3): each map starts as a bit-identical
/// copy of the torso map; the donor's opening zone is pasted feathered and its inner islands unfeathered;
/// the diffuse paste is tone-matched to the torso with the T5 chroma-preserving transfer (statistics from
/// the donor's ring skin and the torso's, outside the opening zone), skin-like texels at full strength
/// and mucosa with the T5-6 feature keep on top; specular, gloss and normal are pasted unchanged; then the
/// gutter round the pasted texels is re-padded. Float32 per texel, deterministic (the dither is a pure
/// function of seed and texel).
/// </summary>
public static class GenitalTileBuilder
{
    /// <summary>The dither stream of the genitals diffuse, apart from the tone match's tile streams.</summary>
    private const uint DitherStream = 0x47454E44; // "GEND"

    /// <summary>
    /// The genitals diffuse: the torso diffuse with the toned donor pasted by <paramref name="layout"/>.
    /// Both maps must be at the layout's resolution; colour (3 or 4 planes). Texels the layout leaves at
    /// 0 keep the torso's value exactly (padding aside, which only reaches the gutter round pasted texels).
    /// </summary>
    public static GenitalDiffuseResult BuildDiffuse(PlanarImage torso, PlanarImage donor, GenitalMaskSet masks, GenitalTileLayout layout,
        GenitalTileOptions? options = null, int seed = 0, int bitDepth = 8)
    {
        options ??= GenitalTileOptions.Default;
        options.Validate();
        var n = layout.Resolution;
        CheckMap(torso, n, "torso diffuse");
        CheckMap(donor, n, "donor diffuse");
        if (torso.Channels < 3 || donor.Channels < 3)
            throw new ArgumentException("The torso and donor diffuse maps must be colour images.");
        if (masks.Resolution != n)
            throw new ArgumentException($"The masks are {masks.Resolution} px; the layout is {n} px.");

        // Ring skin outside the opening zone: where both sets' skin statistics come from. The torso's
        // placeholder paint never counts; when a ring island is taken from the donor, the torso's skin just
        // outside the graft stands in for it.
        var paint = options.ReplacePlaceholders ? FindPlaceholders(torso, masks, options) : null;
        var skin = new float[n * n];
        var torsoSkin = new float[n * n];
        for (var i = 0; i < skin.Length; i++)
        {
            skin[i] = masks.Ring[i] > 0.5f && masks.Opening[i] <= 0f ? 1f : 0f;
            torsoSkin[i] = skin[i] > 0f && (paint is null || !paint.Placeholder[i] && !paint.Replaced[i]) ? 1f : 0f;
        }
        if (paint is { ReplacedIslands: > 0 })
            AddSkinBand(torso, masks, options, torsoSkin);
        var torsoStats = Stats(torso, torsoSkin, "torso");
        var donorStats = Stats(donor, skin, "donor");

        var plain = new ToneTransformOptions { ChromaAb = true, MinScale = options.MinScale, MaxScale = options.MaxScale };
        var withFeatures = new ToneTransformOptions
        {
            ChromaAb = true,
            MinScale = options.MinScale,
            MaxScale = options.MaxScale,
            FeatureChroma = options.FeatureChroma,
            FeatureDarkness = options.FeatureDarkness,
        };
        var full = ToneTransform.Fit(torsoStats, donorStats, plain);
        var reduced = ToneTransform.Fit(torsoStats, donorStats, withFeatures);
        var level = reduced.Features?.LocalLevel(Rgb(donor), null);
        // Mucosa takes only a share of the hue turn (MucosaHueShift): the rest is turned back on its texels.
        var mucosaTurn = -(1 - options.MucosaHueShift) * (reduced.Chroma?.HueShift ?? 0) * (Math.PI / 180);

        var threshold = donorStats.Median[1] + options.MucosaRedness;
        var soft = options.MucosaSoftness;
        var baseAlpha = layout.Alpha;
        if (paint is { ReplacedIslands: > 0 })
        {
            baseAlpha = (float[])layout.Alpha.Clone();
            for (var i = 0; i < baseAlpha.Length; i++)
            {
                if (paint.Replaced[i])
                    baseAlpha[i] = 1f;
            }
        }
        var (alpha, gaps, gapsOutside) = options.FillTorsoGaps ? GapAlpha(torso, masks, layout, baseAlpha, paint?.Placeholder, torsoStats, options) : (baseAlpha, 0L, 0L);

        // The globally toned donor, wherever it is pasted or the local match reads it (the ring round the zone).
        var reference = new bool[n * n];
        for (var i = 0; i < reference.Length; i++)
            reference[i] = masks.Ring[i] > 0.5f && masks.Inner[i] <= 0.5f && masks.Opening[i] < 1f && (paint is null || !paint.Placeholder[i] && !paint.Replaced[i]);
        var seam = SeamDistance(masks);
        // At least the texels next to the border (and their diagonals), however small the tile.
        var seamBand = options.SeamBand <= 0 ? 0 : Math.Max(1.5, options.SeamBand * n / GenitalMaskBuilder.ReferenceResolution);
        if (options.LocalMatch && seamBand > 0)
        {
            for (var i = 0; i < reference.Length; i++)
            {
                if (masks.Ring[i] > 0.5f && masks.Inner[i] <= 0.5f && seam[i] <= seamBand && (paint is null || !paint.Placeholder[i]))
                    reference[i] = true;
            }
        }
        var toned = new[] { new float[n * n], new float[n * n], new float[n * n] };
        var mucosa = new float[n * n];
        float[] dr = donor[0], dg = donor[1], db = donor[2];
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                if (!(alpha[i] > 0f) && !reference[i])
                    continue;
                var x = ColorSpace.SrgbToLab(dr[i], dg[i], db[i]);
                var m = MucosaWeight(x.A, threshold, soft);
                if (alpha[i] > 0f)
                    mucosa[i] = (float)m;
                var t = Tone(x, full, reduced, level, i, m, mucosaTurn);
                toned[0][i] = (float)t.L;
                toned[1][i] = (float)t.A;
                toned[2][i] = (float)t.B;
            }
        });
        level = null;
        var local = options.LocalMatch ? LocalOffset(torso, toned, reference, masks, layout, alpha, torsoStats, options) : null;

        var coloured = options.FeatureColour == ToneFeatureStyle.Skin ? null
            : ColourMucosa(donor, toned, local, masks, alpha, donorStats, torsoStats,
                (options.FeatureColour == ToneFeatureStyle.Vibrant ? ToneFeatureStyle.VibrantStyle : ToneFeatureStyle.NaturalStyle).Mucosa);

        var result = torso.Clone();
        var step = options.Dither ? 1f / (bitDepth > 8 ? 65535f : 255f) : 0f;
        var seedBits = (uint)seed;
        float[] tr = torso[0], tg = torso[1], tb = torso[2], or = result[0], og = result[1], ob = result[2];
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var k = alpha[i];
                if (k <= 0f)
                    continue;
                var lab = coloured is null ? Final(toned, local, i) : new Lab(coloured[0][i], coloured[1][i], coloured[2][i]);
                var (cr, cg, cb) = ColorSpace.LabToSrgb(lab);
                float nr = (float)Math.Clamp(cr, 0, 1), ng = (float)Math.Clamp(cg, 0, 1), nb = (float)Math.Clamp(cb, 0, 1);
                if (k < 1f)
                {
                    nr = k * nr + (1f - k) * tr[i];
                    ng = k * ng + (1f - k) * tg[i];
                    nb = k * nb + (1f - k) * tb[i];
                }
                if (step > 0f)
                {
                    nr = Math.Clamp(nr + step * ToneApply.Triangular(seedBits, DitherStream, (uint)i, 0), 0f, 1f);
                    ng = Math.Clamp(ng + step * ToneApply.Triangular(seedBits, DitherStream, (uint)i, 1), 0f, 1f);
                    nb = Math.Clamp(nb + step * ToneApply.Triangular(seedBits, DitherStream, (uint)i, 2), 0f, 1f);
                }
                or[i] = nr;
                og[i] = ng;
                ob[i] = nb;
            }
        });
        layout.WithAlpha(alpha).PadInPlace(result);

        var report = Measure(torso, donor, masks, skin, torsoStats, donorStats, full, toned, local, threshold, soft, alpha, mucosa, gaps, gapsOutside, seam, result, paint);
        return new GenitalDiffuseResult(result, report, mucosa, alpha);
    }

    /// <summary>
    /// T5-6: the toned donor (Lab planes, the local offset added) with its mucosa moved to the target colour,
    /// or null when the torso isn't clearly paler than the donor, or no mucosa stands out.
    /// </summary>
    private static float[][]? ColourMucosa(PlanarImage donor, float[][] toned, float[][]? local, GenitalMaskSet masks, float[] alpha,
        ToneStats donorStats, ToneStats torsoStats, ToneFeatureTarget target)
    {
        static Lab Median(ToneStats s) => new(s.Median[0], s.Median[1], s.Median[2]);
        var n = masks.Resolution;
        var amount = ToneFeatureColour.Amount(Median(donorStats), Median(torsoStats));
        if (!(amount > 0))
            return null;
        // The opening zone's own feather limits the ring's part, so the paste still meets the torso at its edge.
        var zone = new float[n * n];
        var lab = new[] { new float[n * n], new float[n * n], new float[n * n] };
        for (var i = 0; i < zone.Length; i++)
        {
            if (!(alpha[i] > 0f))
                continue;
            zone[i] = masks.Inner[i] > 0.5f ? 1f : Math.Clamp(masks.Opening[i], 0f, 1f);
            var v = Final(toned, local, i);
            lab[0][i] = (float)v.L;
            lab[1][i] = (float)v.A;
            lab[2][i] = (float)v.B;
        }
        var places = new ToneFeatureColour.MucosaPlaces(zone, zone.Select(z => 0.6f * z).ToArray(), masks.Inner);
        return ToneFeatureColour.ApplyMucosa(donor, lab, places, null, Median(donorStats), Median(torsoStats), target, amount) is null ? null : lab;
    }

    /// <summary>
    /// The donor's weight with the torso's gaps filled (<see cref="GenitalTileOptions.FillTorsoGaps"/>): on
    /// graft texels in the feather (0 &lt; weight &lt; 1), raised towards 1 by how far the torso texel lies
    /// from its ring skin. Also counts the gap texels on the graft outside the zone, which stay the torso's.
    /// </summary>
    private static (float[] Alpha, long Gaps, long Outside) GapAlpha(PlanarImage torso, GenitalMaskSet masks, GenitalTileLayout layout,
        float[] baseAlpha, bool[]? placeholder, ToneStats torsoStats, GenitalTileOptions options)
    {
        var n = layout.Resolution;
        var alpha = (float[])baseAlpha.Clone();
        double medianL = torsoStats.Median[0], spreadL = Math.Max(1e-3, torsoStats.Spread[0]);
        double meanC = torsoStats.MeanChroma, spreadC = Math.Max(1e-3, torsoStats.ChromaSpread);
        double from = options.GapFrom, width = options.GapTo - options.GapFrom;
        long gaps = 0, outside = 0;
        var gate = new object();
        Parallel.For(0, n, y =>
        {
            long g = 0, o = 0;
            for (int i = y * n, end = i + n; i < end; i++)
            {
                if (masks.Graft[i] <= 0.5f || masks.Inner[i] > 0.5f || alpha[i] >= 1f)
                    continue;
                var t = ColorSpace.SrgbToLab(torso[0][i], torso[1][i], torso[2][i]);
                var c = Math.Sqrt(t.A * t.A + t.B * t.B);
                var d = Math.Max(Math.Abs(t.L - medianL) / spreadL, Math.Abs(c - meanC) / spreadC);
                var u = placeholder is not null && placeholder[i] ? 1 : Math.Clamp((d - from) / width, 0, 1);
                if (u <= 0)
                    continue;
                if (alpha[i] <= 0f)
                {
                    if (u >= 1)
                        o++;
                    continue;
                }
                var w = (float)(u * u * (3 - 2 * u));
                alpha[i] += (1f - alpha[i]) * w;
                g++;
            }
            lock (gate)
            {
                gaps += g;
                outside += o;
            }
        });
        return (alpha, gaps, outside);
    }

    /// <summary>The torso's placeholder paint on the ring (<see cref="GenitalTileOptions.ReplacePlaceholders"/>).</summary>
    /// <param name="Placeholder">Ring texels (off the inner islands) whose torso value is placeholder paint.</param>
    /// <param name="Replaced">Ring texels of the islands taken whole from the donor.</param>
    internal sealed record TorsoPaint(bool[] Placeholder, bool[] Replaced, int ReplacedIslands, long PlaceholderTexels);

    /// <summary>
    /// A torso texel's colour is skin: lightness, chroma and hue in skin's range. The hue runs from -30°,
    /// wider than the donor check's 0° (<see cref="GenitalDonorCheck"/>), because pale pink torsos have much
    /// of their skin just below 0°; the grey-blue placeholder blocks seen on real torsos lie at -60° to -90°.
    /// </summary>
    internal static bool IsTorsoSkin(Lab x)
    {
        if (x.L is < 12 or > 97)
            return false;
        var chroma = Math.Sqrt(x.A * x.A + x.B * x.B);
        if (chroma is < 3 or > 65)
            return false;
        var hue = Math.Atan2(x.B, x.A) * 180 / Math.PI;
        return hue is >= -30 and <= 100;
    }

    /// <summary>
    /// Finds the torso's placeholder paint on the ring and the ring islands to take whole from the donor:
    /// those where at least <see cref="GenitalTileOptions.PlaceholderShare"/> of the texels outside the
    /// opening zone are placeholder paint (and at least 64 px × s²).
    /// </summary>
    internal static TorsoPaint FindPlaceholders(PlanarImage torso, GenitalMaskSet masks, GenitalTileOptions options)
    {
        var n = masks.Resolution;
        var ring = new bool[n * n];
        var ringMask = new float[n * n];
        for (var i = 0; i < ring.Length; i++)
        {
            ring[i] = masks.Ring[i] > 0.5f && masks.Inner[i] <= 0.5f;
            ringMask[i] = ring[i] ? 1f : 0f;
        }
        var placeholder = NotSkin(torso, ring, n, options);
        var islands = Morphology.Label(ringMask, n, n);
        var total = new long[islands.Count + 1];
        var painted = new long[islands.Count + 1];
        long count = 0;
        for (var i = 0; i < ring.Length; i++)
        {
            if (!ring[i])
                continue;
            if (placeholder[i])
                count++;
            if (masks.Opening[i] > 0f)
                continue;
            var label = islands.Labels[i];
            total[label]++;
            if (placeholder[i])
                painted[label]++;
        }
        var s = n / (double)GenitalMaskBuilder.ReferenceResolution;
        var replace = new bool[islands.Count + 1];
        var replacedIslands = 0;
        for (var label = 1; label <= islands.Count; label++)
        {
            if (total[label] > 0 && painted[label] >= options.PlaceholderShare * total[label] && painted[label] >= 64 * s * s)
            {
                replace[label] = true;
                replacedIslands++;
            }
        }
        var replaced = new bool[n * n];
        if (replacedIslands > 0)
        {
            for (var i = 0; i < ring.Length; i++)
                replaced[i] = ring[i] && replace[islands.Labels[i]];
        }
        return new TorsoPaint(placeholder, replaced, replacedIslands, count);
    }

    /// <summary>
    /// Adds the torso's skin just outside the graft (8 to 64 px × s from it, off the vulva opening; not
    /// placeholder paint) to its statistics mask: the body skin the graft is welded to, which stands in for
    /// the ring islands taken from the donor.
    /// </summary>
    private static void AddSkinBand(PlanarImage torso, GenitalMaskSet masks, GenitalTileOptions options, float[] mask)
    {
        var n = masks.Resolution;
        var s = n / (double)GenitalMaskBuilder.ReferenceResolution;
        var graft = new bool[n * n];
        for (var i = 0; i < graft.Length; i++)
            graft[i] = masks.Graft[i] > 0.5f || masks.Inner[i] > 0.5f;
        var distance = DistanceTransform.Compute(graft, n, n).Distance;
        var hole = Hole(masks);
        var band = new bool[n * n];
        for (var i = 0; i < band.Length; i++)
            band[i] = !graft[i] && !hole[i] && distance[i] >= 8 * s && distance[i] <= 64 * s;
        var paint = NotSkin(torso, band, n, options);
        for (var i = 0; i < band.Length; i++)
        {
            if (band[i] && !paint[i])
                mask[i] = 1f;
        }
    }

    /// <summary>
    /// Per texel in <paramref name="where"/>: true when the torso there isn't skin-coloured
    /// (<see cref="IsTorsoSkin"/>) or is flat paint (the root of the summed Lab variances over a
    /// 7 × 7 px × s window under <see cref="GenitalTileOptions.FlatSpread"/>).
    /// </summary>
    private static bool[] NotSkin(PlanarImage torso, bool[] where, int n, GenitalTileOptions options)
    {
        var radius = Math.Max(1, (int)Math.Round(3.0 * n / GenitalMaskBuilder.ReferenceResolution));
        var flat = options.FlatSpread * options.FlatSpread;
        var result = new bool[n * n];
        float[] r = torso[0], g = torso[1], b = torso[2];
        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (!where[i])
                    continue;
                if (!IsTorsoSkin(ColorSpace.SrgbToLab(r[i], g[i], b[i])))
                {
                    result[i] = true;
                    continue;
                }
                double sl = 0, sa = 0, sb = 0, ql = 0, qa = 0, qb = 0;
                var count = 0;
                for (int wy = Math.Max(0, y - radius), y1 = Math.Min(n - 1, y + radius); wy <= y1; wy++)
                {
                    for (int wx = Math.Max(0, x - radius), x1 = Math.Min(n - 1, x + radius); wx <= x1; wx++)
                    {
                        var j = wy * n + wx;
                        var v = ColorSpace.SrgbToLab(r[j], g[j], b[j]);
                        sl += v.L;
                        sa += v.A;
                        sb += v.B;
                        ql += v.L * v.L;
                        qa += v.A * v.A;
                        qb += v.B * v.B;
                        count++;
                    }
                }
                var variance = Math.Max(0, ql / count - sl * sl / count / count) + Math.Max(0, qa / count - sa * sa / count / count) + Math.Max(0, qb / count - sb * sb / count / count);
                result[i] = variance < flat;
            }
        });
        return result;
    }

    /// <summary>
    /// A specular, gloss or normal map of the genitals tile: the torso map with the donor's map pasted
    /// unchanged by <paramref name="layout"/> (A6), or by <paramref name="alpha"/> (the diffuse's
    /// <see cref="GenitalDiffuseResult.Alpha"/>, so the torso's gaps are filled in every map alike). Where the feather blends a normal map, the blended
    /// normal is renormalized. Grey and colour maps are matched by repeating the grey plane.
    /// </summary>
    public static PlanarImage BuildOther(PlanarImage torso, PlanarImage donor, GenitalTileLayout layout, bool normal, float[]? alpha = null)
    {
        var n = layout.Resolution;
        CheckMap(torso, n, "torso map");
        CheckMap(donor, n, "donor map");
        int torsoColour = ColourPlanes(torso), donorColour = ColourPlanes(donor);
        var colour = Math.Max(torsoColour, donorColour);
        var torsoAlpha = torsoColour < torso.Channels;
        var result = new PlanarImage(n, n, colour + (torsoAlpha ? 1 : 0));
        for (var c = 0; c < colour; c++)
            Array.Copy(torso[Math.Min(c, torsoColour - 1)], result[c], n * n);
        if (torsoAlpha)
            Array.Copy(torso[torso.Channels - 1], result[colour], n * n);
        alpha ??= layout.Alpha;
        if (alpha.Length != n * n)
            throw new ArgumentException("The donor weights don't match the layout.");
        var renormalize = normal && colour >= 3;
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var k = alpha[i];
                if (k <= 0f)
                    continue;
                for (var c = 0; c < colour; c++)
                {
                    var d = donor[Math.Min(c, donorColour - 1)][i];
                    result[c][i] = k >= 1f ? d : k * d + (1f - k) * result[c][i];
                }
                if (renormalize && k < 1f)
                {
                    float x = 2f * result[0][i] - 1f, yy = 2f * result[1][i] - 1f, z = 2f * result[2][i] - 1f;
                    var length = MathF.Sqrt(x * x + yy * yy + z * z);
                    if (length > 1e-6f)
                    {
                        result[0][i] = Math.Clamp((x / length + 1f) * 0.5f, 0f, 1f);
                        result[1][i] = Math.Clamp((yy / length + 1f) * 0.5f, 0f, 1f);
                        result[2][i] = Math.Clamp((z / length + 1f) * 0.5f, 0f, 1f);
                    }
                }
            }
        });
        layout.WithAlpha(alpha).PadInPlace(result);
        return result;
    }

    /// <summary>A map at n x n: itself, or each plane resampled (area-averaged by whole factors, else bilinear).</summary>
    public static PlanarImage Fit(PlanarImage image, int n)
    {
        if (image.Width == n && image.Height == n)
            return image;
        var planes = new float[image.Channels][];
        for (var c = 0; c < planes.Length; c++)
            planes[c] = MaskResampler.Resample(image[c], image.Width, image.Height, n, n);
        return PlanarImage.FromPlanes(n, n, planes);
    }

    /// <summary>0 below the threshold's ramp, 1 above it: smoothstep over <paramref name="softness"/> a* units centred on the threshold.</summary>
    internal static double MucosaWeight(double a, double threshold, double softness)
    {
        if (softness <= 0)
            return a > threshold ? 1 : 0;
        var t = Math.Clamp((a - (threshold - softness / 2)) / softness, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Lab Tone(Lab x, ToneTransform full, ToneTransform reduced, float[][]? level, int i, double mucosa, double mucosaTurn)
    {
        var y = full.Apply(x);
        if (mucosa <= 0)
            return y;
        var r = level is null ? reduced.Apply(x) : reduced.Apply(x, level[0][i], level[1][i], level[2][i]);
        if (mucosaTurn != 0)
        {
            // Turned about the a*b* origin: chroma and lightness stay the reduced rule's.
            double cos = Math.Cos(mucosaTurn), sin = Math.Sin(mucosaTurn);
            r = new Lab(r.L, cos * r.A - sin * r.B, sin * r.A + cos * r.B);
        }
        return mucosa >= 1 ? r : new Lab(y.L + mucosa * (r.L - y.L), y.A + mucosa * (r.A - y.A), y.B + mucosa * (r.B - y.B));
    }

    /// <summary>The toned donor at a texel with the local offset added (none where there is no offset).</summary>
    private static Lab Final(float[][] toned, float[][]? local, int i) =>
        local is null
            ? new Lab(toned[0][i], toned[1][i], toned[2][i])
            : new Lab(toned[0][i] + local[0][i], toned[1][i] + local[1][i], toned[2][i] + local[2][i]);

    /// <summary>
    /// The local level match (<see cref="GenitalTileOptions.LocalMatch"/>): Lab planes of the offset to add
    /// to the globally toned donor. On the ring round the zone (outside it and in its feather) the offset is
    /// the torso minus the toned donor, smoothed by a masked Gaussian; the torso's outliers (stubble, painted
    /// genitals) don't count. Inside the zone it is the membrane fill of those values; on the inner islands
    /// the mean of the zone's offset along the ring's inner border.
    /// </summary>
    private static float[][] LocalOffset(PlanarImage torso, float[][] toned, bool[] reference, GenitalMaskSet masks, GenitalTileLayout layout,
        float[] alpha, ToneStats torsoStats, GenitalTileOptions options)
    {
        var n = layout.Resolution;
        var s = n / (double)GenitalMaskBuilder.ReferenceResolution;
        double medianL = torsoStats.Median[0], limitL = ToneStatisticsOptions.DefaultOutlierSigma * torsoStats.Spread[0];
        double meanC = torsoStats.MeanChroma, limitC = ToneStatisticsOptions.DefaultOutlierSigma * torsoStats.ChromaSpread;
        var weight = new float[n * n];
        var difference = new[] { new float[n * n], new float[n * n], new float[n * n] };
        Parallel.For(0, n, y =>
        {
            for (int i = y * n, end = i + n; i < end; i++)
            {
                if (!reference[i])
                    continue;
                var t = ColorSpace.SrgbToLab(torso[0][i], torso[1][i], torso[2][i]);
                var c = Math.Sqrt(t.A * t.A + t.B * t.B);
                if (Math.Abs(t.L - medianL) > limitL || Math.Abs(c - meanC) > limitC)
                    continue;
                weight[i] = 1f;
                difference[0][i] = (float)(t.L - toned[0][i]);
                difference[1][i] = (float)(t.A - toned[1][i]);
                difference[2][i] = (float)(t.B - toned[2][i]);
            }
        });
        var smooth = MaskedGaussian.Blur(difference, weight, n, n, (float)Math.Max(1, options.LocalSigma * s), out var share);
        difference = null!;

        // Known: ring texels with enough skin round them. Unknown: the rest of the pasted zone off the inner islands.
        var unknown = new float[n * n];
        var valid = new float[n * n];
        var offset = new[] { new float[n * n], new float[n * n], new float[n * n] };
        for (var i = 0; i < unknown.Length; i++)
        {
            var known = reference[i] && share[i] >= ToneFeatureKeep.MinLocalWeight;
            var zone = alpha[i] > 0f && masks.Inner[i] <= 0.5f;
            if (known)
            {
                valid[i] = 1f;
                for (var c = 0; c < 3; c++)
                    offset[c][i] = smooth[c][i];
            }
            else if (zone)
            {
                valid[i] = 1f;
                unknown[i] = 1f;
            }
        }
        var fill = HarmonicFill.Create(unknown, n, n, valid);
        for (var c = 0; c < 3; c++)
            fill.FillPlane(offset[c], offset[c]);

        // The inner islands meet the ring along its inner border (round the vulva opening): they take the
        // mean offset there, one value per channel, so their own colour isn't bent.
        var hole = Hole(masks);
        var distance = DistanceTransform.Compute(hole, n, n).Distance;
        var border = options.InnerBorder * s;
        double[] sum = new double[3];
        long count = 0;
        for (var i = 0; i < hole.Length; i++)
        {
            if (masks.Ring[i] > 0.5f && valid[i] > 0f && distance[i] <= border)
            {
                for (var c = 0; c < 3; c++)
                    sum[c] += offset[c][i];
                count++;
            }
        }
        for (var i = 0; i < hole.Length; i++)
        {
            if (masks.Inner[i] > 0.5f)
            {
                for (var c = 0; c < 3; c++)
                    offset[c][i] = count == 0 ? 0f : (float)(sum[c] / count);
            }
        }
        return offset;
    }

    /// <summary>The vulva opening: the mesh hole the ring encloses (gutter inside the ring).</summary>
    private static bool[] Hole(GenitalMaskSet masks)
    {
        var n = masks.Resolution;
        var ringFilled = Morphology.FillHoles(masks.Ring, n, n);
        var hole = new bool[n * n];
        for (var i = 0; i < hole.Length; i++)
            hole[i] = ringFilled[i] > 0.5f && masks.Graft[i] <= 0.5f;
        return hole;
    }

    /// <summary>
    /// Per texel, the distance to the graft's outer border: to the nearest texel that is neither graft nor
    /// the vulva opening. On the mesh that border is where the graft is welded to the body.
    /// </summary>
    private static float[] SeamDistance(GenitalMaskSet masks)
    {
        var hole = Hole(masks);
        var outside = new bool[hole.Length];
        for (var i = 0; i < outside.Length; i++)
            outside[i] = masks.Graft[i] <= 0.5f && masks.Inner[i] <= 0.5f && !hole[i];
        return DistanceTransform.Compute(outside, masks.Resolution, masks.Resolution).Distance;
    }

    private static GenitalToneReport Measure(PlanarImage torso, PlanarImage donor, GenitalMaskSet masks, float[] skin,
        ToneStats torsoStats, ToneStats donorStats, ToneTransform full, float[][] toned, float[][]? local, double threshold, double soft, float[] alpha, float[] mucosa, long gaps, long gapsOutside, float[] seam, PlanarImage result,
        TorsoPaint? paint)
    {
        var n = masks.Resolution;
        // The toned donor's ring skin (the global transfer, as the statistics were fitted), measured the way
        // the statistics were (same grid, outlier cut, trimmed mean).
        var sampler = new ToneSampler();
        var gridStep = sampler.StepFor((long)n * n);
        var tl = new List<float>();
        var ta = new List<float>();
        var tb = new List<float>();
        for (var y = 0; y < n; y += gridStep)
        {
            for (var x = 0; x < n; x += gridStep)
            {
                var i = y * n + x;
                if (!(skin[i] > 0.5f))
                    continue;
                tl.Add(toned[0][i]);
                ta.Add(toned[1][i]);
                tb.Add(toned[2][i]);
            }
        }
        var tonedStats = ToneSampler.Compute([.. tl], [.. ta], [.. tb]);

        // The graft edge: the opening zone's feather on the ring, where the paste meets the torso.
        double[] torsoSum = new double[3], donorSum = new double[3], tonedSum = new double[3];
        long edge = 0, mucosaCount = 0, skinCount = 0;
        for (var i = 0; i < n * n; i++)
        {
            if (alpha[i] > 0f)
            {
                if (mucosa[i] >= 0.5f)
                    mucosaCount++;
                else
                    skinCount++;
            }
            var o = masks.Opening[i];
            // Not where the torso is placeholder paint: the paste replaces it there, with nothing to meet.
            if (!(o > 0f && o < 1f) || masks.Ring[i] <= 0.5f || masks.Inner[i] > 0.5f || paint is not null && (paint.Placeholder[i] || paint.Replaced[i]))
                continue;
            edge++;
            Add(torsoSum, ColorSpace.SrgbToLab(torso[0][i], torso[1][i], torso[2][i]));
            Add(donorSum, ColorSpace.SrgbToLab(donor[0][i], donor[1][i], donor[2][i]));
            Add(tonedSum, Final(toned, local, i));
        }
        // The outer seam inside the zone: pasted ring texels next to the graft's outer border, where the
        // paste meets the body on the mesh (the anus patch's outline, the vulva's lower sides).
        double[] seamTorso = new double[3], seamDonor = new double[3], seamToned = new double[3];
        long seamCount = 0;
        var seamWidth = Math.Max(1.5f, 3f * n / GenitalMaskBuilder.ReferenceResolution);
        double medianL = torsoStats.Median[0], limitL = ToneStatisticsOptions.DefaultOutlierSigma * torsoStats.Spread[0];
        double meanC = torsoStats.MeanChroma, limitC = ToneStatisticsOptions.DefaultOutlierSigma * torsoStats.ChromaSpread;
        for (var i = 0; i < n * n; i++)
        {
            if (!(alpha[i] > 0f) || masks.Ring[i] <= 0.5f || masks.Inner[i] > 0.5f || seam[i] > seamWidth)
                continue;
            // Only where the torso is skin: a torso in VaM's own layout has gutter there, with nothing to meet.
            var t = ColorSpace.SrgbToLab(torso[0][i], torso[1][i], torso[2][i]);
            if (Math.Abs(t.L - medianL) > limitL || Math.Abs(Math.Sqrt(t.A * t.A + t.B * t.B) - meanC) > limitC)
                continue;
            seamCount++;
            Add(seamTorso, t);
            Add(seamDonor, ColorSpace.SrgbToLab(donor[0][i], donor[1][i], donor[2][i]));
            Add(seamToned, ColorSpace.SrgbToLab(result[0][i], result[1][i], result[2][i]));
        }
        double seamBefore = double.NaN, seamAfter = double.NaN;
        if (seamCount > 0)
        {
            var tm = Mean(seamTorso, seamCount);
            seamBefore = ColorSpace.DeltaE76(Mean(seamDonor, seamCount), tm);
            seamAfter = ColorSpace.DeltaE76(Mean(seamToned, seamCount), tm);
        }

        double edgeBefore = double.NaN, edgeAfter = double.NaN;
        if (edge > 0)
        {
            var tm = Mean(torsoSum, edge);
            edgeBefore = ColorSpace.DeltaE76(Mean(donorSum, edge), tm);
            edgeAfter = ColorSpace.DeltaE76(Mean(tonedSum, edge), tm);
        }
        return new GenitalToneReport
        {
            TorsoSkin = (double[])torsoStats.Mean.Clone(),
            DonorSkin = (double[])donorStats.Mean.Clone(),
            TonedSkin = (double[])tonedStats.Mean.Clone(),
            EdgeDeltaEBefore = edgeBefore,
            EdgeDeltaE = edgeAfter,
            EdgeTexels = edge,
            SeamDeltaEBefore = seamBefore,
            SeamDeltaE = seamAfter,
            SeamTexels = seamCount,
            MucosaThreshold = threshold,
            MucosaTexels = mucosaCount,
            SkinTexels = skinCount,
            LScale = full.Matrix[0],
            ChromaRatio = full.Chroma?.Ratio ?? 1,
            HueShift = full.Chroma?.HueShift ?? 0,
            GapTexels = gaps,
            GapTexelsOutside = gapsOutside,
            PlaceholderTexels = paint?.PlaceholderTexels ?? 0,
            ReplacedIslands = paint?.ReplacedIslands ?? 0,
        };
    }

    private static void Add(double[] sum, Lab v)
    {
        sum[0] += v.L;
        sum[1] += v.A;
        sum[2] += v.B;
    }

    private static Lab Mean(double[] sum, long count) => new(sum[0] / count, sum[1] / count, sum[2] / count);

    private static ToneStats Stats(PlanarImage image, float[] mask, string what)
    {
        var sampler = new ToneSampler();
        sampler.Add(image, mask);
        try
        {
            return sampler.Compute();
        }
        catch (InvalidOperationException e)
        {
            throw new ArgumentException($"The {what}'s ring skin can't be measured: {e.Message}", e);
        }
    }

    private static PlanarImage Rgb(PlanarImage image) =>
        image.Channels == 3 ? image : PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[1], image[2]);

    private static int ColourPlanes(PlanarImage image) => image.Channels switch
    {
        1 or 2 => 1,
        _ => 3,
    };

    private static void CheckMap(PlanarImage image, int n, string what)
    {
        if (image.Width != n || image.Height != n)
            throw new ArgumentException($"The {what} is {image.Width}x{image.Height}; the genitals tile is {n}x{n}.");
    }
}
