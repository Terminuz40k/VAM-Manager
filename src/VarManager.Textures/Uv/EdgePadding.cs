using VarManager.Textures.Imaging;

namespace VarManager.Textures.Uv;

/// <summary>
/// Edge padding (docs/phase2/SPEC.md 4.2): island content is grown into the gutter so mipmapping
/// and bilinear filtering never pull gutter colour into island edges. The pad is
/// <see cref="BasePixels"/> × s texels wide, s = tile width / 4096 (SPEC 3). Island texels are
/// never written.
/// </summary>
/// <remarks>
/// The gutter is filled ring by ring: ring k is every gutter texel whose nearest island texel is k
/// steps away (8-connected, so the pad is a Chebyshev distance). Each ring texel takes the mean of
/// its 8 neighbours from earlier rings. A ring reads only texels finished before it, so every texel
/// is computed independently and the result is the same whatever the thread order. Gutter texels
/// beyond the pad keep their values.
/// </remarks>
public static class EdgePadding
{
    /// <summary>The pad width for a 4096 tile.</summary>
    public const int BasePixels = 8;

    /// <summary>The pad width for a tile <paramref name="width"/> texels wide: 8 × width / 4096, at least 1.</summary>
    public static int RadiusFor(int width) => Math.Max(1, (int)Math.Round(BasePixels * width / 4096.0, MidpointRounding.AwayFromZero));

    /// <summary>Pads every channel of <paramref name="image"/> in place using the tile's island map.</summary>
    public static void Apply(PlanarImage image, UvTileMaps maps, int? radius = null) =>
        Apply(image, maps.Island, radius);

    /// <summary>
    /// Pads every channel of <paramref name="image"/> in place. <paramref name="island"/> holds one
    /// value per texel, negative for gutter. The default radius is <see cref="RadiusFor"/> the width.
    /// </summary>
    public static void Apply(PlanarImage image, int[] island, int? radius = null)
    {
        var plan = Plan(island, image.Width, image.Height, radius ?? RadiusFor(image.Width));
        foreach (var plane in image.Planes)
            plan.Fill(plane);
    }

    /// <summary>The fill order for one island map, reusable for every map of a tile.</summary>
    public static PaddingPlan Plan(int[] island, int width, int height, int radius)
    {
        if (island.Length != width * height)
            throw new ArgumentException($"The island map holds {island.Length} values; {width}×{height} needs {width * height}.", nameof(island));
        ArgumentOutOfRangeException.ThrowIfNegative(radius);

        // level: 0 island, k ring k, int.MaxValue not (yet) reached.
        var level = new int[island.Length];
        var frontier = new List<int>();
        for (var i = 0; i < island.Length; i++)
            level[i] = island[i] >= 0 ? 0 : int.MaxValue;
        for (var i = 0; i < island.Length; i++)
        {
            if (level[i] == 0)
                continue;
            if (HasNeighbourBelow(level, i, width, height, 1))
                frontier.Add(i);
        }

        var rings = new List<int[]>();
        for (var k = 1; k <= radius && frontier.Count > 0; k++)
        {
            var ring = frontier.ToArray();
            foreach (var i in ring)
                level[i] = k;
            rings.Add(ring);
            frontier.Clear();
            foreach (var i in ring)
            {
                int x = i % width, y = i / width;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = y + dy;
                    if ((uint)ny >= (uint)height)
                        continue;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if ((uint)nx >= (uint)width)
                            continue;
                        var j = ny * width + nx;
                        if (level[j] == int.MaxValue)
                        {
                            level[j] = int.MaxValue - 1; // queued; set to k + 1 when the ring is taken
                            frontier.Add(j);
                        }
                    }
                }
            }
            // The order of a ring doesn't change the result (each texel reads only earlier rings),
            // but sorting keeps memory access in row order.
            frontier.Sort();
        }
        return new PaddingPlan(width, height, level, rings);
    }

    private static bool HasNeighbourBelow(int[] level, int i, int width, int height, int k)
    {
        int x = i % width, y = i / width;
        for (var dy = -1; dy <= 1; dy++)
        {
            var ny = y + dy;
            if ((uint)ny >= (uint)height)
                continue;
            for (var dx = -1; dx <= 1; dx++)
            {
                var nx = x + dx;
                if ((uint)nx < (uint)width && level[ny * width + nx] < k)
                    return true;
            }
        }
        return false;
    }
}

/// <summary>A precomputed padding order (<see cref="EdgePadding.Plan"/>).</summary>
public sealed class PaddingPlan
{
    private readonly int[] _level;
    private readonly List<int[]> _rings;

    internal PaddingPlan(int width, int height, int[] level, List<int[]> rings)
    {
        Width = width;
        Height = height;
        _level = level;
        _rings = rings;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Number of rings actually filled (the radius, or fewer where the gutter runs out).</summary>
    public int RingCount => _rings.Count;

    /// <summary>Gutter texels the pad reaches.</summary>
    public int PaddedTexels => _rings.Sum(r => r.Length);

    /// <summary>Fills the gutter of one plane in place; island texels are only read.</summary>
    public void Fill(float[] plane)
    {
        if (plane.Length != Width * Height)
            throw new ArgumentException("The plane doesn't match the plan's size.", nameof(plane));
        for (var k = 0; k < _rings.Count; k++)
        {
            var ring = _rings[k];
            var ringLevel = k + 1;
            Parallel.For(0, (ring.Length + 4095) / 4096, chunk =>
            {
                var end = Math.Min(ring.Length, (chunk + 1) * 4096);
                for (var r = chunk * 4096; r < end; r++)
                {
                    var i = ring[r];
                    int x = i % Width, y = i / Width;
                    float sum = 0;
                    var count = 0;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        var ny = y + dy;
                        if ((uint)ny >= (uint)Height)
                            continue;
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var nx = x + dx;
                            if ((uint)nx >= (uint)Width)
                                continue;
                            var j = ny * Width + nx;
                            if (_level[j] < ringLevel)
                            {
                                sum += plane[j];
                                count++;
                            }
                        }
                    }
                    plane[i] = sum / count;
                }
            });
        }
    }
}
