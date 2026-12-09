using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// The converter's map types besides diffuse (docs/phase2/SPEC.md 15.7), each read once per texel
/// through the tile's one correspondence (texture rule 6): specular, gloss and roughness like the
/// diffuse; normal maps decoded, turned into the target's tangent frame and re-encoded; bump maps
/// resampled as height and only then turned into slopes, in the target layout.
/// </summary>
/// <remarks>
/// Images are indexed like the route's <see cref="SourceIslands.Maps"/>; a null image means the skin
/// has none of that type for that map. Float32 throughout, every texel on its own: the same inputs
/// give the same output whatever the thread timing.
/// </remarks>
public static class MapSampler
{
    /// <summary>The bump height, in mm, that a full 0 → 1 step of a bump map stands for, unless the job says otherwise.</summary>
    public const float DefaultBumpStrengthMm = 1f;

    /// <summary>A source UV step between neighbouring target texels larger than this many source texels is a source seam.</summary>
    public const double SeamJumpTexels = 8;

    /// <summary>The largest bump strength accepted, in mm.</summary>
    public const float MaxBumpStrengthMm = 100f;

    /// <summary>
    /// The bump path's conditioning limit: the source's u and v axes on the surface (as a 2 × 2
    /// matrix) whose smaller singular value is below this share of the larger are ill-conditioned;
    /// the solve from the source would amplify small errors there.
    /// </summary>
    public const double MinAxisSine = 0.15;

    /// <summary>
    /// The damping of the bump path's ill-conditioned solve, as a share of the conditioning limit:
    /// τ = share · <see cref="MinAxisSine"/>² · λ₁.
    /// </summary>
    public const double DampingShare = 0.25;

    /// <summary>How far, in target texels, the bump path looks for a texel with usable source axes.</summary>
    public const int AxisSearchRadius = 3;

    /// <summary>
    /// Per map of the correspondence, the largest source UV step (u, v) between neighbouring target
    /// texels that is still a derivative: <see cref="SeamJumpTexels"/> texels of that map's image.
    /// Larger is a source seam. Unlimited for a map without an image.
    /// </summary>
    public static (double U, double V)[] SeamJumps(TileCorrespondence c, SourceIslands islands, IReadOnlyList<PlanarImage?> images)
    {
        var imageOf = ImageIndices(c, islands);
        return imageOf.Select(k => images[k] is { } image
            ? (SeamJumpTexels / image.Width, SeamJumpTexels / image.Height)
            : (double.PositiveInfinity, double.PositiveInfinity)).ToArray();
    }

    /// <summary>For each map of the correspondence, the index of its image in the route's islands.</summary>
    public static int[] ImageIndices(TileCorrespondence c, SourceIslands islands)
    {
        var imageOf = new int[c.Maps.Count];
        for (var m = 0; m < c.Maps.Count; m++)
        {
            imageOf[m] = islands.IndexOf(c.Maps[m]);
            if (imageOf[m] < 0)
                throw new InvalidDataException($"The {c.RouteId} correspondence reads map {c.Maps[m]}, which the route's islands don't have.");
        }
        return imageOf;
    }

    /// <summary>
    /// Per tile triangle, the renderer's tangent frame: T, the unit +U direction (it lies in the
    /// face), and B = ±N × T, the unit direction across it towards +V (6 values). Zero for a
    /// triangle degenerate in UV or 3D.
    /// </summary>
    internal static float[] TangentFrames(UvTileMaps target)
    {
        var count = target.TriangleCount;
        var result = new float[6 * count];
        var uv = target.TriangleUv;
        var pos = target.TrianglePositions;
        for (var t = 0; t < count; t++)
        {
            int o = 6 * t, q = 9 * t;
            double du1 = uv[o + 2] - uv[o], dv1 = uv[o + 3] - uv[o + 1], du2 = uv[o + 4] - uv[o], dv2 = uv[o + 5] - uv[o + 1];
            var det = du1 * dv2 - du2 * dv1;
            if (Math.Abs(det) < 1e-14)
                continue;
            double e1x = pos[q + 3] - pos[q], e1y = pos[q + 4] - pos[q + 1], e1z = pos[q + 5] - pos[q + 2];
            double e2x = pos[q + 6] - pos[q], e2y = pos[q + 7] - pos[q + 1], e2z = pos[q + 8] - pos[q + 2];
            double tux = (e1x * dv2 - e2x * dv1) / det, tuy = (e1y * dv2 - e2y * dv1) / det, tuz = (e1z * dv2 - e2z * dv1) / det;
            double tvx = (e2x * du1 - e1x * du2) / det, tvy = (e2y * du1 - e1y * du2) / det, tvz = (e2z * du1 - e1z * du2) / det;
            double nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x;
            double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz), tl = Math.Sqrt(tux * tux + tuy * tuy + tuz * tuz);
            if (!(nl > 1e-20) || !(tl > 1e-12))
                continue;
            (nx, ny, nz) = (nx / nl, ny / nl, nz / nl);
            (tux, tuy, tuz) = (tux / tl, tuy / tl, tuz / tl);
            double cx = tuy * tvz - tuz * tvy, cy = tuz * tvx - tux * tvz, cz = tux * tvy - tuy * tvx;
            var sign = cx * nx + cy * ny + cz * nz < 0 ? -1.0 : 1.0;
            result[6 * t] = (float)tux;
            result[6 * t + 1] = (float)tuy;
            result[6 * t + 2] = (float)tuz;
            result[6 * t + 3] = (float)(sign * (ny * tuz - nz * tuy));
            result[6 * t + 4] = (float)(sign * (nz * tux - nx * tuz));
            result[6 * t + 5] = (float)(sign * (nx * tuy - ny * tux));
        }
        return result;
    }

    /// <summary>
    /// Specular, gloss or roughness for one tile: a bicubic read per texel of the map
    /// <paramref name="map"/> names, values kept as they are (linear data), then the output padding.
    /// One plane when the sources have one, else three. Every image must be given.
    /// </summary>
    public static PlanarImage SampleScalar(TileCorrespondence c, sbyte[] map, IReadOnlyList<PlanarImage?> images, SourceIslands islands)
    {
        var imageOf = ImageIndices(c, islands);
        var channels = images.All(i => i is null || i.Channels == 1) ? 1 : 3;
        var n = c.Resolution;
        var output = new PlanarImage(n, n, channels);
        var known = new bool[map.Length];
        Parallel.For(0, n, y =>
        {
            Span<float> values = stackalloc float[3];
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var m = map[i];
                if (m < 0)
                    continue;
                var k = imageOf[m];
                var image = images[k] ?? throw new ArgumentException($"No image for the {islands.Maps[k]} map.", nameof(images));
                var (tu, tv) = islands.TileOffset(k);
                Bicubic.SampleUv(image, (double)c.U[i] - tu, (double)c.V[i] - tv, values[..channels]);
                for (var ch = 0; ch < channels; ch++)
                    output[ch][i] = Math.Clamp(values[ch], 0f, 1f);
                known[i] = true;
            }
        });
        SkinConverter.PadOutput(output, known);
        return output;
    }

    /// <summary>
    /// Adds a normal map's slopes, turned into the target frame, to <paramref name="slopes"/> (p, q):
    /// per texel the source vector is read bicubically, decoded (n = 2·rgb − 1, green flipped for
    /// <see cref="NormalConvention.DirectX"/>), its in-plane part turned by <paramref name="frames"/>,
    /// and its slopes taken (nz clamped like <see cref="NormalSlopes.Decode"/>). Texels of a map with
    /// no normal image add nothing (flat). Returns how many texels read a normal map.
    /// </summary>
    public static int AddNormalSlopes(TileCorrespondence c, sbyte[] map, IReadOnlyList<PlanarImage?> normals, SourceIslands islands,
        FrameTransform frames, NormalConvention convention, PlanarImage slopes)
    {
        NormalSlopes.CheckSlopes(slopes);
        var imageOf = ImageIndices(c, islands);
        var n = c.Resolution;
        if (frames.Resolution != n || slopes.Width != n || slopes.Height != n)
            throw new ArgumentException("The frames and slopes must be the tile's size.");
        var greenSign = convention == NormalConvention.DirectX ? -1f : 1f;
        float[] p = slopes[0], q = slopes[1];
        var rows = new int[n];
        Parallel.For(0, n, y =>
        {
            Span<float> rgb = stackalloc float[3];
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var m = map[i];
                if (m < 0)
                    continue;
                var k = imageOf[m];
                if (normals[k] is not { } image)
                    continue;
                var (tu, tv) = islands.TileOffset(k);
                Bicubic.SampleUv(image, (double)c.U[i] - tu, (double)c.V[i] - tv, rgb);
                var (x, yy) = frames.Apply(i, 2f * rgb[0] - 1f, greenSign * (2f * rgb[1] - 1f));
                var (dp, dq) = NormalSlopes.FromVector(x, yy, 2f * rgb[2] - 1f);
                p[i] += dp;
                q[i] += dq;
                rows[y]++;
            }
        });
        return rows.Sum();
    }

    /// <summary>
    /// Adds a bump map's slopes in the target layout to <paramref name="slopes"/> (SPEC 15.7).
    /// Where the route's source islands know their 3D corners (hop A routes, T11-6a), the height's
    /// gradient is measured on the surface in the source layout (<see cref="SurfaceGradient"/>, world
    /// space), read bicubically at the texel's source UV and taken into the target's tangent frame:
    /// no derivative of the correspondence is involved, so a fold (a derivative that jumps between
    /// neighbouring texels) can't make a speck. A read that reaches a source texel where the layout
    /// overlaps itself (it shows two surfaces) takes the UV way below. Otherwise (hop B routes, whose source mesh isn't the
    /// target's shape) the height's gradient is taken in each source map's own layout, differenced only between texels
    /// of the same source UV island (<see cref="SourceGradient"/>), so a source seam or the padding
    /// is never differenced across; it is read bicubically at the texel's source UV, so the relief
    /// lands exactly where the diffuse's features do. The surface gradient then comes from solving
    /// it against the source's u and v axes on the surface: the target triangle's 3D axes through
    /// the inverse of the correspondence's one-texel derivative (never taken across a source seam of
    /// more than <see cref="SeamJumpTexels"/> source texels; measured, the solved derivative fits the
    /// source-layout gradient's own blur at triangle edges worse).
    /// Where those axes are ill-conditioned (<see cref="MinAxisSine"/>) the solve is damped; with
    /// no usable axes at the texel, a nearby texel's (<see cref="AxisSearchRadius"/>); failing that,
    /// the resampled height differenced between joined target neighbours, from 3D texel steps.
    /// A height step of 1 is <paramref name="strengthMm"/> mm on the surface, so a bump is as steep
    /// on every tile, graft and resolution. The slopes are in the renderer's tangent frame: along
    /// +U, and across it towards +V. Texels of a map with no bump image add nothing (flat).
    /// Returns how many texels read a bump map.
    /// </summary>
    public static int AddBumpSlopes(TileCorrespondence c, sbyte[] map, IReadOnlyList<PlanarImage?> bumps, SourceIslands islands,
        UvTileMaps target, float strengthMm, PlanarImage slopes)
    {
        NormalSlopes.CheckSlopes(slopes);
        if (!float.IsFinite(strengthMm) || strengthMm <= 0 || strengthMm > MaxBumpStrengthMm)
            throw new ArgumentOutOfRangeException(nameof(strengthMm), strengthMm, $"The bump strength must be above 0 and at most {MaxBumpStrengthMm} mm.");
        var imageOf = ImageIndices(c, islands);
        var n = c.Resolution;
        if (target.Resolution != n || slopes.Width != n || slopes.Height != n)
            throw new ArgumentException("The target maps and slopes must be the tile's size.");

        // The height's gradient in each source map's own layout, differenced only between texels
        // inside that map's islands (one-sided at an island edge), never into the padding; the
        // gradient itself is then padded, so a bicubic read at an island edge sees no false step.
        // Where the islands know their 3D corners (T11-6a), the relief is measured on the surface
        // itself instead (SurfaceGradient), and the UV gradient is only the fallback.
        // Where the source layout overlaps itself the surface way can't tell which surface a texel
        // shows, so a read that reaches such a texel (SurfacePointMap.Overlapped) takes the UV way.
        var gradients = new PlanarImage?[bumps.Count];
        var surface = new PlanarImage?[bumps.Count];
        var overlapped = new bool[]?[bumps.Count];
        for (var k = 0; k < bumps.Count; k++)
        {
            if (bumps[k] is { } image && imageOf.Contains(k))
            {
                var labels = islands.Labels(k, image.Width, image.Height);
                if (islands.SurfacePoints(k, image.Width, image.Height) is { } points)
                {
                    surface[k] = SurfaceGradient(image, labels, points);
                    overlapped[k] = points.Overlapped(2); // the bicubic reads 2 texels either side
                }
                if (surface[k] is null || overlapped[k]!.Contains(true))
                    gradients[k] = SourceGradient(image, labels);
            }
        }

        var height = new float[map.Length];
        var has = new bool[map.Length];
        var anyUv = gradients.Any(g => g is not null);
        var anySurface = surface.Any(g => g is not null);
        var gu = anyUv ? new float[map.Length] : [];
        var gv = anyUv ? new float[map.Length] : [];
        var world = anySurface ? new float[3 * map.Length] : [];
        var onSurface = new bool[map.Length];
        var rows = new int[n];
        Parallel.For(0, n, y =>
        {
            Span<float> rgb = stackalloc float[3];
            Span<float> g = stackalloc float[2];
            Span<float> w = stackalloc float[3];
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var m = map[i];
                if (m < 0)
                    continue;
                var k = imageOf[m];
                if (bumps[k] is not { } image)
                    continue;
                var channels = Math.Min(3, image.Channels);
                var (tu, tv) = islands.TileOffset(k);
                Bicubic.SampleUv(image, (double)c.U[i] - tu, (double)c.V[i] - tv, rgb[..channels]);
                float sum = 0;
                for (var ch = 0; ch < channels; ch++)
                    sum += rgb[ch];
                height[i] = sum / channels;
                if (surface[k] is { } sg && !Blocked(overlapped[k]!, image.Width, image.Height, (double)c.U[i] - tu, (double)c.V[i] - tv))
                {
                    Bicubic.SampleUv(sg, (double)c.U[i] - tu, (double)c.V[i] - tv, w);
                    (world[3 * i], world[3 * i + 1], world[3 * i + 2]) = (w[0], w[1], w[2]);
                    onSurface[i] = true;
                }
                else
                {
                    Bicubic.SampleUv(gradients[k]!, (double)c.U[i] - tu, (double)c.V[i] - tv, g);
                    gu[i] = g[0];
                    gv[i] = g[1];
                }
                has[i] = true;
                rows[y]++;
            }
        });

        var island = target.Island;
        var triangle = target.Triangle;
        var graft = c.Graft;
        float[] su = c.U, sv = c.V;
        var frames = TangentFrames(target);
        var axes = FrameTransform.TriangleAxes(target);
        var position = target.PositionMap();
        float[] px = position[0], py = position[1], pz = position[2];
        float[] p = slopes[0], q = slopes[1];
        Parallel.For(0, n, y =>
        {
            var axisU = new double[3];
            var axisV = new double[3];
            for (var x = 0; x < n; x++)
            {
                var i = y * n + x;
                if (!has[i] || triangle[i] < 0)
                    continue;
                var f = 6 * triangle[i];
                float tx = frames[f], ty = frames[f + 1], tz = frames[f + 2], bx = frames[f + 3], by = frames[f + 4], bz = frames[f + 5];
                if (tx == 0 && ty == 0 && tz == 0)
                    continue;
                var image = bumps[imageOf[map[i]]]!;
                double jumpU = SeamJumpTexels / image.Width, jumpV = SeamJumpTexels / image.Height;

                // The surface way (T11-6a), where the source islands know their 3D corners: the
                // relief's gradient measured on the surface where it was painted (height units per
                // cm, world space), read like the height and taken into the target's tangent frame.
                // It needs no derivative of the correspondence, so neither a source layout that is
                // ill-conditioned on the surface nor a jump of the derivative at a triangle edge
                // (a fold, where the source-layout gradient mixes two triangles) can amplify it.
                if (onSurface[i])
                {
                    var o3 = 3 * i;
                    double wx = world[o3], wy = world[o3 + 1], wz = world[o3 + 2];
                    p[i] += (float)(strengthMm / 10.0 * (wx * tx + wy * ty + wz * tz));
                    q[i] += (float)(strengthMm / 10.0 * (wx * bx + wy * by + wz * bz));
                    continue;
                }

                // Two ways to the surface gradient. From the source (preferred): the height's
                // gradient in the source layout (differenced within its UV island, read above)
                // against the source's own u and v axes on the surface (mm per source UV unit, in
                // the target tangent plane T, B; from the correspondence's derivative), solved for
                // the gradient. It never differences across a source seam. From the target: the
                // resampled height differenced between target neighbours on the same island, map,
                // graft and source side; well-posed inside an island, weak across a source seam.
                // Where the source axes are ill-conditioned on the surface (a collapsed or sheared
                // layout holds little relief across one direction) the solve is damped there, so
                // nothing is amplified (the target way is no help: its differences blow up in the
                // same places, measured on the T11-6 relief test). With no usable
                // source axes at the texel (a lone texel between seams, or a derivative that jumps
                // one), a nearby texel's well-conditioned axes; failing that, the target way alone.
                if (FromSource(x, y, i, truncate: true))
                    continue;
                var found = false;
                for (var r = 1; r <= AxisSearchRadius && !found; r++)
                {
                    for (var dy = -r; dy <= r && !found; dy++)
                    {
                        for (var dx = -r; dx <= r && !found; dx++)
                        {
                            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r)
                                found = FromSource(x + dx, y + dy, i, truncate: false);
                        }
                    }
                }
                if (found)
                    continue;
                var hasU = Step(x > 0 ? i - 1 : -1, x + 1 < n ? i + 1 : -1, out var e1t, out var e1b, out var dh1);
                var hasV = Step(y + 1 < n ? i + n : -1, y > 0 ? i - n : -1, out var e2t, out var e2b, out var dh2);
                var det = e1t * e2b - e1b * e2t;
                double gt, gb;
                if (hasU && hasV && Math.Abs(det) > 1e-6 * (e1t * e1t + e1b * e1b + e2t * e2t + e2b * e2b))
                {
                    gt = (dh1 * e2b - dh2 * e1b) / det;
                    gb = (e1t * dh2 - e2t * dh1) / det;
                }
                else if (hasU || hasV)
                {
                    // One direction only: the gradient's part along it.
                    var (et, eb, dh) = hasU ? (e1t, e1b, dh1) : (e2t, e2b, dh2);
                    var l2 = et * et + eb * eb;
                    if (!(l2 > 0))
                        continue;
                    gt = dh * et / l2;
                    gb = dh * eb / l2;
                }
                else
                {
                    continue;
                }
                p[i] += (float)gt;
                q[i] += (float)gb;

                // The gradient at texel i from the source way, with the source axes of texel
                // (xx, yy) (i itself, or a neighbour on its island); false where they are unusable,
                // or ill-conditioned unless <truncate> keeps only the well-determined direction.
                bool FromSource(int xx, int yy, int at, bool truncate)
                {
                    if (xx < 0 || yy < 0 || xx >= n || yy >= n)
                        return false;
                    var j = yy * n + xx;
                    if (j != at && (map[j] != map[at] || graft[j] != graft[at] || island[j] != island[at] || triangle[j] < 0))
                        return false;
                    if (!FrameTransform.SourceSteps(c, map, xx, yy, out var ax, out var ay, out var bx2, out var by2, out _, jumpU, jumpV, solved: false)
                        || !FrameTransform.SourceAxes(axes, 9 * triangle[j], n, ax, ay, bx2, by2, axisU, axisV))
                        return false;
                    // Rows of M: the source u and v axes in (T, B), mm per source UV unit; M·g = h.
                    double ut = 10 * (axisU[0] * tx + axisU[1] * ty + axisU[2] * tz), ub = 10 * (axisU[0] * bx + axisU[1] * by + axisU[2] * bz);
                    double vt = 10 * (axisV[0] * tx + axisV[1] * ty + axisV[2] * tz), vb = 10 * (axisV[0] * bx + axisV[1] * by + axisV[2] * bz);
                    double hu = strengthMm * (double)gu[at], hv = strengthMm * (double)gv[at];
                    // MᵀM's eigenvalues are the squared singular values of M.
                    double a11 = ut * ut + vt * vt, a12 = ut * ub + vt * vb, a22 = ub * ub + vb * vb;
                    double mean = (a11 + a22) / 2, spread = Math.Sqrt((a11 - a22) * (a11 - a22) / 4 + a12 * a12);
                    double l1 = mean + spread, l2 = mean - spread;
                    if (!(l1 > 0) || !double.IsFinite(l1))
                        return false;
                    var wellConditioned = l2 >= MinAxisSine * MinAxisSine * l1;
                    if (wellConditioned)
                    {
                        var d = ut * vb - ub * vt;
                        p[at] += (float)((hu * vb - hv * ub) / d);
                        q[at] += (float)((ut * hv - vt * hu) / d);
                        return true;
                    }
                    if (!truncate)
                        return false;
                    // Damped (Tikhonov) solve: g = Σ v_k (v_kᵀ Mᵀ h) / (λ_k + τ). The strong
                    // direction is all but exact; the weak one is damped instead of amplified, so
                    // its error stays within a few times the relief's own slope.
                    var tau = DampingShare * MinAxisSine * MinAxisSine * l1;
                    double e1x = a12, e1y = l1 - a11;
                    if (Math.Abs(e1x) + Math.Abs(e1y) < 1e-12 * l1)
                        (e1x, e1y) = a11 >= a22 ? (1.0, 0.0) : (0.0, 1.0);
                    var el = Math.Sqrt(e1x * e1x + e1y * e1y);
                    e1x /= el;
                    e1y /= el;
                    double mtx = ut * hu + vt * hv, mty = ub * hu + vb * hv;
                    var k1 = (e1x * mtx + e1y * mty) / (l1 + tau);
                    var k2 = (-e1y * mtx + e1x * mty) / (Math.Max(l2, 0) + tau);
                    p[at] += (float)(k1 * e1x - k2 * e1y);
                    q[at] += (float)(k1 * e1y + k2 * e1x);
                    return true;
                }

                bool Joined(int j) => j >= 0 && has[j] && island[j] == island[i] && map[j] == map[i] && graft[j] == graft[i]
                    && Math.Abs(su[j] - su[i]) <= jumpU && Math.Abs(sv[j] - sv[i]) <= jumpV;

                // The step from "before" to "after" through texel i (central, or one-sided where a
                // neighbour isn't joined to it): its tangent-plane components in mm and the height change in mm.
                bool Step(int before, int after, out double et, out double eb, out double dh)
                {
                    et = eb = dh = 0;
                    var b = Joined(before);
                    var a = Joined(after);
                    if (!a && !b)
                        return false;
                    int from = b ? before : i, to = a ? after : i;
                    double dx = 10.0 * (px[to] - px[from]), dy = 10.0 * (py[to] - py[from]), dz = 10.0 * (pz[to] - pz[from]);
                    et = dx * tx + dy * ty + dz * tz;
                    eb = dx * bx + dy * by + dz * bz;
                    dh = strengthMm * (height[to] - height[from]);
                    return true;
                }
            }
        });
        return rows.Sum();
    }

    /// <summary>True where the source texel holding UV (u, v) is in <paramref name="mask"/>.</summary>
    private static bool Blocked(bool[] mask, int width, int height, double u, double v)
    {
        var x = (int)Math.Floor(u * width);
        var y = (int)Math.Floor((1 - v) * height);
        return x >= 0 && y >= 0 && x < width && y < height && mask[y * width + x];
    }

    /// <summary>
    /// The surface gradient of a bump image's height (mean of up to three channels) in world space,
    /// height units per cm (T11-6a): per texel a triangle covers, the gradient in its triangle's
    /// tangent plane that best fits the height differences to its 8 neighbours on the same UV island
    /// (<paramref name="labels"/>) against the 3D steps to them (<paramref name="points"/>, from
    /// <see cref="SourceIslands.SurfacePoints"/>). Each texel's height belongs to the point it shows,
    /// so the fit holds across the layout's triangle edges however the layout is stretched there.
    /// Where the neighbours span the plane poorly (a layout collapsed on the surface) the fit is
    /// damped like the UV way (<see cref="MinAxisSine"/>, <see cref="DampingShare"/>). The rest is
    /// push-pull filled, so a bicubic read at an island edge sees no false step.
    /// </summary>
    internal static PlanarImage SurfaceGradient(PlanarImage image, int[] labels, SurfacePointMap points)
    {
        int w = image.Width, h = image.Height;
        var channels = Math.Min(3, image.Channels);
        var height = new float[w * h];
        for (var i = 0; i < height.Length; i++)
        {
            float sum = 0;
            for (var ch = 0; ch < channels; ch++)
                sum += image[ch][i];
            height[i] = sum / channels;
        }
        var gradient = new PlanarImage(w, h, 3);
        var known = new bool[w * h];
        float[] px = points.X, py = points.Y, pz = points.Z;
        var triangleOf = points.Triangle;
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var label = labels[i];
                if (label < 0 || triangleOf[i] < 0 || !points.Normal(triangleOf[i], out var fx, out var fy, out var fz))
                    continue;
                // An orthonormal tangent basis (t1, t2) of the texel's triangle.
                double ax = Math.Abs(fx) < 0.9 ? 1 : 0, ay = ax == 1 ? 0 : 1;
                double t1x = ay * fz, t1y = -ax * fz, t1z = ax * fy - ay * fx;
                var l = Math.Sqrt(t1x * t1x + t1y * t1y + t1z * t1z);
                (t1x, t1y, t1z) = (t1x / l, t1y / l, t1z / l);
                double t2x = fy * t1z - fz * t1y, t2y = fz * t1x - fx * t1z, t2z = fx * t1y - fy * t1x;
                double a11 = 0, a12 = 0, a22 = 0, r1 = 0, r2 = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if ((dx == 0 && dy == 0) || xx < 0 || yy < 0 || xx >= w || yy >= h)
                            continue;
                        var j = yy * w + xx;
                        if (labels[j] != label || triangleOf[j] < 0)
                            continue;
                        double ex = (double)px[j] - px[i], ey = (double)py[j] - py[i], ez = (double)pz[j] - pz[i];
                        double s1 = ex * t1x + ey * t1y + ez * t1z, s2 = ex * t2x + ey * t2y + ez * t2z;
                        double dh = (double)height[j] - height[i];
                        a11 += s1 * s1;
                        a12 += s1 * s2;
                        a22 += s2 * s2;
                        r1 += s1 * dh;
                        r2 += s2 * dh;
                    }
                }
                double mean = (a11 + a22) / 2, spread = Math.Sqrt((a11 - a22) * (a11 - a22) / 4 + a12 * a12);
                double l1 = mean + spread, l2 = mean - spread;
                if (!(l1 > 0) || !double.IsFinite(l1))
                    continue;
                // Exact where the neighbours span the plane; damped (Tikhonov) where they don't.
                var tau = l2 >= MinAxisSine * MinAxisSine * l1 ? 0 : DampingShare * MinAxisSine * MinAxisSine * l1;
                double b11 = a11 + tau, b22 = a22 + tau, det = b11 * b22 - a12 * a12;
                if (!(det > 0))
                    continue;
                double g1 = (b22 * r1 - a12 * r2) / det, g2 = (b11 * r2 - a12 * r1) / det;
                gradient[0][i] = (float)(g1 * t1x + g2 * t2x);
                gradient[1][i] = (float)(g1 * t1y + g2 * t2y);
                gradient[2][i] = (float)(g1 * t1z + g2 * t2z);
                known[i] = true;
            }
        });
        PushPull.Fill(gradient, known);
        return gradient;
    }

    /// <summary>
    /// The gradient of a bump image's height (mean of up to three channels) per source UV unit:
    /// plane 0 ∂h/∂u, plane 1 ∂h/∂v (+v up). Differences only join two texels of the same UV island
    /// (<paramref name="labels"/>, from <see cref="SourceIslands.Labels"/>; central where both
    /// neighbours are on it, one-sided where one is), never a texel of the padding or of another
    /// island; the rest is push-pull filled.
    /// </summary>
    internal static PlanarImage SourceGradient(PlanarImage image, int[] labels)
    {
        int w = image.Width, h = image.Height;
        var channels = Math.Min(3, image.Channels);
        var height = new float[w * h];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                float sum = 0;
                for (var ch = 0; ch < channels; ch++)
                    sum += image[ch][i];
                height[i] = sum / channels;
            }
        });
        // Each axis is filled on its own: a texel with a neighbour on one axis only keeps that part.
        var alongU = new PlanarImage(w, h, 1);
        var alongV = new PlanarImage(w, h, 1);
        float[] du = alongU[0], dv = alongV[0];
        var knownU = new bool[w * h];
        var knownV = new bool[w * h];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var label = labels[i];
                if (label < 0)
                    continue;
                // Per texel to per UV unit; image rows run down, +v up.
                if (Difference(x > 0 && labels[i - 1] == label ? i - 1 : -1, x + 1 < w && labels[i + 1] == label ? i + 1 : -1, out var gx))
                {
                    du[i] = (float)(gx * w);
                    knownU[i] = true;
                }
                if (Difference(y > 0 && labels[i - w] == label ? i - w : -1, y + 1 < h && labels[i + w] == label ? i + w : -1, out var gy))
                {
                    dv[i] = (float)(-gy * h);
                    knownV[i] = true;
                }

                bool Difference(int before, int after, out double d)
                {
                    d = before >= 0 && after >= 0 ? (height[after] - height[before]) / 2.0
                        : after >= 0 ? height[after] - height[i]
                        : before >= 0 ? height[i] - height[before] : 0;
                    return before >= 0 || after >= 0;
                }
            }
        });
        PushPull.Fill(alongU, knownU);
        PushPull.Fill(alongV, knownV);
        var gradient = new PlanarImage(w, h, 2);
        du.CopyTo(gradient[0], 0);
        dv.CopyTo(gradient[1], 0);
        return gradient;
    }
}
