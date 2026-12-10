using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Fill;

/// <summary>Which map of a tile a <see cref="FillMap"/> is (docs/phase2/SPEC.md 5.3).</summary>
public enum FillMapKind
{
    Diffuse,
    Normal,
    Specular,
    Gloss,
}

/// <summary>What the fill does with a map's base (low-frequency) layer inside the edit (SPEC 5.3 item 3).</summary>
public enum BasePolicy
{
    /// <summary>Harmonic (membrane) fill from the surrounding base: removes the blemish's colour or bump.</summary>
    Replace,

    /// <summary>Leave the base as it is: the shape survives (normals when removing hair or brows).</summary>
    Keep,
}

/// <summary>One map of a tile for <see cref="MultiMapFill"/>: its kind, pixels (0..1) and base policy.</summary>
public sealed class FillMap
{
    public FillMap(FillMapKind kind, PlanarImage image, BasePolicy? policy = null, NormalConvention convention = NormalDefaults.VaM)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (policy is { } p && !Enum.IsDefined(p))
            throw new ArgumentOutOfRangeException(nameof(policy));
        Kind = kind;
        Image = image;
        Policy = policy ?? DefaultPolicy(kind);
        Convention = convention;
    }

    public FillMapKind Kind { get; }

    /// <summary>The source map, 0..1; not modified.</summary>
    public PlanarImage Image { get; }

    public BasePolicy Policy { get; }

    /// <summary>The normal map's green convention; ignored for other kinds.</summary>
    public NormalConvention Convention { get; }

    /// <summary>
    /// <see cref="BasePolicy.Keep"/> for normals (hair and brows: the shape under them stays, SPEC 8.4),
    /// <see cref="BasePolicy.Replace"/> for the others. Blemishes on the normal map want replace (SPEC 8.3).
    /// </summary>
    public static BasePolicy DefaultPolicy(FillMapKind kind) => kind == FillMapKind.Normal ? BasePolicy.Keep : BasePolicy.Replace;

    /// <summary>The planes the fill edits: colour (R, G, B, or grey), never alpha.</summary>
    internal int[] EditedChannels() => Image.Channels switch
    {
        1 or 2 => [0],
        _ => [0, 1, 2],
    };
}

/// <summary>Settings of <see cref="MultiMapFill"/>. Defaults follow docs/phase2/SPEC.md 5.3; s = tile width ÷ 4096.</summary>
public sealed record MultiMapFillOptions
{
    public const float MaxRadius = 256f;
    public const int MaxPadRadius = 64;

    /// <summary>How far the mask is grown before filling, in texels; null means 3 px × s, at least 1.</summary>
    public float? Dilate { get; init; }

    /// <summary>
    /// Width of the feather in texels; null means 4 px × s, at least 1; 0 is a hard edge. The blend
    /// weight ramps from 0 at the grown mask's edge to 1 this far in, and is 1 everywhere in the mask
    /// itself, so nothing outside the grown mask changes.
    /// </summary>
    public float? Feather { get; init; }

    /// <summary>σ of the base/detail split for diffuse, specular and gloss; 0 means 24 px × s, at least 1.</summary>
    public float BaseSigma { get; init; }

    /// <summary>σ_shape of the slope split for normals; 0 means 40 px × s, at least 1 (SPEC 5.2).</summary>
    public float ShapeSigma { get; init; }

    /// <summary>Guide weight of the diffuse luminance detail (SPEC 5.3: diffuse L and normal slopes dominate).</summary>
    public float LuminanceWeight { get; init; } = 1f;

    /// <summary>Guide weight of each diffuse colour-difference plane (R − G, B − G).</summary>
    public float ChromaWeight { get; init; } = 0.3f;

    /// <summary>Guide weight of each normal slope plane (p, q).</summary>
    public float NormalWeight { get; init; } = 1f;

    /// <summary>Guide weight of the specular and of the gloss detail.</summary>
    public float ScalarWeight { get; init; } = 0.3f;

    /// <summary>
    /// Rotate normal detail by the frame angle between donor and target (SPEC 5.2). Off by default:
    /// patches are copied by UV translation, and tangent-space slopes follow the UV frame, so
    /// translated (p, q) already match the copied diffuse; rotating (p, q) alone would twist bumps
    /// against the diffuse. Needs a frame map.
    /// </summary>
    public bool RotateNormals { get; init; }

    /// <summary>
    /// Passes of the keep-policy base correction: the low-pass of the change (masked blur at the
    /// map's σ over its island) is taken out again inside the edit, so the re-split base layer stays
    /// as it was. 0 turns it off.
    /// </summary>
    public int BaseCorrectionPasses { get; init; } = DefaultBaseCorrectionPasses;

    public const int DefaultBaseCorrectionPasses = 32;
    public const int MaxBaseCorrectionPasses = 128;

    /// <summary>
    /// Texels (above 0.5) that never set the base layer of a <see cref="BasePolicy.Replace"/> map:
    /// the split takes its known texels from the rest of the island, so a protected spot, an
    /// excluded feature or another task's unfilled texels next to the edit can't tint the membrane.
    /// The membrane also solves over the excluded texels connected to the edit (nothing outside the
    /// edit is written), so they never act as its boundary. An island left with no known texel keeps them all. Null (default): every island texel outside
    /// the edit is known.
    /// </summary>
    public float[]? BaseExclusion { get; init; }

    /// <summary>The edge padding width round edited texels; null means <see cref="EdgePadding.RadiusFor"/> the width. Needs islands.</summary>
    public int? PadRadius { get; init; }

    /// <summary>The detail completion's settings, the seed included.</summary>
    public PatchMatchOptions PatchMatch { get; init; } = new();

    /// <summary>The base layer's membrane solve.</summary>
    public HarmonicFillOptions Harmonic { get; init; } = new();

    public void Validate()
    {
        CheckRadius(Dilate, nameof(Dilate));
        CheckRadius(Feather, nameof(Feather));
        if (!float.IsFinite(BaseSigma) || BaseSigma < 0 || BaseSigma > 1024)
            throw new ArgumentException($"The base σ is 0 (automatic) to 1024 texels, not {BaseSigma}.", nameof(BaseSigma));
        if (!float.IsFinite(ShapeSigma) || ShapeSigma < 0 || ShapeSigma > 1024)
            throw new ArgumentException($"The shape σ is 0 (automatic) to 1024 texels, not {ShapeSigma}.", nameof(ShapeSigma));
        foreach (var (value, name) in new[] { (LuminanceWeight, nameof(LuminanceWeight)), (ChromaWeight, nameof(ChromaWeight)), (NormalWeight, nameof(NormalWeight)), (ScalarWeight, nameof(ScalarWeight)) })
        {
            if (!float.IsFinite(value) || value < 0 || value > 100)
                throw new ArgumentException($"A guide weight is 0 to 100, not {value}.", name);
        }
        if (PadRadius is { } pad && pad is < 0 or > MaxPadRadius)
            throw new ArgumentException($"The padding is 0 to {MaxPadRadius} texels, not {pad}.", nameof(PadRadius));
        if (BaseCorrectionPasses is < 0 or > MaxBaseCorrectionPasses)
            throw new ArgumentException($"The base correction runs 0 to {MaxBaseCorrectionPasses} passes, not {BaseCorrectionPasses}.", nameof(BaseCorrectionPasses));
        ArgumentNullException.ThrowIfNull(PatchMatch);
        ArgumentNullException.ThrowIfNull(Harmonic);
        PatchMatch.Validate();
        if (!double.IsFinite(Harmonic.Tolerance) || Harmonic.Tolerance is <= 0 or >= 1)
            throw new ArgumentException($"The membrane tolerance is above 0 and below 1, not {Harmonic.Tolerance}.", nameof(Harmonic));
    }

    private static void CheckRadius(float? value, string name)
    {
        if (value is { } v && (!float.IsFinite(v) || v < 0 || v > MaxRadius))
            throw new ArgumentException($"{name} is 0 to {MaxRadius} texels, not {v}.", name);
    }

    public static float DefaultDilate(int width) => Math.Max(1f, 3f * width / 4096f);

    public static float DefaultFeather(int width) => Math.Max(1f, 4f * width / 4096f);
}

/// <summary>What <see cref="MultiMapFill.Fill"/> produced.</summary>
public sealed class MultiMapFillResult
{
    internal MultiMapFillResult(IReadOnlyList<PlanarImage> images, PatchMatchResult match, float[] region, float[] alpha, float[] footprint,
        HarmonicSolveStats baseStats, bool baseConverged, int paddedTexels, float maxRotationDegrees,
        float dilate, float feather, int padRadius, float baseSigma, float shapeSigma, double? normalBaseShiftDegrees)
    {
        NormalBaseShiftDegrees = normalBaseShiftDegrees;
        Images = images;
        Match = match;
        Region = region;
        Alpha = alpha;
        Footprint = footprint;
        BaseStats = baseStats;
        BaseConverged = baseConverged;
        PaddedTexels = paddedTexels;
        MaxRotationDegrees = maxRotationDegrees;
        Dilate = dilate;
        Feather = feather;
        PadRadius = padRadius;
        BaseSigma = baseSigma;
        ShapeSigma = shapeSigma;
    }

    /// <summary>The edited maps, in the order given, with the source's channel count. Texels outside <see cref="Footprint"/> are bit-identical to the source.</summary>
    public IReadOnlyList<PlanarImage> Images { get; }

    /// <summary>The one correspondence every map used, its donor check and pyramid statistics.</summary>
    public PatchMatchResult Match { get; }

    /// <summary>The grown mask (1 = filled, 0 = not), island texels only.</summary>
    public float[] Region { get; }

    /// <summary>The feathered blend weight, 0 outside <see cref="Region"/>.</summary>
    public float[] Alpha { get; }

    /// <summary>Every texel that may differ from the source: <see cref="Region"/> plus the gutter texels re-padded round it.</summary>
    public float[] Footprint { get; }

    /// <summary>The worst channel of the base membrane solves (0 iterations when every map keeps its base).</summary>
    public HarmonicSolveStats BaseStats { get; }

    public bool BaseConverged { get; }

    /// <summary>Gutter texels re-padded round the edit.</summary>
    public int PaddedTexels { get; }

    /// <summary>The largest normal-detail rotation applied, in degrees (0 without a frame map).</summary>
    public float MaxRotationDegrees { get; }

    public float Dilate { get; }

    public float Feather { get; }

    public int PadRadius { get; }

    public float BaseSigma { get; }

    public float ShapeSigma { get; }

    /// <summary>
    /// For a normal map with policy keep: the largest angle, at any filled texel, between the
    /// source's base layer and the written map's (SPEC 5.2: the slopes masked-blurred at σ_shape over
    /// the island), measured on the encoded output. Null without such a map.
    /// </summary>
    public double? NormalBaseShiftDegrees { get; }
}

/// <summary>
/// The fill engine of docs/phase2/SPEC.md 5.3 for all maps of one tile together (texture rule 6):
/// one correspondence, computed on a guide that stacks every map's detail, is applied to every
/// map's detail layer, so diffuse, normal, specular and gloss stay consistent.
/// </summary>
/// <remarks>
/// Steps: grow the mask by <see cref="MultiMapFillOptions.Dilate"/> on each island separately and
/// feather it inward; split each map into base and detail (normals in slope space, SPEC 5.2); fill the base
/// per policy (membrane for <see cref="BasePolicy.Replace"/>, untouched for
/// <see cref="BasePolicy.Keep"/>); PatchMatch on the stacked detail; give every map's targets its
/// donor's detail (normal detail rotated by the frame angle only when
/// <see cref="MultiMapFillOptions.RotateNormals"/> is set); blend across the feather; with policy
/// keep, take the low-pass of the change out again so the base layer stays; re-pad the gutter round the edit (texture rule 4); write texels of the footprint only
/// (rule 3). Normals are encoded with <see cref="NormalMap.EncodeEdited"/>, so they are unit length
/// where edited and untouched elsewhere. Alpha planes are never edited.
/// </remarks>
public static class MultiMapFill
{
    /// <param name="maps">The tile's maps: at most one of each kind, all the same size.</param>
    /// <param name="mask">The edit mask; texels above 0.5 on an island are filled.</param>
    /// <param name="constraints">
    /// Donor rules: <c>Islands</c> (null = one island, no gutter), <c>Exclusion</c> (the other edit
    /// masks and the exclusion masks), donor region or radius, and <c>Frame</c> (the tile's frame map:
    /// it turns on the frame-angle rule, and the normal rotation when asked for).
    /// </param>
    public static MultiMapFillResult Fill(IReadOnlyList<FillMap> maps, float[] mask, DonorConstraints? constraints = null, MultiMapFillOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(mask);
        options ??= new MultiMapFillOptions();
        options.Validate();
        constraints ??= new DonorConstraints();
        if (maps.Count == 0)
            throw new ArgumentException("Give at least one map.", nameof(maps));
        int w = maps[0].Image.Width, h = maps[0].Image.Height, n = w * h;
        foreach (var map in maps)
        {
            ArgumentNullException.ThrowIfNull(map);
            if (map.Image.Width != w || map.Image.Height != h)
                throw new ArgumentException($"The {Name(map.Kind)} map is {map.Image.Width}×{map.Image.Height}; the {Name(maps[0].Kind)} map is {w}×{h}. A tile's maps are filled together and must be the same size.", nameof(maps));
            if (maps.Count(m => m.Kind == map.Kind) > 1)
                throw new ArgumentException($"There are two {Name(map.Kind)} maps; give one of each kind.", nameof(maps));
            if (map.Kind == FillMapKind.Normal && map.Image.Channels < 3)
                throw new ArgumentException($"The normal map has {map.Image.Channels} channels; it needs R, G and B.", nameof(maps));
            for (var c = 0; c < map.Image.Channels; c++)
            {
                if (!DonorRules.AllFinite(map.Image[c]))
                    throw new ArgumentException($"Channel {c} of the {Name(map.Kind)} map holds a value that isn't a finite number (NaN or infinity); nothing was filled.", nameof(maps));
            }
        }
        if (mask.Length != n)
            throw new ArgumentException($"The mask holds {mask.Length} values; {w}×{h} needs {n}.", nameof(mask));
        if (!DonorRules.AllFinite(mask))
            throw new ArgumentException("The mask holds a value that isn't a finite number.", nameof(mask));
        var islands = constraints.Islands;
        if (islands is not null && islands.Length != n)
            throw new ArgumentException($"Islands holds {islands.Length} values; {w}×{h} needs {n}.", nameof(constraints));
        bool OnIsland(int i) => islands is null || islands[i] >= 0;

        // 1. Mask prep: grow on the islands, feather inward.
        var dilate = options.Dilate ?? MultiMapFillOptions.DefaultDilate(w);
        var feather = options.Feather ?? MultiMapFillOptions.DefaultFeather(w);
        var hole = new float[n];
        for (var i = 0; i < n; i++)
            hole[i] = mask[i] > 0.5f && OnIsland(i) ? 1f : 0f;
        var region = GrowPerIsland(hole, islands, w, h, dilate);
        var alpha = Feathering(region, hole, islands, w, h, feather);

        var rules = new DonorRules(w, h, region, constraints);
        var patch = options.PatchMatch.PatchSize > 0 ? options.PatchMatch.PatchSize | 1 : PatchMatchOptions.DefaultPatchSize(w);

        // 2. Base and detail of every map. Replace splits from the known texels only, so the blemish
        // doesn't leak into the base round it; keep splits from the whole island, the shape as it is.
        var known = new float[n];
        float[]? dropped = null; // texels the base exclusion took out of the known set
        var island = new float[n];
        var targetPlane = new float[n];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var onIsland = rules.Island(i) >= 0;
                var target = rules.IsTarget(i);
                island[i] = onIsland ? 1f : 0f;
                targetPlane[i] = target ? 1f : 0f;
                known[i] = onIsland && !target ? 1f : 0f;
            }
        });
        if (options.BaseExclusion is { } baseExclusion)
        {
            if (baseExclusion.Length != n)
                throw new ArgumentException($"The base exclusion holds {baseExclusion.Length} values; {w}×{h} needs {n}.", nameof(options));
            // Per island: texels known without the exclusion; an island that would have none keeps them.
            var left = new Dictionary<int, int>();
            for (var i = 0; i < n; i++)
            {
                if (known[i] > 0 && !(baseExclusion[i] > 0.5f))
                    left[rules.Island(i)] = left.GetValueOrDefault(rules.Island(i)) + 1;
            }
            for (var i = 0; i < n; i++)
            {
                if (known[i] > 0 && baseExclusion[i] > 0.5f && left.ContainsKey(rules.Island(i)))
                {
                    known[i] = 0f;
                    (dropped ??= new float[n])[i] = 1f;
                }
            }
        }
        var baseSigma = options.BaseSigma > 0 ? options.BaseSigma : PatchFillOptions.DefaultBaseSigma(w);
        var shapeSigma = options.ShapeSigma > 0 ? options.ShapeSigma : Math.Max(1f, NormalSlopes.ShapeSigma(w));
        var work = new List<Work>();
        foreach (var map in maps)
        {
            NormalMap? normal = null;
            PlanarImage planes;
            if (map.Kind == FillMapKind.Normal)
            {
                normal = NormalMap.Decode(map.Image, map.Convention);
                planes = normal.Slopes();
            }
            else
            {
                planes = PlanarImage.FromPlanes(w, h, map.EditedChannels().Select(c => map.Image[c]).ToArray());
            }
            var sigma = map.Kind == FillMapKind.Normal ? shapeSigma : baseSigma;
            var layers = PatchFill.SplitPerIsland(planes, map.Policy == BasePolicy.Keep ? island : known, rules, sigma, patch);
            work.Add(new Work(map, normal, planes, layers));
        }

        // 3. Base, per policy: one membrane (the same targets for every map).
        HarmonicFill? membrane = null;
        var worst = new HarmonicSolveStats(0, 0);
        var converged = true;
        foreach (var item in work)
        {
            if (item.Map.Policy == BasePolicy.Keep)
            {
                item.Base = item.Layers.Base;
                continue;
            }
            options.PatchMatch.Cancellation.ThrowIfCancellationRequested();
            membrane ??= HarmonicFill.Create(dropped is null ? targetPlane : MembraneUnknowns(targetPlane, dropped, rules, w, h, patch), w, h, island, options.Harmonic);
            item.Base = membrane.Fill(item.Layers.Base, out var stats);
            if (!membrane.Converged(stats))
                converged = false;
            if (stats.RelativeResidual >= worst.RelativeResidual)
                worst = stats;
        }

        // 4. Detail: one correspondence from the stacked guide.
        var guide = new List<GuidePlane>();
        foreach (var item in work)
            Guide(item, options, guide);
        if (guide.Count == 0)
            throw new ArgumentException("Every guide weight is 0; at least one map has to steer the match.", nameof(options));
        options.PatchMatch.Cancellation.ThrowIfCancellationRequested();
        var match = PatchMatch.Fill(w, h, guide, region, constraints, options.PatchMatch);
        options.PatchMatch.Cancellation.ThrowIfCancellationRequested();
        var donor = match.Correspondence.Donor;

        // 5. Normal rotation: the frame angle from target to donor, per filled texel.
        float[]? angle = null;
        var maxRotation = 0f;
        if (options.RotateNormals && constraints.Frame is { } frame && work.Any(x => x.Normal is not null))
        {
            angle = new float[n];
            var maxPerRow = new float[h];
            Parallel.For(0, h, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    if (donor[i] < 0)
                        continue;
                    angle[i] = FrameAngle(frame, i, donor[i]);
                    maxPerRow[y] = Math.Max(maxPerRow[y], MathF.Abs(angle[i]));
                }
            });
            maxRotation = maxPerRow.Max() * 180f / MathF.PI;
        }

        // 6. Recombine and blend across the feather, targets only.
        // With policy keep, the base layer (SPEC 5.2: the masked blur at σ over the island) must not
        // move: the swapped detail rarely averages to exactly what it replaced, so take the low-pass of
        // the change out again inside the edit, a few times (each pass leaves what the feather and the
        // blur's spread outside the edit couldn't reach).
        foreach (var item in work)
        {
            item.Edited = Compose(item, rules, donor, alpha, item.Normal is not null ? angle : null);
            var sigma = item.Normal is not null ? shapeSigma : baseSigma;
            if (item.Map.Policy == BasePolicy.Keep && options.BaseCorrectionPasses > 0)
                item.CorrectionPasses = CorrectBase(item.Planes, item.Edited, rules, alpha, sigma, options.BaseCorrectionPasses);
        }

        // Re-pad the gutter round the edit (texture rule 4): those texels join the footprint.
        var padRadius = options.PadRadius ?? EdgePadding.RadiusFor(w);
        var footprint = (float[])region.Clone();
        var padded = 0;
        if (islands is not null && padRadius > 0 && region.Any(v => v > 0))
        {
            var reach = Morphology.Dilate(region, w, h, padRadius, StructuringElement.Square);
            var ring = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if (islands[i] < 0 && reach[i] > 0.5f)
                    ring.Add(i);
            }
            if (ring.Count > 0)
            {
                var plan = EdgePadding.Plan(islands, w, h, padRadius);
                foreach (var item in work)
                {
                    foreach (var plane in item.Edited!.Planes)
                    {
                        var full = (float[])plane.Clone();
                        plan.Fill(full);
                        foreach (var i in ring)
                            plane[i] = full[i];
                    }
                }
                foreach (var i in ring)
                    footprint[i] = 1f;
                padded = ring.Count;
            }
        }

        // 7. Write the footprint only.
        var images = new List<PlanarImage>();
        foreach (var item in work)
        {
            if (item.Normal is { } normalMap)
            {
                images.Add(normalMap.EncodeEdited(item.Edited!, footprint));
                continue;
            }
            var result = item.Map.Image.Clone();
            var channels = item.Map.EditedChannels();
            for (var k = 0; k < channels.Length; k++)
            {
                float[] to = result[channels[k]], from = item.Edited![k];
                for (var i = 0; i < n; i++)
                {
                    if (footprint[i] > 0)
                        to[i] = Math.Clamp(from[i], 0f, 1f);
                }
            }
            images.Add(result);
        }

        // The check of SPEC 5.2's base layer on what is written: the encoded normal map's slopes,
        // re-split at σ_shape over the island, against the source's, at every filled texel.
        double? baseShift = null;
        for (var k = 0; k < work.Count; k++)
        {
            var item = work[k];
            if (item.Normal is null || item.Map.Policy != BasePolicy.Keep)
                continue;
            var written = NormalSlopes.Decode(images[k], item.Map.Convention);
            var shift = LowPassChange(item.Planes, written, rules, shapeSigma);
            var worstShift = 0.0;
            var b = item.Layers.Base;
            for (var i = 0; i < n; i++)
            {
                if (rules.IsTarget(i))
                    worstShift = Math.Max(worstShift, NormalSlopes.AngleDegrees(b[0][i], b[1][i], b[0][i] + shift[0][i], b[1][i] + shift[1][i]));
            }
            baseShift = worstShift;
        }
        return new MultiMapFillResult(images, match, region, alpha, footprint, worst, converged, padded, maxRotation,
            dilate, feather, padRadius, baseSigma, shapeSigma, baseShift);
    }

    /// <summary>What the base correction stops at: the largest remaining low-pass change, in slope (or value) units.</summary>
    public const float BaseCorrectionTolerance = 1e-4f;

    /// <summary>
    /// Takes the low-pass of the change out again inside the edit, so SPEC 5.2's base layer (the
    /// masked blur at σ over the island) doesn't move. The correction is put in as alpha · g, so it
    /// fades out across the feather; a smooth g put in that way blurs to about g · blur(alpha), so
    /// each pass divides the remaining low-pass by that (a Jacobi-style step). Stops after
    /// <paramref name="maxPasses"/> passes or when the low-pass is under <see cref="BaseCorrectionTolerance"/>.
    /// Returns the passes run.
    /// </summary>
    private static int CorrectBase(PlanarImage source, PlanarImage edited, DonorRules rules, float[] alpha, float sigma, int maxPasses)
    {
        int w = source.Width, h = source.Height, n = w * h;
        var spread = LowPassChange(PlanarImage.FromPlanes(w, h, new float[n]), PlanarImage.FromPlanes(w, h, alpha), rules, sigma)[0];
        for (var pass = 0; pass < maxPasses; pass++)
        {
            var shift = LowPassChange(source, edited, rules, sigma);
            if (shift.All(plane => plane.All(v => MathF.Abs(v) < BaseCorrectionTolerance)))
                return pass;
            for (var c = 0; c < edited.Channels; c++)
            {
                float[] plane = edited[c], delta = shift[c];
                Parallel.For(0, h, y =>
                {
                    for (int i = y * w, end = i + w; i < end; i++)
                    {
                        if (rules.IsTarget(i))
                            plane[i] -= alpha[i] * delta[i] / Math.Max(spread[i], 0.25f);
                    }
                });
            }
        }
        return maxPasses;
    }

    /// <summary>
    /// The low-pass of <paramref name="edited"/> − <paramref name="source"/>: per island holding a
    /// target, the masked blur at <paramref name="sigma"/> over that island (as a whole-tile masked
    /// blur would give it), at the targets; 0 elsewhere.
    /// </summary>
    private static float[][] LowPassChange(PlanarImage source, PlanarImage edited, DonorRules rules, float sigma)
    {
        int w = source.Width, h = source.Height, n = w * h;
        var result = new float[source.Channels][];
        for (var c = 0; c < result.Length; c++)
            result[c] = new float[n];
        var boxes = new SortedDictionary<int, (int X0, int Y0, int X1, int Y1)>();
        for (var i = 0; i < n; i++)
        {
            if (!rules.IsTarget(i))
                continue;
            int x = i % w, y = i / w, id = rules.Island(i);
            boxes[id] = boxes.TryGetValue(id, out var b)
                ? (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y))
                : (x, y, x, y);
        }
        var reach = Gaussian.Radius(sigma);
        foreach (var (id, (tx0, ty0, tx1, ty1)) in boxes)
        {
            int x0 = Math.Max(0, tx0 - reach), y0 = Math.Max(0, ty0 - reach);
            int x1 = Math.Min(w - 1, tx1 + reach), y1 = Math.Min(h - 1, ty1 + reach);
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            var weight = new float[bw * bh];
            var change = new PlanarImage(bw, bh, source.Channels);
            for (var y = 0; y < bh; y++)
            {
                for (var x = 0; x < bw; x++)
                {
                    var i = (y0 + y) * w + x0 + x;
                    if (rules.Island(i) != id)
                        continue;
                    weight[y * bw + x] = 1f;
                    for (var c = 0; c < source.Channels; c++)
                        change[c][y * bw + x] = edited[c][i] - source[c][i];
                }
            }
            var blurred = MaskedGaussian.Blur(change, weight, sigma);
            for (var y = ty0; y <= ty1; y++)
            {
                for (var x = tx0; x <= tx1; x++)
                {
                    var i = y * w + x;
                    if (!rules.IsTarget(i) || rules.Island(i) != id)
                        continue;
                    for (var c = 0; c < source.Channels; c++)
                        result[c][i] = blurred[c][(y - y0) * bw + x - x0];
                }
            }
        }
        return result;
    }

    /// <summary>
    /// The mask grown by <paramref name="radius"/> on each island separately: a hole texel only grows
    /// over its own island, never across a narrow gutter onto a neighbouring one.
    /// </summary>
    private static float[] GrowPerIsland(float[] hole, int[]? islands, int w, int h, float radius)
    {
        var n = w * h;
        if (radius < 1)
            return (float[])hole.Clone();
        if (islands is null)
            return Morphology.Dilate(hole, w, h, radius).Select(v => v > 0.5f ? 1f : 0f).ToArray();
        var boxes = new SortedDictionary<int, (int X0, int Y0, int X1, int Y1)>();
        for (var i = 0; i < n; i++)
        {
            if (hole[i] <= 0)
                continue;
            int x = i % w, y = i / w, id = islands[i];
            boxes[id] = boxes.TryGetValue(id, out var b)
                ? (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y))
                : (x, y, x, y);
        }
        var region = new float[n];
        var reach = (int)MathF.Ceiling(radius);
        foreach (var (id, (hx0, hy0, hx1, hy1)) in boxes)
        {
            int x0 = Math.Max(0, hx0 - reach), y0 = Math.Max(0, hy0 - reach);
            int x1 = Math.Min(w - 1, hx1 + reach), y1 = Math.Min(h - 1, hy1 + reach);
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            var crop = new float[bw * bh];
            for (var y = 0; y < bh; y++)
            {
                for (var x = 0; x < bw; x++)
                {
                    var i = (y0 + y) * w + x0 + x;
                    crop[y * bw + x] = hole[i] > 0 && islands[i] == id ? 1f : 0f;
                }
            }
            var grown = Morphology.Dilate(crop, bw, bh, radius);
            for (var y = 0; y < bh; y++)
            {
                for (var x = 0; x < bw; x++)
                {
                    var i = (y0 + y) * w + x0 + x;
                    if (grown[y * bw + x] > 0.5f && islands[i] == id)
                        region[i] = 1f;
                }
            }
        }
        return region;
    }

    /// <summary>
    /// The angle φ (radians, counterclockwise in the target's (u, v) plane) that turns the target's
    /// UV frame into the donor's, from the frame map (planes 0–2 +U, 3–5 +V): the donor's +U and +V
    /// expressed in the target's frame, averaged. Slope detail from the donor, rotated by φ, points
    /// the same way on the surface at the target (SPEC 5.2).
    /// </summary>
    public static float FrameAngle(PlanarImage frame, int target, int donor)
    {
        double tux = frame[0][target], tuy = frame[1][target], tuz = frame[2][target];
        double tvx = frame[3][target], tvy = frame[4][target], tvz = frame[5][target];
        double dux = frame[0][donor], duy = frame[1][donor], duz = frame[2][donor];
        double dvx = frame[3][donor], dvy = frame[4][donor], dvz = frame[5][donor];
        // Donor +U in the target frame: at angle a1. Donor +V: at a2 + 90°.
        var a1 = Math.Atan2(dux * tvx + duy * tvy + duz * tvz, dux * tux + duy * tuy + duz * tuz);
        var a2 = Math.Atan2(-(dvx * tux + dvy * tuy + dvz * tuz), dvx * tvx + dvy * tvy + dvz * tvz);
        return (float)Math.Atan2(Math.Sin(a1) + Math.Sin(a2), Math.Cos(a1) + Math.Cos(a2));
    }

    /// <summary>
    /// The blend weight: 1 in the mask itself; in the grown ring it rises from 0 at the edge (next to
    /// an unedited island texel) to 1 at <paramref name="feather"/> texels in, smoothstep-shaped; 0
    /// outside the grown mask.
    /// </summary>
    private static float[] Feathering(float[] region, float[] hole, int[]? islands, int w, int h, float feather)
    {
        var n = w * h;
        var alpha = new float[n];
        if (feather <= 0)
        {
            for (var i = 0; i < n; i++)
                alpha[i] = region[i];
            return alpha;
        }
        var outside = new bool[n];
        for (var i = 0; i < n; i++)
            outside[i] = region[i] == 0 && (islands is null || islands[i] >= 0);
        var distance = DistanceTransform.Compute(outside, w, h).Distance;
        for (var i = 0; i < n; i++)
        {
            if (region[i] == 0)
                continue;
            if (hole[i] > 0)
            {
                alpha[i] = 1f;
                continue;
            }
            var t = Math.Clamp(distance[i] / feather, 0f, 1f);
            alpha[i] = t * t * (3f - 2f * t);
        }
        return alpha;
    }

    private static void Guide(Work item, MultiMapFillOptions options, List<GuidePlane> guide)
    {
        var detail = item.Layers.Detail;
        var n = detail.PixelCount;
        void Add(float[] plane, float weight)
        {
            if (weight > 0)
                guide.Add(new GuidePlane(plane, weight));
        }
        switch (item.Map.Kind)
        {
            case FillMapKind.Normal:
                Add(detail[0], options.NormalWeight);
                Add(detail[1], options.NormalWeight);
                break;
            case FillMapKind.Diffuse when detail.Channels >= 3:
            {
                float[] lum = new float[n], rg = new float[n], bg = new float[n];
                float[] r = detail[0], g = detail[1], b = detail[2];
                for (var i = 0; i < n; i++)
                {
                    lum[i] = 0.2126f * r[i] + 0.7152f * g[i] + 0.0722f * b[i];
                    rg[i] = r[i] - g[i];
                    bg[i] = b[i] - g[i];
                }
                Add(lum, options.LuminanceWeight);
                Add(rg, options.ChromaWeight);
                Add(bg, options.ChromaWeight);
                break;
            }
            case FillMapKind.Diffuse:
                Add(detail[0], options.LuminanceWeight);
                break;
            default:
            {
                var mean = new float[n];
                for (var c = 0; c < detail.Channels; c++)
                {
                    var plane = detail[c];
                    for (var i = 0; i < n; i++)
                        mean[i] += plane[i] / detail.Channels;
                }
                Add(mean, options.ScalarWeight);
                break;
            }
        }
    }

    /// <summary>
    /// The edited planes: a copy of the source planes with every target replaced by
    /// source + alpha · (filled base + donor detail − source). For normals the donor's slope detail is
    /// first rotated by <paramref name="angle"/>.
    /// </summary>
    /// <summary>
    /// The membrane's unknowns with a base exclusion: the targets plus the excluded texels connected
    /// to them (4-neighbours), so an excluded texel never holds the membrane's boundary. The masked
    /// blur gives an excluded texel the known texels' mean only within the Gaussian's reach; deeper
    /// inside a wide excluded area it keeps its own value, which would otherwise pull the fill
    /// towards it. The flood stays inside the box the base split writes (the targets' box grown by
    /// the patch radius and, without a donor region, the donor radius), so every boundary value is
    /// one the split computed. Only targets are written; the other unknowns are solved and dropped.
    /// </summary>
    private static float[] MembraneUnknowns(float[] targets, float[] dropped, DonorRules rules, int w, int h, int patch)
    {
        int minX = w, minY = h, maxX = -1, maxY = -1;
        var queue = new Queue<int>();
        var unknown = (float[])targets.Clone();
        for (var i = 0; i < unknown.Length; i++)
        {
            if (unknown[i] <= 0)
                continue;
            queue.Enqueue(i);
            int x = i % w, y = i / w;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }
        if (maxX < 0)
            return unknown;
        var margin = patch / 2 + 1 + (rules.HasRegion ? 0 : (int)Math.Ceiling(rules.Radius));
        int x0 = Math.Max(0, minX - margin), y0 = Math.Max(0, minY - margin);
        int x1 = Math.Min(w - 1, maxX + margin), y1 = Math.Min(h - 1, maxY + margin);
        while (queue.Count > 0)
        {
            var i = queue.Dequeue();
            int x = i % w, y = i / w;
            void Visit(int nx, int ny)
            {
                if (nx < x0 || nx > x1 || ny < y0 || ny > y1)
                    return;
                var j = ny * w + nx;
                if (unknown[j] > 0 || dropped[j] <= 0 || rules.Island(j) != rules.Island(i))
                    return;
                unknown[j] = 1f;
                queue.Enqueue(j);
            }
            Visit(x - 1, y);
            Visit(x + 1, y);
            Visit(x, y - 1);
            Visit(x, y + 1);
        }
        return unknown;
    }

    private static PlanarImage Compose(Work item, DonorRules rules, int[] donor, float[] alpha, float[]? angle)
    {
        var source = item.Planes;
        var result = source.Clone();
        int w = source.Width, h = source.Height;
        var baseLayer = item.Base!;
        var detail = item.Layers.Detail;
        var rotate = item.Normal is not null && angle is not null;
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                if (!rules.IsTarget(i))
                    continue;
                var d = donor[i];
                var a = alpha[i];
                if (rotate)
                {
                    float dp = 0, dq = 0;
                    if (d >= 0)
                    {
                        var (sin, cos) = MathF.SinCos(angle![i]);
                        dp = detail[0][d] * cos - detail[1][d] * sin;
                        dq = detail[0][d] * sin + detail[1][d] * cos;
                    }
                    Blend(result[0], source[0], i, baseLayer[0][i] + dp, a);
                    Blend(result[1], source[1], i, baseLayer[1][i] + dq, a);
                    continue;
                }
                for (var c = 0; c < source.Channels; c++)
                    Blend(result[c], source[c], i, baseLayer[c][i] + (d >= 0 ? detail[c][d] : 0f), a);
            }
        });
        return result;
    }

    private static void Blend(float[] result, float[] source, int i, float filled, float alpha) =>
        result[i] = alpha >= 1f ? filled : source[i] + alpha * (filled - source[i]);

    private static string Name(FillMapKind kind) => kind.ToString().ToLowerInvariant();

    private sealed class Work(FillMap map, NormalMap? normal, PlanarImage planes, FrequencyLayers layers)
    {
        public FillMap Map { get; } = map;

        public NormalMap? Normal { get; } = normal;

        /// <summary>The planes being edited: slopes for normals, colour channels otherwise.</summary>
        public PlanarImage Planes { get; } = planes;

        public FrequencyLayers Layers { get; } = layers;

        public PlanarImage? Base { get; set; }

        public PlanarImage? Edited { get; set; }

        public int CorrectionPasses { get; set; }
    }
}
