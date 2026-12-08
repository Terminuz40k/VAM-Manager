namespace VarManager.Textures.Filters;

/// <summary>The structuring element of a morphology operation.</summary>
public enum StructuringElement
{
    /// <summary>All texels with dx² + dy² ≤ r²: round, the same reach in every direction. The default.</summary>
    Disk,

    /// <summary>All texels with |dx| ≤ r and |dy| ≤ r: faster (separable), but reaches further along the diagonals.</summary>
    Square,
}

/// <summary>Connected components of a mask: Labels[i] is 0 for background, else 1..Count; Sizes[label] is its texel count.</summary>
public sealed class Components(int[] labels, int count, int[] sizes)
{
    public int[] Labels { get; } = labels;

    public int Count { get; } = count;

    /// <summary>Texel count per label; Sizes[0] is unused (0).</summary>
    public int[] Sizes { get; } = sizes;

    /// <summary>The label with the most texels (the lowest label on a tie), or 0 when there are none.</summary>
    public int Largest()
    {
        var best = 0;
        for (var label = 1; label <= Count; label++)
        {
            if (Sizes[label] > Sizes[best])
                best = label;
        }
        return best;
    }

    /// <summary>A 0/1 mask of one component.</summary>
    public float[] Mask(int label) => Labels.Select(l => l == label && label != 0 ? 1f : 0f).ToArray();
}

/// <summary>
/// Morphology on masks stored as float planes. Dilate is the maximum and erode the minimum over
/// the structuring element, so a 0/1 mask stays 0/1 and a feathered mask grows or shrinks
/// smoothly. Outside the image counts as neutral (ignored), not as background: a mask touching
/// the border is not eroded from the border. Radii are in texels and may be fractional (a disk
/// of radius 2.5 holds the texels with dx² + dy² ≤ 6.25).
/// <para>
/// The 1D max/min runs in O(1) per texel (van Herk / Gil-Werman). A square is two 1D passes; a
/// disk is, per output row, one 1D pass of each row it covers with that row's half width.
/// </para>
/// </summary>
public static class Morphology
{
    public static float[] Dilate(float[] mask, int width, int height, float radius, StructuringElement shape = StructuringElement.Disk) =>
        Extremum(mask, width, height, radius, shape, max: true);

    public static float[] Erode(float[] mask, int width, int height, float radius, StructuringElement shape = StructuringElement.Disk) =>
        Extremum(mask, width, height, radius, shape, max: false);

    /// <summary>Dilate then erode: closes gaps and dents narrower than the element.</summary>
    public static float[] Close(float[] mask, int width, int height, float radius, StructuringElement shape = StructuringElement.Disk) =>
        Erode(Dilate(mask, width, height, radius, shape), width, height, radius, shape);

    /// <summary>Erode then dilate: removes specks and spurs narrower than the element.</summary>
    public static float[] Open(float[] mask, int width, int height, float radius, StructuringElement shape = StructuringElement.Disk) =>
        Dilate(Erode(mask, width, height, radius, shape), width, height, radius, shape);

    /// <summary>
    /// Sets every hole to 1: a background texel (≤ <paramref name="threshold"/>) that is not
    /// 4-connected to the image border. Other texels keep their values.
    /// </summary>
    public static float[] FillHoles(float[] mask, int width, int height, float threshold = 0.5f)
    {
        Gaussian.CheckPlane(mask, width, height, nameof(mask));
        var outside = new bool[mask.Length];
        var stack = new Stack<int>();
        void Seed(int i)
        {
            if (!outside[i] && mask[i] <= threshold)
            {
                outside[i] = true;
                stack.Push(i);
            }
        }
        for (var x = 0; x < width; x++)
        {
            Seed(x);
            Seed((height - 1) * width + x);
        }
        for (var y = 0; y < height; y++)
        {
            Seed(y * width);
            Seed(y * width + width - 1);
        }
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            int x = i % width, y = i / width;
            if (x > 0) Seed(i - 1);
            if (x < width - 1) Seed(i + 1);
            if (y > 0) Seed(i - width);
            if (y < height - 1) Seed(i + width);
        }
        var result = (float[])mask.Clone();
        for (var i = 0; i < result.Length; i++)
        {
            if (result[i] <= threshold && !outside[i])
                result[i] = 1f;
        }
        return result;
    }

    /// <summary>
    /// Labels the connected regions of texels above <paramref name="threshold"/>, in scan order
    /// (the region holding the first foreground texel in row-major order is label 1), so labels
    /// are the same every run.
    /// </summary>
    public static Components Label(float[] mask, int width, int height, float threshold = 0.5f, bool eightConnected = true)
    {
        Gaussian.CheckPlane(mask, width, height, nameof(mask));
        var labels = new int[mask.Length];
        var sizes = new List<int> { 0 };
        var stack = new Stack<int>();
        for (var start = 0; start < mask.Length; start++)
        {
            if (labels[start] != 0 || mask[start] <= threshold)
                continue;
            var label = sizes.Count;
            var size = 0;
            labels[start] = label;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                size++;
                int x = i % width, y = i / width;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = y + dy;
                    if (ny < 0 || ny >= height)
                        continue;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if (nx < 0 || nx >= width || (dx == 0 && dy == 0) || (!eightConnected && dx != 0 && dy != 0))
                            continue;
                        var j = ny * width + nx;
                        if (labels[j] == 0 && mask[j] > threshold)
                        {
                            labels[j] = label;
                            stack.Push(j);
                        }
                    }
                }
            }
            sizes.Add(size);
        }
        return new Components(labels, sizes.Count - 1, sizes.ToArray());
    }

    private static float[] Extremum(float[] mask, int width, int height, float radius, StructuringElement shape, bool max)
    {
        Gaussian.CheckPlane(mask, width, height, nameof(mask));
        Gaussian.CheckSigma(radius, nameof(radius));
        var reach = radius <= 0 ? 0 : (int)MathF.Floor(radius);
        if (reach == 0)
            return (float[])mask.Clone();
        var result = new float[mask.Length];
        var neutral = max ? float.NegativeInfinity : float.PositiveInfinity;

        if (shape == StructuringElement.Square)
        {
            var rows = new float[mask.Length];
            Parallel.For(0, height, () => new Filter1D(width, reach), (y, _, f) =>
            {
                f.Run(mask.AsSpan(y * width, width), rows.AsSpan(y * width, width), reach, max);
                return f;
            }, _ => { });
            Parallel.For(0, height, y =>
            {
                var output = result.AsSpan(y * width, width);
                output.Fill(neutral);
                for (var yy = Math.Max(0, y - reach); yy <= Math.Min(height - 1, y + reach); yy++)
                    Combine(rows.AsSpan(yy * width, width), output, max);
            });
            return result;
        }

        // Half width of the disk on each row offset: the largest h with h² + dy² ≤ r².
        var r2 = (double)radius * radius;
        var halfWidth = new int[reach + 1];
        for (var dy = 0; dy <= reach; dy++)
        {
            var h = (int)Math.Floor(Math.Sqrt(r2 - (double)dy * dy));
            while ((double)(h + 1) * (h + 1) + (double)dy * dy <= r2) h++;
            while (h > 0 && (double)h * h + (double)dy * dy > r2) h--;
            halfWidth[dy] = h;
        }
        Parallel.For(0, height, () => new Filter1D(width, reach), (y, _, f) =>
        {
            var output = result.AsSpan(y * width, width);
            output.Fill(neutral);
            for (var yy = Math.Max(0, y - reach); yy <= Math.Min(height - 1, y + reach); yy++)
            {
                f.Run(mask.AsSpan(yy * width, width), f.Row, halfWidth[Math.Abs(yy - y)], max);
                Combine(f.Row, output, max);
            }
            return f;
        }, _ => { });
        return result;
    }

    private static void Combine(ReadOnlySpan<float> row, Span<float> output, bool max)
    {
        for (var x = 0; x < output.Length; x++)
            output[x] = max ? MathF.Max(output[x], row[x]) : MathF.Min(output[x], row[x]);
    }

    /// <summary>Running max/min over a window of 2h+1 (van Herk / Gil-Werman), with neutral padding outside the row.</summary>
    private sealed class Filter1D(int width, int maxHalf)
    {
        private readonly float[] padded = new float[width + 2 * maxHalf];
        private readonly float[] forward = new float[width + 2 * maxHalf];
        private readonly float[] backward = new float[width + 2 * maxHalf];

        public float[] Row { get; } = new float[width];

        public void Run(ReadOnlySpan<float> input, Span<float> output, int half, bool max)
        {
            var n = input.Length;
            if (half == 0)
            {
                input.CopyTo(output);
                return;
            }
            var window = 2 * half + 1;
            var length = n + 2 * half;
            var neutral = max ? float.NegativeInfinity : float.PositiveInfinity;
            padded.AsSpan(0, half).Fill(neutral);
            input.CopyTo(padded.AsSpan(half));
            padded.AsSpan(half + n, half).Fill(neutral);
            for (var i = 0; i < length; i++)
                forward[i] = i % window == 0 ? padded[i] : Pick(forward[i - 1], padded[i], max);
            for (var i = length - 1; i >= 0; i--)
                backward[i] = i % window == window - 1 || i == length - 1 ? padded[i] : Pick(backward[i + 1], padded[i], max);
            for (var x = 0; x < n; x++)
                output[x] = Pick(backward[x], forward[x + window - 1], max);
        }

        private static float Pick(float a, float b, bool max) => max ? MathF.Max(a, b) : MathF.Min(a, b);
    }
}
