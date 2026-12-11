using VarManager.Textures.Daz;

namespace VarManager.Textures.Converter;

/// <summary>
/// One eye disc in a UV layout (T11-11): its centre (the middle of the pupil's UV bounding box), the
/// pupil's outer radius, and the iris's inner and outer radii, in UV units within the disc's UDIM tile.
/// </summary>
public sealed record EyeDisc(double U, double V, double Pupil, double IrisInner, double Iris);

/// <summary>
/// T11-11: hop B's eye registration. Hop A places VaM's eye texels in the G3 eye layout (the kit's
/// UVs on the G2F mesh); hop B reads that point as a G8 base-layout point. The two layouts put the
/// discs in the same places but with different radii (G8's pupil is much smaller, with a gap to the
/// iris), so without this the G2F pupil reads the whole G8 pupil magnified and a clamped smear round
/// it. This maps each point radially, disc by disc, so pupil edge meets pupil edge and iris edge
/// meets iris edge. Every disc is measured from the UV data at run time (texture rule 7).
/// </summary>
public sealed class EyeDiscRegistration
{
    /// <summary>Beyond the iris the offset fades out over this share of the iris radius.</summary>
    public const double FadeShare = 0.25;

    public EyeDiscRegistration(string map, IReadOnlyList<EyeDisc> from, IReadOnlyList<EyeDisc> to)
    {
        if (from.Count != to.Count || from.Count == 0)
            throw new ArgumentException($"Eye registration needs the same number of discs on both sides, not {from.Count} and {to.Count}.");
        Map = map;
        From = from;
        To = to;
    }

    /// <summary>The hop A map whose points are registered (the one holding the irises).</summary>
    public string Map { get; }

    /// <summary>Hop A's discs, left to right.</summary>
    public IReadOnlyList<EyeDisc> From { get; }

    /// <summary>Hop B's base-layout discs, left to right.</summary>
    public IReadOnlyList<EyeDisc> To { get; }

    /// <summary>A short text for logs and cache keys.</summary>
    public string Signature => string.Join(";", From.Zip(To, (f, t) => FormattableString.Invariant(
        $"{f.U:R},{f.V:R},{f.Pupil:R},{f.IrisInner:R},{f.Iris:R}>{t.U:R},{t.V:R},{t.Pupil:R},{t.IrisInner:R},{t.Iris:R}")));

    /// <summary>
    /// The base-layout point for hop A's (u, v): within the fade ring of a disc, moved radially from
    /// that disc's centre; elsewhere unchanged.
    /// </summary>
    public (double U, double V) Apply(double u, double v)
    {
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var d = 0; d < From.Count; d++)
        {
            var distance = Math.Sqrt(Sq(u - From[d].U) + Sq(v - From[d].V));
            if (distance <= From[d].Iris * (1 + FadeShare) && distance < bestDistance)
                (best, bestDistance) = (d, distance);
        }
        if (best < 0)
            return (u, v);
        var (f, t) = (From[best], To[best]);
        var r = bestDistance;
        double mapped;
        if (r <= f.Pupil)
            mapped = r * t.Pupil / f.Pupil;
        else if (r < f.IrisInner)
            mapped = t.Pupil + (r - f.Pupil) * (t.IrisInner - t.Pupil) / (f.IrisInner - f.Pupil);
        else if (r <= f.Iris)
            mapped = t.IrisInner + (r - f.IrisInner) * (t.Iris - t.IrisInner) / Math.Max(1e-12, f.Iris - f.IrisInner);
        else
        {
            // Past the iris: the offset at the edge fades to none, so the map stays continuous.
            var fade = Math.Max(0, 1 - (r - f.Iris) / (FadeShare * f.Iris));
            var centre = (U: f.U + (t.U - f.U) * fade, V: f.V + (t.V - f.V) * fade);
            var radius = r + (t.Iris - f.Iris) * fade;
            return r == 0 ? centre : (centre.U + (u - f.U) / r * radius, centre.V + (v - f.V) / r * radius);
        }
        if (r == 0)
            return (t.U, t.V);
        return (t.U + (u - f.U) / r * mapped, t.V + (v - f.V) / r * mapped);
    }

    /// <summary>
    /// The eye discs of a mesh in a UV layout, left to right: the pupil polygons split into eyes at
    /// the middle of their u range, each disc's centre the middle of its pupil's UV box; each iris
    /// corner belongs to the nearest disc. UVs are taken within their UDIM tile. Null when the mesh
    /// has no pupils or irises, or the eyes don't come out as discs.
    /// </summary>
    public static List<EyeDisc>? Measure(DsfGeometry geometry, DsfUvSet uvSet, string pupilGroup = "Pupils", string irisGroup = "Irises")
    {
        var pupil = geometry.MaterialGroupIndex(pupilGroup);
        var iris = geometry.MaterialGroupIndex(irisGroup);
        if (pupil < 0 || iris < 0)
            return null;
        var corners = uvSet.CornerUvIndices(geometry);
        var pupilUvs = new List<(double U, double V)>();
        var irisUvs = new List<(double U, double V)>();
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            var group = geometry.MaterialGroup[p];
            if (group != pupil && group != iris)
                continue;
            for (var k = geometry.PolygonStart[p]; k < geometry.PolygonStart[p + 1]; k++)
            {
                double u = uvSet.U(corners[k]), v = uvSet.V(corners[k]);
                (group == pupil ? pupilUvs : irisUvs).Add((u - Math.Floor(u), v));
            }
        }
        if (pupilUvs.Count == 0 || irisUvs.Count == 0)
            return null;
        var split = (pupilUvs.Min(p => p.U) + pupilUvs.Max(p => p.U)) / 2;
        var discs = new List<EyeDisc>();
        var centres = new List<(double U, double V, double Pupil)>();
        foreach (var side in new[] { pupilUvs.Where(p => p.U < split).ToList(), pupilUvs.Where(p => p.U >= split).ToList() })
        {
            if (side.Count == 0)
                continue;
            double cu = (side.Min(p => p.U) + side.Max(p => p.U)) / 2, cv = (side.Min(p => p.V) + side.Max(p => p.V)) / 2;
            centres.Add((cu, cv, side.Max(p => Math.Sqrt(Sq(p.U - cu) + Sq(p.V - cv)))));
        }
        foreach (var (cu, cv, pupilRadius) in centres)
        {
            double inner = double.MaxValue, outer = 0;
            foreach (var (u, v) in irisUvs)
            {
                var nearest = centres.MinBy(c => Sq(u - c.U) + Sq(v - c.V));
                if (nearest.U != cu || nearest.V != cv)
                    continue;
                var r = Math.Sqrt(Sq(u - cu) + Sq(v - cv));
                (inner, outer) = (Math.Min(inner, r), Math.Max(outer, r));
            }
            if (outer <= pupilRadius || pupilRadius <= 0)
                return null;
            // An iris that starts inside the pupil's edge (no gap) starts at the pupil's edge.
            discs.Add(new EyeDisc(cu, cv, pupilRadius, Math.Max(inner, pupilRadius), outer));
        }
        return discs.Count == 0 ? null : discs;
    }

    private static double Sq(double x) => x * x;
}
