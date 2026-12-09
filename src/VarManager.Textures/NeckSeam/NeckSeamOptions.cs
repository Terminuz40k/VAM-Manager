using VarManager.Textures.Normals;

namespace VarManager.Textures.NeckSeam;

/// <summary>
/// Settings of the neck seam leveling (docs/phase2/SPEC.md 7.1). Pixel sizes are for a 4096 tile
/// and scale with the tile: × s, s = tile width / 4096 (SPEC 3).
/// </summary>
public sealed class NeckSeamOptions
{
    public const float DefaultFaceShare = 0.7f;
    public const float DefaultBandPixels = 6f;
    public const float DefaultSmoothPixels = 20f;
    public const float DefaultFalloffPixels = 120f;
    public const float DefaultDetailShare = 0.5f;
    public const float DefaultDetailSigmaPixels = 24f;
    public const float DefaultMaxDetailGain = 16f;
    public const float DefaultDetailBandPixels = 16f;
    public const float DefaultMaxDetailBoost = 2f;

    /// <summary>The seam name from the naming rules whose samples are leveled (all its parts: neck, ear, hairline).</summary>
    public const string SeamName = "face|torso";

    /// <summary>The part the check measures (SPEC 7.4, T6-1 acceptance: mean ΔE along the neck seam).</summary>
    public const string MeasuredPart = "neck";

    public const string FaceTile = "face";
    public const string TorsoTile = "torso";

    /// <summary>α: the face side gets +α·Δ, the torso side −(1 − α)·Δ. 0 leaves the face alone, 1 the torso.</summary>
    public float FaceShare { get; init; } = DefaultFaceShare;

    /// <summary>Stops the leveling between maps and detail passes when cancelled (T9-4); never changes a result.</summary>
    public CancellationToken Cancellation { get; init; }

    /// <summary>How deep (texels × s) the band each seam sample averages reaches into its island.</summary>
    public float BandPixels { get; init; } = DefaultBandPixels;

    /// <summary>σ of the Gaussian that smooths Δ(t) along the seam (texels × s).</summary>
    public float SmoothPixels { get; init; } = DefaultSmoothPixels;

    /// <summary>D: the correction fades from 1 at the seam to 0 at this distance (texels × s).</summary>
    public float FalloffPixels { get; init; } = DefaultFalloffPixels;

    /// <summary>
    /// Detail leveling (SPEC 7.2): the detail's strength is evened out across the seam, band by band.
    /// Off leaves the detail as it is; the tone (and, for normal maps, the base slopes) are still leveled.
    /// </summary>
    public bool LevelDetail { get; init; } = true;

    /// <summary>
    /// β: the face's detail gain is (σ_torso/σ_face)^β at the seam, the torso's (σ_face/σ_torso)^(1 − β),
    /// both fading to 1 at D. 0.5 meets halfway (in log); 0 leaves the face's detail alone, 1 the torso's.
    /// </summary>
    public float DetailShare { get; init; } = DefaultDetailShare;

    /// <summary>
    /// σ of the coarsest detail band for diffuse, specular and gloss (texels × s; SPEC 5.3: 24); finer
    /// bands follow at a third of it each (<see cref="NeckSeamLeveler.DetailBandSigmas"/>). Normal maps
    /// start at σ_shape (<see cref="NormalSlopes.ShapeSigmaAt4096"/>, SPEC 5.2).
    /// </summary>
    public float DetailSigmaPixels { get; init; } = DefaultDetailSigmaPixels;

    /// <summary>
    /// How deep (texels × s) the band reaches that each sample measures detail strength over. Deeper
    /// than the tone band: a standard deviation needs more texels than a mean, and the first texels at
    /// an island's edge are often softened by the map's own padding.
    /// </summary>
    public float DetailBandPixels { get; init; } = DefaultDetailBandPixels;

    /// <summary>
    /// The detail strength ratio is capped to 1/this .. this before the gain is taken from it; with β = 0.5
    /// each side's detail moves by at most √this.
    /// </summary>
    public float MaxDetailGain { get; init; } = DefaultMaxDetailGain;

    /// <summary>
    /// The most either side's detail is raised. Raising weak detail also raises what a map has near its
    /// island edge (padding, stretched texels), so when β would raise one side by more than this, the rest
    /// of the ratio goes to the other side as attenuation, which is safe. With β 0 or 1 one side does
    /// all of it and this cap doesn't apply.
    /// </summary>
    public float MaxDetailBoost { get; init; } = DefaultMaxDetailBoost;

    /// <summary>How normal maps are decoded and encoded (VaM: DirectX, green = −V).</summary>
    public NormalConvention NormalConvention { get; init; } = NormalDefaults.VaM;

    /// <summary>s for a tile <paramref name="width"/> texels wide.</summary>
    public static float Scale(int width) => width / 4096f;

    /// <summary>Throws <see cref="ArgumentException"/> naming the first setting out of range.</summary>
    public void Validate()
    {
        if (!(FaceShare is >= 0f and <= 1f))
            throw new ArgumentException($"faceShare is 0 to 1, not {FaceShare}.");
        if (!(BandPixels is >= 1f and <= 64f))
            throw new ArgumentException($"band is 1 to 64 texels, not {BandPixels}.");
        if (!(SmoothPixels is >= 1f and <= 1000f))
            throw new ArgumentException($"smoothing is 1 to 1000 texels, not {SmoothPixels}.");
        if (!(FalloffPixels is > 0f and <= 2048f) || FalloffPixels <= BandPixels)
            throw new ArgumentException($"falloff is above the band ({BandPixels}) and at most 2048 texels, not {FalloffPixels}.");
        if (!(DetailShare is >= 0f and <= 1f))
            throw new ArgumentException($"detailShare is 0 to 1, not {DetailShare}.");
        if (!(DetailSigmaPixels is >= 1f and <= 256f))
            throw new ArgumentException($"detailSigma is 1 to 256 texels, not {DetailSigmaPixels}.");
        if (!(DetailBandPixels is >= 1f and <= 256f) || DetailBandPixels >= FalloffPixels)
            throw new ArgumentException($"detailBand is 1 to 256 texels and below the falloff ({FalloffPixels}), not {DetailBandPixels}.");
        if (!(MaxDetailGain is >= 1f and <= 16f))
            throw new ArgumentException($"maxDetailGain is 1 to 16, not {MaxDetailGain}.");
        if (!(MaxDetailBoost is >= 1f and <= 16f))
            throw new ArgumentException($"maxDetailBoost is 1 to 16, not {MaxDetailBoost}.");
    }
}
