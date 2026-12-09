using VarManager.Textures.Imaging;

namespace VarManager.Textures.Fill;

/// <summary>Solver settings for <see cref="HarmonicFill"/>.</summary>
public sealed class HarmonicFillOptions
{
    /// <summary>
    /// Default stop: the residual's L2 norm falls below 1e-7 of the right-hand side's. The residual
    /// under-reports smooth error, so the bar sits well below what a 16-bit output can show; a test
    /// checks the result against a 1e-12 solve.
    /// </summary>
    public const double DefaultTolerance = 1e-7;

    /// <summary>Relative residual at which the conjugate gradient stops.</summary>
    public double Tolerance { get; init; } = DefaultTolerance;

    /// <summary>Iteration cap, so a pathological mask can't run forever.</summary>
    public int MaxIterations { get; init; } = 1000;

    /// <summary>Stops the fill with <see cref="OperationCanceledException"/> between steps when cancelled (T9-4); never changes a result.</summary>
    public CancellationToken Cancellation { get; init; }
}

/// <summary>How a solve ended: conjugate gradient iterations used and the relative residual reached.</summary>
public readonly record struct HarmonicSolveStats(int Iterations, double RelativeResidual);

/// <summary>
/// Membrane (harmonic) fill, docs/phase2/SPEC.md 5.3 step 3 policy <c>replace</c>: the texels under a
/// mask are replaced by the solution of Laplace's equation with the surrounding texels as the
/// boundary condition. The result is the smoothest surface that meets the boundary, so a blemish's
/// colour goes and the tone runs on without an edge; texture detail comes back from the detail fill
/// (T3-2).
/// <para>
/// Unknown texels are those with mask &gt; 0.5 inside the valid plane (the island mask). Texels
/// outside the valid plane are neither boundary nor unknown: an unknown next to the gutter just has
/// one neighbour fewer (a free, zero-slope edge), so gutter colour never bleeds into the fill. Masked
/// texels that can't reach any boundary (a whole island masked) keep their values. Everything not
/// filled is copied bit-identical (texture rule 3).
/// </para>
/// <para>
/// Solver: conjugate gradient preconditioned by one multigrid V-cycle. The coarse levels aggregate
/// 2×2 blocks of unknowns and take the exact Galerkin operator (edges between blocks are summed), so
/// gutters, image edges and odd mask shapes carry down without special cases; Jacobi smoothing on
/// each level and a dense Cholesky solve on the coarsest. Iterations stay roughly flat as holes
/// grow, where plain CG needs about as many iterations as the hole is wide. Sums use fixed chunks
/// added in order, so the result doesn't depend on thread timing.
/// </para>
/// <para>
/// A prepared fill holds only the mask's structure and is reused for every channel and map of a tile.
/// </para>
/// </summary>
public sealed class HarmonicFill
{
    private const byte Outside = 0, Known = 1, Unknown = 2, Stranded = 3;

    /// <summary>Coarsening stops at this many unknowns; that level is solved directly.</summary>
    private const int CoarsestUnknowns = 256;

    /// <summary>Damped Jacobi weight and sweeps before and after the coarse correction.</summary>
    private const double Omega = 0.8;

    private const int Sweeps = 2;

    /// <summary>Fixed chunk size for parallel loops and partial sums (deterministic sums).</summary>
    private const int Chunk = 8192;

    private readonly Level[] _levels;
    private readonly int[] _boundary;
    private readonly int _cropX, _cropY, _cropW;
    private readonly double[] _cholesky;
    private readonly HarmonicFillOptions _options;

    private HarmonicFill(int width, int height, int stranded, HarmonicFillOptions options,
        Level[] levels, int[] boundary, int cropX, int cropY, int cropW)
    {
        Width = width;
        Height = height;
        StrandedCount = stranded;
        _options = options;
        _levels = levels;
        _boundary = boundary;
        _cropX = cropX;
        _cropY = cropY;
        _cropW = cropW;
        _cholesky = levels.Length == 0 ? [] : Factor(levels[^1]);
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Texels the fill solves for.</summary>
    public int UnknownCount => _levels.Length == 0 ? 0 : _levels[0].Count;

    /// <summary>Masked island texels with no path to a boundary texel; they keep their values.</summary>
    public int StrandedCount { get; }

    /// <summary>Multigrid levels, the full-resolution one included (0 when there is nothing to fill).</summary>
    public int LevelCount => _levels.Length;

    /// <summary>
    /// Prepares a fill. <paramref name="mask"/>: texels above 0.5 are filled. <paramref name="valid"/>
    /// (optional): the island mask, texels above 0.5 are inside an island; null means everything is.
    /// </summary>
    public static HarmonicFill Create(float[] mask, int width, int height, float[]? valid = null, HarmonicFillOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        CheckPlane(mask, width, height, nameof(mask));
        if (valid is not null)
            CheckPlane(valid, width, height, nameof(valid));
        options ??= new HarmonicFillOptions();
        if (!(options.Tolerance > 0) || !double.IsFinite(options.Tolerance))
            throw new ArgumentOutOfRangeException(nameof(options), "The tolerance must be a finite number above 0.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxIterations);

        bool IsUnknown(int i) => mask[i] > 0.5f && (valid is null || valid[i] > 0.5f);

        // Bounding box of the unknowns, plus the one-texel ring that holds their boundary values.
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        {
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                if (!IsUnknown(i))
                    continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < 0)
            return new HarmonicFill(width, height, 0, options, [], [], 0, 0, 0);

        int x0 = Math.Max(0, minX - 1), y0 = Math.Max(0, minY - 1);
        int w = Math.Min(width - 1, maxX + 1) - x0 + 1, h = Math.Min(height - 1, maxY + 1) - y0 + 1;
        var labels = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y0 + y) * width + x0 + x;
                labels[y * w + x] = IsUnknown(i) ? Unknown : valid is null || valid[i] > 0.5f ? Known : Outside;
            }
        }

        var (fine, boundary, stranded) = Level.BuildFinest(w, h, labels);
        if (fine.Count == 0)
            return new HarmonicFill(width, height, stranded, options, [], [], 0, 0, 0);
        var levels = new List<Level> { fine };
        while (levels[^1].Count > CoarsestUnknowns && (levels[^1].W > 1 || levels[^1].H > 1))
            levels.Add(levels[^1].Coarsen());
        return new HarmonicFill(width, height, stranded, options, levels.ToArray(), boundary, x0, y0, w);
    }

    /// <summary>Fills every channel of <paramref name="image"/> under <paramref name="mask"/>.</summary>
    public static PlanarImage Fill(PlanarImage image, float[] mask, float[]? valid = null, HarmonicFillOptions? options = null) =>
        Create(mask, image.Width, image.Height, valid, options).Fill(image);

    /// <summary>A copy of <paramref name="image"/> with every channel filled.</summary>
    public PlanarImage Fill(PlanarImage image) => Fill(image, out _);

    /// <summary>
    /// A copy of <paramref name="image"/> with every channel filled; <paramref name="worst"/> is the
    /// channel solve with the highest residual, so a caller can tell when a solve didn't converge.
    /// </summary>
    public PlanarImage Fill(PlanarImage image, out HarmonicSolveStats worst)
    {
        if (image.Width != Width || image.Height != Height)
            throw new ArgumentException($"The image is {image.Width}×{image.Height}; the mask is {Width}×{Height}.", nameof(image));
        var result = image.Clone();
        worst = new HarmonicSolveStats(0, 0);
        for (var c = 0; c < image.Channels; c++)
        {
            var stats = FillPlane(image[c], result[c]);
            if (stats.RelativeResidual > worst.RelativeResidual || stats.Iterations > worst.Iterations && stats.RelativeResidual == worst.RelativeResidual)
                worst = stats;
        }
        return result;
    }

    /// <summary>True when the solve reached the tolerance.</summary>
    public bool Converged(HarmonicSolveStats stats) => stats.RelativeResidual <= _options.Tolerance;

    /// <summary>A copy of <paramref name="plane"/>, filled.</summary>
    public float[] Fill(float[] plane)
    {
        CheckPlane(plane, Width, Height, nameof(plane));
        var result = (float[])plane.Clone();
        FillPlane(plane, result);
        return result;
    }

    /// <summary>
    /// Solves with <paramref name="source"/>'s boundary values and writes the filled texels into
    /// <paramref name="destination"/>; no other texel of it is touched. The two may be the same array.
    /// Safe to call from several threads at once.
    /// </summary>
    public HarmonicSolveStats FillPlane(float[] source, float[] destination)
    {
        CheckPlane(source, Width, Height, nameof(source));
        CheckPlane(destination, Width, Height, nameof(destination));
        if (_levels.Length == 0)
            return new HarmonicSolveStats(0, 0);

        var fine = _levels[0];
        var n = fine.Count;
        // Right-hand side: the sum of each unknown's known neighbours.
        var b = new double[n];
        ForChunks(n, (_, start, end) =>
        {
            for (var k = start; k < end; k++)
            {
                double sum = 0;
                for (var j = 4 * k; j < 4 * k + 4; j++)
                {
                    var g = _boundary[j];
                    if (g >= 0)
                        sum += source[ImageIndex(g)];
                }
                b[k] = sum;
            }
        });
        // A NaN or infinite boundary value would make the whole hole 0 without a word: refuse it.
        if (!Array.TrueForAll(b, double.IsFinite))
            throw new ArgumentException("A texel on the edge of the fill is not a finite number (NaN or infinity).", nameof(source));

        var x = new double[n];
        var stats = Solve(b, x);
        for (var k = 0; k < n; k++)
            destination[ImageIndex(fine.Cells[k])] = (float)x[k];
        return stats;
    }

    private int ImageIndex(int cropCell) => (_cropY + cropCell / _cropW) * Width + _cropX + cropCell % _cropW;

    /// <summary>Conjugate gradient on the finest level, preconditioned by a V-cycle; x starts at 0.</summary>
    private HarmonicSolveStats Solve(double[] b, double[] x)
    {
        var level = _levels[0];
        var n = level.Count;
        var parts = new double[2 * ((n + Chunk - 1) / Chunk)];
        var bNorm = Math.Sqrt(Dot(b, b, parts));
        if (bNorm == 0)
            return new HarmonicSolveStats(0, 0); // all boundary values 0: the solution is 0

        var r = (double[])b.Clone();
        var z = new double[n];
        var ap = new double[n];
        var work = Workspace.Create(_levels);
        Precondition(r, z, work);
        var p = (double[])z.Clone();
        var rz = Dot(r, z, parts);
        var residual = 1.0;
        var iterations = 0;
        while (iterations < _options.MaxIterations)
        {
            _options.Cancellation.ThrowIfCancellationRequested();
            level.Apply(p, ap);
            var pAp = Dot(p, ap, parts);
            if (!(pAp > 0))
                break; // converged to round-off
            var alpha = rz / pAp;
            var chunks = (n + Chunk - 1) / Chunk;
            ForChunks(n, (c, start, end) =>
            {
                double rr = 0;
                for (var k = start; k < end; k++)
                {
                    x[k] += alpha * p[k];
                    r[k] -= alpha * ap[k];
                    rr += r[k] * r[k];
                }
                parts[c] = rr;
            });
            iterations++;
            residual = Math.Sqrt(Sum(parts, chunks)) / bNorm;
            if (residual <= _options.Tolerance)
                break;
            Precondition(r, z, work);
            var rzNew = Dot(r, z, parts);
            var beta = rzNew / rz;
            rz = rzNew;
            ForChunks(n, (_, start, end) =>
            {
                for (var k = start; k < end; k++)
                    p[k] = z[k] + beta * p[k];
            });
        }
        return new HarmonicSolveStats(iterations, residual);
    }

    /// <summary>z = one V-cycle applied to r, starting from 0. Symmetric, so CG stays valid.</summary>
    private void Precondition(double[] r, double[] z, Workspace work)
    {
        Array.Copy(r, work.B[0], r.Length);
        VCycle(0, work);
        Array.Copy(work.X[0], z, z.Length);
    }

    private void VCycle(int l, Workspace work)
    {
        var level = _levels[l];
        double[] b = work.B[l], x = work.X[l], t = work.T[l];
        if (l == _levels.Length - 1)
        {
            SolveDense(level.Count, b, x);
            return;
        }
        Array.Clear(x);
        for (var s = 0; s < Sweeps; s++)
            level.Jacobi(b, x, t);
        // Coarse correction: restrict the residual (sum over each block), solve, add back per block.
        level.Apply(x, t);
        var coarseB = work.B[l + 1];
        Array.Clear(coarseB);
        for (var k = 0; k < level.Count; k++)
            coarseB[level.Parent[k]] += b[k] - t[k];
        VCycle(l + 1, work);
        var coarseX = work.X[l + 1];
        ForChunks(level.Count, (_, start, end) =>
        {
            for (var k = start; k < end; k++)
                x[k] += coarseX[level.Parent[k]];
        });
        for (var s = 0; s < Sweeps; s++)
            level.Jacobi(b, x, t);
    }

    /// <summary>Dense Cholesky factor (lower, row-major) of the coarsest level's matrix.</summary>
    private static double[] Factor(Level level)
    {
        var n = level.Count;
        var a = new double[n * n];
        for (var k = 0; k < n; k++)
        {
            a[k * n + k] = level.Diagonal[k];
            for (var d = 0; d < 4; d++)
            {
                var j = level.Neighbours[4 * k + d];
                if (j >= 0)
                    a[k * n + j] -= level.Weights[4 * k + d];
            }
        }
        for (var j = 0; j < n; j++)
        {
            var sum = a[j * n + j];
            for (var k = 0; k < j; k++)
                sum -= a[j * n + k] * a[j * n + k];
            var diag = Math.Sqrt(Math.Max(sum, 1e-300));
            a[j * n + j] = diag;
            for (var i = j + 1; i < n; i++)
            {
                var s = a[i * n + j];
                for (var k = 0; k < j; k++)
                    s -= a[i * n + k] * a[j * n + k];
                a[i * n + j] = s / diag;
            }
        }
        return a;
    }

    private void SolveDense(int n, double[] b, double[] x)
    {
        var l = _cholesky;
        for (var i = 0; i < n; i++)
        {
            var s = b[i];
            for (var k = 0; k < i; k++)
                s -= l[i * n + k] * x[k];
            x[i] = s / l[i * n + i];
        }
        for (var i = n - 1; i >= 0; i--)
        {
            var s = x[i];
            for (var k = i + 1; k < n; k++)
                s -= l[k * n + i] * x[k];
            x[i] = s / l[i * n + i];
        }
    }

    private static double Dot(double[] a, double[] b, double[] parts)
    {
        var chunks = (a.Length + Chunk - 1) / Chunk;
        ForChunks(a.Length, (c, start, end) =>
        {
            double s = 0;
            for (var k = start; k < end; k++)
                s += a[k] * b[k];
            parts[c] = s;
        });
        return Sum(parts, chunks);
    }

    /// <summary>Partial sums added in chunk order: the same total whatever the threads did.</summary>
    private static double Sum(double[] parts, int count)
    {
        double s = 0;
        for (var c = 0; c < count; c++)
            s += parts[c];
        return s;
    }

    /// <summary>Runs <paramref name="body"/>(chunk, start, end) over fixed chunks of 0..n, in parallel when there are several.</summary>
    private static void ForChunks(int n, Action<int, int, int> body)
    {
        var chunks = (n + Chunk - 1) / Chunk;
        if (chunks <= 1)
            body(0, 0, n);
        else
            Parallel.For(0, chunks, c => body(c, c * Chunk, Math.Min(n, (c + 1) * Chunk)));
    }

    private static void CheckPlane(float[] plane, int width, int height, string name)
    {
        ArgumentNullException.ThrowIfNull(plane, name);
        if (plane.Length != width * height)
            throw new ArgumentException($"The plane holds {plane.Length} values; {width}×{height} needs {width * height}.", name);
    }

    /// <summary>Per-solve vectors for every level, so one prepared fill can solve several planes at once.</summary>
    private sealed class Workspace
    {
        public required double[][] B { get; init; }
        public required double[][] X { get; init; }
        public required double[][] T { get; init; }

        public static Workspace Create(Level[] levels) => new()
        {
            B = levels.Select(l => new double[l.Count]).ToArray(),
            X = levels.Select(l => new double[l.Count]).ToArray(),
            T = levels.Select(l => new double[l.Count]).ToArray(),
        };
    }

    /// <summary>
    /// One level: unknowns on a grid (the crop at level 0, 2× coarser per level), each with up to four
    /// weighted neighbours left, right, up, down. The matrix is Diagonal·u − Σ weight·neighbour; at
    /// level 0 the weights are 1 and the diagonal counts the domain neighbours (known or unknown).
    /// </summary>
    private sealed class Level
    {
        private Level(int w, int h, int[] cells, int[] neighbours, double[] weights, double[] diagonal)
        {
            W = w;
            H = h;
            Cells = cells;
            Neighbours = neighbours;
            Weights = weights;
            Diagonal = diagonal;
            Parent = new int[cells.Length];
        }

        public int W { get; }

        public int H { get; }

        /// <summary>Grid index of each unknown, in raster order.</summary>
        public int[] Cells { get; }

        /// <summary>Four per unknown (left, right, up, down): an unknown's index, or −1.</summary>
        public int[] Neighbours { get; }

        public double[] Weights { get; }

        public double[] Diagonal { get; }

        /// <summary>Each unknown's block on the next coarser level (set when that level is built).</summary>
        public int[] Parent { get; }

        public int Count => Cells.Length;

        /// <summary>
        /// The full-resolution level: marks stranded unknowns (flood fill from the boundary), numbers
        /// the rest in raster order and links neighbours. <c>boundary</c> holds, four per unknown,
        /// the crop cell of each known neighbour or −1.
        /// </summary>
        public static (Level Level, int[] Boundary, int Stranded) BuildFinest(int w, int h, byte[] labels)
        {
            for (var g = 0; g < labels.Length; g++)
            {
                if (labels[g] == Unknown)
                    labels[g] = Stranded;
            }
            var queue = new int[labels.Length];
            int head = 0, tail = 0;
            for (var g = 0; g < labels.Length; g++)
            {
                if (labels[g] != Stranded)
                    continue;
                int x = g % w, y = g / w;
                if ((x > 0 && labels[g - 1] == Known) || (x < w - 1 && labels[g + 1] == Known)
                    || (y > 0 && labels[g - w] == Known) || (y < h - 1 && labels[g + w] == Known))
                {
                    labels[g] = Unknown;
                    queue[tail++] = g;
                }
            }
            while (head < tail)
            {
                var g = queue[head++];
                int x = g % w, y = g / w;
                void Visit(int n)
                {
                    if (labels[n] == Stranded)
                    {
                        labels[n] = Unknown;
                        queue[tail++] = n;
                    }
                }
                if (x > 0) Visit(g - 1);
                if (x < w - 1) Visit(g + 1);
                if (y > 0) Visit(g - w);
                if (y < h - 1) Visit(g + w);
            }

            var index = queue; // reused: crop cell → unknown index
            int count = 0, stranded = 0;
            for (var g = 0; g < labels.Length; g++)
            {
                index[g] = labels[g] == Unknown ? count++ : -1;
                if (labels[g] == Stranded)
                    stranded++;
            }
            var cells = new int[count];
            var neighbours = new int[4 * count];
            var weights = new double[4 * count];
            var diagonal = new double[count];
            var boundary = new int[4 * count];
            for (var g = 0; g < labels.Length; g++)
            {
                var k = index[g];
                if (k < 0)
                    continue;
                cells[k] = g;
                int x = g % w, y = g / w, degree = 0;
                void Link(int slot, bool inside, int n)
                {
                    neighbours[4 * k + slot] = -1;
                    boundary[4 * k + slot] = -1;
                    if (!inside)
                        return;
                    if (labels[n] == Unknown)
                    {
                        neighbours[4 * k + slot] = index[n];
                        weights[4 * k + slot] = 1;
                        degree++;
                    }
                    else if (labels[n] == Known)
                    {
                        boundary[4 * k + slot] = n;
                        degree++;
                    }
                }
                Link(0, x > 0, g - 1);
                Link(1, x < w - 1, g + 1);
                Link(2, y > 0, g - w);
                Link(3, y < h - 1, g + w);
                diagonal[k] = degree;
            }
            return (new Level(w, h, cells, neighbours, weights, diagonal), boundary, stranded);
        }

        /// <summary>
        /// The next coarser level: one unknown per 2×2 block holding any unknown, with the Galerkin
        /// operator for piecewise-constant prolongation (PᵀAP): edges between two blocks add up to
        /// their weight, edges inside a block drop out of the diagonal, and edges to known texels stay
        /// in it. A fine neighbour to the left lies in the same block or the block to the left, so
        /// the coarse level keeps the four-neighbour layout.
        /// </summary>
        public Level Coarsen()
        {
            int cw = (W + 1) / 2, ch = (H + 1) / 2;
            var used = new bool[cw * ch];
            foreach (var g in Cells)
                used[(g / W / 2) * cw + (g % W) / 2] = true;
            var index = new int[cw * ch];
            var count = 0;
            for (var cg = 0; cg < index.Length; cg++)
                index[cg] = used[cg] ? count++ : -1;
            var cells = new int[count];
            for (var cg = 0; cg < index.Length; cg++)
            {
                if (index[cg] >= 0)
                    cells[index[cg]] = cg;
            }

            var neighbours = new int[4 * count];
            Array.Fill(neighbours, -1);
            var weights = new double[4 * count];
            var diagonal = new double[count];
            for (var k = 0; k < Count; k++)
            {
                var g = Cells[k];
                var parent = index[(g / W / 2) * cw + (g % W) / 2];
                Parent[k] = parent;
                diagonal[parent] += Diagonal[k];
                for (var d = 0; d < 4; d++)
                {
                    var j = Neighbours[4 * k + d];
                    if (j < 0)
                        continue;
                    var gj = Cells[j];
                    var other = index[(gj / W / 2) * cw + (gj % W) / 2];
                    if (other == parent)
                    {
                        diagonal[parent] -= Weights[4 * k + d];
                    }
                    else
                    {
                        neighbours[4 * parent + d] = other;
                        weights[4 * parent + d] += Weights[4 * k + d];
                    }
                }
            }
            return new Level(cw, ch, cells, neighbours, weights, diagonal);
        }

        /// <summary>result = A·v.</summary>
        public void Apply(double[] v, double[] result)
        {
            ForChunks(Count, (_, start, end) =>
            {
                for (var k = start; k < end; k++)
                {
                    var a = Diagonal[k] * v[k];
                    for (var j = 4 * k; j < 4 * k + 4; j++)
                    {
                        var n = Neighbours[j];
                        if (n >= 0)
                            a -= Weights[j] * v[n];
                    }
                    result[k] = a;
                }
            });
        }

        /// <summary>One damped Jacobi sweep on A·x = b; <paramref name="scratch"/> holds A·x.</summary>
        public void Jacobi(double[] b, double[] x, double[] scratch)
        {
            Apply(x, scratch);
            ForChunks(Count, (_, start, end) =>
            {
                for (var k = start; k < end; k++)
                    x[k] += Omega * (b[k] - scratch[k]) / Diagonal[k];
            });
        }
    }
}
