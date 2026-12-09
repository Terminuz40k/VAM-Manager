using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// Per texel of a converted tile: how a tangent-space normal's in-plane part turns from the source
/// layout's UV frame into the target layout's (docs/phase2/SPEC.md 15.7). The target's +U axis lies
/// at angle θ in the source frame, and the target frame is either that turn (sign +1) or that turn
/// mirrored (sign −1, a layout flipped relative to the other). A source normal's tangent components
/// (x, y), or its slopes (p, q), become
/// <c>x' = cos θ·x + sin θ·y</c>, <c>y' = sign·(−sin θ·x + cos θ·y)</c>.
/// </summary>
/// <remarks>
/// <para>
/// Built from the correspondence itself, not from the meshes: the correspondence maps each target
/// texel to a source UV, so its derivative along the target's +u and +v axes gives the target frame
/// expressed in source UV coordinates. That holds for every route alike, through grafts and through
/// both hops (the hops compose, and so does their derivative), and it needs nothing a cached
/// correspondence doesn't already hold. The tangent a renderer uses is the +U direction (the
/// bitangent follows from it and the handedness), so θ is the angle of the target's +U axis.
/// Given the tile's UV maps, the frames are exact: the target's 3D frame per triangle, and the
/// source's 3D frame from it through the inverse of that derivative, both taken as a renderer takes
/// them (T along +U in the face plane, B = ±N × T by handedness). Without them the source UVs are
/// assumed unsheared and θ is the turn of the target's +U axis in source UV.
/// </para>
/// <para>
/// The derivative is the correspondence's own where it carries one (<see cref="TileCorrespondence.Jacobian"/>,
/// solved per texel within its triangles, T11-6a). Otherwise (a correspondence made without it, a
/// degenerate triangle) derivatives are one-texel differences to neighbours that read the same source map through the
/// same graft. A neighbour more than a seam jump away in the source (<see cref="MapSampler.SeamJumpTexels"/>
/// source texels) is across a source seam and never used; where a smaller seam runs between two
/// texels, of the two one-sided differences the shorter is taken (both, averaged, when they
/// agree). A texel with no
/// usable neighbour on either axis takes the transform of an estimated neighbour, and failing that
/// the identity. Every texel is computed on its own: the result doesn't depend on thread timing.
/// </para>
/// </remarks>
public sealed class FrameTransform
{
    /// <summary>Passes of neighbour copying for texels whose transform couldn't be estimated.</summary>
    public const int FillPasses = 8;

    /// <summary>How far, in texels, a frame with one usable axis looks along it for a texel that tells its handedness.</summary>
    public const int HandednessReach = 64;

    /// <summary>The turn counted as "turned" in <see cref="Stats"/>, in degrees.</summary>
    public const double TurnedDegrees = 10;

    private FrameTransform(int resolution, float[] cos, float[] sin, sbyte[] sign, FrameTransformStats stats)
    {
        Resolution = resolution;
        Cos = cos;
        Sin = sin;
        Sign = sign;
        Stats = stats;
    }

    public int Resolution { get; }

    /// <summary>Per texel: cos θ (1 where nothing turns, and in the gutter).</summary>
    public float[] Cos { get; }

    /// <summary>Per texel: sin θ.</summary>
    public float[] Sin { get; }

    /// <summary>Per texel: +1, or −1 where the target frame is the source frame mirrored.</summary>
    public sbyte[] Sign { get; }

    public FrameTransformStats Stats { get; }

    /// <summary>No turn anywhere: what a conversion without normal rotation applies (a control).</summary>
    public static FrameTransform Identity(int resolution)
    {
        var n = checked(resolution * resolution);
        var cos = new float[n];
        Array.Fill(cos, 1f);
        var sign = new sbyte[n];
        Array.Fill(sign, (sbyte)1);
        return new FrameTransform(resolution, cos, new float[n], sign, new FrameTransformStats(0, 0, 0, 0, 0, 0));
    }

    /// <summary>Turns source tangent components (x, y) into the target frame at texel <paramref name="i"/>.</summary>
    public (float X, float Y) Apply(int i, float x, float y)
    {
        float c = Cos[i], s = Sin[i];
        return (c * x + s * y, Sign[i] * (c * y - s * x));
    }

    /// <summary>The turn at texel <paramref name="i"/> in degrees, −180 to 180.</summary>
    public double AngleDegrees(int i) => Math.Atan2(Sin[i], Cos[i]) * 180 / Math.PI;

    /// <summary>
    /// The transform of every texel of <paramref name="c"/> that reads a source map. <paramref name="map"/>
    /// overrides <see cref="TileCorrespondence.Map"/> (a sampled tile drops texels with damaged UVs).
    /// With <paramref name="target"/> (the tile's UV maps) the frames are exact 3D tangent frames:
    /// the target's own per triangle, and the source's from it through the correspondence's
    /// derivative (dP/d(source uv) = dP/d(target uv) · J⁻¹), so stretched or sheared UVs on either
    /// side are handled. Without it the source UVs are taken as unsheared (the turn of the target's
    /// +U axis in source UV). <paramref name="seamJumps"/>, per map of the correspondence, is the
    /// largest source UV step between neighbouring texels that is still a derivative (see
    /// <see cref="MapSampler.SeamJumps"/>); a larger one is a source seam and never used.
    /// </summary>
    public static FrameTransform FromCorrespondence(TileCorrespondence c, sbyte[]? map = null, UvTileMaps? target = null,
        IReadOnlyList<(double U, double V)>? seamJumps = null)
    {
        if (target is not null && target.Resolution != c.Resolution)
            throw new ArgumentException($"The UV maps are at {target.Resolution}, the correspondence at {c.Resolution}.", nameof(target));
        var axes = target is null ? null : TriangleAxes(target);
        map ??= c.Map;
        var n = c.Resolution;
        if (map.Length != c.TexelCount)
            throw new ArgumentException($"The map holds {map.Length} texels; the tile has {c.TexelCount}.", nameof(map));
        float[] u = c.U, v = c.V;
        var cos = new float[c.TexelCount];
        var sin = new float[c.TexelCount];
        var sign = new sbyte[c.TexelCount];
        var known = new bool[c.TexelCount];
        var rowOneAxis = new int[n];

        Parallel.For(0, n, y =>
        {
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                cos[i] = 1f;
                sign[i] = 1;
                if (map[i] < 0 || !float.IsFinite(u[i]) || !float.IsFinite(v[i]))
                    continue;
                var (jumpU, jumpV) = seamJumps is null ? (double.PositiveInfinity, double.PositiveInfinity) : seamJumps[map[i]];
                if (!SourceSteps(c, map, x, y, out var ax, out var ay, out var bx, out var by, out var oneAxis, jumpU, jumpV))
                    continue;
                if (oneAxis)
                    rowOneAxis[y]++;
                if (axes is not null)
                {
                    var t = target!.Triangle[i];
                    if (t < 0 || !Exact(axes, 9 * t, ax, ay, bx, by, out var ec, out var es, out var esign))
                        continue;
                    (cos[i], sin[i], sign[i]) = (ec, es, esign);
                    known[i] = true;
                    continue;
                }
                var length = Math.Sqrt(ax * ax + ay * ay);
                if (!(length > 0) || !double.IsFinite(length))
                    continue;
                cos[i] = (float)(ax / length);
                sin[i] = (float)(ay / length);
                sign[i] = ax * by - ay * bx < 0 ? (sbyte)-1 : (sbyte)1;
                known[i] = true;
            }
        });

        var estimated = 0;
        var mapped = 0;
        for (var i = 0; i < known.Length; i++)
        {
            if (map[i] >= 0)
                mapped++;
            if (known[i])
                estimated++;
        }

        // Texels with no usable neighbour (single-texel slivers between seams): copy an estimated
        // neighbour's transform, a ring at a time, in a fixed neighbour order.
        var filled = 0;
        for (var pass = 0; pass < FillPasses && estimated + filled < mapped; pass++)
        {
            var next = (bool[])known.Clone();
            var rowFilled = new int[n];
            Parallel.For(0, n, y =>
            {
                for (var x = 0; x < n; x++)
                {
                    var i = y * n + x;
                    if (known[i] || map[i] < 0)
                        continue;
                    foreach (var j in (ReadOnlySpan<int>)[x > 0 ? i - 1 : -1, x + 1 < n ? i + 1 : -1, y > 0 ? i - n : -1, y + 1 < n ? i + n : -1])
                    {
                        if (j < 0 || !known[j] || map[j] != map[i])
                            continue;
                        cos[i] = cos[j];
                        sin[i] = sin[j];
                        sign[i] = sign[j];
                        next[i] = true;
                        rowFilled[y]++;
                        break;
                    }
                }
            });
            known = next;
            filled += rowFilled.Sum();
        }

        var turned = 0;
        var mirrored = 0;
        var limit = Math.Cos(TurnedDegrees * Math.PI / 180);
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] < 0)
                continue;
            if (sign[i] < 0)
                mirrored++;
            else if (cos[i] < limit)
                turned++;
        }
        var stats = new FrameTransformStats(mapped, estimated, rowOneAxis.Sum(), filled, turned, mirrored);
        return new FrameTransform(n, cos, sin, sign, stats);
    }

    /// <summary>
    /// The source UV steps (a, b) per one target texel along the target's +u and +v at texel (x, y):
    /// the columns of the correspondence's derivative. Differences go only to neighbours that read
    /// the same map through the same graft, and never across a source seam: a neighbour whose source
    /// UV is more than <paramref name="jumpU"/>, <paramref name="jumpV"/> away is not used (a step
    /// that size is a jump to another island, never a derivative). Where a smaller seam runs between
    /// two texels the shorter one-sided difference is taken (both, averaged, when they agree). With
    /// one usable axis the other is that one turned a quarter, mirrored when the frame is
    /// (<paramref name="oneAxis"/>; the handedness from the nearest texel along the usable axis that
    /// has both, at most <see cref="HandednessReach"/> texels away; unmirrored when none has).
    /// </summary>
    internal static bool SourceSteps(TileCorrespondence c, sbyte[] map, int x, int y,
        out double ax, out double ay, out double bx, out double by, out bool oneAxis,
        double jumpU = double.PositiveInfinity, double jumpV = double.PositiveInfinity, bool solved = true)
    {
        var n = c.Resolution;
        var i = y * n + x;
        float[] u = c.U, v = c.V;
        oneAxis = false;
        bx = by = 0;
        ax = ay = 0;
        if (!Valid(c, map, i))
            return false;
        // The builder's solved derivative (T11-6a): exact, and never mixed across a triangle edge.
        if (solved && c.TryGetSteps(i, out ax, out ay, out bx, out by))
            return true;
        var hasA = AxisStep(c, map, x, y, alongU: true, jumpU, jumpV, out ax, out ay);
        var hasB = AxisStep(c, map, x, y, alongU: false, jumpU, jumpV, out bx, out by);
        if (!hasA && !hasB)
            return false;
        if (hasA && hasB)
            return true;
        oneAxis = true;
        // The handedness from the nearest texel along the usable axis (joined to it step by step,
        // at most HandednessReach away) that has both axes.
        var sign = 1.0;
        var best = int.MaxValue;
        foreach (var direction in (ReadOnlySpan<int>)[1, -1])
        {
            int cx = x, cy = y, at = i;
            for (var step = 1; step <= HandednessReach && step < best; step++)
            {
                int nx = cx + (hasA ? direction : 0), ny = cy + (hasA ? 0 : direction);
                if (nx < 0 || ny < 0 || nx >= n || ny >= n || !Joined(c, map, at, ny * n + nx, jumpU, jumpV))
                    break;
                (cx, cy, at) = (nx, ny, ny * n + nx);
                if (AxisStep(c, map, cx, cy, true, jumpU, jumpV, out var nax, out var nay)
                    && AxisStep(c, map, cx, cy, false, jumpU, jumpV, out var nbx, out var nby)
                    && nax * nby - nbx * nay is var det && det != 0)
                {
                    sign = det < 0 ? -1 : 1;
                    best = step;
                    break;
                }
            }
        }
        if (!hasA)
            // +U is +V turned a quarter clockwise in an unmirrored frame, anticlockwise in a mirrored one.
            (ax, ay) = (sign * by, -sign * bx);
        else
            (bx, by) = (-sign * ay, sign * ax);
        return true;
    }

    private static bool Valid(TileCorrespondence c, sbyte[] map, int i) => map[i] >= 0 && float.IsFinite(c.U[i]) && float.IsFinite(c.V[i]);

    /// <summary>Two texels read the same map through the same graft, within a seam jump of each other.</summary>
    private static bool Joined(TileCorrespondence c, sbyte[] map, int i, int j, double jumpU, double jumpV) =>
        j >= 0 && map[j] == map[i] && c.Graft[j] == c.Graft[i] && Valid(c, map, j)
        && Math.Abs((double)c.U[j] - c.U[i]) <= jumpU && Math.Abs((double)c.V[j] - c.V[i]) <= jumpV;

    /// <summary>
    /// The derivative of the source UV along the target's +u (or +v) at texel (x, y), from the
    /// joined neighbours before and after it on that axis. Target +u is +x; target +v is −y.
    /// </summary>
    private static bool AxisStep(TileCorrespondence c, sbyte[] map, int x, int y, bool alongU, double jumpU, double jumpV, out double dx, out double dy)
    {
        var n = c.Resolution;
        var i = y * n + x;
        int before, after;
        if (alongU)
            (before, after) = (x - 1 >= 0 ? i - 1 : -1, x + 1 < n ? i + 1 : -1);
        else
            (before, after) = (y + 1 < n ? i + n : -1, y - 1 >= 0 ? i - n : -1);
        var hasBefore = Joined(c, map, i, before, jumpU, jumpV);
        var hasAfter = Joined(c, map, i, after, jumpU, jumpV);
        dx = dy = 0;
        if (!hasBefore && !hasAfter)
            return false;
        float[] u = c.U, v = c.V;
        double fx = 0, fy = 0, bx = 0, by = 0;
        if (hasAfter)
        {
            fx = (double)u[after] - u[i];
            fy = (double)v[after] - v[i];
        }
        if (hasBefore)
        {
            bx = (double)u[i] - u[before];
            by = (double)v[i] - v[before];
        }
        if (hasBefore && hasAfter)
        {
            double lf = Math.Sqrt(fx * fx + fy * fy), lb = Math.Sqrt(bx * bx + by * by);
            double ex = fx - bx, ey = fy - by;
            if (Math.Sqrt(ex * ex + ey * ey) <= 0.25 * (lf + lb))
            {
                (dx, dy) = ((fx + bx) / 2, (fy + by) / 2);
                return true;
            }
            // A source seam on one side: the shorter step stays on this texel's island.
            (dx, dy) = lf <= lb ? (fx, fy) : (bx, by);
            return true;
        }
        (dx, dy) = hasAfter ? (fx, fy) : (bx, by);
        return true;
    }

    /// <summary>
    /// The source surface's dP/du and dP/dv (cm per source UV unit) at a texel of target triangle
    /// <paramref name="o"/>/9, from the target's (<see cref="TriangleAxes"/>) and the source UV steps
    /// (a, b) per target texel at resolution <paramref name="n"/>: dP/d(source uv) = dP/d(target uv) · J⁻¹.
    /// </summary>
    internal static bool SourceAxes(double[] axes, int o, int n, double ax, double ay, double bx, double by, Span<double> su, Span<double> sv)
    {
        var det = ax * by - bx * ay;
        if (Math.Abs(det) < 1e-30 || (axes[o + 6] == 0 && axes[o + 7] == 0 && axes[o + 8] == 0))
            return false;
        // J (source UV per target UV) = [a b]·n, so J⁻¹ = [by −bx; −ay ax] / (det·n).
        var scale = 1.0 / (det * n);
        double i00 = by * scale, i01 = -bx * scale, i10 = -ay * scale, i11 = ax * scale;
        for (var k = 0; k < 3; k++)
        {
            su[k] = axes[o + k] * i00 + axes[o + 3 + k] * i10;
            sv[k] = axes[o + k] * i01 + axes[o + 3 + k] * i11;
        }
        return true;
    }

    /// <summary>Per tile triangle: dP/du, dP/dv (cm per UV unit) and the unit face normal; 9 values, zero when degenerate.</summary>
    internal static double[] TriangleAxes(UvTileMaps target)
    {
        var axes = new double[9 * target.TriangleCount];
        var uv = target.TriangleUv;
        var p = target.TrianglePositions;
        for (var t = 0; t < target.TriangleCount; t++)
        {
            int o = 6 * t, q = 9 * t;
            double du1 = uv[o + 2] - uv[o], dv1 = uv[o + 3] - uv[o + 1], du2 = uv[o + 4] - uv[o], dv2 = uv[o + 5] - uv[o + 1];
            var det = du1 * dv2 - du2 * dv1;
            if (Math.Abs(det) < 1e-14)
                continue;
            double e1x = p[q + 3] - p[q], e1y = p[q + 4] - p[q + 1], e1z = p[q + 5] - p[q + 2];
            double e2x = p[q + 6] - p[q], e2y = p[q + 7] - p[q + 1], e2z = p[q + 8] - p[q + 2];
            double nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x;
            var nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (!(nl > 1e-20))
                continue;
            axes[q] = (e1x * dv2 - e2x * dv1) / det;
            axes[q + 1] = (e1y * dv2 - e2y * dv1) / det;
            axes[q + 2] = (e1z * dv2 - e2z * dv1) / det;
            axes[q + 3] = (e2x * du1 - e1x * du2) / det;
            axes[q + 4] = (e2y * du1 - e1y * du2) / det;
            axes[q + 5] = (e2z * du1 - e1z * du2) / det;
            axes[q + 6] = nx / nl;
            axes[q + 7] = ny / nl;
            axes[q + 8] = nz / nl;
        }
        return axes;
    }

    /// <summary>
    /// The exact transform at one texel: (a, b) are the source UV steps along the target's +u and +v
    /// (columns of J). The source's dP/du, dP/dv follow as the target's times J⁻¹; both frames are
    /// then taken as a renderer does (T along +U in the face plane, B = ±N × T by handedness).
    /// </summary>
    private static bool Exact(double[] axes, int o, double ax, double ay, double bx, double by, out float cos, out float sin, out sbyte sign)
    {
        cos = 1;
        sin = 0;
        sign = 1;
        double nx = axes[o + 6], ny = axes[o + 7], nz = axes[o + 8];
        var det = ax * by - bx * ay;
        if (Math.Abs(det) < 1e-30 || (nx == 0 && ny == 0 && nz == 0))
            return false;
        // J⁻¹ = [by −bx; −ay ax] / det (columns a, b of J). Scale doesn't matter: frames are normalized.
        double i00 = by / det, i01 = -bx / det, i10 = -ay / det, i11 = ax / det;
        Span<double> tu = [axes[o], axes[o + 1], axes[o + 2]];
        Span<double> tv = [axes[o + 3], axes[o + 4], axes[o + 5]];
        Span<double> su = stackalloc double[3];
        Span<double> sv = stackalloc double[3];
        for (var k = 0; k < 3; k++)
        {
            su[k] = tu[k] * i00 + tv[k] * i10;
            sv[k] = tu[k] * i01 + tv[k] * i11;
        }
        if (!Tangent(su, sv, nx, ny, nz, out var ts, out var signS) || !Tangent(tu, tv, nx, ny, nz, out var tt, out var signT))
            return false;
        // B_s = signS·N × T_s. cos = T_s·T_t, sin = B_s·T_t.
        double bsx = signS * (ny * ts.Z - nz * ts.Y), bsy = signS * (nz * ts.X - nx * ts.Z), bsz = signS * (nx * ts.Y - ny * ts.X);
        cos = (float)(ts.X * tt.X + ts.Y * tt.Y + ts.Z * tt.Z);
        sin = (float)(bsx * tt.X + bsy * tt.Y + bsz * tt.Z);
        sign = (sbyte)(signS * signT);
        return true;
    }

    private static bool Tangent(ReadOnlySpan<double> du, ReadOnlySpan<double> dv, double nx, double ny, double nz, out (double X, double Y, double Z) t, out int handedness)
    {
        var d = du[0] * nx + du[1] * ny + du[2] * nz;
        double x = du[0] - d * nx, y = du[1] - d * ny, z = du[2] - d * nz;
        var l = Math.Sqrt(x * x + y * y + z * z);
        t = (0, 0, 0);
        handedness = 1;
        if (!(l > 0) || !double.IsFinite(l))
            return false;
        t = (x / l, y / l, z / l);
        double cx = du[1] * dv[2] - du[2] * dv[1], cy = du[2] * dv[0] - du[0] * dv[2], cz = du[0] * dv[1] - du[1] * dv[0];
        handedness = cx * nx + cy * ny + cz * nz < 0 ? -1 : 1;
        return true;
    }
}

/// <summary>What <see cref="FrameTransform.FromCorrespondence"/> found on one tile.</summary>
/// <param name="Texels">Texels that read a source map.</param>
/// <param name="Estimated">Of those, texels whose frame came from their own neighbours.</param>
/// <param name="OneAxis">Of the estimated, texels with a usable neighbour on one axis only (the handedness from a neighbour).</param>
/// <param name="Filled">Texels that took an estimated neighbour's frame; the rest of the texels keep the identity.</param>
/// <param name="Turned">Texels whose frame turns by more than <see cref="FrameTransform.TurnedDegrees"/>.</param>
/// <param name="Mirrored">Texels whose frame is mirrored.</param>
public sealed record FrameTransformStats(int Texels, int Estimated, int OneAxis, int Filled, int Turned, int Mirrored)
{
    public int Unestimated => Texels - Estimated - Filled;

    private double Percent(int count) => Texels == 0 ? 0 : 100.0 * count / Texels;

    public override string ToString() => FormattableString.Invariant(
        $"normal frames: {Percent(Turned):0.00} % of texels turned more than {FrameTransform.TurnedDegrees:0}°, {Percent(Mirrored):0.00} % mirrored; {Filled} taken from a neighbour, {Unestimated} left unturned");
}
