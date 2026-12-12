namespace VarManager.Textures.Cleanup;

/// <summary>
/// Parameters of pubic hair detection (docs/phase2/SPEC.md 8.4). Lengths are px at a 4096 tile and
/// scale with the tile (SPEC 3): lengths by s, areas by s². Every value comes from job.json and is
/// checked by <see cref="Validate"/>.
/// </summary>
public sealed class PubicHairOptions
{
    /// <summary>The tile width the pixel parameters are given for (SPEC 3).</summary>
    public const int ReferenceResolution = 4096;

    /// <summary>
    /// The slider: a texel is hair when its score (0..1) reaches this. Lower finds fainter hair
    /// (stubble) and more skin texture with it; higher keeps only dense, dark hair.
    /// </summary>
    public float Threshold { get; init; } = 0.4f;

    /// <summary>σ of the masked local skin base L* is measured against, px at 4096 (SPEC 8.4: 24).</summary>
    public float BaseSigmaPx { get; init; } = 24f;

    /// <summary>
    /// Passes of the skin base. Each pass after the first leaves out the texels the previous one
    /// found dark (raw darkness above <see cref="BaseKeep"/>), so hair doesn't darken its own base.
    /// </summary>
    public int BaseIterations { get; init; } = 3;

    /// <summary>Texels darker than this raw darkness (0..1) are left out of the next base pass.</summary>
    public float BaseKeep { get; init; } = 0.15f;

    /// <summary>Raw darkness is clamp((L_base − L) / deltaLRef, 0, 1), in L*.</summary>
    public float DeltaLRef { get; init; } = 12f;

    /// <summary>
    /// σ of the window every feature is averaged over, px at 4096. Wide enough that sparse strands
    /// with skin between them read as one hair area.
    /// </summary>
    public float WindowSigmaPx { get; init; } = 10f;

    /// <summary>The window mean of raw darkness that counts as fully dark (darkness feature 1).</summary>
    public float DarkRef { get; init; } = 0.25f;

    /// <summary>σ of the fine base the strand detail is taken against (detail = blur − L), px at 4096.</summary>
    public float DetailSigmaPx { get; init; } = 3f;

    /// <summary>
    /// Only detail darker than this many robust spreads of the skin's own detail counts as energy,
    /// so pores and skin lines (a few L*) add nothing and strands (tens of L*) do.
    /// </summary>
    public float NoiseFactor { get; init; } = 4f;

    /// <summary>The RMS of the dark detail beyond the noise floor that counts as fully busy (energy feature 1), in L*.</summary>
    public float EnergyRef { get; init; } = 1.5f;

    /// <summary>
    /// Strand share gate, low end: the RMS of fine dark detail (blur − L, in L*) over the window,
    /// divided by the window mean of L_base − L plus 1 L*. Hair is dark because of its strands,
    /// so the share is high (0.4 and up on painted hair, dense or sparse); a smooth dark patch
    /// (painted genitals, a shadow, a birthmark) is dark at the base's scale only (about 0.1). At or
    /// below this the score is 0; set both ends to 0 to turn the gate off.
    /// </summary>
    public float StrandShareLow { get; init; } = 0.15f;

    /// <summary>Strand share gate, high end: at or above this the score is kept whole.</summary>
    public float StrandShareHigh { get; init; } = 0.35f;

    /// <summary>σ of the gradient for the structure tensor, px at 4096.</summary>
    public float GradientSigmaPx { get; init; } = 1f;

    /// <summary>Coherence at or below this scores 0 (pores and noise sit about here).</summary>
    public float CoherenceLow { get; init; } = 0.2f;

    /// <summary>Coherence at or above this scores 1.</summary>
    public float CoherenceHigh { get; init; } = 0.6f;

    /// <summary>Weight of darkness in the score (a weighted geometric mean of the features).</summary>
    public float DarkWeight { get; init; } = 1f;

    /// <summary>Weight of high-frequency energy in the score.</summary>
    public float EnergyWeight { get; init; } = 2f;

    /// <summary>Weight of orientation coherence in the score.</summary>
    public float CoherenceWeight { get; init; } = 0.5f;

    /// <summary>
    /// How far the normal map's score can raise the diffuse score (0 = not at all, 1 = fully). The
    /// normal map never lowers it: many skins paint hair on the diffuse only.
    /// </summary>
    public float NormalWeight { get; init; } = 0.5f;

    /// <summary>Slope-detail energy this many times the skin's median (plus 1) counts as fully busy.</summary>
    public float NormalEnergyRange { get; init; } = 2f;

    /// <summary>Closing radius of the thresholded mask, px at 4096 (SPEC 8.4: 3).</summary>
    public float CloseRadiusPx { get; init; } = 3f;

    /// <summary>Dilation radius of the closed mask, px at 4096 (SPEC 8.4: 3).</summary>
    public float DilateRadiusPx { get; init; } = 3f;

    /// <summary>Connected regions smaller than this (summed over the tiles a region spans) are dropped, px² at 4096.</summary>
    public float MinAreaPx { get => _minAreaPx; init => _minAreaPx = value; }

    private float _minAreaPx = 2000f;

    /// <summary>
    /// Across a seam the mask continues into texels whose score reaches this share of
    /// <see cref="Threshold"/> (hysteresis): the window is cut at an island's edge, so the score dips there.
    /// </summary>
    public float SeamFactor { get; init; } = 0.5f;

    public static PubicHairOptions Default { get; } = new();

    /// <summary>
    /// The genitals tile (T7-8): the skin's noise is taken from the calmest parts of the search (there is no
    /// skin outside it), and levels of fine detail follow <see cref="DetailFade"/> on maps below 4096.
    /// Off on the other tiles, whose results stay as they were.
    /// </summary>
    internal bool OnGenitals { get; private set; }

    /// <summary>These options for the genitals tile, with another least region area (px² at 4096) when one is given.</summary>
    internal PubicHairOptions ForGenitals(float? minAreaPx)
    {
        var copy = (PubicHairOptions)MemberwiseClone();
        copy._minAreaPx = minAreaPx ?? _minAreaPx;
        copy.OnGenitals = true;
        return copy;
    }

    /// <summary>
    /// How much of the fine detail's contrast (strands, pores) is left on a map scaled down to
    /// <paramref name="s"/> × 4096: a strand is 2 to 4 px wide at 4096, so a smaller map averages it with the
    /// skin beside it. Measured on eight skins: 0.75 to 0.79 at 2048 and 0.40 to 0.45 at 1024; 1 from 4096 up.
    /// </summary>
    internal static float DetailFade(float s)
    {
        const float c = 0.58f;
        return s >= 1f ? 1f : s / MathF.Sqrt(s * s + c * c) * MathF.Sqrt(1f + c * c);
    }

    /// <summary>Throws <see cref="ArgumentException"/> naming the first bad value (NaN, infinite or out of range).</summary>
    public void Validate()
    {
        Check(Threshold, "threshold", 0, 1, lowOpen: true);
        Check(BaseSigmaPx, "baseSigmaPx", 1, 512, lowOpen: false);
        if (BaseIterations is < 1 or > 10)
            throw new ArgumentException($"baseIterations is {BaseIterations}; it must be 1 to 10.");
        Check(BaseKeep, "baseKeep", 0, 1, lowOpen: true);
        Check(DeltaLRef, "deltaLRef", 0, 100, lowOpen: true);
        Check(WindowSigmaPx, "windowSigmaPx", 1, 256, lowOpen: false);
        Check(DarkRef, "darkRef", 0, 1, lowOpen: true);
        Check(DetailSigmaPx, "detailSigmaPx", 0.5f, 64, lowOpen: false);
        Check(NoiseFactor, "noiseFactor", 0, 50, lowOpen: false);
        Check(EnergyRef, "energyRef", 0, 100, lowOpen: true);
        Check(StrandShareLow, "strandShareLow", 0, 5, lowOpen: false);
        Check(StrandShareHigh, "strandShareHigh", 0, 5, lowOpen: false);
        if (StrandShareHigh <= StrandShareLow && !(StrandShareLow == 0 && StrandShareHigh == 0))
            throw new ArgumentException($"strandShareHigh ({StrandShareHigh}) must be above strandShareLow ({StrandShareLow}), or both 0 to turn the gate off.");
        Check(GradientSigmaPx, "gradientSigmaPx", 0.5f, 16, lowOpen: false);
        Check(CoherenceLow, "coherenceLow", 0, 1, lowOpen: false);
        Check(CoherenceHigh, "coherenceHigh", 0, 1, lowOpen: false);
        if (CoherenceHigh <= CoherenceLow)
            throw new ArgumentException($"coherenceHigh ({CoherenceHigh}) must be above coherenceLow ({CoherenceLow}).");
        Check(DarkWeight, "darkWeight", 0, 10, lowOpen: false);
        Check(EnergyWeight, "energyWeight", 0, 10, lowOpen: false);
        Check(CoherenceWeight, "coherenceWeight", 0, 10, lowOpen: false);
        if (DarkWeight + EnergyWeight + CoherenceWeight <= 0)
            throw new ArgumentException("darkWeight, energyWeight and coherenceWeight can't all be 0.");
        Check(NormalWeight, "normalWeight", 0, 1, lowOpen: false);
        Check(NormalEnergyRange, "normalEnergyRange", 0, 100, lowOpen: true);
        Check(CloseRadiusPx, "closeRadiusPx", 0, 64, lowOpen: false);
        Check(DilateRadiusPx, "dilateRadiusPx", 0, 64, lowOpen: false);
        Check(MinAreaPx, "minAreaPx", 0, 1e7f, lowOpen: false);
        Check(SeamFactor, "seamFactor", 0, 1, lowOpen: true);
    }

    private static void Check(float value, string name, float low, float high, bool lowOpen)
    {
        var ok = float.IsFinite(value) && (lowOpen ? value > low : value >= low) && value <= high;
        if (!ok)
            throw new ArgumentException($"{name} is {value}; it must be a number {(lowOpen ? "above" : "from")} {low} up to {high}.");
    }
}
