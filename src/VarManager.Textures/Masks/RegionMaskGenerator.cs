using System.Collections.Concurrent;
using System.Numerics;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Masks;

/// <summary>
/// Generates region masks (docs/phase2/SPEC.md 4.3) from <see cref="MaskRuleSet"/> rules over the
/// figure mesh, rasterized through a tile's UV maps: each texel's 3D position (the position map)
/// is tested against the rules in cm, then feathered outward. One rule therefore works for every
/// UV set, and the masks follow the surface across UV seams.
/// </summary>
/// <remarks>
/// Every condition is a signed distance that changes at most 1 cm per cm, so a whole triangle is
/// decided from its centroid when the centroid is farther from the mask edge than the triangle is
/// wide; only triangles that straddle the edge are evaluated per texel. Texel values depend only on
/// the texel's own position, so the result is the same whatever the thread timing.
/// </remarks>
public sealed class RegionMaskGenerator
{
    /// <summary>Group distances past a mask's feather plus this much (cm, more than any triangle is wide) count as "far".</summary>
    private const float GroupDistanceSlack = 4f;

    private readonly float _groupDistanceCap;

    private readonly DsfGeometry _geometry;
    private readonly float[] _meshTriangles;
    private readonly int[] _meshTriangleGroup;
    private readonly ConcurrentDictionary<string, TriangleIndex> _groupIndexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<MaskRule, bool> _usesSidedLandmark = [];
    private readonly Dictionary<string, (MaskRule Rule, int Side)> _references = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="geometry">The figure mesh the UV maps were built from (Genesis 2 Female).</param>
    /// <param name="skinGroups">Material groups of the figure's skin; null means every group of the default tile table's figure tiles.</param>
    public RegionMaskGenerator(DsfGeometry geometry, MaskRuleSet? rules = null, IReadOnlyCollection<string>? skinGroups = null)
    {
        _geometry = geometry;
        Rules = rules ?? MaskRuleSet.Default;
        skinGroups ??= VamTileTable.Default.Tiles.Where(t => t.Mesh == VamTile.FigureMesh).SelectMany(t => t.MaterialGroups).ToArray();
        Landmarks = MeshLandmarks.Find(geometry, Rules, skinGroups);
        _groupDistanceCap = Rules.Masks.Select(m => m.Feather).DefaultIfEmpty(0).Max() + GroupDistanceSlack;

        // Resolved once: Distance runs per texel and must not search the rule lists each time.
        foreach (var rule in Rules.Masks)
        {
            var conditions = rule.Regions.Concat(rule.Exclude).SelectMany(r => r).ToList();
            _usesSidedLandmark[rule] = conditions.Any(c => c.Landmark is { } l && Landmarks.IsSided(l));
            foreach (var c in conditions.Where(c => c.MaskName is not null))
            {
                var other = Rules.Find(c.MaskName!, out var otherSide);
                _references[c.MaskName!] = (other, otherSide);
            }
        }

        var triangles = geometry.Triangulate();
        _meshTriangles = new float[9 * triangles.Count];
        _meshTriangleGroup = new int[triangles.Count];
        for (var t = 0; t < triangles.Count; t++)
        {
            _meshTriangleGroup[t] = geometry.MaterialGroup[triangles.Polygon[t]];
            for (var k = 0; k < 3; k++)
            {
                var v = geometry.CornerVertices[triangles.Corners[3 * t + k]];
                for (var c = 0; c < 3; c++)
                    _meshTriangles[9 * t + 3 * k + c] = geometry.Positions[3 * v + c];
            }
        }
    }

    public MaskRuleSet Rules { get; }

    public MeshLandmarks Landmarks { get; }

    /// <summary>
    /// Generates the mask <paramref name="name"/> (a rule name, or a sided rule's half such as
    /// <c>brow_search_L</c>) on one tile: one plane, 1 inside, 0 outside and in the gutter.
    /// </summary>
    public PlanarImage Generate(UvTileMaps maps, string name)
    {
        var rule = Rules.Find(name, out var side);
        if (rule.Skip is { } why)
            throw new InvalidOperationException($"Mask '{name}' is not generated yet: {why}");
        if (rule.Sided && side == 0)
            throw new ArgumentException($"Mask '{name}' has a left and a right half: ask for {name}_L or {name}_R.", nameof(name));

        var feather = rule.Feather;
        var n = maps.Resolution;
        var mask = new float[maps.TexelCount];

        // Decide each triangle from its centroid when it lies clearly inside or outside.
        var state = new sbyte[maps.TriangleCount]; // 1 inside, −1 outside, 0 per texel
        Parallel.For(0, maps.TriangleCount, t =>
        {
            var o = 9 * t;
            var p = maps.TrianglePositions;
            var a = new Vector3(p[o], p[o + 1], p[o + 2]);
            var b = new Vector3(p[o + 3], p[o + 4], p[o + 5]);
            var c = new Vector3(p[o + 6], p[o + 7], p[o + 8]);
            var centroid = (a + b + c) / 3;
            var radius = MathF.Max(Vector3.Distance(a, centroid), MathF.Max(Vector3.Distance(b, centroid), Vector3.Distance(c, centroid)));
            var d = Distance(rule, centroid, side, feather + radius + 2 * InsideTolerance);
            state[t] = d - radius >= feather + InsideTolerance ? (sbyte)-1 : d + radius <= 0 ? (sbyte)1 : (sbyte)0;
        });

        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                var t = maps.Triangle[i];
                if (t < 0)
                    continue;
                switch (state[t])
                {
                    case 1:
                        mask[i] = 1f;
                        break;
                    case 0:
                        maps.Barycentric(t, (x + 0.5f) / n, 1f - (y + 0.5f) / n, out var w0, out var w1, out var w2);
                        var o = 9 * t;
                        var p = maps.TrianglePositions;
                        var q = new Vector3(
                            w0 * p[o] + w1 * p[o + 3] + w2 * p[o + 6],
                            w0 * p[o + 1] + w1 * p[o + 4] + w2 * p[o + 7],
                            w0 * p[o + 2] + w1 * p[o + 5] + w2 * p[o + 8]);
                        mask[i] = Feathered(Distance(rule, q, side, feather + 2 * InsideTolerance), feather);
                        break;
                }
            }
        });
        return PlanarImage.FromPlanes(n, n, mask);
    }

    /// <summary>
    /// Distances this small (cm) count as on the surface: a texel inside a group is at distance 0
    /// only up to float rounding, and an unfeathered group mask must still cover all of it.
    /// </summary>
    public const float InsideTolerance = 1e-3f;

    /// <summary>1 at or inside the edge, easing (smoothstep) to 0 at <paramref name="feather"/> cm outside.</summary>
    public static float Feathered(float distance, float feather)
    {
        if (distance <= InsideTolerance)
            return 1f;
        if (distance >= feather)
            return 0f;
        var t = 1f - distance / feather;
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// The signed distance (cm) from <paramref name="p"/> to the mask's edge: ≤ 0 inside.
    /// <paramref name="side"/> picks one half of a sided rule (±1), or 0 for the rule as a whole
    /// (both halves together).
    /// </summary>
    /// <param name="limit">
    /// Distances from here on all mean the same to the caller (outside the feather): the result is
    /// exact below the limit and at least the limit above it, which keeps group searches short.
    /// </param>
    public float Distance(MaskRule rule, Vector3 p, int side, float limit = float.PositiveInfinity)
    {
        if (rule.Sided)
        {
            if (side == 0)
                return MathF.Min(Half(rule, p, 1, limit), Half(rule, p, -1, limit));
            return Half(rule, p, side, limit);
        }
        if (!_usesSidedLandmark[rule])
            return Body(rule, p, 0, limit);
        return MathF.Min(Body(rule, p, 1, limit), Body(rule, p, -1, limit));
    }

    /// <summary>One side of a sided rule, clipped at the midline.</summary>
    private float Half(MaskRule rule, Vector3 p, int side, float limit) => MathF.Max(Body(rule, p, side, limit), -p.X * side);

    private float Body(MaskRule rule, Vector3 p, int side, float limit)
    {
        var inside = Union(rule.Regions, p, side, limit);
        // Exclusions are measured in full: deep inside one, the limit doesn't apply.
        if (rule.Exclude.Count > 0)
            inside = MathF.Max(inside, -Union(rule.Exclude, p, side, float.PositiveInfinity));
        return inside;
    }

    private float Union(IReadOnlyList<MaskCondition[]> regions, Vector3 p, int side, float limit)
    {
        var best = float.MaxValue;
        foreach (var region in regions)
        {
            // A region only matters where it beats the regions before it.
            var regionLimit = MathF.Min(limit, best);
            var d = float.MinValue;
            foreach (var condition in region)
            {
                d = MathF.Max(d, Condition(condition, p, side, regionLimit));
                if (d >= best)
                    break;
            }
            best = MathF.Min(best, d);
        }
        return best;
    }

    private float Condition(MaskCondition c, Vector3 p, int side, float limit)
    {
        switch (c.Kind)
        {
            case MaskCondition.Group:
                return GroupIndex(c.Groups).Distance(p, c.Grow + MathF.Min(limit + InsideTolerance, _groupDistanceCap)) - c.Grow;
            case MaskCondition.Mask:
            {
                var (other, otherSide) = _references[c.MaskName!];
                return Distance(other, p, otherSide != 0 ? otherSide : other.Sided ? side : 0, limit);
            }
        }

        var landmarkName = c.Landmark!;
        if (side == 0 && Landmarks.IsSided(landmarkName))
            return MathF.Min(Measured(c, p, Landmarks.Get(landmarkName, 1)), Measured(c, p, Landmarks.Get(landmarkName, -1)));
        return Measured(c, p, Landmarks.Get(landmarkName, side));
    }

    private static float Measured(MaskCondition c, Vector3 p, MeshLandmark landmark)
    {
        if (c.Kind == MaskCondition.Near)
            return landmark.DistanceTo(p) - c.Radius;

        var rel = p - landmark.Center;
        var lateral = landmark.Side != 0 ? rel.X * landmark.Side : MathF.Abs(rel.X);
        Span<float> v = [lateral, rel.Y, rel.Z];
        if (c.Kind == MaskCondition.Halfspace)
            return v[0] * c.Normal[0] + v[1] * c.Normal[1] + v[2] * c.Normal[2] - c.Offset;

        // Box: the usual box signed distance over the bounded axes.
        float outside = 0, inside = float.MinValue;
        for (var axis = 0; axis < 3; axis++)
        {
            if (c.Ranges[axis] is not { } range)
                continue;
            var q = MathF.Max(range[0] - v[axis], v[axis] - range[1]);
            if (q > 0)
                outside += q * q;
            inside = MathF.Max(inside, q);
        }
        return outside > 0 ? MathF.Sqrt(outside) : MathF.Min(inside, 0);
    }

    private TriangleIndex GroupIndex(IReadOnlyList<string> groups) =>
        _groupIndexes.GetOrAdd(string.Join("|", groups.Order(StringComparer.OrdinalIgnoreCase)), _ =>
        {
            var wanted = new bool[_geometry.MaterialGroups.Length];
            foreach (var name in groups)
            {
                var index = _geometry.MaterialGroupIndex(name);
                if (index < 0)
                    throw new InvalidOperationException($"A mask rule needs material group '{name}', which mesh '{_geometry.Id}' doesn't have.");
                wanted[index] = true;
            }
            var subset = new List<int>();
            for (var t = 0; t < _meshTriangleGroup.Length; t++)
            {
                if (wanted[_meshTriangleGroup[t]])
                    subset.Add(t);
            }
            return new TriangleIndex(_meshTriangles, subset);
        });
}
