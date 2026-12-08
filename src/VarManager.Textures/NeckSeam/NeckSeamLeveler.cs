using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.NeckSeam;

/// <summary>The map types the neck seam leveling handles (SPEC 7.1). Normal maps are T6-2's.</summary>
public static class SeamMapKind
{
    public const string Diffuse = "diffuse";
    public const string Specular = "specular";
    public const string Gloss = "gloss";

    public static readonly IReadOnlyList<string> All = [Diffuse, Specular, Gloss];
}

/// <summary>One map type of the two tiles: the kept face tile's map and the new torso tile's map.</summary>
public sealed record SeamMapPair(string Kind, PlanarImage Face, PlanarImage Torso);

/// <summary>One map leveled: the new face and torso maps, the band means the correction came from, and the measured step.</summary>
public sealed class LeveledMap
{
    internal LeveledMap(string kind, PlanarImage face, PlanarImage torso, float[] faceBefore, float[] torsoBefore,
        float[] faceAfter, float[] torsoAfter, float[] delta, int channels, float[] stepBefore, float[] stepAfter)
    {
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

    /// <summary>The leveled channels: L, a, b for diffuse; R, G, B (or one grey plane) for specular and gloss.</summary>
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
    /// grey maps as R = G = B, depth <see cref="SeamCheck.DefaultDepth"/>), before leveling.
    /// </summary>
    public float[] StepBefore { get; }

    /// <summary>The same after leveling.</summary>
    public float[] StepAfter { get; }
}

/// <summary>The result of <see cref="NeckSeamLeveler.Level"/>.</summary>
public sealed class NeckSeamResult
{
    internal NeckSeamResult(SeamTable table, int[] samples, bool[] measured, float[] positionsCm, SeamSide face, SeamSide torso,
        IReadOnlyList<LeveledMap> maps, float smoothSigmaMm, float faceFalloffMm, float torsoFalloffMm)
    {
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
            if (pair.Kind == SeamMapKind.Diffuse && (pair.Face.Channels < 3 || pair.Torso.Channels < 3))
                throw new ArgumentException("The diffuse maps must be colour (RGB).", nameof(maps));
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
        var depth = SeamCheck.DefaultDepth(face.Resolution);

        var results = new List<LeveledMap>();
        foreach (var pair in maps)
        {
            var channels = LevelChannels(pair);
            var faceWork = Work(pair.Face, faceSide.Region, pair.Kind, channels);
            var torsoWork = Work(pair.Torso, torsoSide.Region, pair.Kind, channels);
            var faceBefore = BandMeans(faceWork, faceSide, faceBand, baseSigma);
            var torsoBefore = BandMeans(torsoWork, torsoSide, torsoBand, baseSigma);
            var delta = Smooth(positions, faceBefore, torsoBefore, channels, sigmaMm);

            var faceOut = Apply(pair.Face, faceWork, faceSide, delta, options.FaceShare, faceFalloff, pair.Kind, channels);
            var torsoOut = Apply(pair.Torso, torsoWork, torsoSide, delta, -(1f - options.FaceShare), torsoFalloff, pair.Kind, channels);

            var faceAfter = BandMeans(Work(faceOut, faceSide.Region, pair.Kind, channels), faceSide, faceBand, baseSigma);
            var torsoAfter = BandMeans(Work(torsoOut, torsoSide.Region, pair.Kind, channels), torsoSide, torsoBand, baseSigma);
            var stepBefore = SeamCheck.DeltaE(facePlacement, pair.Face, torsoPlacement, pair.Torso, depth);
            var stepAfter = SeamCheck.DeltaE(facePlacement, faceOut, torsoPlacement, torsoOut, depth);
            results.Add(new LeveledMap(pair.Kind, faceOut, torsoOut, faceBefore, torsoBefore, faceAfter, torsoAfter, delta, channels, stepBefore, stepAfter));
        }
        return new NeckSeamResult(table, samples, measured, positions, faceSide, torsoSide, results, sigmaMm, faceFalloff, torsoFalloff);
    }

    /// <summary>
    /// The other seams between the face and torso tiles (UV cuts inside a tile, and differently named
    /// cross-tile seams) where they come within the correction's reach: their step before and after,
    /// from the actual partner texels (<see cref="SeamCheck"/>), for one leveled map. A good leveling
    /// leaves them as they were.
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
            var before = SeamCheck.DeltaE(table, seam, near, t => Images(t, false), depth);
            var after = SeamCheck.DeltaE(table, seam, near, t => Images(t, true), depth);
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
    /// added to every texel of the region within D (gutter texels by their nearest island texel), then
    /// re-padded around the edit. Every other texel keeps its source value bit for bit.
    /// </summary>
    private static PlanarImage Apply(PlanarImage source, PlanarImage work, SeamSide side, float[] delta, float share, float falloffMm,
        string kind, int channels)
    {
        var result = source.Clone();
        var region = side.Region;
        if (region.IsEmpty || share == 0f)
            return result;
        int rw = region.Width, rh = region.Height, w = side.Width;
        var edited = new bool[rw * rh];
        Parallel.For(0, rh, row =>
        {
            Span<float> value = stackalloc float[channels];
            for (var col = 0; col < rw; col++)
            {
                var i = (region.Y + row) * w + region.X + col;
                var d = side.DistanceMm[i];
                var k = side.NearestSample[i];
                if (k < 0 || !(d < falloffMm) || float.IsNaN(delta[k * channels]))
                    continue;
                var x = d / falloffMm;
                var weight = share * (1f - x * x * (3f - 2f * x)) * side.Fade[i];
                if (weight == 0f)
                    continue;
                var j = row * rw + col;
                for (var c = 0; c < channels; c++)
                    value[c] = work[c][j] + weight * delta[k * channels + c];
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
