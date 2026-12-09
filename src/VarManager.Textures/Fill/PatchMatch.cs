using System.Collections.Concurrent;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Fill;

/// <summary>One plane of the stacked guide and its weight in the patch distance.</summary>
/// <remarks>
/// Each plane is scaled to unit standard deviation over the known texels before the weight is
/// applied, so weights compare planes on an equal footing whatever their units (Lab L, a, b, normal
/// slopes, specular). SPEC 5.3: diffuse L and normal slopes should dominate.
/// </remarks>
public sealed class GuidePlane(float[] values, float weight)
{
    public float[] Values { get; } = values;

    public float Weight { get; } = weight;
}

/// <summary>Settings of the PatchMatch completion. Defaults follow docs/phase2/SPEC.md 5.3 item 4.</summary>
public sealed class PatchMatchOptions
{
    /// <summary>Patch width in texels (made odd); 0 means 9 px × s, at least 5 (<see cref="DefaultPatchSize"/>).</summary>
    public int PatchSize { get; init; }

    /// <summary>EM rounds (search, then vote) per pyramid level.</summary>
    public int EmIterations { get; init; } = 4;

    /// <summary>PatchMatch passes (propagation and random search) per EM round.</summary>
    public int SearchIterations { get; init; } = 4;

    /// <summary>The default <see cref="CoarsestSize"/>.</summary>
    public const int DefaultCoarsestSize = 4;

    /// <summary>
    /// The pyramid stops when the hole is about this many texels across (its thickest part). SPEC 5.3
    /// suggests 16; tuning on painted dots (T3-2) showed that a hole still 16 texels thick at the top
    /// level is seeded too smoothly, and many of its texels then copy the same flat spot. At 4 the
    /// coarsest hole is about one patch wide, so its smooth seed doesn't matter.
    /// </summary>
    public int CoarsestSize { get; init; } = DefaultCoarsestSize;

    /// <summary>The default <see cref="ReusePenalty"/>.</summary>
    public const float DefaultReusePenalty = 0.1f;

    /// <summary>
    /// Added to a candidate's patch distance for each other hole texel already taking its centre from
    /// the same donor texel, in units of the guide's summed squared weights (two unrelated patches
    /// differ by about 2). Stops many targets copying one spot (visible repetition); 0 turns it off.
    /// </summary>
    public float ReusePenalty { get; init; } = DefaultReusePenalty;

    /// <summary>The job seed. All randomness is a hash of the seed, the pass and the texel, so threads don't change results.</summary>
    public int Seed { get; init; }

    /// <summary>The smooth fill that seeds the hole at the coarsest level.</summary>
    public IHoleFill InitialFill { get; init; } = PushPullFill.Instance;

    /// <summary>Threads to use; −1 for all. Results are identical for any value (tests check this).</summary>
    public int MaxDegreeOfParallelism { get; init; } = -1;

    /// <summary>Stops the fill with <see cref="OperationCanceledException"/> between steps when cancelled (T9-4); never changes a result.</summary>
    public CancellationToken Cancellation { get; init; }

    /// <summary>The largest patch width.</summary>
    public const int MaxPatchSize = 63;

    /// <summary>The largest number of EM rounds or search passes.</summary>
    public const int MaxIterations = 64;

    /// <summary>Throws <see cref="ArgumentException"/> naming the first setting out of range.</summary>
    public void Validate()
    {
        if (PatchSize != 0 && PatchSize is < 3 or > MaxPatchSize)
            throw new ArgumentException($"The patch size is 0 (automatic) or 3 to {MaxPatchSize} texels, not {PatchSize}.", nameof(PatchSize));
        if (EmIterations is < 1 or > MaxIterations)
            throw new ArgumentException($"EM iterations are 1 to {MaxIterations}, not {EmIterations}.", nameof(EmIterations));
        if (SearchIterations is < 1 or > MaxIterations)
            throw new ArgumentException($"Search iterations are 1 to {MaxIterations}, not {SearchIterations}.", nameof(SearchIterations));
        if (CoarsestSize is < 4 or > 4096)
            throw new ArgumentException($"The coarsest hole size is 4 to 4096 texels, not {CoarsestSize}.", nameof(CoarsestSize));
        if (!float.IsFinite(ReusePenalty) || ReusePenalty is < 0 or > 100)
            throw new ArgumentException($"The reuse penalty is 0 to 100, not {ReusePenalty}.", nameof(ReusePenalty));
        if (MaxDegreeOfParallelism is 0 or < -1)
            throw new ArgumentException($"MaxDegreeOfParallelism is -1 (all) or at least 1, not {MaxDegreeOfParallelism}.", nameof(MaxDegreeOfParallelism));
        ArgumentNullException.ThrowIfNull(InitialFill);
    }

    /// <summary>9 px at 4096, scaled with the tile, odd, at least 5.</summary>
    public static int DefaultPatchSize(int tileWidth)
    {
        var p = (int)Math.Round(9.0 * tileWidth / 4096, MidpointRounding.AwayFromZero);
        if (p % 2 == 0)
            p++;
        return Math.Max(5, p);
    }
}

/// <summary>What the completion produced.</summary>
public sealed class PatchMatchResult(Correspondence correspondence, PlanarImage filledGuide, int levels, int patchSize, int targets, int unfilled, DonorCheck check, float radius)
{
    /// <summary>The donor of every filled texel: apply it to each map of the tile (T3-3).</summary>
    public Correspondence Correspondence { get; } = correspondence;

    /// <summary>The guide planes as given (not normalized), with the hole filled through the correspondence.</summary>
    public PlanarImage FilledGuide { get; } = filledGuide;

    /// <summary>Pyramid levels used, the finest included.</summary>
    public int Levels { get; } = levels;

    public int PatchSize { get; } = patchSize;

    /// <summary>Texels to fill: in the hole and on an island.</summary>
    public int Targets { get; } = targets;

    /// <summary>Targets left unfilled because no texel may donate to them.</summary>
    public int Unfilled { get; } = unfilled;

    /// <summary>The finished correspondence re-checked texel by texel against every donor rule (the debug map).</summary>
    public DonorCheck Check { get; } = check;

    /// <summary>The donor radius used, in texels.</summary>
    public float DonorRadius { get; } = radius;
}

/// <summary>
/// Exemplar-based completion of a masked region (docs/phase2/SPEC.md 5.3 item 4): multi-scale
/// PatchMatch (Barnes et al. 2009) with Wexler-style EM voting (Wexler, Shechtman and Irani 2007),
/// on a stacked, weighted guide, under the donor rules of <see cref="DonorRules"/>.
/// </summary>
/// <remarks>
/// <para>
/// Pyramid: 2×2 levels until the hole is about <see cref="PatchMatchOptions.CoarsestSize"/> texels
/// thick. The coarsest hole is seeded by <see cref="PatchMatchOptions.InitialFill"/> and random valid
/// donors. Per level, EM rounds alternate a PatchMatch search for each hole texel's best source patch
/// with a vote that sets every hole texel to the similarity-weighted mean of what the overlapping
/// patches put there. The offsets go up a level ×2, and a uniform vote seeds the finer hole.
/// </para>
/// <para>
/// Constraints are hard. A patch centre only ever gets a donor that passes every rule; a vote only
/// takes a contribution that passes the rules for the texel it lands on; a candidate patch that would
/// put a forbidden texel into the hole is penalized. On the finest level the rules are exactly
/// <see cref="DonorRules.IsValid"/>, so every filled texel's donor is valid by construction.
/// </para>
/// <para>
/// The output is per texel: each hole texel takes the value at its own best offset (nearest-patch
/// reconstruction), not the vote's average, so fine detail such as pores isn't blurred, and the
/// correspondence is a plain offset field that T3-3 can apply to every map.
/// </para>
/// <para>
/// Determinism: the search is Jacobi-style (each pass reads the previous pass's offsets and writes new
/// arrays), propagation uses neighbours at distance 1 and a jump that halves each pass (jump flooding),
/// and random numbers are a hash of (seed, level, round, pass, texel). The vote reads only donor texels,
/// which are never hole texels, so it can update the hole in place. No result depends on thread timing.
/// </para>
/// <para>
/// Work happens inside the bounding box of the hole grown by the donor radius and the patch, so a
/// small blemish on a 4K tile costs little.
/// </para>
/// </remarks>
public static class PatchMatch
{
    /// <summary>Fills the hole (texels above 0.5 in <paramref name="hole"/>) of the guide.</summary>
    public static PatchMatchResult Fill(int width, int height, IReadOnlyList<GuidePlane> guide, float[] hole, DonorConstraints constraints, PatchMatchOptions? options = null)
    {
        options ??= new PatchMatchOptions();
        ArgumentNullException.ThrowIfNull(guide);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        options.Validate();
        if (guide.Count == 0)
            throw new ArgumentException("The guide needs at least one plane.", nameof(guide));
        if (guide.Count > Engine.MaxPlanes)
            throw new ArgumentException($"The guide has {guide.Count} planes; at most {Engine.MaxPlanes}.", nameof(guide));
        foreach (var plane in guide)
        {
            if (plane.Values.Length != width * height)
                throw new ArgumentException($"A guide plane holds {plane.Values.Length} values; {width}×{height} needs {width * height}.", nameof(guide));
            if (!float.IsFinite(plane.Weight) || plane.Weight < 0)
                throw new ArgumentException($"A guide weight is 0 or more, not {plane.Weight}.", nameof(guide));
            if (!DonorRules.AllFinite(plane.Values))
                throw new ArgumentException("A guide plane holds a value that isn't a finite number (NaN or infinity); nothing was filled.", nameof(guide));
        }
        if (guide.All(p => p.Weight == 0))
            throw new ArgumentException("At least one guide plane needs a weight above 0.", nameof(guide));

        var rules = new DonorRules(width, height, hole, constraints);
        var patch = options.PatchSize > 0 ? options.PatchSize | 1 : PatchMatchOptions.DefaultPatchSize(width);
        var engine = new Engine(rules, guide, patch, options);
        var donor = engine.Run();
        var correspondence = new Correspondence(width, height, donor);
        var filled = PlanarImage.FromPlanes(width, height, guide.Select(g => correspondence.Apply(g.Values)).ToArray());
        var filledCount = donor.Count(d => d >= 0);
        return new PatchMatchResult(correspondence, filled, engine.LevelCount, patch, engine.Targets, engine.Targets - filledCount, rules.Check(correspondence), rules.Radius);
    }

    private sealed class Level
    {
        public int W, H;
        public float[] G = null!;          // guide, interleaved: K values per texel
        public int[] Island = null!;
        public bool[] Hole = null!;        // targets
        public bool[] Known = null!;       // on an island and not a target: usable in distances
        public bool[] Eligible = null!;    // may donate (island, masks, region)
        public float[]? Frame;            // +U, +V directions: 6 values per texel
        public float Radius;               // donor radius at this level
        public int[] Holes = null!;        // target texel indices, ascending
        public int[] Slot = null!;         // texel → index in Holes, or −1
        public int[] Terms = null!;        // per slot: island texels in its patch window
        public Dictionary<int, int[]> Donors = null!; // island → eligible texels, ascending
        public int[]? Occ;                 // reuse counts, scratch for Search
    }

    private sealed class Field(int n)
    {
        public readonly int[] Ox = new int[n];
        public readonly int[] Oy = new int[n];
        public readonly float[] D = new float[n];
        public readonly bool[] Ok = new bool[n];
    }

    private sealed class Engine
    {
        public const int MaxPlanes = 32;
        private const int JumpStart = 8;
        private const int InitTries = 64;
        private const int KindInit = 1, KindUpsample = 2, KindSearch = 3;
        private static readonly (int X, int Y)[] Ring = [(0, 0), (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];

        private readonly DonorRules _rules;
        private readonly IReadOnlyList<GuidePlane> _guide;
        private readonly PatchMatchOptions _options;
        private readonly ParallelOptions _parallel;
        private readonly int _k;
        private readonly int _r;
        private readonly float _penalty;
        private readonly float _reuse;
        private readonly bool _region;
        private readonly double _cosMax;

        public Engine(DonorRules rules, IReadOnlyList<GuidePlane> guide, int patch, PatchMatchOptions options)
        {
            _rules = rules;
            _guide = guide;
            _options = options;
            _parallel = new ParallelOptions { MaxDegreeOfParallelism = options.MaxDegreeOfParallelism };
            _k = guide.Count;
            _r = patch / 2;
            // Normalized planes differ by about √2·weight between two unrelated texels; a forbidden
            // texel costs four times that, so a patch avoids them but a lone one doesn't veto it.
            _penalty = 8f * guide.Sum(p => p.Weight * p.Weight);
            _reuse = options.ReusePenalty * guide.Sum(p => p.Weight * p.Weight);
            _region = rules.HasRegion;
            _cosMax = rules.CosMaxAngle;
        }

        public int LevelCount { get; private set; }

        public int Targets { get; private set; }

        public int[] Run()
        {
            int width = _rules.Width, height = _rules.Height;
            var donor = new int[width * height];
            Array.Fill(donor, -1);

            // The region of interest: the hole's bounding box grown by everything a patch can reach.
            int minX = width, minY = height, maxX = -1, maxY = -1;
            for (var i = 0; i < donor.Length; i++)
            {
                if (!_rules.IsTarget(i))
                    continue;
                Targets++;
                int x = i % width, y = i / width;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
            if (Targets == 0)
            {
                LevelCount = 1;
                return donor;
            }
            var margin = _r + 1 + (_region ? 0 : (int)Math.Ceiling(_rules.Radius));
            int x0 = Math.Max(0, minX - margin), y0 = Math.Max(0, minY - margin);
            int x1 = Math.Min(width - 1, maxX + margin), y1 = Math.Min(height - 1, maxY + margin);
            if (_region)
            {
                for (var i = 0; i < donor.Length; i++)
                {
                    if (!_rules.IsDonorTexel(i))
                        continue;
                    int x = i % width, y = i / width;
                    x0 = Math.Min(x0, Math.Max(0, x - _r - 1));
                    x1 = Math.Max(x1, Math.Min(width - 1, x + _r + 1));
                    y0 = Math.Min(y0, Math.Max(0, y - _r - 1));
                    y1 = Math.Max(y1, Math.Min(height - 1, y + _r + 1));
                }
            }

            var levels = new List<Level> { Finest(x0, y0, x1 - x0 + 1, y1 - y0 + 1) };
            var thickness = Thickness(levels[0]);
            while (thickness > _options.CoarsestSize && Math.Min(levels[^1].W, levels[^1].H) / 2 >= 2 * _r + 1)
            {
                levels.Add(Downsample(levels[^1]));
                thickness /= 2;
            }
            LevelCount = levels.Count;

            var top = levels.Count - 1;
            var field = InitCoarsest(levels[top], top);
            for (var l = top; l >= 0; l--)
            {
                var level = levels[l];
                if (l < top)
                    field = Upsample(levels[l + 1], field, level, l);
                for (var em = 0; em < _options.EmIterations; em++)
                {
                    _options.Cancellation.ThrowIfCancellationRequested();
                    Search(level, field, l, em);
                    Vote(level, field, uniform: false);
                }
            }
            // One more search on the final guide, so the offsets match what the last vote settled on.
            var finest = levels[0];
            Search(finest, field, 0, _options.EmIterations);

            for (var slot = 0; slot < finest.Holes.Length; slot++)
            {
                if (!field.Ok[slot])
                    continue;
                var p = finest.Holes[slot];
                int px = p % finest.W, py = p / finest.W;
                donor[(y0 + py) * width + x0 + px] = (y0 + py + field.Oy[slot]) * width + x0 + px + field.Ox[slot];
            }
            return donor;
        }

        private Level Finest(int x0, int y0, int w, int h)
        {
            var n = w * h;
            var width = _rules.Width;
            var level = new Level
            {
                W = w,
                H = h,
                Radius = _rules.Radius,
                Island = new int[n],
                Hole = new bool[n],
                Known = new bool[n],
                Eligible = new bool[n],
                Frame = _rules.Frame is null ? null : new float[n * 6],
                G = new float[n * _k],
            };
            var frame = _rules.Frame;
            For(h, (from, to) =>
            {
                for (var y = from; y < to; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        int i = y * w + x, f = (y0 + y) * width + x0 + x;
                        var island = _rules.Island(f);
                        level.Island[i] = island;
                        level.Hole[i] = _rules.IsTarget(f);
                        level.Known[i] = island >= 0 && !level.Hole[i];
                        level.Eligible[i] = _rules.IsDonorTexel(f);
                        if (level.Frame is not null)
                        {
                            for (var c = 0; c < 6; c++)
                                level.Frame[i * 6 + c] = frame![c][f];
                        }
                    }
                }
            });

            // Each plane to unit spread over the known texels, times its weight.
            for (var k = 0; k < _k; k++)
            {
                var values = _guide[k].Values;
                double sum = 0, sumSq = 0;
                long count = 0;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        if (!level.Known[y * w + x])
                            continue;
                        double v = values[(y0 + y) * width + x0 + x];
                        sum += v;
                        sumSq += v * v;
                        count++;
                    }
                }
                var mean = count > 0 ? sum / count : 0;
                var std = count > 0 ? Math.Sqrt(Math.Max(0, sumSq / count - mean * mean)) : 0;
                var scale = (float)(_guide[k].Weight / (std > 1e-9 ? std : 1.0));
                var offset = (float)mean;
                var kk = k;
                For(h, (from, to) =>
                {
                    for (var y = from; y < to; y++)
                    {
                        for (var x = 0; x < w; x++)
                            level.G[(y * w + x) * _k + kk] = (values[(y0 + y) * width + x0 + x] - offset) * scale;
                    }
                });
            }
            Index(level);
            return level;
        }

        private Level Downsample(Level f)
        {
            int cw = (f.W + 1) / 2, ch = (f.H + 1) / 2, n = cw * ch;
            var c = new Level
            {
                W = cw,
                H = ch,
                Radius = f.Radius / 2,
                Island = new int[n],
                Hole = new bool[n],
                Known = new bool[n],
                Eligible = new bool[n],
                Frame = f.Frame is null ? null : new float[n * 6],
                G = new float[n * _k],
            };
            For(ch, (from, to) =>
            {
                Span<int> children = stackalloc int[4];
                Span<float> acc = stackalloc float[_k];
                Span<double> dir = stackalloc double[6];
                for (var cy = from; cy < to; cy++)
                {
                    for (var cx = 0; cx < cw; cx++)
                    {
                        var m = 0;
                        for (var j = 0; j < 2; j++)
                        {
                            for (var i = 0; i < 2; i++)
                            {
                                int x = 2 * cx + i, y = 2 * cy + j;
                                if (x < f.W && y < f.H)
                                    children[m++] = y * f.W + x;
                            }
                        }
                        var ci = cy * cw + cx;

                        // Island: the most common island among the children (lowest id on a tie).
                        int island = -1, best = 0;
                        for (var a = 0; a < m; a++)
                        {
                            var id = f.Island[children[a]];
                            if (id < 0)
                                continue;
                            var votes = 0;
                            for (var b = 0; b < m; b++)
                            {
                                if (f.Island[children[b]] == id)
                                    votes++;
                            }
                            if (votes > best || (votes == best && id < island))
                            {
                                best = votes;
                                island = id;
                            }
                        }
                        c.Island[ci] = island;

                        bool hole = false, eligible = island >= 0;
                        dir.Clear();
                        acc.Clear();
                        var known = 0;
                        for (var a = 0; a < m; a++)
                        {
                            var t = children[a];
                            hole |= f.Hole[t];
                            eligible &= f.Eligible[t] && f.Island[t] == island;
                            if (f.Known[t])
                            {
                                known++;
                                for (var k = 0; k < _k; k++)
                                    acc[k] += f.G[t * _k + k];
                            }
                            if (f.Frame is not null && f.Island[t] == island)
                            {
                                for (var c = 0; c < 6; c++)
                                    dir[c] += f.Frame[t * 6 + c];
                            }
                        }
                        c.Hole[ci] = island >= 0 && hole;
                        c.Known[ci] = island >= 0 && !hole;
                        c.Eligible[ci] = eligible && !hole;
                        if (known > 0)
                        {
                            for (var k = 0; k < _k; k++)
                                c.G[ci * _k + k] = acc[k] / known;
                        }
                        if (c.Frame is not null)
                        {
                            // The mean direction of the island's children, renormalized.
                            for (var v = 0; v < 6; v += 3)
                            {
                                var len = Math.Sqrt(dir[v] * dir[v] + dir[v + 1] * dir[v + 1] + dir[v + 2] * dir[v + 2]);
                                for (var a = 0; a < 3; a++)
                                    c.Frame[ci * 6 + v + a] = len > 0 ? (float)(dir[v + a] / len) : 0f;
                            }
                        }
                    }
                }
            });
            Index(c);
            return c;
        }

        private void Index(Level level)
        {
            var n = level.W * level.H;
            level.Slot = new int[n];
            var holes = new List<int>();
            var donors = new SortedDictionary<int, List<int>>();
            for (var i = 0; i < n; i++)
            {
                if (level.Hole[i])
                {
                    level.Slot[i] = holes.Count;
                    holes.Add(i);
                }
                else
                {
                    level.Slot[i] = -1;
                }
                if (level.Eligible[i])
                {
                    if (!donors.TryGetValue(level.Island[i], out var list))
                        donors[level.Island[i]] = list = [];
                    list.Add(i);
                }
            }
            level.Holes = holes.ToArray();
            level.Donors = donors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
            level.Terms = new int[level.Holes.Length];
            For(level.Holes.Length, (from, to) =>
            {
                for (var s = from; s < to; s++)
                {
                    int p = level.Holes[s], px = p % level.W, py = p / level.W, count = 0;
                    for (var y = Math.Max(0, py - _r); y <= Math.Min(level.H - 1, py + _r); y++)
                    {
                        for (var x = Math.Max(0, px - _r); x <= Math.Min(level.W - 1, px + _r); x++)
                        {
                            if (level.Island[y * level.W + x] >= 0)
                                count++;
                        }
                    }
                    level.Terms[s] = count;
                }
            });
        }

        /// <summary>Twice the largest distance from a hole texel to the nearest non-hole texel: how thick the hole is.</summary>
        private static double Thickness(Level level)
        {
            var sources = new bool[level.Hole.Length];
            for (var i = 0; i < sources.Length; i++)
                sources[i] = !level.Hole[i];
            var field = DistanceTransform.Compute(sources, level.W, level.H);
            var max = 0f;
            foreach (var p in level.Holes)
                max = Math.Max(max, field.Distance[p]);
            return float.IsFinite(max) ? 2.0 * max : Math.Max(level.W, level.H);
        }

        private Field InitCoarsest(Level level, int l)
        {
            int w = level.W, h = level.H, n = w * h;
            var plane = new float[n];
            for (var k = 0; k < _k; k++)
            {
                for (var i = 0; i < n; i++)
                    plane[i] = level.G[i * _k + k];
                var filled = _options.InitialFill.Fill(plane, level.Known, w, h);
                foreach (var p in level.Holes)
                    level.G[p * _k + k] = filled[p];
            }

            var field = new Field(level.Holes.Length);
            var seed = PassSeed(l, 0, 0, KindInit);
            For(level.Holes.Length, (from, to) =>
            {
                for (var s = from; s < to; s++)
                {
                    var p = level.Holes[s];
                    var rng = new HashRandom(seed, p);
                    field.Ok[s] = FindValid(level, p % w, p / w, ref rng, out field.Ox[s], out field.Oy[s]);
                }
            });
            return field;
        }

        private Field Upsample(Level coarse, Field coarseField, Level fine, int l)
        {
            var field = new Field(fine.Holes.Length);
            var seed = PassSeed(l, 0, 0, KindUpsample);
            var cancellation = _options.Cancellation;
            For(fine.Holes.Length, (from, to) =>
            {
                for (var s = from; s < to; s++)
                {
                    // The fallback search below can take seconds at 4096; a cancelled run stops here
                    // (thrown after the loop, not inside it, so it isn't wrapped in an AggregateException).
                    if (cancellation.IsCancellationRequested)
                        return;
                    var p = fine.Holes[s];
                    int px = p % fine.W, py = p / fine.W;
                    int cx = Math.Min(px / 2, coarse.W - 1), cy = Math.Min(py / 2, coarse.H - 1);
                    var found = false;
                    foreach (var (dx, dy) in Ring)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= coarse.W || ny >= coarse.H)
                            continue;
                        var cs = coarse.Slot[ny * coarse.W + nx];
                        if (cs < 0 || !coarseField.Ok[cs])
                            continue;
                        int ox = 2 * coarseField.Ox[cs], oy = 2 * coarseField.Oy[cs];
                        if (CenterOk(fine, px, py, ox, oy))
                        {
                            field.Ox[s] = ox;
                            field.Oy[s] = oy;
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                    {
                        var rng = new HashRandom(seed, p);
                        found = FindValid(fine, px, py, ref rng, out field.Ox[s], out field.Oy[s]);
                    }
                    field.Ok[s] = found;
                }
            });
            cancellation.ThrowIfCancellationRequested();
            Vote(fine, field, uniform: true);
            return field;
        }

        private void Search(Level level, Field field, int l, int em)
        {
            ComputeDistances(level, field);
            var n = level.Holes.Length;
            int[] ox = field.Ox, oy = field.Oy;
            float[] d = field.D;
            int[] nox = new int[n], noy = new int[n];
            var nd = new float[n];
            var occ = level.Occ ??= new int[level.W * level.H]; // one buffer per level, reused by every EM round
            var searchRadius = _region ? Math.Max(level.W, level.H) : 2 * (int)Math.Ceiling(level.Radius);
            for (var it = 0; it < _options.SearchIterations; it++)
            {
                _options.Cancellation.ThrowIfCancellationRequested();
                var jump = Math.Max(1, JumpStart >> it);
                var seed = PassSeed(l, em, it, KindSearch);
                CountOccurrences(level, field, ox, oy, occ);
                For(n, (from, to) =>
                {
                    for (var s = from; s < to; s++)
                    {
                        var best = new Candidate { X = ox[s], Y = oy[s], D = d[s], Cost = float.PositiveInfinity };
                        if (field.Ok[s])
                        {
                            var p = level.Holes[s];
                            int px = p % level.W, py = p / level.W;
                            var self = (py + best.Y) * level.W + px + best.X;
                            best.Cost = best.D + Reuse(occ, self, self);

                            // Propagation: the offsets of the neighbours at 1 and at the jump.
                            for (var step = 1; step <= jump; step = step == jump ? jump + 1 : jump)
                            {
                                Propagate(level, field, ox, oy, occ, self, s, px, py, px - step, py, ref best);
                                Propagate(level, field, ox, oy, occ, self, s, px, py, px + step, py, ref best);
                                Propagate(level, field, ox, oy, occ, self, s, px, py, px, py - step, ref best);
                                Propagate(level, field, ox, oy, occ, self, s, px, py, px, py + step, ref best);
                            }

                            // Random search around the best offset, the window halving each time.
                            var rng = new HashRandom(seed, p);
                            if (_region && level.Donors.TryGetValue(level.Island[p], out var list))
                            {
                                var q = list[rng.Next(list.Length)];
                                Try(level, occ, self, s, px, py, q % level.W - px, q / level.W - py, ref best);
                            }
                            for (var radius = searchRadius; radius >= 1; radius /= 2)
                                Try(level, occ, self, s, px, py, best.X + rng.Range(-radius, radius), best.Y + rng.Range(-radius, radius), ref best);
                        }
                        nox[s] = best.X;
                        noy[s] = best.Y;
                        nd[s] = best.D;
                    }
                });
                (ox, nox) = (nox, ox);
                (oy, noy) = (noy, oy);
                (d, nd) = (nd, d);
            }
            Array.Copy(ox, field.Ox, n);
            Array.Copy(oy, field.Oy, n);
            Array.Copy(d, field.D, n);
        }

        /// <summary>The best offset so far, its patch distance, and its distance plus the reuse penalty.</summary>
        private struct Candidate
        {
            public int X, Y;
            public float D, Cost;
        }

        /// <summary>How many hole texels take their centre from each texel (Jacobi: from the previous pass's offsets).</summary>
        private void CountOccurrences(Level level, Field field, int[] ox, int[] oy, int[] occ)
        {
            Array.Clear(occ);
            for (var s = 0; s < level.Holes.Length; s++)
            {
                if (!field.Ok[s])
                    continue;
                var p = level.Holes[s];
                occ[(p / level.W + oy[s]) * level.W + p % level.W + ox[s]]++;
            }
        }

        /// <summary>
        /// The reuse penalty of taking texel q as a centre: <see cref="PatchMatchOptions.ReusePenalty"/>
        /// per other hole texel already using it (Kaspar et al. 2015's occurrence term), so the fill
        /// spreads over the donors instead of copying the one best-matching spot again and again.
        /// </summary>
        private float Reuse(int[] occ, int q, int self) => _reuse * (occ[q] - (q == self ? 1 : 0));

        private void Propagate(Level level, Field field, int[] ox, int[] oy, int[] occ, int self, int s, int px, int py, int nx, int ny, ref Candidate best)
        {
            if (nx < 0 || ny < 0 || nx >= level.W || ny >= level.H)
                return;
            var ns = level.Slot[ny * level.W + nx];
            if (ns < 0 || !field.Ok[ns])
                return;
            Try(level, occ, self, s, px, py, ox[ns], oy[ns], ref best);
        }

        private void Try(Level level, int[] occ, int self, int s, int px, int py, int ox, int oy, ref Candidate best)
        {
            if (ox == best.X && oy == best.Y)
                return;
            if (!CenterOk(level, px, py, ox, oy))
                return;
            var reuse = Reuse(occ, (py + oy) * level.W + px + ox, self);
            if (reuse >= best.Cost)
                return;
            var d = Distance(level, s, px, py, ox, oy, best.Cost - reuse);
            if (d + reuse < best.Cost)
            {
                best.X = ox;
                best.Y = oy;
                best.D = d;
                best.Cost = d + reuse;
            }
        }

        private void ComputeDistances(Level level, Field field)
        {
            For(level.Holes.Length, (from, to) =>
            {
                for (var s = from; s < to; s++)
                {
                    var p = level.Holes[s];
                    field.D[s] = field.Ok[s]
                        ? Distance(level, s, p % level.W, p / level.W, field.Ox[s], field.Oy[s], float.PositiveInfinity)
                        : float.PositiveInfinity;
                }
            });
        }

        /// <summary>
        /// Mean squared guide difference between the patch at p and the one at p + offset, over the
        /// patch's island texels. A hole texel whose source may not donate to it, or a known texel whose
        /// source isn't known, or a source off the image, costs the penalty instead. Stops early (and
        /// returns +∞) once the sum passes <paramref name="bound"/>.
        /// </summary>
        private float Distance(Level level, int s, int px, int py, int ox, int oy, float bound)
        {
            int w = level.W, h = level.H, k = _k, r = _r;
            var g = level.G;
            var terms = level.Terms[s];
            var limit = float.IsPositiveInfinity(bound) ? float.PositiveInfinity : bound * terms;
            var sum = 0f;
            for (var dy = -r; dy <= r; dy++)
            {
                var ty = py + dy;
                if (ty < 0 || ty >= h)
                    continue;
                var sy = ty + oy;
                var rowIn = sy >= 0 && sy < h;
                for (var dx = -r; dx <= r; dx++)
                {
                    var tx = px + dx;
                    if (tx < 0 || tx >= w)
                        continue;
                    var t = ty * w + tx;
                    if (level.Island[t] < 0)
                        continue;
                    var sx = tx + ox;
                    if (!rowIn || sx < 0 || sx >= w)
                    {
                        sum += _penalty;
                        continue;
                    }
                    var q = sy * w + sx;
                    if (level.Hole[t] ? !PairOk(level, t, q) : !level.Known[q])
                    {
                        sum += _penalty;
                        continue;
                    }
                    int ti = t * k, qi = q * k;
                    for (var c = 0; c < k; c++)
                    {
                        var diff = g[ti + c] - g[qi + c];
                        sum += diff * diff;
                    }
                }
                if (sum > limit)
                    return float.PositiveInfinity;
            }
            return sum / terms;
        }

        /// <summary>
        /// The M step: every hole texel becomes the weighted mean of what the patches over it would put
        /// there. Weights are exp(−D / 2σ²) with σ² the 75th percentile of the patch distances (Wexler
        /// et al.), or 1 for the seeding vote after an upsample.
        /// </summary>
        private void Vote(Level level, Field field, bool uniform)
        {
            var n = level.Holes.Length;
            var weight = new float[n];
            var inv = 0f;
            if (!uniform)
            {
                var ds = new List<float>(n);
                for (var s = 0; s < n; s++)
                {
                    if (field.Ok[s] && float.IsFinite(field.D[s]))
                        ds.Add(field.D[s]);
                }
                if (ds.Count > 0)
                {
                    ds.Sort();
                    var sigma2 = ds[(int)(0.75 * (ds.Count - 1))];
                    inv = sigma2 > 0 ? 1f / (2f * sigma2) : 0f;
                }
            }
            for (var s = 0; s < n; s++)
                weight[s] = !field.Ok[s] ? 0f : uniform ? 1f : float.IsFinite(field.D[s]) ? MathF.Exp(-field.D[s] * inv) : 0f;

            int w = level.W, h = level.H, r = _r;
            For(n, (from, to) =>
            {
                Span<float> acc = stackalloc float[_k];
                for (var s = from; s < to; s++)
                {
                    var p = level.Holes[s];
                    int px = p % w, py = p / w;
                    acc.Clear();
                    var wsum = 0f;
                    for (var dy = -r; dy <= r; dy++)
                    {
                        var cy = py - dy;
                        if (cy < 0 || cy >= h)
                            continue;
                        for (var dx = -r; dx <= r; dx++)
                        {
                            var cx = px - dx;
                            if (cx < 0 || cx >= w)
                                continue;
                            var cs = level.Slot[cy * w + cx];
                            if (cs < 0 || weight[cs] <= 0)
                                continue;
                            int sx = px + field.Ox[cs], sy = py + field.Oy[cs];
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h)
                                continue;
                            var q = sy * w + sx;
                            if (!PairOk(level, p, q))
                                continue;
                            var wt = weight[cs];
                            for (var k = 0; k < _k; k++)
                                acc[k] += wt * level.G[q * _k + k];
                            wsum += wt;
                        }
                    }
                    if (wsum > 0)
                    {
                        for (var k = 0; k < _k; k++)
                            level.G[p * _k + k] = acc[k] / wsum;
                    }
                }
            });
        }

        /// <summary>
        /// A valid donor for a texel with no usable candidate: random tries first, then the nearest
        /// valid one (raster order breaks ties). False when no texel may donate to it.
        /// </summary>
        private bool FindValid(Level level, int px, int py, ref HashRandom rng, out int ox, out int oy)
        {
            ox = oy = 0;
            var p = py * level.W + px;
            if (!level.Donors.TryGetValue(level.Island[p], out var list) || list.Length == 0)
                return false;
            var radius = (int)Math.Ceiling(level.Radius);
            for (var t = 0; t < InitTries; t++)
            {
                int cx, cy;
                if (_region)
                {
                    var q = list[rng.Next(list.Length)];
                    cx = q % level.W - px;
                    cy = q / level.W - py;
                }
                else
                {
                    cx = rng.Range(-radius, radius);
                    cy = rng.Range(-radius, radius);
                }
                if (CenterOk(level, px, py, cx, cy))
                {
                    ox = cx;
                    oy = cy;
                    return true;
                }
            }

            var best = long.MaxValue;
            if (!_region && (2L * radius + 1) * (2L * radius + 1) < list.Length)
            {
                for (var dy = -radius; dy <= radius; dy++)
                {
                    for (var dx = -radius; dx <= radius; dx++)
                    {
                        var d2 = (long)dx * dx + (long)dy * dy;
                        if (d2 < best && CenterOk(level, px, py, dx, dy))
                        {
                            best = d2;
                            ox = dx;
                            oy = dy;
                        }
                    }
                }
            }
            else
            {
                foreach (var q in list)
                {
                    int dx = q % level.W - px, dy = q / level.W - py;
                    var d2 = (long)dx * dx + (long)dy * dy;
                    if (d2 < best && CenterOk(level, px, py, dx, dy))
                    {
                        best = d2;
                        ox = dx;
                        oy = dy;
                    }
                }
            }
            return best != long.MaxValue;
        }

        /// <summary>Whether the texel at p + offset may donate to the hole texel p: every rule, the radius included.</summary>
        private bool CenterOk(Level level, int px, int py, int ox, int oy)
        {
            int sx = px + ox, sy = py + oy;
            if (sx < 0 || sy < 0 || sx >= level.W || sy >= level.H)
                return false;
            if (!_region && !DonorRules.WithinRadius(ox, oy, level.Radius))
                return false;
            return PairOk(level, py * level.W + px, sy * level.W + sx);
        }

        /// <summary>The per-texel rules (the radius depends only on the offset and is checked by the caller).</summary>
        private bool PairOk(Level level, int t, int q)
        {
            if (!level.Eligible[q] || level.Island[q] != level.Island[t])
                return false;
            if (level.Frame is not { } f)
                return true;
            int a = t * 6, b = q * 6;
            return DonorRules.FramesWithin(f[a], f[a + 1], f[a + 2], f[a + 3], f[a + 4], f[a + 5],
                f[b], f[b + 1], f[b + 2], f[b + 3], f[b + 4], f[b + 5], _cosMax);
        }

        private ulong PassSeed(int level, int em, int iteration, int kind) =>
            HashRandom.Mix((ulong)(uint)_options.Seed ^ HashRandom.Mix(((ulong)(uint)level << 48) | ((ulong)(uint)em << 32) | ((ulong)(uint)iteration << 16) | (uint)kind));

        /// <summary>Runs <paramref name="body"/> over [0, n) in chunks. Chunks write disjoint data, so order doesn't matter.</summary>
        private void For(int n, Action<int, int> body)
        {
            if (n <= 0)
                return;
            Parallel.ForEach(Partitioner.Create(0, n, Math.Max(16, n / (4 * Environment.ProcessorCount) + 1)), _parallel, range => body(range.Item1, range.Item2));
        }
    }
}

/// <summary>
/// A tiny counter-based random source: SplitMix64 seeded by a hash of (pass seed, texel), so every
/// texel's random numbers are fixed by the job seed and don't depend on which thread runs it.
/// </summary>
internal struct HashRandom
{
    private ulong _state;

    public HashRandom(ulong passSeed, int texel)
    {
        _state = Mix(passSeed ^ ((ulong)(uint)texel * 0x9E3779B97F4A7C15UL));
    }

    /// <summary>The SplitMix64 finalizer: a good 64-bit mix.</summary>
    public static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15UL;
        return Mix(_state);
    }

    /// <summary>0 ≤ value &lt; <paramref name="maxExclusive"/>.</summary>
    public int Next(int maxExclusive) => (int)(((NextUInt64() >> 32) * (ulong)(uint)maxExclusive) >> 32);

    /// <summary><paramref name="min"/> ≤ value ≤ <paramref name="max"/>.</summary>
    public int Range(int min, int max) => min + Next(max - min + 1);
}
