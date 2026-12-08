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

    /// <summary>The seam name from the naming rules whose samples are leveled (all its parts: neck, ear, hairline).</summary>
    public const string SeamName = "face|torso";

    /// <summary>The part the check measures (SPEC 7.4, T6-1 acceptance: mean ΔE along the neck seam).</summary>
    public const string MeasuredPart = "neck";

    public const string FaceTile = "face";
    public const string TorsoTile = "torso";

    /// <summary>α: the face side gets +α·Δ, the torso side −(1 − α)·Δ. 0 leaves the face alone, 1 the torso.</summary>
    public float FaceShare { get; init; } = DefaultFaceShare;

    /// <summary>How deep (texels × s) the band each seam sample averages reaches into its island.</summary>
    public float BandPixels { get; init; } = DefaultBandPixels;

    /// <summary>σ of the Gaussian that smooths Δ(t) along the seam (texels × s).</summary>
    public float SmoothPixels { get; init; } = DefaultSmoothPixels;

    /// <summary>D: the correction fades from 1 at the seam to 0 at this distance (texels × s).</summary>
    public float FalloffPixels { get; init; } = DefaultFalloffPixels;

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
    }
}
