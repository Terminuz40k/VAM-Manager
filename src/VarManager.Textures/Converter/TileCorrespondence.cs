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
/// </remarks>
public sealed class TileCorrespondence
{
    public TileCorrespondence(string routeId, string tile, int resolution, IReadOnlyList<string> maps,
        sbyte[] map, float[] u, float[] v, IReadOnlyList<string> grafts, sbyte[] graft,
        int unmappedTexels, GraftProjectionStats projection)
    {
        var n = checked(resolution * resolution);
        if (map.Length != n || u.Length != n || v.Length != n || graft.Length != n)
            throw new ArgumentException($"Every per-texel array must hold {n} values ({resolution}²).");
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

    /// <summary>Texels that read a source map.</summary>
    public int MappedTexels => Map.Count(m => m >= 0);
}
