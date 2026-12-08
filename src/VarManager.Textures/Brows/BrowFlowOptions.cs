namespace VarManager.Textures.Brows;

/// <summary>
/// Parameters of the brow flow field (docs/phase2/SPEC.md 9.3). Angles are in degrees from the
/// spine tangent (which points from the head to the tail), positive toward the spine's "up" side
/// (up on the body), so they mean the same on every UV layout, mirrored or not. Pixel values are
/// for a 4096 px tile and scale with the tile (SPEC 3); distances on the mesh are in mm. Every
/// value comes from job.json and is checked by <see cref="Validate"/>.
/// </summary>
public sealed class BrowFlowOptions
{
    /// <summary>The head zone ends at this t (SPEC: t &lt; 0.15).</summary>
    public float HeadEnd { get; init; } = 0.15f;

    /// <summary>The tail zone starts at this t (SPEC: t &gt; 0.8).</summary>
    public float TailStart { get; init; } = 0.8f;

    /// <summary>Width in t of the smooth hand-over between zones, centered on each zone boundary.</summary>
    public float ZoneBlend { get; init; } = 0.1f;

    /// <summary>Head angle at the medial end, t = 0: nearly straight up.</summary>
    public float HeadAngleMedial { get; init; } = 85f;

    /// <summary>Head angle where the head zone ends: up and more lateral.</summary>
    public float HeadAngleEnd { get; init; } = 60f;

    /// <summary>Body, below the spine: up and out.</summary>
    public float BodyAngleBelow { get; init; } = 25f;

    /// <summary>Body, above the spine: down and out. With <see cref="BodyAngleBelow"/> the hairs converge on the spine (herringbone).</summary>
    public float BodyAngleAbove { get; init; } = -20f;

    /// <summary>Tail angle where the tail zone starts.</summary>
    public float TailAngleStart { get; init; } = -5f;

    /// <summary>Tail angle at the lateral end, t = 1.</summary>
    public float TailAngleEnd { get; init; } = -10f;

    /// <summary>
    /// Half width (mm on the mesh) of the smooth switch between the "below" and "above" body angles
    /// across the spine. 0 is a hard switch.
    /// </summary>
    public float SpineBlendMm { get; init; } = 0.5f;

    /// <summary>The field is defined up to this distance (mm on the mesh) outside the brow mask, where strands end.</summary>
    public float ReachMm { get; init; } = 6f;

    /// <summary>High-pass σ for the L detail the structure tensor reads, px at 4096: takes out the brow's own broad edge.</summary>
    public float DetailSigmaPx { get; init; } = 4f;

    /// <summary>Structure tensor gradient σ, px at 4096 (SPEC: 1.5).</summary>
    public float GradientSigmaPx { get; init; } = 1.5f;

    /// <summary>Structure tensor integration σ, px at 4096 (SPEC: 4).</summary>
    public float IntegrationSigmaPx { get; init; } = 4f;

    /// <summary>Coherence where the measured direction starts to count (SPEC: 0.3).</summary>
    public float CoherenceLow { get; init; } = 0.3f;

    /// <summary>Coherence span over which the measured weight rises from 0 to 1 (SPEC: 0.4).</summary>
    public float CoherenceRange { get; init; } = 0.4f;

    /// <summary>
    /// Strand contrast, relative to the surrounding skin's, below which the measured direction
    /// doesn't count (deviation from SPEC 9.3, seen on the samples): a soft, airbrushed brow has
    /// faint streaks along its length that are coherent but are not strands. Contrast is the RMS
    /// gradient of the high-passed L over the median of the skin ring between the measured feather
    /// and the reach, so 1 means "as busy as the skin". Both this and <see cref="ContrastRange"/> at
    /// 0 turn the gate off.
    /// </summary>
    public float ContrastLow { get; init; } = 3f;

    /// <summary>Relative contrast span over which the measured direction rises from not counting to counting fully.</summary>
    public float ContrastRange { get; init; } = 1.5f;

    /// <summary>
    /// The skin contrast used as the reference is at least this (CIELAB L per texel at 4096 px), so a
    /// perfectly smooth or blurred skin doesn't make every faint streak count as a strand.
    /// </summary>
    public float SkinContrastFloor { get; init; } = 0.1f;

    /// <summary>
    /// The measured direction fades out over this many degrees before it is perpendicular to the
    /// template (linearly in cos δ), where its sign is a coin toss. 0 turns the fade off.
    /// </summary>
    public float PerpendicularFade { get; init; } = 30f;
    /// <summary>The fidelity slider: 0 is the template only, 1 trusts the painted strands fully (SPEC default 1).</summary>
    public float Fidelity { get; init; } = 1f;

    /// <summary>
    /// The measured direction counts fully inside the brow mask and fades to nothing over this many
    /// px (at 4096) outside it, so forehead wrinkles and lid creases next to the brow don't steer the
    /// hairs. 0 measures inside the mask only.
    /// </summary>
    public float MeasuredFeatherPx { get; init; } = 8f;

    public static BrowFlowOptions Default { get; } = new();

    /// <summary>Throws <see cref="ArgumentException"/> naming the first bad value (NaN, infinite or out of range).</summary>
    public void Validate()
    {
        Check(HeadEnd, "headEnd", 0, 1, lowOpen: false);
        Check(TailStart, "tailStart", 0, 1, lowOpen: false);
        if (TailStart < HeadEnd)
            throw new ArgumentException($"tailStart ({TailStart}) must be at least headEnd ({HeadEnd}).");
        Check(ZoneBlend, "zoneBlend", 0, 0.5f, lowOpen: false);
        Check(HeadAngleMedial, "headAngleMedial", -90, 90, lowOpen: false);
        Check(HeadAngleEnd, "headAngleEnd", -90, 90, lowOpen: false);
        Check(BodyAngleBelow, "bodyAngleBelow", -90, 90, lowOpen: false);
        Check(BodyAngleAbove, "bodyAngleAbove", -90, 90, lowOpen: false);
        Check(TailAngleStart, "tailAngleStart", -90, 90, lowOpen: false);
        Check(TailAngleEnd, "tailAngleEnd", -90, 90, lowOpen: false);
        Check(SpineBlendMm, "spineBlendMm", 0, 20, lowOpen: false);
        Check(ReachMm, "reachMm", 0, 30, lowOpen: false);
        Check(DetailSigmaPx, "detailSigmaPx", 0, 64, lowOpen: false);
        Check(GradientSigmaPx, "gradientSigmaPx", 0, 32, lowOpen: false);
        Check(IntegrationSigmaPx, "integrationSigmaPx", 0, 64, lowOpen: true);
        Check(CoherenceLow, "coherenceLow", 0, 1, lowOpen: false, highOpen: true);
        Check(CoherenceRange, "coherenceRange", 0, 1, lowOpen: true);
        Check(ContrastLow, "contrastLow", 0, 100, lowOpen: false);
        Check(ContrastRange, "contrastRange", 0, 100, lowOpen: false);
        Check(SkinContrastFloor, "skinContrastFloor", 0, 100, lowOpen: true);
        Check(PerpendicularFade, "perpendicularFade", 0, 90, lowOpen: false);
        Check(Fidelity, "fidelity", 0, 1, lowOpen: false);
        Check(MeasuredFeatherPx, "measuredFeatherPx", 0, 128, lowOpen: false);
    }

    private static void Check(float value, string name, float low, float high, bool lowOpen, bool highOpen = false)
    {
        var ok = float.IsFinite(value)
            && (lowOpen ? value > low : value >= low)
            && (highOpen ? value < high : value <= high);
        if (!ok)
        {
            throw new ArgumentException(
                $"{name} is {value}; it must be a number {(lowOpen ? "above" : "from")} {low} {(highOpen ? "and below" : "up to")} {high}.");
        }
    }
}
