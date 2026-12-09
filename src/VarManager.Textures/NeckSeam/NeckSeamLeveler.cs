using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.NeckSeam;

/// <summary>The map types the neck seam leveling handles (SPEC 7.1, and normal maps from 7.2).</summary>
public static class SeamMapKind
{
    public const string Diffuse = "diffuse";
    public const string Specular = "specular";
    public const string Gloss = "gloss";
    public const string Normal = "normal";

    public static readonly IReadOnlyList<string> All = [Diffuse, Specular, Gloss, Normal];
}

/// <summary>One map type of the two tiles: the kept face tile's map and the new torso tile's map.</summary>
public sealed record SeamMapPair(string Kind, PlanarImage Face, PlanarImage Torso);

/// <summary>One map leveled: the new face and torso maps, the band means the correction came from, and the measured step.</summary>
public sealed class LeveledMap
{
    internal LeveledMap(string kind, PlanarImage face, PlanarImage torso, float[] faceBefore, float[] torsoBefore,
        float[] faceAfter, float[] torsoAfter, float[] delta, int channels, float[] stepBefore, float[] stepAfter,
        DetailStrength? faceDetailBefore, DetailStrength? torsoDetailBefore, DetailStrength? faceDetailAfter, DetailStrength? torsoDetailAfter,
        float[][]? detailRatio)
    {
        FaceDetailBefore = faceDetailBefore;
        TorsoDetailBefore = torsoDetailBefore;
        FaceDetailAfter = faceDetailAfter;
        TorsoDetailAfter = torsoDetailAfter;
        DetailRatio = detailRatio;
        Kind = kind;
        Face = face;
        Torso = torso;
        FaceBefore = faceBefore;
        TorsoBefore = torsoBefore;
        FaceAfter = faceAfter;
        TorsoAfter = torsoAfter;
        SmoothedDelta = delta;
        Channels = channels;
        StepBefore = stepBefore;
        StepAfter = stepAfter;
    }

    public string Kind { get; }

    public PlanarImage Face { get; }

    public PlanarImage Torso { get; }

    /// <summary>
    /// The leveled channels: L, a, b for diffuse; R, G, B (or one grey plane) for specular and gloss;
    /// for normal maps the 3D tilt x, y, z (slopes through each tile's frame, see <see cref="SeamDetail"/>).
    /// </summary>
    public int Channels { get; }

    /// <summary>Per sample and channel (k · Channels + c): band mean of the face base layer before; NaN where the band is empty.</summary>
    public float[] FaceBefore { get; }

    public float[] TorsoBefore { get; }

    public float[] FaceAfter { get; }

    public float[] TorsoAfter { get; }

    /// <summary>Per sample and channel: Δ(t) = torso − face after smoothing along the seam (NaN where nothing is in reach).</summary>
    public float[] SmoothedDelta { get; }

    /// <summary>
    /// Per sample: the step across the seam measured from the texels (<see cref="SeamCheck"/>, ΔE76,
    /// grey maps as R = G = B, depth <see cref="SeamCheck.DefaultDepth"/>), before leveling. For normal
    /// maps the angle in degrees between the two sides' mean normals over the same depth.
    /// </summary>
    public float[] StepBefore { get; }

    /// <summary>The same after leveling.</summary>
    public float[] StepAfter { get; }

    /// <summary>The face band's detail strength before detail leveling (SPEC 7.2); null when it was off.</summary>
    public DetailStrength? FaceDetailBefore { get; }

    public DetailStrength? TorsoDetailBefore { get; }

    public DetailStrength? FaceDetailAfter { get; }

    public DetailStrength? TorsoDetailAfter { get; }

    /// <summary>
    /// Per detail band (<see cref="NeckSeamLeveler.DetailBandSigmas"/>, finest first), per sample:
    /// σ_torso / σ_face smoothed along the seam and capped, the gains came from (NaN where unknown); null when off.
    /// </summary>
    public float[][]? DetailRatio { get; }

    /// <summary>Face detail RMS over torso detail RMS in the bands (the leveler's own split), over the samples given (all when null).</summary>
    public double DetailRatioFaceOverTorso(bool after, bool[]? include = null)
    {
        var face = after ? FaceDetailAfter : FaceDetailBefore;
        var torso = after ? TorsoDetailAfter : TorsoDetailBefore;
        return face is null || torso is null ? double.NaN : face.Rms(include) / torso.Rms(include);
    }
}

/// <summary>The result of <see cref="NeckSeamLeveler.Level"/>.</summary>
public sealed class NeckSeamResult
{
    internal NeckSeamResult(SeamTable table, int[] samples, bool[] measured, float[] positionsCm, SeamSide face, SeamSide torso,
        IReadOnlyList<LeveledMap> maps, float smoothSigmaMm, float faceFalloffMm, float torsoFalloffMm, Normals.NormalConvention normalConvention)
    {
        NormalConvention = normalConvention;
        FaceFalloffMm = faceFalloffMm;
        TorsoFalloffMm = torsoFalloffMm;
        Table = table;
        Samples = samples;
        Measured = measured;
        PositionsCm = positionsCm;
        Face = face;
        Torso = torso;
        Maps = maps;
        SmoothSigmaMm = smoothSigmaMm;
    }

    public SeamTable Table { get; }

    /// <summary>How the normal maps were decoded and encoded.</summary>
    public Normals.NormalConvention NormalConvention { get; }

    /// <summary>The seam table samples leveled (every face|torso sample), in table order.</summary>
    public int[] Samples { get; }

    /// <summary>Per sample: on the measured part (the neck), or every sample when the table has no neck part.</summary>
    public bool[] Measured { get; }

    /// <summary>x, y, z in cm per sample.</summary>
    public float[] PositionsCm { get; }

    public SeamSide Face { get; }

    public SeamSide Torso { get; }

    public IReadOnlyList<LeveledMap> Maps { get; }

    /// <summary>σ of the smoothing along the seam, in mm on the mesh.</summary>
    public float SmoothSigmaMm { get; }

    /// <summary>D on the face tile in mm on the mesh (3D distance): falloff × s face texels.</summary>
    public float FaceFalloffMm { get; }

    /// <summary>D on the torso tile in mm: falloff × s torso texels.</summary>
    public float TorsoFalloffMm { get; }

    /// <summary>The longer of the two reaches.</summary>
    public float FalloffMm => Math.Max(FaceFalloffMm, TorsoFalloffMm);

    public LeveledMap? Map(string kind) => Maps.FirstOrDefault(m => m.Kind == kind);

    /// <summary>The indices (into <see cref="Samples"/>) of the measured part, in order.</summary>
    public int[] MeasuredSamples() => Enumerable.Range(0, Samples.Length).Where(k => Measured[k]).ToArray();

    /// <summary>Mean measured step (<see cref="LeveledMap.StepBefore"/> / <see cref="LeveledMap.StepAfter"/>) over the neck, or every sample.</summary>
    public double MeanStep(string kind, bool after, bool measuredOnly = true)
    {
        var map = Map(kind) ?? throw new ArgumentException($"No {kind} map was leveled.", nameof(kind));
        return SeamCheck.Mean(after ? map.StepAfter : map.StepBefore, measuredOnly ? Measured : null);
    }
}

/// <summary>
/// Neck seam color leveling (docs/phase2/SPEC.md 7.1): evens out the tone step between the kept
/// face tile and the new torso tile along every <c>face|torso</c> seam sample.
/// </summary>
/// <remarks>
/// Per map type, with one shared seam geometry (texture rule 6):
/// <list type="number">
/// <item>Base layer: a masked Gaussian (σ = band) over the seam's own islands, in Lab for diffuse
/// and in the stored values for specular and gloss.</item>
/// <item>Each sample averages the base layer over its band: the texels of its own island within
/// band × s (3D, on the mesh) whose nearest seam sample it is. Δ = torso − face.</item>
/// <item>Δ(t) is smoothed along the seam with a Gaussian of σ = smoothing × s texels, measured as 3D
/// distance between samples (so the neck, ear and hairline parts join up).</item>
/// <item>Each texel within D = falloff × s of the seam, measured in 3D on the mesh, takes its nearest
/// sample's Δ times 1 − smoothstep(d / D): the face gets +α·Δ, the torso −(1 − α)·Δ. D and the band
/// are × s texels of each tile's own scale, so the face keeps all but 120 × s of its texels. Because
/// the distance is 3D, both sides of any UV cut inside a tile get the same correction. Gutter texels
/// within <see cref="GutterPixels"/> × s of an island follow their nearest island texel, fading out
/// (maps often paint skin into the gutter).</item>
/// <item>Texels the correction doesn't reach are copied bit-identical; the edit is re-padded into
/// the gutter around it (texture rule 4).</item>
/// </list>
/// Texel sizes in mm come from each tile's texel size along the seam on the mesh. Everything is deterministic: per-texel work in parallel, every sum in a fixed order.
/// </remarks>
public static class NeckSeamLeveler
{
    /// <summary>
    /// The face|torso samples of the table, in table order, and which of them are on the neck part.
    /// Throws when the table has no face|torso seam between the face and torso tiles.
    /// </summary>
    public static (int[] Samples, bool[] Measured) SelectSamples(SeamTable table)
    {
        int face = table.TileIndex(NeckSeamOptions.FaceTile), torso = table.TileIndex(NeckSeamOptions.TorsoTile);
        var seams = table.Named(NeckSeamOptions.SeamName)
            .Where(s => (s.TileA == face && s.TileB == torso) || (s.TileA == torso && s.TileB == face))
            .OrderBy(s => s.Id)
            .ToList();
        if (seams.Count == 0 || seams.Sum(s => s.SampleCount) == 0)
            throw new ArgumentException($"The seam table has no {NeckSeamOptions.SeamName} seam between the face and torso tiles.", nameof(table));
        var anyNeck = seams.Any(IsMeasured);
        var samples = new List<int>();
        var measured = new List<bool>();
        foreach (var seam in seams)
        {
            foreach (var i in table.SamplesOf(seam))
            {
                samples.Add(i);
                measured.Add(!anyNeck || IsMeasured(seam));
            }
        }
        return (samples.ToArray(), measured.ToArray());

        static bool IsMeasured(Seam s) => string.Equals(s.Part, NeckSeamOptions.MeasuredPart, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Levels every map pair across the face|torso seams. Inputs are never changed.</summary>
    public static NeckSeamResult Level(SeamTable table, UvTileMaps face, UvTileMaps torso, IReadOnlyList<SeamMapPair> maps, NeckSeamOptions? options = null)
    {
        options ??= new NeckSeamOptions();
        options.Validate();
        if (!string.Equals(face.Tile, NeckSeamOptions.FaceTile, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The face maps are for the {face.Tile} tile.", nameof(face));
        if (!string.Equals(torso.Tile, NeckSeamOptions.TorsoTile, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The torso maps are for the {torso.Tile} tile.", nameof(torso));
        if (maps.Count == 0)
            throw new ArgumentException("Give at least one map pair.", nameof(maps));
        foreach (var pair in maps)
        {
            if (!SeamMapKind.All.Contains(pair.Kind))
                throw new ArgumentException($"Map kind \"{pair.Kind}\" isn't one of {string.Join(", ", SeamMapKind.All)}.", nameof(maps));
            if (maps.Count(m => m.Kind == pair.Kind) > 1)
                throw new ArgumentException($"Two {pair.Kind} pairs.", nameof(maps));
            Check(pair.Face, face, "face", pair.Kind);
            Check(pair.Torso, torso, "torso", pair.Kind);
            if (pair.Kind is SeamMapKind.Diffuse or SeamMapKind.Normal && (pair.Face.Channels < 3 || pair.Torso.Channels < 3))
                throw new ArgumentException($"The {pair.Kind} maps must have 3 or 4 channels.", nameof(maps));
        }

        var (samples, measured) = SelectSamples(table);
        var positions = new float[3 * samples.Length];
        for (var k = 0; k < samples.Length; k++)
            Array.Copy(table.PositionCm, 3 * samples[k], positions, 3 * k, 3);
        var facePlacement = SeamPlacement.Build(face, table, samples);
        var torsoPlacement = SeamPlacement.Build(torso, table, samples);

        // Pixel sizes in mm, per tile (SPEC 7.1: band and D are × s texels of each side's own tile): × s
        // texels at the texel size that tile has along the seam. The face tile is denser, so the face
        // side's reach is shorter in mm than the torso side's. A UV cut inside one tile has both its
        // sides on that tile, at one scale, so it stays continuous.
        var s = NeckSeamOptions.Scale(face.Resolution);
        var faceMm = Scale(facePlacement.TexelSizeMm, torsoPlacement.TexelSizeMm) * s;
        var torsoMm = Scale(torsoPlacement.TexelSizeMm, facePlacement.TexelSizeMm) * s;
        if (!(faceMm > 0) || !float.IsFinite(faceMm) || !(torsoMm > 0) || !float.IsFinite(torsoMm))
            throw new ArgumentException("No seam sample lies on a triangle of the face or torso tile, so the seam's scale is unknown.", nameof(table));
        var sigmaMm = options.SmoothPixels * (faceMm + torsoMm) / 2; // along the seam: one curve for both sides
        var baseSigma = options.BandPixels * s; // texels
        var gutterReach = GutterPixels * s; // texels
        var margin = Math.Max(Math.Max((int)MathF.Ceiling(3 * baseSigma) + 2, 2 * EdgePadding.RadiusFor(face.Resolution) + 4),
            (int)MathF.Ceiling(gutterReach) + 2);
        var faceSide = SeamSide.Build(facePlacement, positions, options.FalloffPixels * faceMm, margin, gutterReach);
        var torsoSide = SeamSide.Build(torsoPlacement, positions, options.FalloffPixels * torsoMm, margin, gutterReach);
        float faceFalloff = options.FalloffPixels * faceMm, torsoFalloff = options.FalloffPixels * torsoMm;
        float faceBand = options.BandPixels * faceMm, torsoBand = options.BandPixels * torsoMm;
        float faceDetailBand = options.DetailBandPixels * faceMm, torsoDetailBand = options.DetailBandPixels * torsoMm;
        var depth = SeamCheck.DefaultDepth(face.Resolution);

        var convention = options.NormalConvention;
        var results = new List<LeveledMap>();
        foreach (var pair in maps)
        {
            options.Cancellation.ThrowIfCancellationRequested();
            var normal = pair.Kind == SeamMapKind.Normal;
            var channels = normal ? 3 : LevelChannels(pair);
            var faceIn = Prepare(pair.Face, faceSide, pair.Kind, channels, convention);
            var torsoIn = Prepare(pair.Torso, torsoSide, pair.Kind, channels, convention);
            var faceBefore = BandMeans(faceIn.Work, faceSide, faceBand, baseSigma);
            var torsoBefore = BandMeans(torsoIn.Work, torsoSide, torsoBand, baseSigma);

            // SPEC 7.2: detail strength in each band, smoothed along the seam like Δ; the face's detail
            // takes r^β at the seam and the torso's r^−(1−β), r = σ_torso/σ_face, both fading to 1 at D.
            // Done per frequency band (see DetailBandSigmas), so fine pores and coarser mottling each meet.
            var bandSigmas = DetailBandSigmas(normal ? NormalSlopes.ShapeSigmaAt4096 : options.DetailSigmaPixels, s);
            PlanarImage[]? faceBands = null, torsoBands = null;
            DetailStrength? faceStrength = null, torsoStrength = null;
            float[][]? ratios = null, faceGains = null, torsoGains = null;
            if (options.LevelDetail)
            {
                faceBands = SeamDetail.Split(faceIn.DetailSource, faceSide, bandSigmas);
                torsoBands = SeamDetail.Split(torsoIn.DetailSource, torsoSide, bandSigmas);
                var faceBandStrength = faceBands.Select(b => SeamDetail.Band(SeamDetail.Energy(b, pair.Kind), faceSide, faceDetailBand)).ToList();
                var torsoBandStrength = torsoBands.Select(b => SeamDetail.Band(SeamDetail.Energy(b, pair.Kind), torsoSide, torsoDetailBand)).ToList();
                faceStrength = DetailStrength.Total(faceBandStrength);
                torsoStrength = DetailStrength.Total(torsoBandStrength);
                var cap = MathF.Log(options.MaxDetailGain);
                ratios = new float[bandSigmas.Length][];
                faceGains = new float[bandSigmas.Length][];
                torsoGains = new float[bandSigmas.Length][];
                for (var band = 0; band < bandSigmas.Length; band++)
                {
                    var faceSigma = SeamDetail.Smooth(positions, faceBandStrength[band], sigmaMm);
                    var torsoSigma = SeamDetail.Smooth(positions, torsoBandStrength[band], sigmaMm);
                    var logRatio = new float[samples.Length];
                    for (var k = 0; k < samples.Length; k++)
                        logRatio[k] = faceSigma[k] > 0 && torsoSigma[k] > 0 ? Math.Clamp(MathF.Log(torsoSigma[k] / faceSigma[k]), -cap, cap) : float.NaN;
                    ratios[band] = logRatio.Select(MathF.Exp).ToArray();
                    faceGains[band] = new float[samples.Length];
                    torsoGains[band] = new float[samples.Length];
                    for (var k = 0; k < samples.Length; k++)
                        (faceGains[band][k], torsoGains[band][k]) = SplitGain(logRatio[k], options);
                }
            }

            // The bands overlap (Gaussian splits), so raising one band and lowering its neighbours partly
            // cancels when the output is split again. A few fixed-point passes fix that: each pass measures
            // every band's remaining ratio on the output and adds its log to the gains, which are then
            // applied to the source again.
            PlanarImage faceDetailed = pair.Face, torsoDetailed = pair.Torso;
            List<DetailStrength>? faceAfterBands = null, torsoAfterBands = null;
            for (var pass = 0; options.LevelDetail; pass++)
            {
                options.Cancellation.ThrowIfCancellationRequested();
                faceDetailed = Apply(pair.Face, faceIn, faceBands, options.DetailShare == 0f ? null : faceGains, faceSide, null,
                    0f, faceFalloff, faceDetailBand, pair.Kind, channels, convention);
                torsoDetailed = Apply(pair.Torso, torsoIn, torsoBands, options.DetailShare == 1f ? null : torsoGains, torsoSide, null,
                    0f, torsoFalloff, torsoDetailBand, pair.Kind, channels, convention);
                faceAfterBands = BandStrengths(Prepare(faceDetailed, faceSide, pair.Kind, channels, convention), faceSide, faceDetailBand, bandSigmas, pair.Kind);
                torsoAfterBands = BandStrengths(Prepare(torsoDetailed, torsoSide, pair.Kind, channels, convention), torsoSide, torsoDetailBand, bandSigmas, pair.Kind);
                if (pass == DetailRefinements)
                    break;
                var cap = MathF.Log(options.MaxDetailGain);
                for (var band = 0; band < bandSigmas.Length; band++)
                {
                    var faceSigma = SeamDetail.Smooth(positions, faceAfterBands[band], sigmaMm);
                    var torsoSigma = SeamDetail.Smooth(positions, torsoAfterBands[band], sigmaMm);
                    for (var k = 0; k < samples.Length; k++)
                    {
                        if (!(faceSigma[k] > 0 && torsoSigma[k] > 0) || !float.IsFinite(faceGains![band][k]))
                            continue;
                        // The total log ratio the gains carry, plus what is still left, within the cap,
                        // split again between the sides.
                        var total = faceGains[band][k] - torsoGains![band][k] + MathF.Log(torsoSigma[k] / faceSigma[k]);
                        (faceGains[band][k], torsoGains[band][k]) = SplitGain(Math.Clamp(total, -cap, cap), options);
                    }
                }
            }

            // Then the tone (SPEC 7.1; for normal maps the base tilt), with Δ measured on the detail-leveled
            // maps: near an island's edge a band isn't zero-mean (a one-sided blur over a tone gradient), so
            // scaling it shifts the edge's tone a little, and Δ taken from the source would miss that.
            var faceMid = options.LevelDetail ? Prepare(faceDetailed, faceSide, pair.Kind, channels, convention) : faceIn;
            var torsoMid = options.LevelDetail ? Prepare(torsoDetailed, torsoSide, pair.Kind, channels, convention) : torsoIn;
            var delta = Smooth(positions, options.LevelDetail ? BandMeans(faceMid.Work, faceSide, faceBand, baseSigma) : faceBefore,
                options.LevelDetail ? BandMeans(torsoMid.Work, torsoSide, torsoBand, baseSigma) : torsoBefore, channels, sigmaMm);
            var faceOut = Apply(faceDetailed, faceMid, null, null, faceSide, delta, options.FaceShare, faceFalloff, faceDetailBand, pair.Kind, channels, convention);
            var torsoOut = Apply(torsoDetailed, torsoMid, null, null, torsoSide, delta, -(1f - options.FaceShare), torsoFalloff, torsoDetailBand, pair.Kind, channels, convention);

            var faceAfterPrep = Prepare(faceOut, faceSide, pair.Kind, channels, convention);
            var torsoAfterPrep = Prepare(torsoOut, torsoSide, pair.Kind, channels, convention);
            var faceAfter = BandMeans(faceAfterPrep.Work, faceSide, faceBand, baseSigma);
            var torsoAfter = BandMeans(torsoAfterPrep.Work, torsoSide, torsoBand, baseSigma);
            var faceStrengthAfter = faceAfterBands is null ? null : DetailStrength.Total(faceAfterBands);
            var torsoStrengthAfter = torsoAfterBands is null ? null : DetailStrength.Total(torsoAfterBands);
            var stepBefore = normal
                ? SeamDetail.NormalStep(facePlacement, pair.Face, torsoPlacement, pair.Torso, depth, convention)
                : SeamCheck.DeltaE(facePlacement, pair.Face, torsoPlacement, pair.Torso, depth);
            var stepAfter = normal
                ? SeamDetail.NormalStep(facePlacement, faceOut, torsoPlacement, torsoOut, depth, convention)
                : SeamCheck.DeltaE(facePlacement, faceOut, torsoPlacement, torsoOut, depth);
            results.Add(new LeveledMap(pair.Kind, faceOut, torsoOut, faceBefore, torsoBefore, faceAfter, torsoAfter, delta, channels, stepBefore, stepAfter,
                faceStrength, torsoStrength, faceStrengthAfter, torsoStrengthAfter, ratios));
        }
        return new NeckSeamResult(table, samples, measured, positions, faceSide, torsoSide, results, sigmaMm, faceFalloff, torsoFalloff, convention);
    }

    /// <summary>
    /// The other seams between the face and torso tiles (UV cuts inside a tile, and differently named
    /// cross-tile seams) where they come within the correction's reach: their step before and after,
    /// from the actual partner texels (<see cref="SeamCheck"/>; for normal maps the angle between the
    /// sides' mean normals in degrees), for one leveled map. A good leveling leaves them as they were.
    /// </summary>
    /// <param name="source">The maps as given, for the same kind.</param>
    /// <param name="depth">Texels averaged on each side; 1 = the partner texels themselves.</param>
    public static IReadOnlyList<SeamStepChange> OtherSeams(NeckSeamResult result, SeamMapPair source, int depth = 1)
    {
        var leveled = result.Map(source.Kind) ?? throw new ArgumentException($"No {source.Kind} map was leveled.", nameof(source));
        var table = result.Table;
        int face = table.TileIndex(NeckSeamOptions.FaceTile), torso = table.TileIndex(NeckSeamOptions.TorsoTile);
        var tree = new PointTree(result.PositionsCm.Select(v => v * 10f).ToArray());
        var changes = new List<SeamStepChange>();
        foreach (var seam in table.Seams)
        {
            if (string.Equals(seam.Name, NeckSeamOptions.SeamName, StringComparison.OrdinalIgnoreCase)
                || (seam.TileA != face && seam.TileA != torso) || (seam.TileB != face && seam.TileB != torso))
                continue;
            var near = table.SamplesOf(seam).Where(i => tree.Nearest(table.PositionCm[3 * i] * 10f, table.PositionCm[3 * i + 1] * 10f,
                table.PositionCm[3 * i + 2] * 10f, result.FalloffMm, out _) >= 0).ToList();
            if (near.Count == 0)
                continue;
            (UvTileMaps, PlanarImage) Images(string tile, bool after) =>
                string.Equals(tile, NeckSeamOptions.FaceTile, StringComparison.OrdinalIgnoreCase)
                    ? (result.Face.Maps, after ? leveled.Face : source.Face)
                    : (result.Torso.Maps, after ? leveled.Torso : source.Torso);
            float[] Step(bool after)
            {
                if (source.Kind != SeamMapKind.Normal)
                    return SeamCheck.DeltaE(table, seam, near, t => Images(t, after), depth);
                var (mapsA, imageA) = Images(table.TileNames[seam.TileA], after);
                var (mapsB, imageB) = Images(table.TileNames[seam.TileB], after);
                return SeamDetail.NormalStep(SeamPlacement.Build(mapsA, table, near, sideA: true), imageA,
                    SeamPlacement.Build(mapsB, table, near, sideA: false), imageB, depth, result.NormalConvention);
            }
            var before = Step(false);
            var after = Step(true);
            double maxAdded = 0;
            for (var k = 0; k < before.Length; k++)
            {
                if (float.IsFinite(before[k]) && float.IsFinite(after[k]))
                    maxAdded = Math.Max(maxAdded, after[k] - before[k]);
            }
            changes.Add(new SeamStepChange(seam.Label, near.Count, SeamCheck.Mean(before), SeamCheck.Mean(after), maxAdded));
        }
        return changes;
    }

    /// <summary>
    /// Per neck seam sample: the angle in degrees between the face side's and the torso side's mean
    /// normal over the first <paramref name="depth"/> texels, each taken into 3D through its own
    /// tile's frame (the normal maps' step, as <see cref="LeveledMap.StepBefore"/> gives it).
    /// </summary>
    public static float[] NormalStep(NeckSeamResult result, PlanarImage face, PlanarImage torso, int depth) =>
        SeamDetail.NormalStep(result.Face.Placement, face, result.Torso.Placement, torso, depth, result.NormalConvention);

    /// <summary>How far (texels × s) painted-in gutter follows its edited island, fading out.</summary>
    public const float GutterPixels = 64f;

    /// <summary>A tile's texel size along the seam, or the other tile's when none of its samples lies on a triangle.</summary>
    private static float Scale(float own, float other) => float.IsNaN(own) ? other : own;

    private static void Check(PlanarImage image, UvTileMaps maps, string side, string kind)
    {
        if (image.Width != maps.Resolution || image.Height != maps.Resolution)
            throw new ArgumentException($"The {side} {kind} map is {image.Width}x{image.Height}; the tile maps are {maps.Resolution}x{maps.Resolution}.");
    }

    /// <summary>Diffuse: L, a, b. Specular and gloss: the colour channels (alpha is never touched).</summary>
    private static int LevelChannels(SeamMapPair pair) =>
        pair.Kind == SeamMapKind.Diffuse ? 3 : Math.Min(Colour(pair.Face), Colour(pair.Torso));

    private static int Colour(PlanarImage image) => image.Channels >= 3 ? 3 : 1;

    /// <summary>
    /// One side's map over the region, ready to level: <c>Work</c> is what the base is leveled in (Lab
    /// for diffuse, the stored channels for specular and gloss, the 3D tilt for normals) and
    /// <c>DetailSource</c> what the detail is split from (the same, but the slopes for normals:
    /// detail strength doesn't depend on the frame). <c>Slopes</c> is null except for normals.
    /// </summary>
    private readonly record struct Prepared(PlanarImage Work, PlanarImage DetailSource, PlanarImage? Slopes);

    private static Prepared Prepare(PlanarImage image, SeamSide side, string kind, int channels, NormalConvention convention)
    {
        if (kind != SeamMapKind.Normal)
        {
            var work = Work(image, side.Region, kind, channels);
            return new Prepared(work, work, null);
        }
        var slopes = SeamDetail.RegionSlopes(image, side.Region, convention);
        return new Prepared(SeamDetail.Tilt(slopes, side), slopes, slopes);
    }

    /// <summary>The region of the map in the space the leveling works in (Lab for diffuse).</summary>
    private static PlanarImage Work(PlanarImage image, TexelRect region, string kind, int channels)
    {
        if (region.IsEmpty)
            return new PlanarImage(1, 1, channels);
        var crop = SheetImages.Crop(image, region.X, region.Y, region.Width, region.Height);
        if (kind == SeamMapKind.Diffuse)
            return ColorSpace.SrgbToLab(crop);
        return PlanarImage.FromPlanes(crop.Width, crop.Height, crop.Planes.Take(channels).ToArray());
    }

    /// <summary>
    /// Per sample and channel: the mean of the base layer over the sample's band (texels of its own
    /// island within <paramref name="bandMm"/> whose nearest sample it is); NaN for an empty band.
    /// </summary>
    private static float[] BandMeans(PlanarImage work, SeamSide side, float bandMm, float baseSigma)
    {
        var n = side.SampleCount;
        var channels = work.Channels;
        var result = new float[n * channels];
        Array.Fill(result, float.NaN);
        var region = side.Region;
        if (region.IsEmpty)
            return result;
        var weight = new float[work.PixelCount];
        for (var row = 0; row < region.Height; row++)
        {
            for (var col = 0; col < region.Width; col++)
                weight[row * region.Width + col] = side.InSeamIsland[(region.Y + row) * side.Width + region.X + col] ? 1f : 0f;
        }
        var baseLayer = MaskedGaussian.Blur(work, weight, baseSigma);
        var island = side.Maps.Island;
        var sampleIsland = side.Placement.Island;
        var sums = new double[n * channels];
        var counts = new int[n];
        for (var row = 0; row < region.Height; row++)
        {
            for (var col = 0; col < region.Width; col++)
            {
                var i = (region.Y + row) * side.Width + region.X + col;
                var k = side.NearestSample[i];
                if (k < 0 || island[i] < 0 || island[i] != sampleIsland[k] || !(side.DistanceMm[i] <= bandMm))
                    continue;
                var j = row * region.Width + col;
                for (var c = 0; c < channels; c++)
                    sums[k * channels + c] += baseLayer[c][j];
                counts[k]++;
            }
        }
        for (var k = 0; k < n; k++)
        {
            if (counts[k] == 0)
                continue;
            for (var c = 0; c < channels; c++)
                result[k * channels + c] = (float)(sums[k * channels + c] / counts[k]);
        }
        return result;
    }

    /// <summary>Δ = torso − face per sample, smoothed with a Gaussian over 3D distance between samples (cut at 3σ).</summary>
    private static float[] Smooth(float[] positionsCm, float[] face, float[] torso, int channels, float sigmaMm)
    {
        var n = positionsCm.Length / 3;
        var valid = new bool[n];
        var raw = new float[n * channels];
        for (var k = 0; k < n; k++)
        {
            valid[k] = !float.IsNaN(face[k * channels]) && !float.IsNaN(torso[k * channels]);
            for (var c = 0; c < channels; c++)
                raw[k * channels + c] = valid[k] ? torso[k * channels + c] - face[k * channels + c] : 0f;
        }
        var pos = positionsCm.Select(v => v * 10f).ToArray(); // mm
        var cut2 = 9.0 * sigmaMm * sigmaMm;
        var inv = 1.0 / (2.0 * sigmaMm * sigmaMm);
        var result = new float[n * channels];
        Parallel.For(0, n, k =>
        {
            Span<double> sum = stackalloc double[channels];
            double total = 0;
            for (var j = 0; j < n; j++)
            {
                if (!valid[j])
                    continue;
                double dx = pos[3 * j] - pos[3 * k], dy = pos[3 * j + 1] - pos[3 * k + 1], dz = pos[3 * j + 2] - pos[3 * k + 2];
                var d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > cut2)
                    continue;
                var g = Math.Exp(-d2 * inv);
                total += g;
                for (var c = 0; c < channels; c++)
                    sum[c] += g * raw[j * channels + c];
            }
            for (var c = 0; c < channels; c++)
                result[k * channels + c] = total > 0 ? (float)(sum[c] / total) : float.NaN;
        });
        return result;
    }

    /// <summary>
    /// A copy of <paramref name="source"/> with <paramref name="share"/> · Δ · (1 − smoothstep(d / D))
    /// added to every texel of the region within D (gutter texels by their nearest island texel), and
    /// each detail band of island texels within D scaled by exp(log gain · w): w = 1 up to
    /// <paramref name="holdMm"/> (the band the strength was measured in), then 1 − smoothstep down to 0 at D;
    /// then re-padded around the edit. Every other texel keeps its source value bit for bit. Normal
    /// maps take Δ (a 3D tilt) into each texel's own frame and are encoded as unit normals again.
    /// </summary>
    private static PlanarImage Apply(PlanarImage source, Prepared prepared, PlanarImage[]? bands, float[][]? logGains,
        SeamSide side, float[]? delta, float share, float falloffMm, float holdMm, string kind, int channels, NormalConvention convention)
    {
        var result = source.Clone();
        var region = side.Region;
        if (region.IsEmpty || (share == 0f && logGains is null))
            return result;
        var bandCount = bands?.Length ?? 0;
        var edgeTaper = Math.Max(1f, EdgeTaperPixels * side.Width / 4096f);
        var work = prepared.Work;
        var normal = kind == SeamMapKind.Normal;
        var slopes = prepared.Slopes;
        int rw = region.Width, rh = region.Height, w = side.Width;
        var edited = new bool[rw * rh];
        var island = side.Maps.Island;
        Parallel.For(0, rh, row =>
        {
            Span<float> value = stackalloc float[channels];
            var detailChannels = normal ? 2 : channels;
            Span<float> extra = stackalloc float[detailChannels];
            for (var col = 0; col < rw; col++)
            {
                var i = (region.Y + row) * w + region.X + col;
                var d = side.DistanceMm[i];
                var k = side.NearestSample[i];
                if (k < 0 || !(d < falloffMm))
                    continue;
                var x = d / falloffMm;
                var fall = 1f - x * x * (3f - 2f * x);
                // The detail gain holds its full value over the band its strength was measured in, then fades to 1 at D.
                var xg = d <= holdMm ? 0f : (d - holdMm) / (falloffMm - holdMm);
                var gainFall = 1f - xg * xg * (3f - 2f * xg);
                // The first texels inside an island's edge take the gain gradually: maps often carry a rim or
                // bleed there, and amplifying it would draw a line right at the seam.
                var xe = Math.Clamp((side.EdgeDistance[i] - 0.5f) / edgeTaper, 0f, 1f);
                gainFall *= xe * xe * (3f - 2f * xe);
                var hasDelta = delta is not null && !float.IsNaN(delta[k * channels]);
                var weight = hasDelta ? share * fall * side.Fade[i] : 0f;
                var j = row * rw + col;
                // Σ over bands of (gain − 1) · band, per detail channel (slopes for normals).
                extra.Clear();
                var anyGain = false;
                if (logGains is not null && island[i] >= 0)
                {
                    for (var b = 0; b < bandCount; b++)
                    {
                        if (!float.IsFinite(logGains[b][k]))
                            continue;
                        var g = MathF.Exp(logGains[b][k] * gainFall) - 1f;
                        if (g == 0f)
                            continue;
                        anyGain = true;
                        for (var c = 0; c < detailChannels; c++)
                            extra[c] += g * bands![b][c][j];
                    }
                }
                if (weight == 0f && !anyGain)
                    continue;
                if (normal)
                {
                    float p = slopes![0][j] + extra[0], q = slopes[1][j] + extra[1];
                    if (weight != 0f && SeamDetail.FrameTriangle(side, i) is var t and >= 0)
                    {
                        var (dp, dq) = SeamDetail.FromTilt(side.Maps, t, weight * delta![3 * k], weight * delta[3 * k + 1], weight * delta[3 * k + 2]);
                        p += dp;
                        q += dq;
                    }
                    var (nx, ny, nz) = NormalSlopes.ToVector(p, q);
                    if (convention == NormalConvention.DirectX)
                        ny = -ny;
                    result[0][i] = 0.5f * (nx + 1f);
                    result[1][i] = 0.5f * (ny + 1f);
                    result[2][i] = 0.5f * (nz + 1f);
                    edited[j] = true;
                    continue;
                }
                for (var c = 0; c < channels; c++)
                {
                    value[c] = work[c][j] + (hasDelta ? weight * delta![k * channels + c] : 0f) + extra[c];
                }
                if (kind == SeamMapKind.Diffuse)
                {
                    var (r, g, b) = ColorSpace.LabToSrgb(new Lab(value[0], value[1], value[2]));
                    result[0][i] = (float)Math.Clamp(r, 0, 1);
                    result[1][i] = (float)Math.Clamp(g, 0, 1);
                    result[2][i] = (float)Math.Clamp(b, 0, 1);
                }
                else if (channels == 1 && source.Channels >= 3)
                {
                    for (var c = 0; c < 3; c++)
                        result[c][i] = Math.Clamp(source[c][i] + (value[0] - work[0][j]), 0f, 1f);
                }
                else
                {
                    for (var c = 0; c < channels; c++)
                        result[c][i] = Math.Clamp(value[c], 0f, 1f);
                }
                edited[j] = true;
            }
        });
        Repad(result, side, edited);
        return result;
    }

    /// <summary>
    /// The detail bands' σ in texels, finest first: <paramref name="coarsest"/> × s divided by 3, 9, 27…
    /// (steps of about 1.6 octaves) down to 0.45 × s, kept only where at least 0.5 texel and distinct.
    /// Each band is leveled on its own, because two skins rarely differ by the same factor at every
    /// scale: on the samples the finest pores differed most.
    /// </summary>
    /// <summary>
    /// Splits a log ratio ln(σ_torso/σ_face) into the face's and the torso's log gains (their difference is
    /// the ratio): β to the face, 1 − β to the torso, but no side raised by more than
    /// <see cref="NeckSeamOptions.MaxDetailBoost"/>; the rest goes to the other side as attenuation.
    /// With β 0 or 1 only one side changes, so the boost cap doesn't apply.
    /// </summary>
    internal static (float Face, float Torso) SplitGain(float logRatio, NeckSeamOptions options)
    {
        if (!float.IsFinite(logRatio))
            return (float.NaN, float.NaN);
        var face = options.DetailShare * logRatio;
        var torso = -(1f - options.DetailShare) * logRatio;
        if (options.DetailShare is > 0f and < 1f)
        {
            var boost = MathF.Log(options.MaxDetailBoost);
            if (face > boost)
            {
                torso -= face - boost;
                face = boost;
            }
            else if (torso > boost)
            {
                face -= torso - boost;
                torso = boost;
            }
        }
        return (face, torso);
    }

    public static float[] DetailBandSigmas(float coarsest, float s)
    {
        var sigmas = new List<float>();
        for (var sigma = coarsest; sigma >= 0.45f; sigma /= 3f)
        {
            var texels = sigma * s;
            if (texels >= 0.5f && (sigmas.Count == 0 || texels < sigmas[^1] - 1e-3f))
                sigmas.Add(texels);
        }
        if (sigmas.Count == 0)
            sigmas.Add(Math.Max(0.5f, coarsest * s));
        sigmas.Reverse();
        return sigmas.ToArray();
    }

    /// <summary>
    /// Texels × s over which the detail gain comes in from an island's edge (smoothstep from the
    /// edge texel's centre): the edge texel itself takes about a sixth of it.
    /// </summary>
    public const float EdgeTaperPixels = 2f;

    /// <summary>Fixed-point passes after the first application of the detail gains (see <see cref="Level"/>).</summary>
    public const int DetailRefinements = 2;

    /// <summary>
    /// Per band: the detail strength of a detail-leveled map over the detail band (before the tone
    /// leveling, whose ramp over D a one-sided blur at an island's edge would read as detail).
    /// </summary>
    private static List<DetailStrength> BandStrengths(Prepared output, SeamSide side, float bandMm, float[] sigmas, string kind) =>
        SeamDetail.Split(output.DetailSource, side, sigmas)
            .Select(b => SeamDetail.Band(SeamDetail.Energy(b, kind), side, bandMm)).ToList();


    /// <summary>
    /// Pads the edited islands into the gutter (texture rule 4): the region is padded as a whole, and
    /// only edited gutter texels (whose nearest island texel took the correction) take the result.
    /// </summary>
    private static void Repad(PlanarImage result, SeamSide side, bool[] edited)
    {
        var region = side.Region;
        int rw = region.Width, rh = region.Height, w = side.Width;
        var crop = SheetImages.Crop(result, region.X, region.Y, rw, rh);
        var island = new int[rw * rh];
        for (var row = 0; row < rh; row++)
            Array.Copy(side.Maps.Island, (region.Y + row) * w + region.X, island, row * rw, rw);
        EdgePadding.Apply(crop, island, EdgePadding.RadiusFor(w));
        for (var row = 0; row < rh; row++)
        {
            for (var col = 0; col < rw; col++)
            {
                var j = row * rw + col;
                if (island[j] >= 0 || !edited[j])
                    continue;
                var i = (region.Y + row) * w + region.X + col;
                for (var c = 0; c < result.Channels; c++)
                    result[c][i] = crop[c][j];
            }
        }
    }
}
