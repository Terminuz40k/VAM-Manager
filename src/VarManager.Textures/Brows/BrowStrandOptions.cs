namespace VarManager.Textures.Brows;

/// <summary>
/// Parameters of the brow strand renderer (docs/phase2/SPEC.md 9.4 steps 1–5). Lengths and widths
/// on the mesh are in mm and become texels through the face's texel size (T4-1's median over the
/// brow search area); pixel values are for a 4096 px tile and scale with it (SPEC 3), except where
/// a value says "tile px". Every value comes from job.json and is checked by <see cref="Validate"/>.
/// </summary>
public sealed class BrowStrandOptions
{
    /// <summary>
    /// Roots per mm² of brow mask (the density slider). The count per brow is this times the brow's
    /// area on the mesh, so a bigger brow gets more hairs at the same density. 0.75 gives 240 to 470
    /// per brow on the sample faces (brows of 320 to 620 mm²), about 330 on average (SPEC 9.4: "about 300 per brow").
    /// </summary>
    public float Density { get; init; } = 0.75f;

    /// <summary>Root density follows D^γ inside the mask (SPEC: γ = 1.2): dense where the painted brow is dark.</summary>
    public float DensityGamma { get; init; } = 1.2f;

    /// <summary>Width of the sparse root ring outside the mask, px at 4096 (SPEC: 4 px × s), so the brow has no hard edge.</summary>
    public float RootFeatherPx { get; init; } = 4f;

    /// <summary>Root density in the ring relative to the mean inside the mask, falling linearly to 0 at the ring's outer edge.</summary>
    public float RootFeatherDensity { get; init; } = 0.3f;

    /// <summary>
    /// Poisson-disk spacing: two roots are at least this fraction of the local mean root spacing
    /// (1/√density) apart. 0 is plain random sampling; above about 0.7 the sampler can't place every root.
    /// </summary>
    public float PoissonSpacing { get; init; } = 0.5f;

    /// <summary>Shortest strand on the mesh, mm (SPEC: L ~ U(6, 10) mm; the length slider moves both ends).</summary>
    public float LengthMinMm { get; init; } = 6f;

    /// <summary>Longest strand on the mesh, mm.</summary>
    public float LengthMaxMm { get; init; } = 10f;

    /// <summary>Path integration step, tile px (SPEC: RK2, step 0.5 px).</summary>
    public float StepPx { get; init; } = 0.5f;

    /// <summary>Per-strand angle jitter, degrees: each strand turns from the flow by a constant U(−j, j) (SPEC: ±8°).</summary>
    public float AngleJitter { get; init; } = 8f;

    /// <summary>Per-strand bend, degrees: each strand turns a further U(−b, b) evenly over its length (SPEC: a slight constant bend).</summary>
    public float Bend { get; init; } = 10f;

    /// <summary>Strand width at the root on the mesh, mm (SPEC: w0 = max(0.08 mm, 1.0 px); the thickness slider).</summary>
    public float WidthMm { get; init; } = 0.08f;

    /// <summary>The root width is at least this many tile px, so a low-resolution tile still draws whole hairs.</summary>
    public float MinWidthPx { get; init; } = 1f;

    /// <summary>Width and height at the tip as a fraction of the root's (SPEC: 0.3).</summary>
    public float TipTaper { get; init; } = 0.3f;

    /// <summary>Per-strand height h0 ~ U(min, max), in units of the root half-width (SPEC: U(0.8, 1.0)).</summary>
    public float HeightMin { get; init; } = 0.8f;

    public float HeightMax { get; init; } = 1f;

    /// <summary>
    /// The strength slider: slopes = this × the gradient of the height (in texels), added to the
    /// cleaned normal (SPEC 9.4 step 5; T4-6 tunes the default with the user). At 1 a hair is as steep
    /// as its round cross-section before the downsample; a hair one texel wide is then only a few
    /// degrees, so the default is 2 (seen on the review sheets: about 26° at most inside the brow
    /// with the 4× tent render, single hairs clear in the relit zoom).
    /// </summary>
    public float Strength { get; init; } = 2f;

    /// <summary>
    /// The height buffer's resolution over the tile's, max-blended, then downsampled. SPEC 9.4 says 2×;
    /// 4× (deviation, seen on the review sheets) with the tent filter keeps hairs one texel wide from
    /// stair-stepping into a checker pattern under side light.
    /// </summary>
    public int Supersample { get; init; } = 4;

    /// <summary>The tent downsample (<see cref="Downsample"/>): each texel weighs the buffer by a triangle 2 texels wide.</summary>
    public const string Tent = "tent";

    /// <summary>The box downsample: each texel is the mean of its own supersamples (the first build; aliases one-texel hairs).</summary>
    public const string Box = "box";

    /// <summary>How the buffer is downsampled: <see cref="Tent"/> (default) or <see cref="Box"/>.</summary>
    public string Downsample { get; init; } = Tent;

    /// <summary>
    /// Diffuse-driven detail (SPEC 9.4 step 6), the mix m: 0 (default) is off. Inside the edit the
    /// height becomes (1 − m·w) · strands + m·w · h_diffuse, with w the flow's blend weight
    /// (<see cref="BrowFlowField.Weight"/>: high where the painted hairs are coherent and clear, 0 on
    /// the template), so the relief follows the painted hairs where they are readable and the drawn
    /// strands everywhere else.
    /// </summary>
    public float DiffuseDetail { get; init; }

    /// <summary>
    /// The high-pass of the diffuse L for <see cref="DiffuseDetail"/>: L minus a masked Gaussian of this
    /// σ, px at 4096. SPEC says 1 px × s; 2 (deviation, seen on the review sheets) keeps painted hairs
    /// two to four texels wide whole instead of breaking them into dots under side light.
    /// </summary>
    public float DiffuseDetailSigmaPx { get; init; } = 2f;

    /// <summary>
    /// The darkness (CIELAB L* below the high-pass's local mean) that stands as high as a drawn hair:
    /// h_diffuse = clamp(darkness / this, 0, 1) × the root half-width × the mean h0. Lighter-than-local
    /// texels give no height (no pits).
    /// </summary>
    public float DiffuseDetailRefL { get; init; } = 4f;

    /// <summary>
    /// The diffuse strand layer (SPEC 9.4 step 7), k in CIELAB L*: 0 (default) is off. The diffuse L is
    /// lowered by k × the coverage (a fully covered texel is k darker), chromaticity kept, only
    /// inside the edit. The coverage follows the relief: the strands', mixed like the height when
    /// <see cref="DiffuseDetail"/> is on.
    /// </summary>
    public float DiffuseDarken { get; init; }

    public static BrowStrandOptions Default { get; } = new();

    /// <summary>Throws <see cref="ArgumentException"/> naming the first bad value (NaN, infinite or out of range).</summary>
    public void Validate()
    {
        Check(Density, "density", 0, 50, lowOpen: true);
        Check(DensityGamma, "densityGamma", 0, 8, lowOpen: false);
        Check(RootFeatherPx, "rootFeatherPx", 0, 64, lowOpen: false);
        Check(RootFeatherDensity, "rootFeatherDensity", 0, 1, lowOpen: false);
        Check(PoissonSpacing, "poissonSpacing", 0, 1, lowOpen: false);
        Check(LengthMinMm, "lengthMinMm", 0, 50, lowOpen: true);
        Check(LengthMaxMm, "lengthMaxMm", 0, 50, lowOpen: true);
        if (LengthMaxMm < LengthMinMm)
            throw new ArgumentException($"lengthMaxMm ({LengthMaxMm}) must be at least lengthMinMm ({LengthMinMm}).");
        Check(StepPx, "stepPx", 0.05f, 4, lowOpen: false);
        Check(AngleJitter, "angleJitter", 0, 45, lowOpen: false);
        Check(Bend, "bend", 0, 90, lowOpen: false);
        Check(WidthMm, "widthMm", 0, 2, lowOpen: true);
        Check(MinWidthPx, "minWidthPx", 0, 16, lowOpen: false);
        Check(TipTaper, "tipTaper", 0, 1, lowOpen: false);
        Check(HeightMin, "heightMin", 0, 10, lowOpen: false);
        Check(HeightMax, "heightMax", 0, 10, lowOpen: false);
        if (HeightMax < HeightMin)
            throw new ArgumentException($"heightMax ({HeightMax}) must be at least heightMin ({HeightMin}).");
        Check(Strength, "strength", 0, 10, lowOpen: false);
        if (Supersample is < 1 or > 8)
            throw new ArgumentException($"supersample is {Supersample}; it must be a whole number from 1 up to 8.");
        if (Downsample is not (Tent or Box))
            throw new ArgumentException($"downsample is \"{Downsample}\"; it must be \"{Tent}\" or \"{Box}\".");
        Check(DiffuseDetail, "diffuseDetail", 0, 1, lowOpen: false);
        Check(DiffuseDetailSigmaPx, "diffuseDetailSigmaPx", 0.25f, 16, lowOpen: false);
        Check(DiffuseDetailRefL, "diffuseDetailRefL", 0.1f, 100, lowOpen: false);
        Check(DiffuseDarken, "diffuseDarken", 0, 100, lowOpen: false);
    }

    private static void Check(float value, string name, float low, float high, bool lowOpen)
    {
        var ok = float.IsFinite(value) && (lowOpen ? value > low : value >= low) && value <= high;
        if (!ok)
            throw new ArgumentException($"{name} is {value}; it must be a number {(lowOpen ? "above" : "from")} {low} up to {high}.");
    }
}
