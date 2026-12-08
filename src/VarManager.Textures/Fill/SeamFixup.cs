using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Fill;

/// <summary>Settings of <see cref="SeamFixup"/>. Pixel sizes are for a 4096 tile; s = tile width ÷ 4096.</summary>
public sealed record SeamFixOptions
{
    public const float MaxRadius = 256f;

    /// <summary>Depth of the band averaged on each side of a seam sample (SPEC 7.1: 6 px × s); null means that, at least 1.</summary>
    public float? Band { get; init; }

    /// <summary>
    /// Distance from the seam over which the correction fades to 0 on an edited side
    /// (1 − smoothstep(d / falloff)); null means 24 px × s (the base σ of the fill), at least 2.
    /// </summary>
    public float? Falloff { get; init; }

    /// <summary>
    /// σ of the smoothing along the seam, in texels (measured as 3D distance between samples on the
    /// mesh); null means 6 px × s, at least 1; 0 turns it off. It keeps texture detail in the band
    /// means (pores, creases, the partner's own features) from being copied across the seam as
    /// streaks; wider smoothing leaves a little of the step where the fill's feather ends.
    /// </summary>
    public float? Smoothing { get; init; }

    /// <summary>The gutter re-pad width round corrected texels; null means <see cref="EdgePadding.RadiusFor"/> the width.</summary>
    public int? PadRadius { get; init; }

    public void Validate()
    {
        Check(Band, nameof(Band), 0.5f);
        Check(Falloff, nameof(Falloff), 1f);
        Check(Smoothing, nameof(Smoothing), 0f);
        if (PadRadius is { } pad && pad is < 0 or > MultiMapFillOptions.MaxPadRadius)
            throw new ArgumentException($"The padding is 0 to {MultiMapFillOptions.MaxPadRadius} texels, not {pad}.", nameof(PadRadius));
    }

    private static void Check(float? value, string name, float min)
    {
        if (value is { } v && (!float.IsFinite(v) || v < min || v > MaxRadius))
            throw new ArgumentException($"{name} is {min} to {MaxRadius} texels, not {v}.", name);
    }

    public static float DefaultBand(int width) => Math.Max(1f, 6f * width / 4096f);

    public static float DefaultFalloff(int width) => Math.Max(2f, 24f * width / 4096f);

    public static float DefaultSmoothing(int width) => Math.Max(1f, 6f * width / 4096f);
}

/// <summary>
/// One tile for <see cref="SeamFixup.Fix"/>: its index in the seam table, island map, its maps as
/// they are now (after the edit) and, for an edited tile, the same maps before the edit.
/// </summary>
public sealed class SeamFixTile
{
    /// <param name="tile">Index into <see cref="SeamTable.TileNames"/>.</param>
    /// <param name="islands">Per texel the island id (as <see cref="UvTileMaps.Island"/>), −1 for the gutter.</param>
    /// <param name="maps">The tile's maps (at most one of each kind, all the same size); <see cref="FillMap.Image"/> is the map to level.</param>
    /// <param name="sources">
    /// The same maps before the edit, in the same order; null for a partner tile that wasn't edited:
    /// it is read, never changed.
    /// </param>
    /// <param name="frame">
    /// The tile's frame map (<see cref="UvTileMaps.FrameMap"/>: +U and +V in 3D). Needed to compare
    /// normal maps across a seam whose sides have different UV orientation; without it both sides
    /// are taken to share one orientation.
    /// </param>
    public SeamFixTile(int tile, int[] islands, IReadOnlyList<FillMap> maps, IReadOnlyList<PlanarImage>? sources = null, PlanarImage? frame = null)
    {
        ArgumentNullException.ThrowIfNull(islands);
        ArgumentNullException.ThrowIfNull(maps);
        if (maps.Count == 0)
            throw new ArgumentException("Give at least one map.", nameof(maps));
        int w = maps[0].Image.Width, h = maps[0].Image.Height;
        foreach (var map in maps)
        {
            ArgumentNullException.ThrowIfNull(map);
            if (map.Image.Width != w || map.Image.Height != h)
                throw new ArgumentException("A tile's maps must all be the same size.", nameof(maps));
            if (maps.Count(m => m.Kind == map.Kind) > 1)
                throw new ArgumentException($"There are two {map.Kind} maps; give one of each kind.", nameof(maps));
            if (map.Kind == FillMapKind.Normal && map.Image.Channels < 3)
                throw new ArgumentException("The normal map needs R, G and B.", nameof(maps));
        }
        if (islands.Length != w * h)
            throw new ArgumentException($"The island map holds {islands.Length} values; {w}×{h} needs {w * h}.", nameof(islands));
        if (sources is not null)
        {
            if (sources.Count != maps.Count)
                throw new ArgumentException($"Give one source per map ({maps.Count}), not {sources.Count}.", nameof(sources));
            for (var m = 0; m < maps.Count; m++)
            {
                if (sources[m] is not { } s || !s.SameSize(maps[m].Image) || s.Channels != maps[m].Image.Channels)
                    throw new ArgumentException($"Source {m} doesn't match its map's size and channels.", nameof(sources));
            }
        }
        if (frame is not null && (frame.Width != w || frame.Height != h || frame.Channels < 6))
            throw new ArgumentException("The frame map must be the maps' size with +U and +V planes.", nameof(frame));
        Tile = tile;
        Islands = islands;
        Maps = maps;
        Sources = sources;
        Frame = frame;
        Width = w;
        Height = h;
    }

    public int Tile { get; }

    public int[] Islands { get; }

    public IReadOnlyList<FillMap> Maps { get; }

    public IReadOnlyList<PlanarImage>? Sources { get; }

    public PlanarImage? Frame { get; }

    public int Width { get; }

    public int Height { get; }
}

/// <summary>The step across the leveled seam samples for one map kind, before and after the fix-up.</summary>
/// <remarks>
/// Per sample, the step is the difference of the two sides' band means, smoothed along the seam as
/// the fix-up smooths it: the largest channel difference in 8-bit levels (0..255) for diffuse,
/// specular and gloss; the angle in degrees between the two sides' normals, compared in one tangent
/// frame, for normal maps.
/// </remarks>
public sealed class SeamFixMapStats
{
    internal SeamFixMapStats(FillMapKind kind, float[] source, float[] before, float[] after)
    {
        Kind = kind;
        Source = source;
        Before = before;
        After = after;
    }

    public FillMapKind Kind { get; }

    /// <summary>Per leveled sample (in <see cref="SeamFixResult.Samples"/> order): the step in the source, before the edit.</summary>
    public float[] Source { get; }

    /// <summary>The step after the edit, before the fix-up.</summary>
    public float[] Before { get; }

    public float[] After { get; }

    public double MeanSource => Mean(Source);

    public double MeanBefore => Mean(Before);

    public double MeanAfter => Mean(After);

    public double MaxSource => Max(Source);

    public double MaxBefore => Max(Before);

    public double MaxAfter => Max(After);

    private static double Mean(float[] values)
    {
        var finite = values.Where(float.IsFinite).ToList();
        return finite.Count == 0 ? 0 : finite.Average();
    }

    private static double Max(float[] values) => values.Where(float.IsFinite).DefaultIfEmpty(0f).Max();
}

/// <summary>What <see cref="SeamFixup.Fix"/> did.</summary>
public sealed class SeamFixResult
{
    internal SeamFixResult(IReadOnlyList<IReadOnlyList<PlanarImage>> images, IReadOnlyList<float[]> footprints, int[] samples,
        int skipped, int fixedTexels, int paddedTexels, IReadOnlyList<SeamFixMapStats> maps, float band, float falloff, float smoothing, int padRadius)
    {
        Images = images;
        Footprints = footprints;
        Samples = samples;
        SkippedSamples = skipped;
        FixedTexels = fixedTexels;
        PaddedTexels = paddedTexels;
        Maps = maps;
        Band = band;
        Falloff = falloff;
        Smoothing = smoothing;
        PadRadius = padRadius;
    }

    /// <summary>Per tile (in the order given), its maps (in the order given) after the fix-up; an unchanged map is the one given.</summary>
    public IReadOnlyList<IReadOnlyList<PlanarImage>> Images { get; }

    /// <summary>Per tile: 1 where the fix-up may have changed a texel (corrected island texels and the gutter re-padded round them).</summary>
    public IReadOnlyList<float[]> Footprints { get; }

    /// <summary>The seam table samples leveled: both sides found, the edit reaches the band of at least one.</summary>
    public int[] Samples { get; }

    /// <summary>Samples the edit reaches whose other side is on a tile not given (or has no texel at this resolution): left alone.</summary>
    public int SkippedSamples { get; }

    /// <summary>Island texels corrected, over all tiles.</summary>
    public int FixedTexels { get; }

    public int PaddedTexels { get; }

    /// <summary>Per map kind every tile has.</summary>
    public IReadOnlyList<SeamFixMapStats> Maps { get; }

    public float Band { get; }

    public float Falloff { get; }

    public float Smoothing { get; }

    public int PadRadius { get; }
}

/// <summary>
/// Seam fix-up for edits (docs/phase2/SPEC.md 5.3 step 7): where an edit reaches an island boundary
/// that has a partner in the seam table, the step across that stretch of seam is leveled on every
/// map, so both sides meet again.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>Each seam sample's side is found on its tile: the texel of the sample's island nearest its
/// UV point. A sample is leveled when an edited texel (one that differs from the source) lies
/// within the band of either side's texel and both sides are on the tiles given.</item>
/// <item>Per side, each island texel near the seam belongs to its nearest sample texel of its own
/// island (a distance transform per island); the texels within the band of a sample give its band
/// mean, in the edited map and in the source.</item>
/// <item>Step = partner mean − own mean; δ = how far each side's mean moved in the edit. For normal
/// maps the means are slopes (SPEC 5.2) in each side's own tangent frame; side B's are carried into
/// side A's frame through 3D with the frame maps (a 2×2 map, so rotated and mirrored UV layouts
/// work). Step and δ are smoothed along the seam (Gaussian over 3D distance between leveled samples
/// of the same seam).</item>
/// <item>The correction is the part of the smoothed step the edit added, per channel: how far it
/// lies outside the range from 0 to the source's (smoothed) step. So a step the source already had
/// (a painted outline, a texture mismatch) is never leveled, a step the edit shrank (a blemish at
/// the seam cleaned away) is left as the edit made it, and a step the edit grew or flipped goes
/// back to the source's. It is capped at |δA| + |δB| (smoothed with only a third of the σ), so the
/// correction stops close to where the edit stops along the seam. It is shared by the smoothed |δ|: a side the edit didn't move doesn't
/// change; two sides moved alike meet half way.</item>
/// <item>Each side's correction fades into its island with 1 − smoothstep(d / falloff) from the
/// seam, then the gutter round the corrected texels is re-padded (texture rule 4). Every other
/// texel is kept bit-identical (rule 3).</item>
/// </list>
/// </remarks>
public static class SeamFixup
{
    public static SeamFixResult Fix(SeamTable table, IReadOnlyList<SeamFixTile> tiles, SeamFixOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(tiles);
        options ??= new SeamFixOptions();
        options.Validate();
        if (tiles.Count == 0)
            throw new ArgumentException("Give at least one tile.", nameof(tiles));
        int w = tiles[0].Width, h = tiles[0].Height;
        var byTile = new Dictionary<int, int>();
        for (var t = 0; t < tiles.Count; t++)
        {
            var tile = tiles[t];
            ArgumentNullException.ThrowIfNull(tile);
            if (tile.Tile < 0 || tile.Tile >= table.TileNames.Length)
                throw new ArgumentException($"Tile index {tile.Tile} isn't in the seam table.", nameof(tiles));
            if (!byTile.TryAdd(tile.Tile, t))
                throw new ArgumentException($"The {table.TileNames[tile.Tile]} tile is given twice.", nameof(tiles));
            if (tile.Width != w || tile.Height != h)
                throw new ArgumentException("Every tile's maps must be the same size.", nameof(tiles));
        }

        var band = options.Band ?? SeamFixOptions.DefaultBand(w);
        var falloff = options.Falloff ?? SeamFixOptions.DefaultFalloff(w);
        var smoothing = options.Smoothing ?? SeamFixOptions.DefaultSmoothing(w);
        var padRadius = options.PadRadius ?? EdgePadding.RadiusFor(w);
        var kinds = tiles[0].Maps.Select(m => m.Kind).Where(kind => tiles.All(t => t.Maps.Any(m => m.Kind == kind))).ToList();
        IReadOnlyList<IReadOnlyList<PlanarImage>> Unchanged() => tiles.Select(t => (IReadOnlyList<PlanarImage>)t.Maps.Select(m => m.Image).ToList()).ToList();

        // 1. Each sample's texel on both sides; the samples whose band the edit reaches.
        var near = tiles.Select(t => EditedNear(t, band + 2f)).ToArray();
        var count = table.SampleCount;
        var seedA = new int[count];
        var seedB = new int[count];
        var reached = new List<int>();
        var skipped = 0;
        for (var k = 0; k < count; k++)
        {
            var hasA = byTile.TryGetValue(table.TileA[k], out var ta);
            var hasB = byTile.TryGetValue(table.TileB[k], out var tb);
            seedA[k] = hasA ? Seed(tiles[ta], table.UvA[2 * k], table.UvA[2 * k + 1], table.IslandA[k]) : -1;
            seedB[k] = hasB ? Seed(tiles[tb], table.UvB[2 * k], table.UvB[2 * k + 1], table.IslandB[k]) : -1;
            var hit = (seedA[k] >= 0 && near[ta] is { } na && na.Contains(seedA[k])) || (seedB[k] >= 0 && near[tb] is { } nb && nb.Contains(seedB[k]));
            if (!hit)
                continue;
            if (seedA[k] < 0 || seedB[k] < 0)
                skipped++;
            else
                reached.Add(k);
        }
        var samples = reached.ToArray();
        var n = samples.Length;
        if (n == 0)
        {
            return new SeamFixResult(Unchanged(), tiles.Select(_ => new float[w * h]).ToList(), samples, skipped, 0, 0,
                kinds.Select(k => new SeamFixMapStats(k, [], [], [])).ToList(), band, falloff, smoothing, padRadius);
        }

        // 2. Per tile: the neighbourhood of those samples and its owner field.
        var sides = new Side?[tiles.Count];
        for (var t = 0; t < tiles.Count; t++)
        {
            var seeds = new List<int>();
            foreach (var k in samples)
            {
                if (table.TileA[k] == tiles[t].Tile)
                    seeds.Add(seedA[k]);
                if (table.TileB[k] == tiles[t].Tile)
                    seeds.Add(seedB[k]);
            }
            if (seeds.Count > 0)
                sides[t] = Side.Build(tiles[t], table, seedA, seedB, seeds, band, falloff, padRadius);
        }
        int TileOfA(int k) => byTile[table.TileA[k]];
        int TileOfB(int k) => byTile[table.TileB[k]];

        // Frame maps carry normal slopes from side B's tangent frame into side A's and back.
        var toA = new float[4 * n];
        var toB = new float[4 * n];
        for (var j = 0; j < n; j++)
        {
            var k = samples[j];
            var fa = tiles[TileOfA(k)].Frame;
            var fb = tiles[TileOfB(k)].Frame;
            var m = fa is not null && fb is not null ? FrameMap(fb, seedB[k], fa, seedA[k]) : null;
            var inv = m is not null ? Invert(m) : null;
            if (m is null || inv is null)
            {
                m = [1, 0, 0, 1];
                inv = [1, 0, 0, 1];
            }
            Array.Copy(m, 0, toA, 4 * j, 4);
            Array.Copy(inv, 0, toB, 4 * j, 4);
        }

        var sigmaMm = smoothing > 0 ? smoothing * TexelMm(table, samples, w) : 0f;
        var stats = new List<SeamFixMapStats>();
        var outImages = tiles.Select(t => t.Maps.Select(m => m.Image).ToList()).ToList();
        var changed = tiles.Select(_ => new bool[w * h]).ToList();
        foreach (var kind in kinds)
        {
            var mapIndex = tiles.Select(t => IndexOf(t.Maps, kind)).ToArray();
            var isNormal = kind == FillMapKind.Normal;
            var work = new PlanarImage?[tiles.Count];
            var sourceMeans = new Dictionary<int, float[]>?[tiles.Count];
            var means = new Dictionary<int, float[]>?[tiles.Count];
            for (var t = 0; t < tiles.Count; t++)
            {
                if (sides[t] is not { } side)
                    continue;
                var map = tiles[t].Maps[mapIndex[t]];
                work[t] = Planes(map, map.Image);
                means[t] = side.BandMeans(work[t]!);
                sourceMeans[t] = tiles[t].Sources is { } src ? side.BandMeans(Planes(map, src[mapIndex[t]])) : means[t];
            }
            var channels = work.First(x => x is not null)!.Channels;
            if (work.Any(x => x is not null && x.Channels != channels))
                continue;
            var frameMaps = isNormal ? toA : null;

            // 3. Step and how far each side moved, in side A's terms, smoothed along the seam.
            var step = new float[n * channels];
            var moveA = new float[n * channels];
            var moveB = new float[n * channels];
            var sourceStep = new float[n * channels];
            for (var j = 0; j < n; j++)
            {
                var k = samples[j];
                float[] a = means[TileOfA(k)]![seedA[k]], b = means[TileOfB(k)]![seedB[k]];
                float[] a0 = sourceMeans[TileOfA(k)]![seedA[k]], b0 = sourceMeans[TileOfB(k)]![seedB[k]];
                var bInA = ToA(b, frameMaps, j);
                var b0InA = ToA(b0, frameMaps, j);
                for (var c = 0; c < channels; c++)
                {
                    step[j * channels + c] = bInA[c] - a[c];
                    sourceStep[j * channels + c] = b0InA[c] - a0[c];
                    moveA[j * channels + c] = a[c] - a0[c];
                    moveB[j * channels + c] = bInA[c] - b0InA[c];
                }
            }
            var sStep = Smooth(table, samples, step, channels, sigmaMm);
            var sSourceStep = Smooth(table, samples, sourceStep, channels, sigmaMm);
            var sMoveA = Smooth(table, samples, moveA, channels, sigmaMm);
            var sMoveB = Smooth(table, samples, moveB, channels, sigmaMm);
            // The cap: how far the edit moved the two sides, |δA| + |δB| per channel, smoothed only a
            // little (σ / 3): enough that pores and creases don't make it jump from sample to sample
            // (which would stripe the correction), little enough that it ends where the edit ends.
            var reach = new float[n * channels];
            for (var i = 0; i < reach.Length; i++)
                reach[i] = MathF.Abs(moveA[i]) + MathF.Abs(moveB[i]);
            var cap = Smooth(table, samples, reach, channels, sigmaMm / 3f);

            // 4. The correction per sample: the step, capped at what the edit moved; shared by movement.
            var corrections = tiles.Select(_ => new Dictionary<int, float[]>()).ToList();
            for (var j = 0; j < n; j++)
            {
                var k = samples[j];
                double na = 0, nb = 0;
                for (var c = 0; c < channels; c++)
                {
                    na += sMoveA[j * channels + c] * sMoveA[j * channels + c];
                    nb += sMoveB[j * channels + c] * sMoveB[j * channels + c];
                }
                na = Math.Sqrt(na);
                nb = Math.Sqrt(nb);
                if (na + nb <= 0)
                    continue;
                float shareA = (float)(na / (na + nb)), shareB = 1f - shareA;
                var cA = new float[channels];
                var cB = new float[channels];
                var total = new float[channels];
                for (var c = 0; c < channels; c++)
                {
                    var limit = cap[j * channels + c];
                    total[c] = Math.Clamp(Excess(sStep[j * channels + c], sSourceStep[j * channels + c]), -limit, limit);
                    cA[c] = shareA * total[c];
                }
                if (isNormal)
                {
                    var o = 4 * j;
                    cB[0] = -shareB * (toB[o] * total[0] + toB[o + 1] * total[1]);
                    cB[1] = -shareB * (toB[o + 2] * total[0] + toB[o + 3] * total[1]);
                }
                else
                {
                    for (var c = 0; c < channels; c++)
                        cB[c] = -shareB * total[c];
                }
                Add(corrections[TileOfA(k)], seedA[k], cA, tiles[TileOfA(k)].Sources is not null);
                Add(corrections[TileOfB(k)], seedB[k], cB, tiles[TileOfB(k)].Sources is not null);
            }

            // 5. Apply on each tile: fade into the island; samples sharing a texel are averaged.
            for (var t = 0; t < tiles.Count; t++)
            {
                if (sides[t] is not { } side || work[t] is not { } planes || corrections[t].Count == 0)
                    continue;
                // Averaged over the samples on the texel, and scaled up by the fade's mean over the
                // band, so the band mean moves by the full correction.
                var perSeed = corrections[t].ToDictionary(e => e.Key,
                    e => e.Value.Select(v => v / Math.Max(1, side.SamplesAt(e.Key)) / side.BandFade(e.Key)).ToArray());
                if (!side.Apply(planes, perSeed, changed[t]))
                    continue;
                var map = tiles[t].Maps[mapIndex[t]];
                outImages[t][mapIndex[t]] = WriteBack(map, outImages[t][mapIndex[t]], planes, side, changed[t]);
                means[t] = side.BandMeans(planes);
            }

            var after = new float[n * channels];
            for (var j = 0; j < n; j++)
            {
                var k = samples[j];
                var bInA = ToA(means[TileOfB(k)]![seedB[k]], frameMaps, j);
                var a = means[TileOfA(k)]![seedA[k]];
                for (var c = 0; c < channels; c++)
                    after[j * channels + c] = bInA[c] - a[c];
            }
            float[] Magnitude(float[] values)
            {
                var smoothed = Smooth(table, samples, values, channels, sigmaMm);
                return Magnitudes(smoothed, channels, isNormal, j => means[TileOfA(samples[j])]![seedA[samples[j]]]);
            }
            stats.Add(new SeamFixMapStats(kind, Magnitude(sourceStep), Magnitude(step), Magnitude(after)));
        }

        // 6. Re-pad the gutter round the corrected texels.
        var footprints = tiles.Select(_ => new float[w * h]).ToList();
        var fixedTexels = 0;
        var padded = 0;
        for (var t = 0; t < tiles.Count; t++)
        {
            if (sides[t] is not { } side)
                continue;
            for (var i = 0; i < w * h; i++)
            {
                if (changed[t][i])
                {
                    footprints[t][i] = 1f;
                    fixedTexels++;
                }
            }
            padded += side.Repad(outImages[t], tiles[t].Maps, changed[t], footprints[t], padRadius);
        }
        return new SeamFixResult(outImages.Select(l => (IReadOnlyList<PlanarImage>)l).ToList(), footprints, samples, skipped, fixedTexels, padded,
            stats, band, falloff, smoothing, padRadius);
    }

    /// <summary>
    /// The part of a step the edit added: how far <paramref name="step"/> lies outside the range from
    /// 0 to <paramref name="sourceStep"/>. A step the edit shrank (towards 0, not past it) gives 0, so
    /// a step the source already had is never leveled; a grown or flipped step goes back to the source's.
    /// </summary>
    internal static float Excess(float step, float sourceStep) =>
        step - Math.Clamp(step, Math.Min(0f, sourceStep), Math.Max(0f, sourceStep));

    private static float[] ToA(float[] b, float[]? toA, int j)
    {
        if (toA is null)
            return b;
        var o = 4 * j;
        return [toA[o] * b[0] + toA[o + 1] * b[1], toA[o + 2] * b[0] + toA[o + 3] * b[1]];
    }

    private static int IndexOf(IReadOnlyList<FillMap> maps, FillMapKind kind)
    {
        for (var i = 0; i < maps.Count; i++)
        {
            if (maps[i].Kind == kind)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The island texels within <paramref name="radius"/> of an edited texel (one whose value differs
    /// from the source in any map, on an island); null for a tile without sources or edits.
    /// </summary>
    private static HashSet<int>? EditedNear(SeamFixTile tile, float radius)
    {
        if (tile.Sources is not { } sources)
            return null;
        int w = tile.Width, h = tile.Height;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        var edited = new bool[w * h];
        for (var i = 0; i < w * h; i++)
        {
            if (tile.Islands[i] < 0)
                continue;
            for (var m = 0; m < sources.Count && !edited[i]; m++)
            {
                PlanarImage a = tile.Maps[m].Image, b = sources[m];
                for (var c = 0; c < a.Channels; c++)
                {
                    if (a[c][i] != b[c][i])
                    {
                        edited[i] = true;
                        break;
                    }
                }
            }
            if (!edited[i])
                continue;
            int x = i % w, y = i / w;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }
        if (x1 < 0)
            return null;
        var reach = (int)MathF.Ceiling(radius) + 1;
        x0 = Math.Max(0, x0 - reach);
        y0 = Math.Max(0, y0 - reach);
        x1 = Math.Min(w - 1, x1 + reach);
        y1 = Math.Min(h - 1, y1 + reach);
        int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
        var crop = new bool[cw * ch];
        for (var j = 0; j < crop.Length; j++)
            crop[j] = edited[(y0 + j / cw) * w + x0 + j % cw];
        var field = DistanceTransform.Compute(crop, cw, ch);
        var result = new HashSet<int>();
        for (var j = 0; j < crop.Length; j++)
        {
            var i = (y0 + j / cw) * w + x0 + j % cw;
            if (tile.Islands[i] >= 0 && field.Distance[j] <= radius)
                result.Add(i);
        }
        return result;
    }

    /// <summary>The planes leveled: slopes for normals, colour channels otherwise (never alpha).</summary>
    private static PlanarImage Planes(FillMap map, PlanarImage image)
    {
        if (map.Kind == FillMapKind.Normal)
            return NormalSlopes.Decode(image, map.Convention);
        return PlanarImage.FromPlanes(image.Width, image.Height, map.EditedChannels().Select(c => (float[])image[c].Clone()).ToArray());
    }

    /// <summary>The map with the corrected texels written (normals re-encoded there only); every other texel as it was.</summary>
    private static PlanarImage WriteBack(FillMap map, PlanarImage current, PlanarImage planes, Side side, bool[] changed)
    {
        if (map.Kind == FillMapKind.Normal)
        {
            var mask = new float[planes.PixelCount];
            for (var i = 0; i < mask.Length; i++)
                mask[i] = changed[i] ? 1f : 0f;
            return NormalMap.Decode(current, map.Convention).EncodeEdited(planes, mask);
        }
        var result = current.Clone();
        var channels = map.EditedChannels();
        foreach (var i in side.Texels)
        {
            if (!changed[i])
                continue;
            for (var c = 0; c < channels.Length; c++)
                result[channels[c]][i] = Math.Clamp(planes[c][i], 0f, 1f);
        }
        return result;
    }

    /// <summary>Adds a sample's correction to its seam texel; a side without sources (not edited) takes none.</summary>
    private static void Add(Dictionary<int, float[]> into, int seed, float[] value, bool editable)
    {
        if (!editable || value.All(v => v == 0f))
            return;
        if (!into.TryGetValue(seed, out var sum))
            into[seed] = sum = new float[value.Length];
        for (var c = 0; c < value.Length; c++)
            sum[c] += value[c];
    }

    /// <summary>
    /// The texel of <paramref name="island"/> nearest the UV point (texel centres at
    /// u = (x + 0.5)/w, v = 1 − (y + 0.5)/h), searched within 2 texels; −1 when there is none.
    /// </summary>
    internal static int Seed(SeamFixTile tile, float u, float v, int island)
    {
        int w = tile.Width, h = tile.Height;
        float fx = u * w - 0.5f, fy = (1f - v) * h - 0.5f;
        int cx = (int)MathF.Round(fx), cy = (int)MathF.Round(fy);
        var best = -1;
        var bestD = float.MaxValue;
        for (var y = cy - 2; y <= cy + 2; y++)
        {
            for (var x = cx - 2; x <= cx + 2; x++)
            {
                if (x < 0 || y < 0 || x >= w || y >= h)
                    continue;
                var i = y * w + x;
                if (tile.Islands[i] != island)
                    continue;
                var d = (x - fx) * (x - fx) + (y - fy) * (y - fy);
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// The 2×2 map (row-major) that carries slopes from frame <paramref name="from"/> at texel
    /// <paramref name="i"/> to frame <paramref name="to"/> at texel <paramref name="j"/>: the 3D tilt
    /// p·U + q·V of the source, written in the target's (U, V) by least squares. Null when a frame is
    /// degenerate.
    /// </summary>
    internal static float[]? FrameMap(PlanarImage from, int i, PlanarImage to, int j)
    {
        double[] us = [from[0][i], from[1][i], from[2][i]], vs = [from[3][i], from[4][i], from[5][i]];
        double[] ut = [to[0][j], to[1][j], to[2][j]], vt = [to[3][j], to[4][j], to[5][j]];
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        double g00 = Dot(ut, ut), g01 = Dot(ut, vt), g11 = Dot(vt, vt);
        var det = g00 * g11 - g01 * g01;
        if (!(det > 1e-8) || Dot(us, us) < 1e-8 || Dot(vs, vs) < 1e-8)
            return null;
        double a0 = Dot(ut, us), a1 = Dot(vt, us), b0 = Dot(ut, vs), b1 = Dot(vt, vs);
        double i00 = g11 / det, i01 = -g01 / det, i11 = g00 / det;
        return
        [
            (float)(i00 * a0 + i01 * a1), (float)(i00 * b0 + i01 * b1),
            (float)(i01 * a0 + i11 * a1), (float)(i01 * b0 + i11 * b1),
        ];
    }

    private static float[]? Invert(float[] m)
    {
        var det = m[0] * m[3] - m[1] * m[2];
        if (MathF.Abs(det) < 1e-6f)
            return null;
        return [m[3] / det, -m[1] / det, -m[2] / det, m[0] / det];
    }

    /// <summary>Per sample: the largest channel value in 8-bit levels, or for normals the angle a step tilts side A's mean normal by.</summary>
    private static float[] Magnitudes(float[] step, int channels, bool normal, Func<int, float[]> meanA)
    {
        var result = new float[step.Length / channels];
        for (var j = 0; j < result.Length; j++)
        {
            if (normal)
            {
                var a = meanA(j);
                result[j] = (float)NormalSlopes.AngleDegrees(a[0], a[1], a[0] + step[j * channels], a[1] + step[j * channels + 1]);
                continue;
            }
            var max = 0f;
            for (var c = 0; c < channels; c++)
                max = Math.Max(max, MathF.Abs(step[j * channels + c]));
            result[j] = max * 255f;
        }
        return result;
    }

    /// <summary>
    /// Values smoothed along the seam: a Gaussian over 3D distance to the other leveled samples of the
    /// same seam (cut at 3σ). σ = 0 leaves them as they are.
    /// </summary>
    private static float[] Smooth(SeamTable table, int[] samples, float[] values, int channels, float sigmaMm)
    {
        if (sigmaMm <= 0)
            return (float[])values.Clone();
        var n = samples.Length;
        var result = new float[n * channels];
        var inv = 1.0 / (2.0 * sigmaMm * sigmaMm);
        var cut2 = 9.0 * sigmaMm * sigmaMm;
        Parallel.For(0, n, j =>
        {
            var k = samples[j];
            var sum = new double[channels];
            double total = 0;
            for (var m = 0; m < n; m++)
            {
                var l = samples[m];
                if (table.SampleSeam[l] != table.SampleSeam[k])
                    continue;
                double dx = (table.PositionCm[3 * l] - table.PositionCm[3 * k]) * 10.0;
                double dy = (table.PositionCm[3 * l + 1] - table.PositionCm[3 * k + 1]) * 10.0;
                double dz = (table.PositionCm[3 * l + 2] - table.PositionCm[3 * k + 2]) * 10.0;
                var d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > cut2)
                    continue;
                var g = Math.Exp(-d2 * inv);
                total += g;
                for (var c = 0; c < channels; c++)
                    sum[c] += g * values[m * channels + c];
            }
            for (var c = 0; c < channels; c++)
                result[j * channels + c] = (float)(sum[c] / total);
        });
        return result;
    }

    /// <summary>
    /// Millimetres per texel along the seam: the median, over neighbouring leveled samples of one
    /// seam, of their 3D distance over their UV distance in texels (side A). 0 when unknown.
    /// </summary>
    private static float TexelMm(SeamTable table, int[] samples, int width)
    {
        var ratios = new List<float>();
        for (var j = 1; j < samples.Length; j++)
        {
            int a = samples[j - 1], b = samples[j];
            if (table.SampleSeam[a] != table.SampleSeam[b] || table.TileA[a] != table.TileA[b])
                continue;
            float du = (table.UvA[2 * b] - table.UvA[2 * a]) * width, dv = (table.UvA[2 * b + 1] - table.UvA[2 * a + 1]) * width;
            var texels = MathF.Sqrt(du * du + dv * dv);
            float dx = table.PositionCm[3 * b] - table.PositionCm[3 * a], dy = table.PositionCm[3 * b + 1] - table.PositionCm[3 * a + 1],
                dz = table.PositionCm[3 * b + 2] - table.PositionCm[3 * a + 2];
            var mm = 10f * MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (texels > 0.05f && mm > 0)
                ratios.Add(mm / texels);
        }
        if (ratios.Count == 0)
            return 0f;
        ratios.Sort();
        return ratios[ratios.Count / 2];
    }

    /// <summary>
    /// One tile's working area round the leveled samples: a crop, and per island texel in it the
    /// nearest seam texel of its own island and the distance to it.
    /// </summary>
    private sealed class Side
    {
        private readonly SeamFixTile _tile;
        private readonly int _x0, _y0, _cw, _ch;
        private readonly float _band, _falloff;
        private readonly Dictionary<int, int> _samplesAt;
        private readonly int[] _owner;
        private readonly float[] _distance;

        private Side(SeamFixTile tile, int x0, int y0, int cw, int ch, float band, float falloff, Dictionary<int, int> samplesAt)
        {
            _tile = tile;
            _x0 = x0;
            _y0 = y0;
            _cw = cw;
            _ch = ch;
            _band = band;
            _falloff = falloff;
            _samplesAt = samplesAt;
            _owner = new int[cw * ch];
            _distance = new float[cw * ch];
            Array.Fill(_owner, -1);
            Array.Fill(_distance, float.PositiveInfinity);
        }

        /// <summary>The tile indices of the crop's texels, row by row.</summary>
        public IEnumerable<int> Texels
        {
            get
            {
                for (var y = 0; y < _ch; y++)
                {
                    for (var x = 0; x < _cw; x++)
                        yield return (_y0 + y) * _tile.Width + _x0 + x;
                }
            }
        }

        /// <summary>The mean of the fade (1 − smoothstep(d / falloff)) over the band a seam texel owns; at least 0.5.</summary>
        public float BandFade(int seed)
        {
            if (_bandFade is null)
            {
                var sums = new Dictionary<int, (double Sum, int Count)>();
                for (var j = 0; j < _owner.Length; j++)
                {
                    if (_owner[j] < 0 || _distance[j] > _band)
                        continue;
                    var x = Math.Min(1f, _distance[j] / _falloff);
                    var e = sums.TryGetValue(_owner[j], out var v) ? v : (0, 0);
                    sums[_owner[j]] = (e.Sum + 1f - x * x * (3f - 2f * x), e.Count + 1);
                }
                _bandFade = sums.ToDictionary(e => e.Key, e => (float)Math.Max(0.5, e.Value.Sum / e.Value.Count));
            }
            return _bandFade.TryGetValue(seed, out var f) ? f : 1f;
        }

        private Dictionary<int, float>? _bandFade;

        /// <summary>How many table samples (either side) sit on this seam texel.</summary>
        public int SamplesAt(int seed) => _samplesAt.TryGetValue(seed, out var c) ? c : 0;

        private int TileIndex(int j) => (_y0 + j / _cw) * _tile.Width + _x0 + j % _cw;

        public static Side Build(SeamFixTile tile, SeamTable table, int[] seedA, int[] seedB, List<int> leveledSeeds, float band, float falloff, int pad)
        {
            int w = tile.Width, h = tile.Height;
            var margin = (int)MathF.Ceiling(falloff + 2 * band) + pad + 4;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            foreach (var s in leveledSeeds)
            {
                int x = s % w, y = s / w;
                x0 = Math.Min(x0, x);
                y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x);
                y1 = Math.Max(y1, y);
            }
            x0 = Math.Max(0, x0 - margin);
            y0 = Math.Max(0, y0 - margin);
            x1 = Math.Min(w - 1, x1 + margin);
            y1 = Math.Min(h - 1, y1 + margin);
            int cw = x1 - x0 + 1, ch = y1 - y0 + 1;

            // Every seam texel of this tile in the crop, leveled or not, so each texel goes to its
            // truly nearest seam texel.
            var samplesAt = new Dictionary<int, int>();
            void Count(int seed)
            {
                if (seed < 0)
                    return;
                int x = seed % w, y = seed / w;
                if (x < x0 || x > x1 || y < y0 || y > y1)
                    return;
                samplesAt[seed] = samplesAt.TryGetValue(seed, out var c) ? c + 1 : 1;
            }
            for (var k = 0; k < table.SampleCount; k++)
            {
                if (table.TileA[k] == tile.Tile)
                    Count(seedA[k] >= 0 ? seedA[k] : Seed(tile, table.UvA[2 * k], table.UvA[2 * k + 1], table.IslandA[k]));
                if (table.TileB[k] == tile.Tile)
                    Count(seedB[k] >= 0 ? seedB[k] : Seed(tile, table.UvB[2 * k], table.UvB[2 * k + 1], table.IslandB[k]));
            }
            var side = new Side(tile, x0, y0, cw, ch, band, falloff, samplesAt);
            foreach (var island in leveledSeeds.Select(s => tile.Islands[s]).Distinct().Order())
            {
                var sources = new bool[cw * ch];
                foreach (var seed in samplesAt.Keys)
                {
                    if (tile.Islands[seed] == island)
                        sources[(seed / w - y0) * cw + seed % w - x0] = true;
                }
                var field = DistanceTransform.Compute(sources, cw, ch);
                for (var j = 0; j < cw * ch; j++)
                {
                    if (tile.Islands[side.TileIndex(j)] != island || field.Nearest[j] < 0)
                        continue;
                    side._owner[j] = side.TileIndex(field.Nearest[j]);
                    side._distance[j] = field.Distance[j];
                }
            }
            return side;
        }

        /// <summary>Per seam texel in the crop: the mean of <paramref name="planes"/> over the island texels within the band that it owns.</summary>
        public Dictionary<int, float[]> BandMeans(PlanarImage planes)
        {
            var channels = planes.Channels;
            var sums = new Dictionary<int, (double[] Sum, int Count)>();
            for (var j = 0; j < _owner.Length; j++)
            {
                var owner = _owner[j];
                if (owner < 0 || _distance[j] > _band)
                    continue;
                if (!sums.TryGetValue(owner, out var entry))
                    entry = (new double[channels], 0);
                var i = TileIndex(j);
                for (var c = 0; c < channels; c++)
                    entry.Sum[c] += planes[c][i];
                sums[owner] = (entry.Sum, entry.Count + 1);
            }
            return sums.ToDictionary(e => e.Key, e => e.Value.Sum.Select(v => (float)(v / e.Value.Count)).ToArray());
        }

        /// <summary>
        /// Adds each seam texel's correction to the island texels it owns, faded by
        /// 1 − smoothstep(d / falloff). Marks the texels changed. Returns whether any changed.
        /// </summary>
        public bool Apply(PlanarImage planes, Dictionary<int, float[]> corrections, bool[] changed)
        {
            var any = false;
            for (var j = 0; j < _owner.Length; j++)
            {
                var owner = _owner[j];
                if (owner < 0 || !(_distance[j] < _falloff) || !corrections.TryGetValue(owner, out var c))
                    continue;
                var x = _distance[j] / _falloff;
                var fade = 1f - x * x * (3f - 2f * x);
                var i = TileIndex(j);
                var touched = false;
                for (var ch = 0; ch < planes.Channels; ch++)
                {
                    var delta = fade * c[ch];
                    if (delta == 0f)
                        continue;
                    planes[ch][i] += delta;
                    touched = true;
                }
                if (touched)
                {
                    changed[i] = true;
                    any = true;
                }
            }
            return any;
        }

        /// <summary>Re-pads the gutter within <paramref name="radius"/> of changed texels in every map; returns the gutter texels written.</summary>
        public int Repad(List<PlanarImage> images, IReadOnlyList<FillMap> maps, bool[] changed, float[] footprint, int radius)
        {
            if (radius <= 0)
                return 0;
            var island = new int[_cw * _ch];
            var near = new float[_cw * _ch];
            var any = false;
            for (var j = 0; j < island.Length; j++)
            {
                var i = TileIndex(j);
                island[j] = _tile.Islands[i];
                if (changed[i])
                {
                    near[j] = 1f;
                    any = true;
                }
            }
            if (!any)
                return 0;
            var reach = Morphology.Dilate(near, _cw, _ch, radius, StructuringElement.Square);
            var ring = new List<int>();
            for (var j = 0; j < island.Length; j++)
            {
                if (island[j] < 0 && reach[j] > 0.5f)
                    ring.Add(j);
            }
            if (ring.Count == 0)
                return 0;
            var plan = EdgePadding.Plan(island, _cw, _ch, radius);
            for (var m = 0; m < images.Count; m++)
            {
                var image = images[m] = ReferenceEquals(images[m], maps[m].Image) ? images[m].Clone() : images[m];
                var planes = maps[m].Kind == FillMapKind.Normal ? [0, 1, 2] : maps[m].EditedChannels();
                foreach (var c in planes)
                {
                    var crop = new float[_cw * _ch];
                    for (var y = 0; y < _ch; y++)
                        Array.Copy(image[c], (_y0 + y) * _tile.Width + _x0, crop, y * _cw, _cw);
                    plan.Fill(crop);
                    foreach (var j in ring)
                        image[c][TileIndex(j)] = crop[j];
                }
            }
            foreach (var j in ring)
                footprint[TileIndex(j)] = 1f;
            return ring.Count;
        }
    }
}
