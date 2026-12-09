namespace VarManager.Textures.Cleanup;

/// <summary>
/// Parameters of diffuse blemish detection (docs/phase2/SPEC.md 8.2). Pixel values are for a
/// 4096 px tile and scale with the tile (SPEC 3): lengths by s, areas by s². Every value comes
/// from job.json and is checked by <see cref="Validate"/>.
/// </summary>
public sealed class BlemishOptions
{
    /// <summary>The tile width the pixel parameters are given for (SPEC 3).</summary>
    public const int ReferenceResolution = 4096;

    /// <summary>A blob counts when it is darker than its surroundings by more than this (CIELAB L*).</summary>
    public float DeltaL { get; init; } = 4f;

    /// <summary>… or redder than its surroundings by more than this (CIELAB a*).</summary>
    public float DeltaA { get; init; } = 4f;

    /// <summary>The smallest Difference-of-Gaussians scale (inner σ), in px at 4096.</summary>
    public float MinScalePx { get; init; } = 2f;

    /// <summary>The largest inner σ, in px at 4096. Scales step by √2 from <see cref="MinScalePx"/>.</summary>
    public float MaxScalePx { get; init; } = 12f;

    /// <summary>The smallest blob area, px² at 4096.</summary>
    public float MinAreaPx { get; init; } = 4f;

    /// <summary>The largest blob area, px² at 4096.</summary>
    public float MaxAreaPx { get; init; } = 1500f;

    /// <summary>Roundness 4πA/P² a blob must exceed: lines (creases, seams, hair) fall below it.</summary>
    public float MinCircularity { get; init; } = 0.4f;

    /// <summary>
    /// A blob is looked at when its scale-normalized DoG response reaches this share of
    /// <see cref="DeltaL"/> (or <see cref="DeltaA"/>). Below 1 so that blobs whose DoG estimate
    /// undershoots are still measured; the measured contrast decides.
    /// </summary>
    public float SeedFactor { get; init; } = 0.75f;

    /// <summary>
    /// Local texture gate: the measured contrast must also exceed this many times the robust
    /// spread (1.4826 × median absolute deviation) of the same channel in the ring around the
    /// blob. 0 turns it off. A blob that stands out by 4 L* on smooth skin is a blemish; the same
    /// 4 L* among pores and fine hair that vary by as much is texture.
    /// </summary>
    public float MinRingContrast { get; init; } = 3f;

    /// <summary>
    /// The ring around a blob must be at least this share valid skin (inside an island and not
    /// excluded); a blob pressed against an exclusion or an island edge can't be measured fairly.
    /// </summary>
    public float MinRingCoverage { get; init; } = 0.4f;

    /// <summary>
    /// Isolation: at most this share of the ring may itself be at least half as dark (or red) as
    /// the blob. A blob is a spot on skin; a piece of a crease, a streak or a cluster of pores
    /// continues into its ring. 1 turns it off.
    /// </summary>
    public float MaxRingShare { get; init; } = 0.15f;

    /// <summary>
    /// Crowding: the radius (px at 4096) in which other candidates are counted. A spot among many
    /// like it (a freckle field, follicles on a leg) is skin texture, not a blemish.
    /// </summary>
    public float CrowdRadiusPx { get; init; } = 64f;

    /// <summary>
    /// A candidate with at least this many other candidates within <see cref="CrowdRadiusPx"/> is
    /// dropped unless it stands out from them (<see cref="CrowdRatio"/>). 0 turns crowding off.
    /// </summary>
    public int CrowdCount { get; init; } = 4;

    /// <summary>A crowded candidate is kept when its score is at least this many times its neighbours' median score.</summary>
    public float CrowdRatio { get; init; } = 1.5f;

    public static BlemishOptions Default { get; } = new();

    /// <summary>The inner σ of each scale for a tile of <paramref name="resolution"/> px, smallest first (√2 steps).</summary>
    public float[] Scales(int resolution)
    {
        var s = resolution / (float)ReferenceResolution;
        var list = new List<float>();
        for (var sigma = MinScalePx; sigma <= MaxScalePx * 1.0001f; sigma *= MathF.Sqrt(2f))
            list.Add(sigma * s);
        if (list.Count == 0)
            list.Add(MinScalePx * s);
        return [.. list];
    }

    /// <summary>Throws <see cref="ArgumentException"/> naming the first bad value (NaN, infinite or out of range).</summary>
    public void Validate()
    {
        Check(DeltaL, "deltaL", 0, 100, lowOpen: true);
        Check(DeltaA, "deltaA", 0, 100, lowOpen: true);
        Check(MinScalePx, "minScalePx", 0.5f, 64, lowOpen: false);
        Check(MaxScalePx, "maxScalePx", 0.5f, 64, lowOpen: false);
        if (MaxScalePx < MinScalePx)
            throw new ArgumentException($"maxScalePx ({MaxScalePx}) must be at least minScalePx ({MinScalePx}).");
        Check(MinAreaPx, "minAreaPx", 1, 100000, lowOpen: false);
        Check(MaxAreaPx, "maxAreaPx", 1, 100000, lowOpen: false);
        if (MaxAreaPx < MinAreaPx)
            throw new ArgumentException($"maxAreaPx ({MaxAreaPx}) must be at least minAreaPx ({MinAreaPx}).");
        Check(MinCircularity, "minCircularity", 0, 1, lowOpen: false);
        Check(SeedFactor, "seedFactor", 0.1f, 2, lowOpen: false);
        Check(MinRingContrast, "minRingContrast", 0, 20, lowOpen: false);
        Check(MinRingCoverage, "minRingCoverage", 0, 1, lowOpen: false);
        Check(MaxRingShare, "maxRingShare", 0, 1, lowOpen: false);
        Check(CrowdRadiusPx, "crowdRadiusPx", 1, 1024, lowOpen: false);
        Check(CrowdRatio, "crowdRatio", 1, 100, lowOpen: false);
        if (CrowdCount is < 0 or > 1000)
            throw new ArgumentException($"crowdCount is {CrowdCount}; it must be 0 to 1000.");
    }

    private static void Check(float value, string name, float low, float high, bool lowOpen)
    {
        var ok = float.IsFinite(value) && (lowOpen ? value > low : value >= low) && value <= high;
        if (!ok)
            throw new ArgumentException($"{name} is {value}; it must be a number {(lowOpen ? "above" : "from")} {low} up to {high}.");
    }
}
