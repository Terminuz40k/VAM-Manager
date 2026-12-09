namespace VarManager.Textures.Converter;

/// <summary>
/// How far hidden-polygon texels had to move to land on a graft (docs/phase2/SPEC.md 15.10): the
/// distance in cm from the point on the G2F surface to the closest point on the graft triangles.
/// Graft vertices lie on the base surface, so these stay tiny for the right kit files.
/// </summary>
public sealed record GraftProjectionStats(int Texels, double MeanCm, double P50Cm, double P99Cm, double MaxCm)
{
    /// <summary>SPEC 15.10: a route whose p99 is above this is failed (wrong or modified kit files).</summary>
    public const double P99LimitCm = 0.05;

    public static GraftProjectionStats None { get; } = new(0, 0, 0, 0, 0);

    /// <summary>Stats over <paramref name="distances"/> (sorted in place). Percentiles are nearest-rank.</summary>
    public static GraftProjectionStats From(float[] distances)
    {
        if (distances.Length == 0)
            return None;
        Array.Sort(distances);
        double sum = 0;
        foreach (var d in distances)
            sum += d;
        double Rank(double q) => distances[(int)Math.Min(distances.Length - 1, Math.Ceiling(q * distances.Length) - 1)];
        return new GraftProjectionStats(distances.Length, sum / distances.Length, Rank(0.5), Rank(0.99), distances[^1]);
    }

    public override string ToString() => Texels == 0
        ? "no graft texels"
        : FormattableString.Invariant($"{Texels} graft texels, projection distance mean {MeanCm:0.0000} cm, p50 {P50Cm:0.0000}, p99 {P99Cm:0.0000}, max {MaxCm:0.0000}");
}

/// <summary>
/// The correspondence of one VaM target tile (docs/phase2/SPEC.md 15.4): for every texel, which
/// source map to read and where in it. Hop A (<see cref="HopA"/>) produces it in the route's source
/// layout on the G2F mesh; hop B (T11-3) composes onto it by rewriting <see cref="Map"/>,
/// <see cref="U"/> and <see cref="V"/> into the G8.1 or G9 layout, so the source is still sampled once.
/// </summary>
/// <remarks>
/// Texel conventions are those of <see cref="Uv.UvTileMaps"/>: row 0 is the top (v = 1). Source UVs
/// are kept exactly as the source UV set stores them (a UDIM layout keeps its integer u offset);
/// v = 1 is the top row of the source image. Texels with no source (gutter, or a surface the route
/// doesn't paint) have <see cref="Map"/> −1 and NaN UVs.
/// <para>
/// The builders also keep the correspondence's exact derivative per texel (<see cref="Jacobian"/>,
/// T11-6a): the source UV change along the target's +u and +v, solved within the texel's own
/// target triangle, source triangle and graft triangle. A one-texel difference straddles a
/// triangle edge wherever the source and target layouts are shaped differently, and mixes the two
/// triangles' derivatives into one that belongs to neither (a fold of the correspondence); the
/// solved derivative never does.
/// </para>
/// </remarks>
public sealed class TileCorrespondence
{
    public TileCorrespondence(string routeId, string tile, int resolution, IReadOnlyList<string> maps,
        sbyte[] map, float[] u, float[] v, IReadOnlyList<string> grafts, sbyte[] graft,
        int unmappedTexels, GraftProjectionStats projection, Half[]? jacobian = null)
    {
        var n = checked(resolution * resolution);
        if (map.Length != n || u.Length != n || v.Length != n || graft.Length != n)
            throw new ArgumentException($"Every per-texel array must hold {n} values ({resolution}²).");
        if (jacobian is not null && jacobian.Length != 4L * n)
            throw new ArgumentException($"The derivative must hold 4 values per texel ({4L * n}).", nameof(jacobian));
        if (maps.Count > sbyte.MaxValue || grafts.Count > sbyte.MaxValue)
            throw new ArgumentException("At most 127 source maps and 127 grafts.");
        RouteId = routeId;
        Tile = tile;
        Resolution = resolution;
        Maps = maps;
        Map = map;
        U = u;
        V = v;
        Grafts = grafts;
        Graft = graft;
        UnmappedTexels = unmappedTexels;
        Projection = projection;
        Jacobian = jacobian;
    }

    public string RouteId { get; }

    /// <summary>The VaM target tile (face, torso, limbs).</summary>
    public string Tile { get; }

    public int Resolution { get; }

    public int TexelCount => Resolution * Resolution;

    /// <summary>Source map names (head, body, …, from the route's tile table); <see cref="Map"/> indexes into it.</summary>
    public IReadOnlyList<string> Maps { get; }

    /// <summary>Per texel: the source map index, or −1 when the texel reads nothing.</summary>
    public sbyte[] Map { get; }

    /// <summary>Per texel: source-layout u (NaN where <see cref="Map"/> is −1).</summary>
    public float[] U { get; }

    /// <summary>Per texel: source-layout v (NaN where <see cref="Map"/> is −1).</summary>
    public float[] V { get; }

    /// <summary>Graft names; <see cref="Graft"/> indexes into it.</summary>
    public IReadOnlyList<string> Grafts { get; }

    /// <summary>Per texel: the graft it was projected onto, or −1 for an ordinary figure polygon (and the gutter).</summary>
    public sbyte[] Graft { get; }

    /// <summary>Island texels whose surface the route's tile table doesn't paint (Map −1 inside an island).</summary>
    public int UnmappedTexels { get; }

    public GraftProjectionStats Projection { get; }

    /// <summary>
    /// Per texel, 4 values: the correspondence's derivative in source UV units per target UV unit,
    /// (∂u/∂u', ∂v/∂u', ∂u/∂v', ∂v/∂v') for the target's u', v' (the source UV steps along the
    /// target's +u and +v, times the resolution). NaN where it is unknown (a degenerate triangle);
    /// null when the correspondence was made without it. Half precision: the derivative only turns
    /// frames, where a relative error of 10⁻³ is a few hundredths of a degree.
    /// </summary>
    public Half[]? Jacobian { get; }

    /// <summary>
    /// The source UV steps (a, b) per one target texel along the target's +u and +v at texel
    /// <paramref name="i"/>, from <see cref="Jacobian"/>; false where it is absent or unknown.
    /// </summary>
    public bool TryGetSteps(int i, out double ax, out double ay, out double bx, out double by)
    {
        ax = ay = bx = by = 0;
        if (Jacobian is not { } j)
            return false;
        var o = 4 * i;
        double a0 = (double)j[o], a1 = (double)j[o + 1], b0 = (double)j[o + 2], b1 = (double)j[o + 3];
        if (!double.IsFinite(a0) || !double.IsFinite(a1) || !double.IsFinite(b0) || !double.IsFinite(b1) || a0 * b1 - a1 * b0 == 0)
            return false;
        var scale = 1.0 / Resolution;
        (ax, ay, bx, by) = (a0 * scale, a1 * scale, b0 * scale, b1 * scale);
        return true;
    }

    /// <summary>Texels that read a source map.</summary>
    public int MappedTexels => Map.Count(m => m >= 0);
}
