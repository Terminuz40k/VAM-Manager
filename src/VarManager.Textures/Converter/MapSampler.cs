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
    /// Adds a bump map's slopes in the target layout to <paramref name="slopes"/> (SPEC 15.7): the
    /// height is resampled first (bicubic, the mean of its colour channels), so its features land
    /// exactly where the diffuse's do, and only then differentiated, by central differences between
    /// neighbouring texels that are neighbours in the source too: same target island, same source
    /// map and graft, and no source seam between them (the source UV moves by at most
    /// <see cref="SeamJumpTexels"/> source texels). Elsewhere the difference is one-sided, so a
    /// small height mismatch at a source seam never becomes a ridge. A height step of 1 is
    /// <paramref name="strengthMm"/> mm on the surface, so a bump is as steep
    /// on every tile, graft and resolution: each texel step is measured as the 3D step between the
    /// texel centres on the target mesh (position map, SPEC 4.2), taken in the texel's tangent
    /// plane, so UV stretch, shear and thin triangles don't skew the slopes. The slopes are in the
    /// renderer's tangent frame: along +U, and across it towards +V.
    /// Texels of a map with no bump image add nothing (flat). Returns how many texels read a bump map.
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

        var height = new float[map.Length];
        var has = new bool[map.Length];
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
                if (bumps[k] is not { } image)
                    continue;
                var channels = Math.Min(3, image.Channels);
                var (tu, tv) = islands.TileOffset(k);
                Bicubic.SampleUv(image, (double)c.U[i] - tu, (double)c.V[i] - tv, rgb[..channels]);
                float sum = 0;
                for (var ch = 0; ch < channels; ch++)
                    sum += rgb[ch];
                height[i] = sum / channels;
                has[i] = true;
                rows[y]++;
            }
        });

        var island = target.Island;
        var triangle = target.Triangle;
        var graft = c.Graft;
        float[] su = c.U, sv = c.V;
        var frames = TangentFrames(target);
        var position = target.PositionMap();
        float[] px = position[0], py = position[1], pz = position[2];
        float[] p = slopes[0], q = slopes[1];
        Parallel.For(0, n, y =>
        {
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

                // Each axis gives one step on the surface (in mm, in the tangent plane T, B) and the
                // height change along it; the gradient is what fits both.
                var hasU = Step(x > 0 ? i - 1 : -1, x + 1 < n ? i + 1 : -1, out var e1t, out var e1b, out var dh1);
                var hasV = Step(y + 1 < n ? i + n : -1, y > 0 ? i - n : -1, out var e2t, out var e2b, out var dh2);
                double gt, gb;
                var det = e1t * e2b - e1b * e2t;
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
}
