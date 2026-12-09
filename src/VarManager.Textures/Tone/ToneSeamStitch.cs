using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tone;

/// <summary>One tile of a <see cref="ToneSeamStitch"/>: its size, region map and the σ its base is blurred with.</summary>
/// <param name="Name">The tile name (for messages).</param>
/// <param name="Regions">Per texel the region (island) id, or −1 for a texel that takes no part, as given to <see cref="ToneSpatial.BaseShift"/>.</param>
/// <param name="Sigma">σ of the tile's low-pass in texels (already scaled to the tile).</param>
public sealed record ToneStitchTile(string Name, int Width, int Height, int[] Regions, float Sigma);

/// <summary>
/// One seam sample pair: the same surface point on side A and side B, in texels on each side's tile
/// (continuous: texel (x, y) covers [x, x + 1) × [y, y + 1)). Tiles index into the stitch's tile list.
/// </summary>
/// <param name="Seam">The seam the sample belongs to; consecutive samples of one seam give the seam's direction.</param>
public readonly record struct ToneStitchSample(int Seam, int TileA, float XA, float YA, int RegionA, int TileB, float XB, float YB, int RegionB);

/// <summary>
/// Texels from across a seam added to one region's low-pass (<see cref="ToneSpatial.RegionBlur(PlanarImage, int[], float, ToneRegionApron?)"/>):
/// per entry the region it extends, the texel it sits on (outside that region) and its value per channel.
/// Entries are sorted by region, then texel.
/// </summary>
public sealed class ToneRegionApron
{
    internal ToneRegionApron(int[] region, int[] pixel, float[][] values, float weight)
    {
        Region = region;
        Pixel = pixel;
        Values = values;
        Weight = weight;
    }

    public int Count => Region.Length;

    public int[] Region { get; }

    public int[] Pixel { get; }

    /// <summary>One array per channel (L, a, b), one value per entry; NaN where the source texel couldn't be read.</summary>
    public float[][] Values { get; }

    /// <summary>The blur weight of every entry: the apron is laid on every stride-th texel, so each stands for stride² texels.</summary>
    public float Weight { get; }
}

/// <summary>
/// The seam-aware spatial tone base (T5-4, docs/phase2/SPEC.md 6.2 "As built"): each region's
/// low-pass is continued across its seams, so the base on the two sides of a seam is the low-pass of
/// the same stretch of surface and the spatial shift doesn't step there.
/// </summary>
/// <remarks>
/// <para>A region blurred on its own (T5-2) sees only its own side near a seam: its base there is the mean
/// of a half disc reaching inward, and where the tone difference between the two skins changes across
/// the seam the two sides' half discs disagree by about σ times that gradient, a step the seam check
/// (T5-3) sees at the shoulders. The stitch lays an apron round each region where it meets a seam:
/// every texel outside the region within the blur radius of the region's seam samples is linked, through
/// its nearest sample, to the matching texel on the other side (outward distance t and offset s along
/// the seam on this side become inward ρt and ρs on the other, ρ the local texel-size ratio along the
/// seam). The apron texels then count in the normalized convolution like the region's own, so near the
/// seam the disc is whole: half this side, half the other side.</para>
/// <para>Only texels the blur reads are touched: the apron lives in the region's own blur buffer, never
/// in the image, and the output still changes only the region's own texels, so the gutter stays as it
/// was. The apron is laid on every stride-th texel (stride ≈ σ / 15, each texel weighted stride²), which
/// the blur can't tell from a full one and which keeps it small at 4096. Links are made from the region
/// maps and the seam samples alone; the colour of each linked texel is read when its tile is gathered
/// (<see cref="Gather"/>), so a job holds one tile image at a time. Everything runs in a fixed order and
/// ties go to the lower sample, so the result is deterministic.</para>
/// </remarks>
public sealed class ToneSeamStitch
{
    /// <summary>The apron is laid on every stride-th texel, stride = max(1, ⌊σ / this⌋).</summary>
    public const float SigmaPerStride = 15f;

    /// <summary>Samples of one seam closer than this (texels, both sides) are neighbours for the seam's direction.</summary>
    private const float NeighbourDistance = 8f;

    private readonly ToneStitchTile[] _tiles;
    private readonly Links[] _links;
    private readonly bool[] _gathered;

    private sealed class Links(int stride, int[] region, int[] pixel, int[] sourceTile, int[] sourcePixel)
    {
        public readonly int Stride = stride;
        public readonly int[] Region = region;
        public readonly int[] Pixel = pixel;
        public readonly int[] SourceTile = sourceTile;
        public readonly int[] SourcePixel = sourcePixel;
        public readonly float[][] Original = [new float[pixel.Length], new float[pixel.Length], new float[pixel.Length]];
        public readonly float[][] New = [new float[pixel.Length], new float[pixel.Length], new float[pixel.Length]];
    }

    private ToneSeamStitch(ToneStitchTile[] tiles, Links[] links, int samples)
    {
        _tiles = tiles;
        _links = links;
        _gathered = new bool[tiles.Length];
        Samples = samples;
    }

    public IReadOnlyList<ToneStitchTile> Tiles => _tiles;

    /// <summary>Seam samples stitched.</summary>
    public int Samples { get; }

    /// <summary>Apron texels on a tile (all regions).</summary>
    public int LinkCount(int tile) => _links[tile].Pixel.Length;

    /// <summary>
    /// The stitch for <paramref name="tiles"/> from the seam samples of <paramref name="table"/> whose
    /// two tiles are both in the list (by name, case-insensitive): every seam, across tiles or inside
    /// one. Region ids are the UV set's island ids (<see cref="SeamTable.IslandA"/>).
    /// </summary>
    public static ToneSeamStitch FromSeamTable(SeamTable table, IReadOnlyList<ToneStitchTile> tiles)
    {
        var index = table.TileNames.Select(n => tiles.ToList().FindIndex(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase))).ToArray();
        var samples = new List<ToneStitchSample>();
        for (var i = 0; i < table.SampleCount; i++)
        {
            int a = index[table.TileA[i]], b = index[table.TileB[i]];
            if (a < 0 || b < 0)
                continue;
            ToneStitchTile ta = tiles[a], tb = tiles[b];
            samples.Add(new ToneStitchSample(table.SampleSeam[i],
                a, table.UvA[2 * i] * ta.Width, (1f - table.UvA[2 * i + 1]) * ta.Height, table.IslandA[i],
                b, table.UvB[2 * i] * tb.Width, (1f - table.UvB[2 * i + 1]) * tb.Height, table.IslandB[i]));
        }
        return Build(tiles, samples);
    }

    /// <summary>
    /// Links every apron texel of every region on <paramref name="tiles"/> to its texel across the seam.
    /// Samples must be in walk order per seam (consecutive samples of one seam follow on along it).
    /// </summary>
    public static ToneSeamStitch Build(IReadOnlyList<ToneStitchTile> tiles, IReadOnlyList<ToneStitchSample> samples)
    {
        foreach (var t in tiles)
        {
            if (t.Width <= 0 || t.Height <= 0 || t.Regions.Length != t.Width * t.Height)
                throw new ArgumentException($"The {t.Name} tile's region map doesn't match its size.", nameof(tiles));
            if (!(float.IsFinite(t.Sigma) && t.Sigma > 0))
                throw new ArgumentException($"The {t.Name} tile's sigma must be a positive number.", nameof(tiles));
        }
        foreach (var s in samples)
        {
            if ((uint)s.TileA >= (uint)tiles.Count || (uint)s.TileB >= (uint)tiles.Count)
                throw new ArgumentException("A stitch sample names a tile outside the list.", nameof(samples));
        }
        var sides = Geometry(tiles, samples);

        // Per tile and region: the sample sides on it whose region that is (the targets), each with
        // its source on the other side.
        var links = new Links[tiles.Count];
        for (var t = 0; t < tiles.Count; t++)
        {
            var tile = tiles[t];
            var byRegion = new SortedDictionary<int, List<int>>(); // region -> side indices (2k = A, 2k + 1 = B)
            for (var k = 0; k < samples.Count; k++)
            {
                var s = samples[k];
                if (s.TileA == t && s.RegionA >= 0 && s.RegionB >= 0)
                    Add(byRegion, s.RegionA, 2 * k);
                if (s.TileB == t && s.RegionB >= 0 && s.RegionA >= 0)
                    Add(byRegion, s.RegionB, 2 * k + 1);
            }
            var stride = Math.Max(1, (int)MathF.Floor(tile.Sigma / SigmaPerStride));
            var reach = Gaussian.Radius(tile.Sigma);
            var boxes = RegionBoxes(tile);
            List<int> region = [], pixel = [], sourceTile = [], sourcePixel = [];
            foreach (var (id, targets) in byRegion)
            {
                if (!boxes.TryGetValue(id, out var box))
                    continue;
                LinkRegion(tiles, samples, sides, t, id, targets, box, stride, reach, region, pixel, sourceTile, sourcePixel);
            }
            links[t] = new Links(stride, [.. region], [.. pixel], [.. sourceTile], [.. sourcePixel]);
        }
        return new ToneSeamStitch([.. tiles], links, samples.Count);
    }

    /// <summary>
    /// Reads the colour (Lab) of every apron texel whose source is on tile <paramref name="tile"/>, in
    /// the original and in the new set. Every tile with links into it must be gathered before
    /// <see cref="Apron"/>.
    /// </summary>
    public void Gather(int tile, PlanarImage originalSrgb, PlanarImage newSrgb)
    {
        var t = _tiles[tile];
        foreach (var image in new[] { originalSrgb, newSrgb })
        {
            if (image.Width != t.Width || image.Height != t.Height || image.Channels < 3)
                throw new ArgumentException($"The {t.Name} tile's images must be {t.Width}×{t.Height} colour images to gather the seam stitch.");
        }
        foreach (var links in _links)
        {
            Parallel.For(0, links.Pixel.Length, i =>
            {
                if (links.SourceTile[i] != tile)
                    return;
                var p = links.SourcePixel[i];
                Read(originalSrgb, p, links.Original, i);
                Read(newSrgb, p, links.New, i);
            });
        }
        _gathered[tile] = true;
    }

    /// <summary>The apron of tile <paramref name="tile"/> in the original's (true) or the new set's colours.</summary>
    public ToneRegionApron Apron(int tile, bool original)
    {
        var links = _links[tile];
        foreach (var source in links.SourceTile.Distinct())
        {
            if (!_gathered[source])
                throw new InvalidOperationException($"The seam stitch needs the {_tiles[source].Name} tile gathered before the {_tiles[tile].Name} tile's base.");
        }
        return new ToneRegionApron(links.Region, links.Pixel, original ? links.Original : links.New, links.Stride * links.Stride);
    }

    private static void Read(PlanarImage srgb, int p, float[][] into, int i)
    {
        float r = srgb[0][p], g = srgb[1][p], b = srgb[2][p];
        if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b))
        {
            into[0][i] = into[1][i] = into[2][i] = float.NaN;
            return;
        }
        var lab = ColorSpace.SrgbToLab(r, g, b);
        into[0][i] = (float)lab.L;
        into[1][i] = (float)lab.A;
        into[2][i] = (float)lab.B;
    }

    private static void Add(SortedDictionary<int, List<int>> map, int key, int value)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(value);
    }

    /// <summary>Per sample side (2k = A, 2k + 1 = B): unit tangent (in sample order), unit inward normal, and the texel-size ratio to the other side.</summary>
    private readonly record struct Side(float X, float Y, float Tx, float Ty, float Nx, float Ny, float Scale);

    private static Side[] Geometry(IReadOnlyList<ToneStitchTile> tiles, IReadOnlyList<ToneStitchSample> samples)
    {
        var n = samples.Count;
        var sides = new Side[2 * n];
        var ratio = new float[n];
        var spanA = new (float X, float Y)[n];
        var spanB = new (float X, float Y)[n];
        for (var k = 0; k < n; k++)
        {
            int first = k, last = k;
            for (var j = k - 1; j >= Math.Max(0, k - 3) && Follows(samples, j, j + 1); j--)
                first = j;
            for (var j = k + 1; j <= Math.Min(n - 1, k + 3) && Follows(samples, j - 1, j); j++)
                last = j;
            spanA[k] = (samples[last].XA - samples[first].XA, samples[last].YA - samples[first].YA);
            spanB[k] = (samples[last].XB - samples[first].XB, samples[last].YB - samples[first].YB);
            float la = Length(spanA[k]), lb = Length(spanB[k]);
            ratio[k] = la > 1e-3f && lb > 1e-3f ? Math.Clamp(lb / la, 0.25f, 4f) : float.NaN;
        }
        // A sample with no usable span (a seam of one sample) takes its seam's median ratio, else 1.
        var median = samples.Select((s, k) => (s.Seam, k)).Where(p => float.IsFinite(ratio[p.k])).GroupBy(p => p.Seam)
            .ToDictionary(g => g.Key, g => { var v = g.Select(p => ratio[p.k]).Order().ToArray(); return v[v.Length / 2]; });
        for (var k = 0; k < n; k++)
        {
            var s = samples[k];
            var r = float.IsFinite(ratio[k]) ? ratio[k] : median.GetValueOrDefault(s.Seam, 1f);
            sides[2 * k] = Make(tiles[s.TileA], s.XA, s.YA, s.RegionA, spanA[k], r);
            sides[2 * k + 1] = Make(tiles[s.TileB], s.XB, s.YB, s.RegionB, spanB[k], 1f / r);
        }
        return sides;
    }

    private static bool Follows(IReadOnlyList<ToneStitchSample> samples, int j, int k)
    {
        ToneStitchSample a = samples[j], b = samples[k];
        return a.Seam == b.Seam
            && Length((b.XA - a.XA, b.YA - a.YA)) <= NeighbourDistance
            && Length((b.XB - a.XB, b.YB - a.YB)) <= NeighbourDistance;
    }

    private static float Length((float X, float Y) v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y);

    /// <summary>One side: the tangent along the span, the normal turned 90° towards the side with more of the sample's own region.</summary>
    private static Side Make(ToneStitchTile tile, float x, float y, int region, (float X, float Y) span, float scale)
    {
        var length = Length(span);
        float tx, ty;
        if (length < 1e-6f)
            (tx, ty) = (1f, 0f);
        else
            (tx, ty) = (span.X / length, span.Y / length);
        float nx = -ty, ny = tx;
        if (Score(tile, x, y, -nx, -ny, region) > Score(tile, x, y, nx, ny, region))
            (nx, ny) = (-nx, -ny);
        return new Side(x, y, tx, ty, nx, ny, scale);
    }

    private static int Score(ToneStitchTile tile, float x, float y, float dx, float dy, int region)
    {
        var score = 0;
        foreach (var d in (ReadOnlySpan<float>)[1f, 2f, 3f, 5f, 8f])
        {
            int px = (int)MathF.Floor(x + dx * d), py = (int)MathF.Floor(y + dy * d);
            if ((uint)px < (uint)tile.Width && (uint)py < (uint)tile.Height && tile.Regions[py * tile.Width + px] == region)
                score++;
        }
        return score;
    }

    private readonly record struct Box(int X0, int Y0, int X1, int Y1);

    private static Dictionary<int, Box> RegionBoxes(ToneStitchTile tile)
    {
        var boxes = new Dictionary<int, Box>();
        int w = tile.Width, h = tile.Height;
        for (var y = 0; y < h; y++)
        {
            for (int x = 0, i = y * w; x < w; x++, i++)
            {
                var id = tile.Regions[i];
                if (id < 0)
                    continue;
                boxes[id] = boxes.TryGetValue(id, out var b)
                    ? new Box(Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y))
                    : new Box(x, y, x, y);
            }
        }
        return boxes;
    }

    /// <summary>
    /// The apron of one region: every stride-th texel outside it within <paramref name="reach"/> of one
    /// of its seam samples, on the outer side of that sample, linked to the matching texel on the other side.
    /// </summary>
    private static void LinkRegion(IReadOnlyList<ToneStitchTile> tiles, IReadOnlyList<ToneStitchSample> samples, Side[] sides,
        int t, int id, List<int> targets, Box box, int stride, int reach,
        List<int> region, List<int> pixel, List<int> sourceTile, List<int> sourcePixel)
    {
        var tile = tiles[t];
        int w = tile.Width, h = tile.Height;
        var xyz = new float[3 * targets.Count];
        for (var j = 0; j < targets.Count; j++)
        {
            var side = sides[targets[j]];
            xyz[3 * j] = side.X;
            xyz[3 * j + 1] = side.Y;
        }
        var tree = new PointTree(xyz);
        int x0 = Math.Max(0, box.X0 - reach), y0 = Math.Max(0, box.Y0 - reach);
        int x1 = Math.Min(w - 1, box.X1 + reach), y1 = Math.Min(h - 1, box.Y1 + reach);
        foreach (var j in Enumerable.Range(0, targets.Count))
        {
            var side = sides[targets[j]];
            x0 = Math.Max(0, Math.Min(x0, (int)side.X - reach));
            y0 = Math.Max(0, Math.Min(y0, (int)side.Y - reach));
            x1 = Math.Min(w - 1, Math.Max(x1, (int)side.X + reach));
            y1 = Math.Min(h - 1, Math.Max(y1, (int)side.Y + reach));
        }
        var firstRow = (y0 + stride - 1) / stride * stride;
        var firstColumn = (x0 + stride - 1) / stride * stride;
        var rows = firstRow > y1 ? 0 : (y1 - firstRow) / stride + 1;
        var found = new List<(int Pixel, int SourceTile, int SourcePixel)>[rows];
        Parallel.For(0, rows, r =>
        {
            var y = firstRow + r * stride;
            var list = found[r] = [];
            for (var x = firstColumn; x <= x1; x += stride)
            {
                var i = y * w + x;
                if (tile.Regions[i] == id)
                    continue;
                float qx = x + 0.5f, qy = y + 0.5f;
                var j = tree.Nearest(qx, qy, 0f, reach, out _);
                if (j < 0)
                    continue;
                var at = targets[j];
                var side = sides[at];
                float vx = qx - side.X, vy = qy - side.Y;
                var out_ = -(vx * side.Nx + vy * side.Ny); // outward distance from the seam
                var along = vx * side.Tx + vy * side.Ty;
                // On the region's own side, or past the end of the seam (beyond a 1:2 fan): no link.
                if (out_ <= 0f || MathF.Abs(along) > 0.5f * out_ + 2f)
                    continue;
                var k = at / 2;
                var other = sides[at ^ 1];
                var s = samples[k];
                var (otherTile, otherRegion) = (at & 1) == 0 ? (s.TileB, s.RegionB) : (s.TileA, s.RegionA);
                var source = tiles[otherTile];
                var scale = side.Scale;
                var sx = other.X + scale * (out_ * other.Nx + along * other.Tx);
                var sy = other.Y + scale * (out_ * other.Ny + along * other.Ty);
                int px = (int)MathF.Floor(sx), py = (int)MathF.Floor(sy);
                if ((uint)px >= (uint)source.Width || (uint)py >= (uint)source.Height)
                    continue;
                var p = py * source.Width + px;
                if (source.Regions[p] != otherRegion)
                    continue; // the other side's island is narrower than the reach here
                list.Add((i, otherTile, p));
            }
        });
        foreach (var list in found)
        {
            foreach (var (p, st, sp) in list)
            {
                region.Add(id);
                pixel.Add(p);
                sourceTile.Add(st);
                sourcePixel.Add(sp);
            }
        }
    }
}
