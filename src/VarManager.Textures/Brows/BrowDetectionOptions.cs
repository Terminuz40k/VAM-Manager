namespace VarManager.Textures.Brows;

/// <summary>
/// Parameters of brow detection (docs/phase2/SPEC.md 9.1). Pixel values are for a 4096 px tile and
/// scale with the tile (SPEC 3); the skin base is measured in mm on the mesh, so it means the same
/// on every UV set. Every value comes from job.json and is checked by <see cref="Validate"/>.
/// </summary>
public sealed class BrowDetectionOptions
{
    /// <summary>The tile width the pixel parameters are given for (SPEC 3).</summary>
    public const int ReferenceResolution = 4096;

    /// <summary>ΔL_ref: the darkening (CIELAB L) that counts as full density, D = 1.</summary>
    public float DeltaLRef { get; init; } = 25f;

    /// <summary>Gaussian σ that smooths D, in px at 4096.</summary>
    public float SmoothPx { get; init; } = 2f;

    /// <summary>D above this is brow.</summary>
    public float Threshold { get; init; } = 0.15f;

    /// <summary>
    /// D above this marks the core of a dark region. Dark regions that touch (the brow and lid
    /// make-up or socket shading) are split along the valley of D between their cores. A side
    /// whose darkest D stays below it (a soft brow) uses halfway between <see cref="Threshold"/>
    /// and its darkest D instead.
    /// </summary>
    public float SeedThreshold { get; init; } = 0.4f;

    /// <summary>
    /// Split regions join again when the valley between them is shallow: its D is at least this
    /// share of the lower of their two peaks (a sparse brow head next to the dense body).
    /// </summary>
    public float MergeRatio { get; init; } = 0.7f;

    /// <summary>
    /// Touching regions whose cores overlap across the face (|x| on the mesh) by less than this
    /// share of the shorter one lie side by side, not stacked, and join again (clumps of a patchy
    /// brow). Lid make-up under the brow spans the same |x| range and stays apart.
    /// </summary>
    public float StackOverlap { get; init; } = 0.5f;

    /// <summary>
    /// Regions holding at least this share of the darkest region's D-weighted mass are brow
    /// candidates; of those the uppermost on the body is the brow.
    /// </summary>
    public float MinShare { get; init; } = 0.3f;

    /// <summary>Radius of the closing that joins strands into one brow, in px at 4096.</summary>
    public float CloseRadiusPx { get; init; } = 6f;

    /// <summary>
    /// Gaussian σ of the local skin base L_base, in mm on the mesh: wide enough to see past the brow
    /// (about 10 to 15 mm tall), narrow enough to follow the shading of the brow ridge and temple.
    /// </summary>
    public float BaseSigmaMm { get; init; } = 6f;

    /// <summary>
    /// Passes of the skin base: each pass after the first leaves out the texels the previous pass
    /// found dark (D above <see cref="Threshold"/>), so the brow itself doesn't darken its own base.
    /// </summary>
    public int BaseIterations { get; init; } = 3;

    /// <summary>Spine control points (slices along the brow's main axis).</summary>
    public int ControlPoints { get; init; } = 8;

    /// <summary>
    /// A brow smaller than this (mm²) counts as not found: a few dark specks in the search area
    /// are not a brow.
    /// </summary>
    public float MinAreaMm2 { get; init; } = 20f;

    /// <summary>
    /// Texels within this distance (cm, on the mesh) of an eye opening are never brow: the upper lid,
    /// lashes and lid make-up are dark and sit inside the search area's lower edge.
    /// </summary>
    public float EyeMarginCm { get; init; } = 0.6f;

    public static BrowDetectionOptions Default { get; } = new();

    /// <summary>Throws <see cref="ArgumentException"/> naming the first bad value (NaN, infinite or out of range).</summary>
    public void Validate()
    {
        Check(DeltaLRef, "deltaLRef", 1, 100, lowOpen: false);
        Check(SmoothPx, "smoothPx", 0, 64, lowOpen: false);
        Check(Threshold, "threshold", 0, 1, lowOpen: true, highOpen: true);
        Check(SeedThreshold, "seedThreshold", 0, 1, lowOpen: true, highOpen: true);
        Check(MergeRatio, "mergeRatio", 0, 1, lowOpen: false);
        Check(StackOverlap, "stackOverlap", 0, 1, lowOpen: false);
        Check(MinShare, "minShare", 0, 1, lowOpen: true);
        if (SeedThreshold < Threshold)
            throw new ArgumentException($"seedThreshold ({SeedThreshold}) must be at least threshold ({Threshold}).");
        Check(CloseRadiusPx, "closeRadiusPx", 0, 128, lowOpen: false);
        Check(BaseSigmaMm, "baseSigmaMm", 0.5f, 50, lowOpen: false);
        Check(EyeMarginCm, "eyeMarginCm", 0, 3, lowOpen: false);
        Check(MinAreaMm2, "minAreaMm2", 0, 10000, lowOpen: false);
        if (BaseIterations is < 1 or > 10)
            throw new ArgumentException($"baseIterations is {BaseIterations}; it must be 1 to 10.");
        if (ControlPoints is < 4 or > 32)
            throw new ArgumentException($"controlPoints is {ControlPoints}; it must be 4 to 32.");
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
