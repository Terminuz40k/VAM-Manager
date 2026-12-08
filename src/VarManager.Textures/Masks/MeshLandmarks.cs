using System.Numerics;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Masks;

/// <summary>
/// A landmark found on the mesh: a center plus, for an opening, the loop of edges around it, so
/// "near the eye" means near the eyelid rim and not near one point.
/// </summary>
/// <param name="Side">+1 for the figure's left (+x), −1 for its right, 0 on the midline.</param>
public sealed class MeshLandmark(string name, int side, Vector3 center, Vector3[] segmentStarts, Vector3[] segmentEnds)
{
    public string Name { get; } = name;

    public int Side { get; } = side;

    public Vector3 Center { get; } = center;

    /// <summary>The loop's edges (start, end); a point landmark has one zero-length edge at its center.</summary>
    public Vector3[] SegmentStarts { get; } = segmentStarts;

    public Vector3[] SegmentEnds { get; } = segmentEnds;

    public string DisplayName => Side switch { 1 => Name + "_L", -1 => Name + "_R", _ => Name };

    /// <summary>Distance from <paramref name="p"/> to the landmark's point or loop, in cm.</summary>
    public float DistanceTo(Vector3 p)
    {
        var best = float.MaxValue;
        for (var i = 0; i < SegmentStarts.Length; i++)
        {
            var a = SegmentStarts[i];
            var ab = SegmentEnds[i] - a;
            var lengthSquared = ab.LengthSquared();
            var t = lengthSquared > 0 ? Math.Clamp(Vector3.Dot(p - a, ab) / lengthSquared, 0f, 1f) : 0f;
            best = Math.Min(best, Vector3.DistanceSquared(p, a + t * ab));
        }
        return MathF.Sqrt(best);
    }

    internal static MeshLandmark Point(string name, int side, Vector3 p) => new(name, side, p, [p], [p]);
}

/// <summary>
/// Finds the landmarks of <see cref="MaskRuleSet.Landmarks"/> on a mesh at runtime. Nothing about
/// the mesh is stored: texture hard rule 7 forbids vertex indices or coordinates taken from DAZ
/// files in source or data, so every landmark is worked out from group names and geometry:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>groupCentroid</b> (nipple): the mean of the named material groups' vertices, per side.
/// G2F's Nipples group is the nipple plus areola, so its centroid is the nipple.</item>
/// <item><b>opening</b> (eye, mouth): the skin surfaces (every material group of the figure's VaM
/// tiles) are open where the eyes and mouth are. Edges used by only one skin polygon form loops;
/// the loop whose center is nearest the named groups' centroid (the eyeball groups, the lips) is
/// the opening. The landmark is that loop: its center plus its edges.</item>
/// <item><b>midlinePit</b> (navel): front-facing vertices of the named polygon groups within a
/// small distance of x = 0 form the front midline profile. For each one, the mean depth (z) of
/// the profile between <c>inner</c> and <c>outer</c> cm above and below it, minus its own depth,
/// measures how far it sits in a dent; the deepest dent is the navel. The belly's own curve is
/// convex there, so only a real pit scores.</item>
/// </list>
/// Ties always go to the lowest vertex or loop index, so the result is the same every run.
/// </remarks>
public sealed class MeshLandmarks
{
    // Per name: one landmark on the midline, or [left, right].
    private readonly Dictionary<string, MeshLandmark[]> _landmarks;

    private MeshLandmarks(Dictionary<string, MeshLandmark[]> landmarks) => _landmarks = landmarks;

    public IEnumerable<MeshLandmark> All => _landmarks.OrderBy(l => l.Key, StringComparer.Ordinal).SelectMany(l => l.Value);

    /// <summary>
    /// The landmark <paramref name="name"/> on <paramref name="side"/>. For a sided landmark the side
    /// must be ±1; a midline landmark ignores it.
    /// </summary>
    public MeshLandmark Get(string name, int side)
    {
        if (_landmarks.TryGetValue(name, out var found))
        {
            if (found.Length == 1)
                return found[0];
            if (side != 0)
                return found[side > 0 ? 0 : 1];
        }
        throw new KeyNotFoundException($"No landmark '{name}'{(side == 0 ? "" : side > 0 ? " on the left" : " on the right")}.");
    }

    public bool IsSided(string name) => _landmarks.TryGetValue(name, out var found) && found.Length == 2;

    /// <param name="skinGroups">The material groups of the figure's skin (every group of its VaM tiles).</param>
    public static MeshLandmarks Find(DsfGeometry geometry, MaskRuleSet rules, IReadOnlyCollection<string> skinGroups)
    {
        var found = new Dictionary<string, MeshLandmark[]>(StringComparer.OrdinalIgnoreCase);
        List<Loop>? loops = null;
        foreach (var rule in rules.Landmarks.Values)
        {
            var sides = rule.Sided ? new[] { 1, -1 } : new[] { 0 };
            found[rule.Name] = sides.Select(side => rule.Method switch
            {
                LandmarkRule.GroupCentroid => MeshLandmark.Point(rule.Name, side, GroupCentroid(geometry, rule, side)),
                LandmarkRule.Opening => FindOpening(geometry, rule, side, loops ??= SkinLoops(geometry, skinGroups)),
                _ => MeshLandmark.Point(rule.Name, side, MidlinePit(geometry, rule)),
            }).ToArray();
        }
        Check(found, rules, geometry.Id);
        return new MeshLandmarks(found);
    }

    /// <summary>How far apart (cm) a left landmark and its mirrored right one may be.</summary>
    public const float MirrorTolerance = 0.01f;

    /// <summary>How far (cm) a midline landmark may be from x = 0.</summary>
    public const float MidlineTolerance = 1f;

    /// <summary>
    /// Plausibility, so a wrong mesh or a misfound landmark fails here instead of producing masks in
    /// the wrong place: each sided pair sits on its own side and mirrors the other, midline landmarks
    /// sit near x = 0, and every landmark is above the ones its rule names in <c>above</c>.
    /// </summary>
    private static void Check(Dictionary<string, MeshLandmark[]> found, MaskRuleSet rules, string mesh)
    {
        foreach (var (name, landmarks) in found.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (landmarks.Length == 2)
            {
                var (left, right) = (landmarks[0].Center, landmarks[1].Center);
                if (!(left.X > 0 && right.X < 0))
                    throw new InvalidOperationException($"Landmark '{name}' on mesh '{mesh}': the left one isn't on the left (+x) or the right one isn't on the right.");
                var mirrored = new Vector3(-right.X, right.Y, right.Z);
                if (!(Vector3.Distance(left, mirrored) <= MirrorTolerance))
                    throw new InvalidOperationException(FormattableString.Invariant($"Landmark '{name}' on mesh '{mesh}': left and right don't mirror each other ({Vector3.Distance(left, mirrored):0.###} cm apart). Is this a symmetric G2F mesh?"));
            }
            else if (!(MathF.Abs(landmarks[0].Center.X) <= MidlineTolerance))
            {
                throw new InvalidOperationException(FormattableString.Invariant($"Landmark '{name}' on mesh '{mesh}' is {MathF.Abs(landmarks[0].Center.X):0.##} cm off the midline (at most {MidlineTolerance})."));
            }
        }
        foreach (var rule in rules.Landmarks.Values)
        {
            foreach (var below in rule.Above)
            {
                var y = found[rule.Name].Min(l => l.Center.Y);
                var other = found[below].Max(l => l.Center.Y);
                if (!(y > other))
                    throw new InvalidOperationException($"Landmark '{rule.Name}' on mesh '{mesh}' should be above '{below}' but isn't.");
            }
        }
    }

    private static Vector3 Position(DsfGeometry g, int v) => new(g.Positions[3 * v], g.Positions[3 * v + 1], g.Positions[3 * v + 2]);

    /// <summary>The vertices of the named material groups, in index order (on one side when side ≠ 0).</summary>
    private static List<int> GroupVertices(DsfGeometry geometry, IReadOnlyList<string> groups, int side, string landmark)
    {
        if (groups.Count == 0)
            throw new InvalidOperationException($"Landmark '{landmark}' names no material groups.");
        var wanted = new bool[geometry.MaterialGroups.Length];
        foreach (var name in groups)
        {
            var index = geometry.MaterialGroupIndex(name);
            if (index < 0)
                throw new InvalidOperationException($"Landmark '{landmark}' needs material group '{name}', which mesh '{geometry.Id}' doesn't have.");
            wanted[index] = true;
        }
        var seen = new bool[geometry.VertexCount];
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            if (!wanted[geometry.MaterialGroup[p]])
                continue;
            foreach (var v in geometry.PolygonCorners(p))
                seen[v] = true;
        }
        var result = new List<int>();
        for (var v = 0; v < seen.Length; v++)
        {
            if (seen[v] && (side == 0 || geometry.Positions[3 * v] * side > 0))
                result.Add(v);
        }
        if (result.Count == 0)
            throw new InvalidOperationException($"Landmark '{landmark}': groups {string.Join(", ", groups)} have no vertices{(side == 0 ? "" : " on that side")}.");
        return result;
    }

    private static Vector3 Centroid(DsfGeometry geometry, List<int> vertices)
    {
        double x = 0, y = 0, z = 0;
        foreach (var v in vertices)
        {
            x += geometry.Positions[3 * v];
            y += geometry.Positions[3 * v + 1];
            z += geometry.Positions[3 * v + 2];
        }
        return new Vector3((float)(x / vertices.Count), (float)(y / vertices.Count), (float)(z / vertices.Count));
    }

    private static Vector3 GroupCentroid(DsfGeometry geometry, LandmarkRule rule, int side) =>
        Centroid(geometry, GroupVertices(geometry, rule.Groups, side, rule.Name));

    private sealed record Loop(Vector3 Center, int[] Edges);

    /// <summary>Boundary loops of the skin: edges used by exactly one skin polygon, grouped by connection.</summary>
    private static List<Loop> SkinLoops(DsfGeometry geometry, IReadOnlyCollection<string> skinGroups)
    {
        var skin = new bool[geometry.MaterialGroups.Length];
        foreach (var name in skinGroups)
        {
            var index = geometry.MaterialGroupIndex(name);
            if (index >= 0)
                skin[index] = true;
        }
        var uses = new Dictionary<long, int>();
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            if (!skin[geometry.MaterialGroup[p]])
                continue;
            var corners = geometry.PolygonCorners(p);
            for (var k = 0; k < corners.Length; k++)
            {
                var key = EdgeKey(corners[k], corners[(k + 1) % corners.Length]);
                uses[key] = uses.GetValueOrDefault(key) + 1;
            }
        }
        var boundary = uses.Where(e => e.Value == 1).Select(e => e.Key).Order().ToArray();

        var parent = new Dictionary<int, int>();
        int Find(int a)
        {
            if (!parent.TryGetValue(a, out var p))
                return parent[a] = a;
            while (p != a)
            {
                var grand = parent[p];
                parent[a] = grand;
                a = p;
                p = grand;
            }
            return a;
        }
        foreach (var edge in boundary)
        {
            int a = Find((int)(edge >> 32)), b = Find((int)(edge & 0xffffffff));
            if (a != b)
                parent[Math.Max(a, b)] = Math.Min(a, b);
        }

        var loops = new List<Loop>();
        foreach (var group in boundary.GroupBy(e => Find((int)(e >> 32))).OrderBy(g => g.Key))
        {
            var edges = group.SelectMany(e => new[] { (int)(e >> 32), (int)(e & 0xffffffff) }).ToArray();
            var vertices = edges.Distinct().Order().ToList();
            loops.Add(new Loop(Centroid(geometry, vertices), edges));
        }
        return loops;
    }

    private static long EdgeKey(int a, int b) => ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);

    private static MeshLandmark FindOpening(DsfGeometry geometry, LandmarkRule rule, int side, List<Loop> loops)
    {
        var target = Centroid(geometry, GroupVertices(geometry, rule.Groups, side, rule.Name));
        Loop? best = null;
        var bestDistance = float.MaxValue;
        foreach (var loop in loops)
        {
            if (side != 0 && loop.Center.X * side <= 0)
                continue;
            var d = Vector3.Distance(loop.Center, target);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = loop;
            }
        }
        // An opening farther than this from its groups isn't theirs: the skin has no hole there.
        const float MaxDistance = 5f;
        if (best is null || bestDistance > MaxDistance)
            throw new InvalidOperationException($"Landmark '{rule.Name}': the skin of mesh '{geometry.Id}' has no opening near groups {string.Join(", ", rule.Groups)}.");
        var starts = new Vector3[best.Edges.Length / 2];
        var ends = new Vector3[starts.Length];
        for (var i = 0; i < starts.Length; i++)
        {
            starts[i] = Position(geometry, best.Edges[2 * i]);
            ends[i] = Position(geometry, best.Edges[2 * i + 1]);
        }
        return new MeshLandmark(rule.Name, side, best.Center, starts, ends);
    }

    /// <summary>The shallowest dent (cm) that counts as the navel: less is the belly's own unevenness.</summary>
    public const float MinPitDepth = 0.1f;

    private static Vector3 MidlinePit(DsfGeometry geometry, LandmarkRule rule)
    {
        if (rule.PolygonGroups.Count == 0)
            throw new InvalidOperationException($"Landmark '{rule.Name}' names no polygon groups.");
        var wanted = new bool[geometry.PolygonGroups.Length];
        foreach (var name in rule.PolygonGroups)
        {
            var index = Array.FindIndex(geometry.PolygonGroups, g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                throw new InvalidOperationException($"Landmark '{rule.Name}' needs polygon group '{name}', which mesh '{geometry.Id}' doesn't have.");
            wanted[index] = true;
        }
        var seen = new bool[geometry.VertexCount];
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            if (!wanted[geometry.PolygonGroup[p]])
                continue;
            foreach (var v in geometry.PolygonCorners(p))
                seen[v] = true;
        }
        var all = Enumerable.Range(0, seen.Length).Where(v => seen[v]).ToList();
        var center = Centroid(geometry, all);
        var profile = all.Where(v => MathF.Abs(geometry.Positions[3 * v]) <= rule.Midline && geometry.Positions[3 * v + 2] > center.Z).ToList();

        var best = -1;
        var bestDepth = float.MinValue;
        foreach (var v in profile)
        {
            var y = geometry.Positions[3 * v + 1];
            double above = 0, below = 0;
            int nAbove = 0, nBelow = 0;
            foreach (var n in profile)
            {
                var dy = geometry.Positions[3 * n + 1] - y;
                var ady = MathF.Abs(dy);
                if (ady < rule.Inner || ady > rule.Outer)
                    continue;
                if (dy > 0)
                {
                    above += geometry.Positions[3 * n + 2];
                    nAbove++;
                }
                else
                {
                    below += geometry.Positions[3 * n + 2];
                    nBelow++;
                }
            }
            if (nAbove == 0 || nBelow == 0)
                continue;
            // Average the two sides separately, so a denser mesh on one side doesn't tilt the score.
            var depth = (float)((above / nAbove + below / nBelow) / 2) - geometry.Positions[3 * v + 2];
            if (depth > bestDepth)
            {
                bestDepth = depth;
                best = v;
            }
        }
        if (best < 0 || !(bestDepth >= MinPitDepth))
            throw new InvalidOperationException(FormattableString.Invariant($"Landmark '{rule.Name}': no dent at least {MinPitDepth} cm deep on the front midline of polygon groups {string.Join(", ", rule.PolygonGroups)}."));
        return Position(geometry, best);
    }
}
