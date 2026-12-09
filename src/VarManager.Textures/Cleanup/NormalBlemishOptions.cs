namespace VarManager.Textures.Cleanup;

/// <summary>
/// Parameters of normal-map blemish detection (docs/phase2/SPEC.md 8.3). Pixel values are for a
/// 4096 px tile and scale with the tile (SPEC 3): lengths by s, areas by s². Every value comes
/// from job.json (with the prefix <c>normal</c>, see <see cref="BlemishDetectJob"/>) and is
/// checked by <see cref="Validate"/>.
/// </summary>
public sealed class NormalBlemishOptions
{
    /// <summary>
    /// A blob counts when its curvature stands out from the tile's curvature noise at the same
    /// scale by more than this many robust standard deviations (1.4826 × MAD). SPEC 8.3 says 4; on real
    /// normal maps 4 is the tail of pore texture (750 to 1,000 per 4096 tile), so the default is 8.
    /// </summary>
    public float Threshold { get; init; } = 8f;

    /// <summary>The smallest smoothing scale σ, px at 4096 (as the diffuse detection).</summary>
    public float MinScalePx { get; init; } = 2f;

    /// <summary>The largest σ, px at 4096. Scales step by √2.</summary>
    public float MaxScalePx { get; init; } = 12f;

    /// <summary>The smallest footprint, px² at 4096.</summary>
    public float MinAreaPx { get; init; } = 4f;

    /// <summary>The largest footprint, px² at 4096.</summary>
    public float MaxAreaPx { get; init; } = 1500f;

    /// <summary>Roundness 4πA/P² a footprint must exceed: creases and folds fall below it.</summary>
    public float MinCircularity { get; init; } = 0.4f;

    /// <summary>A blob is looked at when its response reaches this share of <see cref="Threshold"/>; the peak must still exceed the threshold.</summary>
    public float SeedFactor { get; init; } = 0.75f;

    /// <summary>
    /// Local texture gate: the peak must also exceed this many times the robust spread of the
    /// response in the ring around the footprint. 0 turns it off. A bump among pores that are as
    /// strong is texture.
    /// </summary>
    public float MinRingContrast { get; init; } = 3f;

    /// <summary>The ring around a blob must be at least this share valid skin.</summary>
    public float MinRingCoverage { get; init; } = 0.4f;

    /// <summary>Isolation: at most this share of the ring may itself reach half the peak with the same sign. 1 turns it off.</summary>
    public float MaxRingShare { get; init; } = 0.15f;

    /// <summary>Crowding radius, px at 4096.</summary>
    public float CrowdRadiusPx { get; init; } = 64f;

    /// <summary>A candidate with this many others within <see cref="CrowdRadiusPx"/> is dropped unless it stands out (<see cref="CrowdRatio"/>). 0 turns crowding off.</summary>
    public int CrowdCount { get; init; } = 4;

    /// <summary>A crowded candidate is kept when its score is at least this many times its neighbours' median.</summary>
    public float CrowdRatio { get; init; } = 1.5f;

    /// <summary>
    /// The noise floor: the robust spread of the curvature at a scale is taken as at least this
    /// value divided by σ² (σ in px at the tile). It stops a flat or nearly flat normal map (no
    /// pores, only 8-bit steps) from turning rounding into candidates. The default is about the
    /// curvature of one 8-bit step in the green or red channel over one texel.
    /// </summary>
    public float MinNoise { get; init; } = 0.008f;

    /// <summary>
    /// The local noise window, px at 4096 (at least 4σ of the scale): the response is κ divided by
    /// the larger of the tile's noise and the local noise, 1.2533 × the masked mean |κ| in a
    /// Gaussian window of this σ. Pore fields (cheeks, nose) are far busier than the rest of a
    /// tile; measured against the whole tile every strong pore there is a blob. 0 uses the tile's
    /// noise only, as SPEC 8.3 is written.
    /// </summary>
    public float LocalNoiseSigmaPx { get; init; } = 32f;

    /// <summary>A diffuse and a normal candidate are the same blemish when their centres are within this many px at 4096, or their footprints overlap.</summary>
    public float CrossRadiusPx { get; init; } = 4f;

    public static NormalBlemishOptions Default { get; } = new();

    /// <summary>The σ of each scale for a tile of <paramref name="resolution"/> px, smallest first (√2 steps).</summary>
    public float[] Scales(int resolution)
    {
        var s = resolution / (float)BlemishOptions.ReferenceResolution;
        var list = new List<float>();
        for (var sigma = MinScalePx; sigma <= MaxScalePx * 1.0001f; sigma *= MathF.Sqrt(2f))
            list.Add(sigma * s);
        if (list.Count == 0)
            list.Add(MinScalePx * s);
        return [.. list];
    }

    /// <summary>Throws <see cref="ArgumentException"/> naming the first bad value (the job-file name).</summary>
    public void Validate()
    {
        Check(Threshold, "normalThreshold", 0, 100, lowOpen: true);
        Check(MinScalePx, "normalMinScalePx", 0.5f, 64, lowOpen: false);
        Check(MaxScalePx, "normalMaxScalePx", 0.5f, 64, lowOpen: false);
        if (MaxScalePx < MinScalePx)
            throw new ArgumentException($"normalMaxScalePx ({MaxScalePx}) must be at least normalMinScalePx ({MinScalePx}).");
        Check(MinAreaPx, "normalMinAreaPx", 1, 100000, lowOpen: false);
        Check(MaxAreaPx, "normalMaxAreaPx", 1, 100000, lowOpen: false);
        if (MaxAreaPx < MinAreaPx)
            throw new ArgumentException($"normalMaxAreaPx ({MaxAreaPx}) must be at least normalMinAreaPx ({MinAreaPx}).");
        Check(MinCircularity, "normalMinCircularity", 0, 1, lowOpen: false);
        Check(SeedFactor, "normalSeedFactor", 0.1f, 2, lowOpen: false);
        Check(MinRingContrast, "normalMinRingContrast", 0, 20, lowOpen: false);
        Check(MinRingCoverage, "normalMinRingCoverage", 0, 1, lowOpen: false);
        Check(MaxRingShare, "normalMaxRingShare", 0, 1, lowOpen: false);
        Check(CrowdRadiusPx, "normalCrowdRadiusPx", 1, 1024, lowOpen: false);
        Check(CrowdRatio, "normalCrowdRatio", 1, 100, lowOpen: false);
        if (CrowdCount is < 0 or > 1000)
            throw new ArgumentException($"normalCrowdCount is {CrowdCount}; it must be 0 to 1000.");
        Check(MinNoise, "normalMinNoise", 0, 10, lowOpen: false);
        Check(LocalNoiseSigmaPx, "normalLocalNoiseSigmaPx", 0, 512, lowOpen: false);
        Check(CrossRadiusPx, "crossRadiusPx", 0, 256, lowOpen: false);
    }

    private static void Check(float value, string name, float low, float high, bool lowOpen)
    {
        var ok = float.IsFinite(value) && (lowOpen ? value > low : value >= low) && value <= high;
        if (!ok)
            throw new ArgumentException($"{name} is {value}; it must be a number {(lowOpen ? "above" : "from")} {low} up to {high}.");
    }
}
