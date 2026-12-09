using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-4 strand renderer (docs/phase2/SPEC.md 9.4 steps 1–5, 8). The criteria are measured on the
/// written normal map with code of this file only (its own decode, segmentation, principal axes and
/// cross-section integration), never from the renderer's strand list. Each check has a control that
/// fails it.
/// </summary>
public class BrowStrandTests(ITestOutputHelper output)
{
    // --- measuring ---------------------------------------------------------------------------

    /// <summary>Slopes (∂h/∂x, ∂h/∂y) in image coordinates (y down) from an RGB normal map, DirectX (green = −v), decoded here from scratch.</summary>
    internal static (float[] Dx, float[] Dy) ImageSlopes(PlanarImage map)
    {
        var n = map.PixelCount;
        var dx = new float[n];
        var dy = new float[n];
        for (var i = 0; i < n; i++)
        {
            float nx = 2 * map[0][i] - 1, nyDown = 2 * map[1][i] - 1, nz = Math.Max(0.05f, 2 * map[2][i] - 1);
            // DirectX green points down the image: the normal's image-space y is +green. A surface
            // rising toward +x tilts its normal toward −x: ∂h/∂x = −nx/nz, likewise for y.
            dx[i] = -nx / nz;
            dy[i] = -nyDown / nz;
        }
        return (dx, dy);
    }

    /// <summary>Per texel, the angle in degrees between two normal maps' (renormalized) normals.</summary>
    internal static float[] Angles(PlanarImage a, PlanarImage b)
    {
        var result = new float[a.PixelCount];
        for (var i = 0; i < result.Length; i++)
        {
            double ax = 2 * a[0][i] - 1, ay = 2 * a[1][i] - 1, az = 2 * a[2][i] - 1;
            double bx = 2 * b[0][i] - 1, by = 2 * b[1][i] - 1, bz = 2 * b[2][i] - 1;
            double la = Math.Sqrt(ax * ax + ay * ay + az * az), lb = Math.Sqrt(bx * bx + by * by + bz * bz);
            var dot = (ax * bx + ay * by + az * bz) / (la * lb);
            result[i] = (float)(Math.Acos(Math.Clamp(dot, -1, 1)) * 180 / Math.PI);
        }
        return result;
    }

    /// <summary>One hair: length, widths by the round-profile measure at <see cref="Fractions"/> of the length from the root, and the cross-section areas (slope-integrated height × texels) there.</summary>
    internal sealed record Measured(float LengthPx, float RootWidthPx, float[] WidthsPx, float[] Fractions, float[] AreasPx2);

    /// <summary>
    /// Segments the hairs on a map that is flat apart from them (normal tilted over 1°), takes each
    /// 8-connected component's principal axis, and measures its length (extent along the axis) and
    /// its width at several fractions along it, from the root (the wider end). Width at a cross
    /// section: the height is rebuilt by integrating the slope across it, and a round profile's
    /// width is 4 · area / (π · peak). Components that are two hairs merged (wider than
    /// <paramref name="maxWidthPx"/> across) are left out.
    /// </summary>
    internal static List<Measured> MeasureStrands(PlanarImage map, float maxWidthPx)
    {
        int n = map.Width;
        var flat = PlanarImage.FromPlanes(n, n, Fill(n * n, 0.5f), Fill(n * n, 0.5f), Fill(n * n, 1f));
        var angle = Angles(map, flat);
        var (sx, sy) = ImageSlopes(map);
        var label = new int[n * n];
        var result = new List<Measured>();
        var next = 0;
        for (var start = 0; start < label.Length; start++)
        {
            if (label[start] != 0 || angle[start] <= 1f)
                continue;
            next++;
            var pixels = new List<int>();
            var stack = new Stack<int>();
            stack.Push(start);
            label[start] = next;
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                pixels.Add(i);
                int x = i % n, y = i / n;
                for (var oy = -1; oy <= 1; oy++)
                {
                    for (var ox = -1; ox <= 1; ox++)
                    {
                        int xx = x + ox, yy = y + oy;
                        if (xx < 0 || yy < 0 || xx >= n || yy >= n)
                            continue;
                        var j = yy * n + xx;
                        if (label[j] == 0 && angle[j] > 1f)
                        {
                            label[j] = next;
                            stack.Push(j);
                        }
                    }
                }
            }
            if (pixels.Count < 20)
                continue;

            // Principal axis.
            double mx = pixels.Average(i => i % n), my = pixels.Average(i => i / n);
            double cxx = 0, cyy = 0, cxy = 0;
            foreach (var i in pixels)
            {
                double dx = i % n - mx, dy = i / n - my;
                cxx += dx * dx;
                cyy += dy * dy;
                cxy += dx * dy;
            }
            var theta = 0.5 * Math.Atan2(2 * cxy, cxx - cyy);
            float ax = (float)Math.Cos(theta), ay = (float)Math.Sin(theta), px = -ay, py = ax;
            float lo = float.MaxValue, hi = float.MinValue, plo = float.MaxValue, phi = float.MinValue;
            foreach (var i in pixels)
            {
                float t = (float)((i % n - mx) * ax + (i / n - my) * ay), u = (float)((i % n - mx) * px + (i / n - my) * py);
                lo = Math.Min(lo, t);
                hi = Math.Max(hi, t);
                plo = Math.Min(plo, u);
                phi = Math.Max(phi, u);
            }
            if (phi - plo > maxWidthPx)
                continue;

            (float Width, float Area) Width(float t)
            {
                // Cross-section through the component's mid-line at t: the axis point offset by the
                // mean perpendicular position of the component's texels near t.
                double sum = 0;
                var count = 0;
                foreach (var i in pixels)
                {
                    float ti = (float)((i % n - mx) * ax + (i / n - my) * ay);
                    if (MathF.Abs(ti - t) > 1.5f)
                        continue;
                    sum += (i % n - mx) * px + (i / n - my) * py;
                    count++;
                }
                if (count == 0)
                    return (0, 0);
                var u0 = (float)(sum / count);
                float ox = (float)mx + t * ax + u0 * px, oy = (float)my + t * ay + u0 * py;
                const float step = 0.1f;
                var span = maxWidthPx;
                float h = 0, area = 0, peak = 0;
                for (var s = -span; s <= span; s += step)
                {
                    float qx = ox + s * px, qy = oy + s * py;
                    var slope = Bilinear(sx, n, qx, qy) * px + Bilinear(sy, n, qx, qy) * py;
                    h += slope * step;
                    area += Math.Max(0, h) * step;
                    peak = Math.Max(peak, h);
                }
                return peak <= 0 ? (0, 0) : (4 * area / (MathF.PI * peak), area);
            }

            // The root is the wider end.
            var length = hi - lo + 1;
            var nearLo = Width(lo + 0.15f * length).Area;
            var nearHi = Width(hi - 0.15f * length).Area;
            var fromLo = nearLo >= nearHi;
            float[] fractions = [0.15f, 0.3f, 0.5f, 0.7f];
            var sections = fractions.Select(f => Width(fromLo ? lo + f * length : hi - f * length)).ToArray();
            var widths = sections.Select(x => x.Width).ToArray();
            result.Add(new Measured(length, widths[0], widths, fractions, sections.Select(x => x.Area).ToArray()));
        }
        return result;
    }

    private static float Bilinear(float[] plane, int n, float x, float y)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float ax = x - x0, ay = y - y0;
        float At(int xx, int yy) => xx < 0 || yy < 0 || xx >= n || yy >= n ? 0 : plane[yy * n + xx];
        return (1 - ax) * (1 - ay) * At(x0, y0) + ax * (1 - ay) * At(x0 + 1, y0) + (1 - ax) * ay * At(x0, y0 + 1) + ax * ay * At(x0 + 1, y0 + 1);
    }

    private static float[] Fill(int count, float value)
    {
        var plane = new float[count];
        Array.Fill(plane, value);
        return plane;
    }

    // --- fixtures -----------------------------------------------------------------------------

    private const int Size = 1024;

    /// <summary>A tile whose texels are 0.05 mm on the mesh, as the renderer is told.</summary>
    private const float TexelMm = 0.05f;

    /// <summary>Settings that keep hairs apart and straight so each can be measured: wide (0.5 mm = 10 px), few, no jitter or bend.</summary>
    private static readonly BrowStrandOptions Sparse = new()
    {
        Density = 1.2f,
        PoissonSpacing = 0.9f,
        WidthMm = 0.5f,
        AngleJitter = 0,
        Bend = 0,
        HeightMin = 1,
        HeightMax = 1,
        Strength = 0.5f,
        RootFeatherDensity = 0,
    };

    private static readonly (float X, float Y) Uniform = (MathF.Cos(0.35f), MathF.Sin(0.35f));

    private static bool UniformFlow(float x, float y, out float dx, out float dy)
    {
        (dx, dy) = Uniform;
        return true;
    }

    private static PlanarImage FlatNormal(int n) => PlanarImage.FromPlanes(n, n, Fill(n * n, 0.5f), Fill(n * n, 0.5f), Fill(n * n, 1f));

    /// <summary>A strip on the left of the tile where the roots grow; the whole tile but its border may hold hairs.</summary>
    private static (BrowStrandSource Source, float[] Allowed) SparseTile(float texelMm = TexelMm)
    {
        var mask = new float[Size * Size];
        // A tall strip 12 px wide: hairs leave it sideways, one beside the other, and no root lies
        // on another hair's path (that would take a rise of 12 · tan 20° = 4 px, under the spacing).
        for (var y = 40; y < 880; y++)
        {
            for (var x = 80; x < 92; x++)
                mask[y * Size + x] = 1f;
        }
        var allowed = new float[Size * Size];
        for (var y = 8; y < Size - 8; y++)
        {
            for (var x = 8; x < Size - 8; x++)
                allowed[y * Size + x] = 1f;
        }
        // Area on the mesh from the stated texel size.
        var area = mask.Count(v => v > 0) * texelMm * texelMm;
        return (new BrowStrandSource { Side = 1, Mask = mask, AreaMm2 = area }, allowed);
    }

    private static PlanarImage RenderSparse(float texelMmTold, int seed = 4)
    {
        var (source, allowed) = SparseTile();
        var strands = BrowStrands.Render(Size, texelMmTold, [source], UniformFlow, allowed, seed, Sparse);
        return BrowRemovalMeasures.Quantize(BrowStrands.Apply(FlatNormal(Size), NormalConvention.DirectX, strands, Sparse.Strength, allowed));
    }

    /// <summary>The ways the measured hairs miss the mm settings at <see cref="TexelMm"/> (empty when they match).</summary>
    private List<string> CheckAgainstSettings(List<Measured> measured)
    {
        var failures = new List<string>();
        if (measured.Count < 15)
            return [$"only {measured.Count} separate hairs to measure"];
        var lengths = measured.Select(m => m.LengthPx * TexelMm).Order().ToList();
        // The segmentation reaches about a texel past each flat end (the gradient stencil), and a
        // slanted end's texels stick out a little more along the axis: allow 5 px (0.25 mm, 2.5 %).
        var slack = 5 * TexelMm;
        output.WriteLine($"lengths mm: min {lengths[0]:0.00} max {lengths[^1]:0.00} mean {lengths.Average():0.00} (settings {Sparse.LengthMinMm}..{Sparse.LengthMaxMm})");
        if (lengths[0] < Sparse.LengthMinMm - slack || lengths[^1] > Sparse.LengthMaxMm + slack)
            failures.Add($"length: {lengths[0]:0.00}..{lengths[^1]:0.00} mm fall outside {Sparse.LengthMinMm}..{Sparse.LengthMaxMm} mm");
        var mean = lengths.Average();
        if (Math.Abs(mean - (Sparse.LengthMinMm + Sparse.LengthMaxMm) / 2) > 0.6)
            failures.Add($"length: mean {mean:0.00} mm, settings mean {(Sparse.LengthMinMm + Sparse.LengthMaxMm) / 2} mm");
        if (lengths[0] > Sparse.LengthMinMm + 1 || lengths[^1] < Sparse.LengthMaxMm - 1)
            failures.Add($"length: {lengths[0]:0.00}..{lengths[^1]:0.00} mm don't span the settings");

        // Width: w0 · (1 − (1 − tip) · f) at fraction f from the root (the taper).
        var w0 = Sparse.WidthMm;
        for (var k = 0; k < measured[0].Fractions.Length; k++)
        {
            var f = measured[0].Fractions[k];
            var expected = w0 * (1 - (1 - Sparse.TipTaper) * f);
            var widths = measured.Select(m => m.WidthsPx[k] * TexelMm).Order().ToList();
            var median = widths[widths.Count / 2];
            output.WriteLine($"width at {f:0.00} of the length: median {median:0.000} mm, expected {expected:0.000} mm");
            if (Math.Abs(median - expected) > 0.1 * expected)
                failures.Add($"width at {f:0.00}: {median:0.000} mm, expected {expected:0.000} mm");
        }
        return failures;
    }

    [Fact]
    public void Strand_length_and_width_match_the_mm_settings_and_a_wrong_texel_size_fails()
    {
        var measured = MeasureStrands(RenderSparse(TexelMm), maxWidthPx: 1.7f * Sparse.WidthMm / TexelMm);
        output.WriteLine($"{measured.Count} hairs measured");
        Assert.Empty(CheckAgainstSettings(measured));

        // Control: the renderer told the texels are 1.4 times bigger than they are draws hairs too
        // short and too thin; both the length and the width checks must catch it.
        var wrong = MeasureStrands(RenderSparse(TexelMm * 1.4f), maxWidthPx: 1.7f * Sparse.WidthMm / TexelMm);
        var failures = CheckAgainstSettings(wrong);
        output.WriteLine($"control: {string.Join("; ", failures)}");
        Assert.Contains(failures, f => f.StartsWith("length", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.StartsWith("width", StringComparison.Ordinal));
    }

    /// <summary>A noisy skin normal map, a brow ellipse and its edit mask (the brow grown by 12 px), herringbone-ish flow.</summary>
    private static (PlanarImage Skin, BrowStrandSource Source, float[] Edit) BrowTile(int n = 512)
    {
        var random = new Random(3);
        var noise = new float[n * n];
        for (var i = 0; i < noise.Length; i++)
            noise[i] = (float)random.NextDouble();
        var skin = BrowRemovalMeasures.Quantize(NormalSlopes.Encode(NormalSlopes.FromHeight(Gaussian.Blur(noise, n, n, 1.2f), n, n, 2f)));
        var mask = new float[n * n];
        float cx = n / 2f, cy = n / 2f, ax = n * 0.3f, ay = n * 0.06f;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                float dx = (x - cx) / ax, dy = (y - cy) / ay;
                if (dx * dx + dy * dy <= 1)
                    mask[y * n + x] = 1;
            }
        }
        var edit = BrowRemoval.EditMask(mask, n, n, null, 12f);
        var density = new float[n * n];
        for (var i = 0; i < density.Length; i++)
            density[i] = mask[i] * 0.8f;
        return (skin, new BrowStrandSource { Side = 1, Mask = mask, Density = density, AreaMm2 = mask.Count(v => v > 0) * 0.1f * 0.1f }, edit);
    }

    private static bool Herringbone(float x, float y, out float dx, out float dy)
    {
        // Below the middle row up and out (−y), above it down and out.
        var angle = (y > 256 ? -25f : 20f) * MathF.PI / 180f;
        (dx, dy) = (MathF.Cos(angle), MathF.Sin(angle));
        return true;
    }

    [Fact]
    public void Normals_outside_the_dilated_brow_mask_change_under_half_a_degree_and_an_unconfined_render_fails()
    {
        var (skin, source, edit) = BrowTile();
        const int n = 512;
        double MaxOutside(float[] allowed)
        {
            var strands = BrowStrands.Render(n, 0.1f, [source], Herringbone, allowed, 1);
            var result = BrowRemovalMeasures.Quantize(BrowStrands.Apply(skin, NormalConvention.DirectX, strands, BrowStrandOptions.Default.Strength, allowed));
            var angles = Angles(skin, result);
            double worst = 0, inside = 0;
            for (var i = 0; i < angles.Length; i++)
            {
                if (edit[i] > 0.5f)
                    inside = Math.Max(inside, angles[i]);
                else
                    worst = Math.Max(worst, angles[i]);
            }
            output.WriteLine($"{strands.Strands.Count} strands; max change inside the edit {inside:0.00} deg, outside {worst:0.000} deg");
            Assert.True(inside > 5, "the strands changed nothing inside the brow");
            return worst;
        }
        Assert.True(MaxOutside(edit) < 0.5);

        // Control: the same strands with nothing to keep them in reach past the edit.
        Assert.True(MaxOutside(Fill(n * n, 1f)) > 0.5, "control: an unconfined render stayed inside the edit; the check couldn't fail");
    }

    [Fact]
    public void Same_seed_gives_identical_maps_and_another_seed_does_not()
    {
        var (skin, source, edit) = BrowTile(256);
        byte[] Run(int seed)
        {
            var strands = BrowStrands.Render(256, 0.2f, [source], Herringbone, edit, seed);
            return ImageIO.EncodePng(BrowStrands.Apply(skin, NormalConvention.DirectX, strands, 0.35f, edit));
        }
        Assert.Equal(Run(9), Run(9));
        Assert.NotEqual(Run(9), Run(10));
    }

    [Fact]
    public void Roots_follow_D_to_the_gamma_and_the_count_follows_the_area()
    {
        // Two halves of one mask: D = 1 on the left, 0.3 on the right. With γ = 1.2 the right half gets
        // about 0.3^1.2 ≈ 0.24 as many roots per texel.
        const int n = 512;
        var mask = new float[n * n];
        var density = new float[n * n];
        for (var y = 200; y < 300; y++)
        {
            for (var x = 56; x < 456; x++)
            {
                mask[y * n + x] = 1;
                density[y * n + x] = x < 256 ? 1f : 0.3f;
            }
        }
        var options = new BrowStrandOptions { RootFeatherDensity = 0, PoissonSpacing = 0.3f, LengthMinMm = 0.5f, LengthMaxMm = 0.5f };
        var source = new BrowStrandSource { Side = 1, Mask = mask, Density = density, AreaMm2 = 400 };
        var strands = BrowStrands.Render(n, 0.1f, [source], (float x, float y, out float dx, out float dy) => { (dx, dy) = (1, 0); return true; },
            Fill(n * n, 1f), 2, options);
        var left = strands.Strands.Count(s => s.PathX[0] < 255.5f);
        var right = strands.Strands.Count - left;
        output.WriteLine($"roots: {strands.Strands.Count} (asked {strands.Requested[1]}), left {left}, right {right}, ratio {right / (double)left:0.000}");
        Assert.InRange(strands.Strands.Count, 0.95 * options.Density * 400, 1.05 * options.Density * 400);
        Assert.InRange(right / (double)left, 0.18, 0.32);
    }

    [Fact]
    public void Paths_follow_the_flow_with_the_set_jitter()
    {
        const int n = 256;
        var mask = new float[n * n];
        for (var y = 100; y < 156; y++)
        {
            for (var x = 30; x < 100; x++)
                mask[y * n + x] = 1;
        }
        var source = new BrowStrandSource { Side = 1, Mask = mask, AreaMm2 = 200 };
        // A flow that turns: the direction is the tangent of circles round (128, 300).
        static bool Circles(float x, float y, out float dx, out float dy)
        {
            float rx = x - 128, ry = y - 300;
            var r = MathF.Sqrt(rx * rx + ry * ry);
            (dx, dy) = (-ry / r, rx / r);
            return true;
        }
        var options = new BrowStrandOptions { AngleJitter = 0, Bend = 0, LengthMinMm = 5, LengthMaxMm = 5, RootFeatherDensity = 0 };
        var strands = BrowStrands.Render(n, 0.1f, [source], Circles, Fill(n * n, 1f), 3, options);
        Assert.NotEmpty(strands.Strands);
        foreach (var strand in strands.Strands)
        {
            // RK2 along circles keeps the radius to well under a texel over 50 px.
            float R(int k) => MathF.Sqrt((strand.PathX[k] - 128) * (strand.PathX[k] - 128) + (strand.PathY[k] - 300) * (strand.PathY[k] - 300));
            Assert.InRange(R(strand.PathX.Length - 1) - R(0), -0.05f, 0.05f);
            Assert.InRange(strand.LengthPx, 49.9f, 50.1f);
        }

        // With jitter, each strand's first step turns from the flow by at most the jitter.
        var withJitter = BrowStrands.Render(n, 0.1f, [source], Circles, Fill(n * n, 1f), 3,
            new BrowStrandOptions { AngleJitter = 8, Bend = 0, LengthMinMm = 5, LengthMaxMm = 5, RootFeatherDensity = 0 });
        var turns = withJitter.Strands.Select(s =>
        {
            Circles(s.PathX[0], s.PathY[0], out var fx, out var fy);
            float sx = s.PathX[1] - s.PathX[0], sy = s.PathY[1] - s.PathY[0];
            return MathF.Atan2(fx * sy - fy * sx, fx * sx + fy * sy) * 180 / MathF.PI;
        }).ToList();
        output.WriteLine($"first-step turns: {turns.Min():0.0} .. {turns.Max():0.0} deg");
        Assert.All(turns, t => Assert.InRange(t, -8.5f, 8.5f));
        Assert.True(turns.Max() - turns.Min() > 8, "the jitter doesn't spread");
    }

    [Fact]
    public void Options_reject_bad_values()
    {
        Assert.Throws<ArgumentException>(new BrowStrandOptions { Density = 0 }.Validate);
        Assert.Throws<ArgumentException>(new BrowStrandOptions { LengthMinMm = 9, LengthMaxMm = 8 }.Validate);
        Assert.Throws<ArgumentException>(new BrowStrandOptions { WidthMm = float.NaN }.Validate);
        Assert.Throws<ArgumentException>(new BrowStrandOptions { Supersample = 0 }.Validate);
        Assert.Throws<ArgumentException>(new BrowStrandOptions { HeightMin = 2, HeightMax = 1 }.Validate);
    }

    // --- one-texel hairs (the default regime) ---------------------------------------------------

    /// <summary>The texel size of the sample faces at 4096 (T4-1's median), where the default 0.08 mm hair is clamped to 1 px.</summary>
    private const float FaceTexelMm = 0.088f;

    /// <summary>The default hair (0.08 mm, so 1 px here), kept apart and straight so each can be measured.</summary>
    private static readonly BrowStrandOptions Thin = new()
    {
        Density = 0.5f,
        PoissonSpacing = 0.9f,
        AngleJitter = 0,
        Bend = 0,
        RootFeatherDensity = 0,
    };

    private static PlanarImage RenderThin(BrowStrandOptions options, float texelMmTold, int seed = 4)
    {
        var (source, allowed) = SparseTile(FaceTexelMm);
        var strands = BrowStrands.Render(Size, texelMmTold, [source], UniformFlow, allowed, seed, options);
        return BrowRemovalMeasures.Quantize(BrowStrands.Apply(FlatNormal(Size), NormalConvention.DirectX, strands, options.Strength, allowed));
    }

    /// <summary>
    /// The ways one-texel hairs miss the settings (empty when they match). Length as for wide hairs,
    /// with 5 px of slack for the tent filter and the gradient stencil at each end. Width: the peak of
    /// a hair one texel wide is smeared by the filters, so its width is read from the cross-section's
    /// area instead, which every normalized filter keeps. A round profile of width w and height
    /// h0 · w/2 (SPEC 9.4, h0 from the settings' middle) has area π · h0 · w² / 8 times the strength,
    /// so w = sqrt(8 · area / (π · strength · h0)). With h0 ~ U(0.8, 1) that is good to about ±6 %;
    /// the check allows 15 %, at 15 % and 30 % of the length from the root (taper included).
    /// </summary>
    private List<string> CheckThin(List<Measured> measured, BrowStrandOptions options)
    {
        var failures = new List<string>();
        if (measured.Count < 15)
            return [$"only {measured.Count} separate hairs to measure"];
        var lengths = measured.Select(m => m.LengthPx * FaceTexelMm).Order().ToList();
        var slack = 5 * FaceTexelMm;
        output.WriteLine($"1 px hairs: {measured.Count}; lengths mm min {lengths[0]:0.00} max {lengths[^1]:0.00} mean {lengths.Average():0.00}");
        if (lengths[0] < options.LengthMinMm - slack || lengths[^1] > options.LengthMaxMm + slack)
            failures.Add($"length: {lengths[0]:0.00}..{lengths[^1]:0.00} mm fall outside {options.LengthMinMm}..{options.LengthMaxMm} mm");
        if (Math.Abs(lengths.Average() - (options.LengthMinMm + options.LengthMaxMm) / 2) > 0.6)
            failures.Add($"length: mean {lengths.Average():0.00} mm");

        var w0 = Math.Max(options.WidthMm / FaceTexelMm, options.MinWidthPx);
        var h0 = (options.HeightMin + options.HeightMax) / 2;
        for (var k = 0; k < 2; k++)
        {
            var f = measured[0].Fractions[k];
            var expected = w0 * (1 - (1 - options.TipTaper) * f);
            var widths = measured.Select(m => MathF.Sqrt(8 * m.AreasPx2[k] / (MathF.PI * options.Strength * h0))).Order().ToList();
            var median = widths[widths.Count / 2];
            output.WriteLine($"1 px hairs: width at {f:0.00} of the length {median:0.000} px from the area, expected {expected:0.000} px");
            if (Math.Abs(median - expected) > 0.15 * expected)
                failures.Add($"width at {f:0.00}: {median:0.000} px, expected {expected:0.000} px");
        }
        return failures;
    }

    [Fact]
    public void One_texel_hairs_match_the_length_and_width_settings_and_wider_or_mis_scaled_hairs_fail()
    {
        var thin = MeasureStrands(RenderThin(Thin, FaceTexelMm), maxWidthPx: 6);
        Assert.Empty(CheckThin(thin, Thin));

        // Controls: hairs 1.5 px wide fail the width check; a texel size off by 1.4 fails the length.
        var wide = CheckThin(MeasureStrands(RenderThin(new BrowStrandOptions
        {
            Density = 0.5f, PoissonSpacing = 0.9f, AngleJitter = 0, Bend = 0, RootFeatherDensity = 0, MinWidthPx = 1.5f,
        }, FaceTexelMm), maxWidthPx: 9), Thin);
        output.WriteLine($"control (1.5 px): {string.Join("; ", wide)}");
        Assert.Contains(wide, f => f.StartsWith("width", StringComparison.Ordinal));
        var scaled = CheckThin(MeasureStrands(RenderThin(Thin, FaceTexelMm * 1.4f), maxWidthPx: 6), Thin);
        output.WriteLine($"control (texel 1.4x): {string.Join("; ", scaled)}");
        Assert.Contains(scaled, f => f.StartsWith("length", StringComparison.Ordinal));
    }

    /// <summary>
    /// Checker energy: the share of the slope energy at the (−1)^(x+y) frequency, from the 2 × 2
    /// checker filter s(x, y) − s(x+1, y) − s(x, y+1) + s(x+1, y+1) on both slope planes of the
    /// written map, over the texels where hairs tilt the normal.
    /// </summary>
    internal static double CheckerShare(PlanarImage map)
    {
        int n = map.Width;
        var (sx, sy) = ImageSlopes(map);
        double checker = 0, total = 0;
        for (var y = 0; y + 1 < n; y++)
        {
            for (var x = 0; x + 1 < n; x++)
            {
                int i = y * n + x;
                if (sx[i] == 0 && sy[i] == 0)
                    continue;
                foreach (var s in new[] { sx, sy })
                {
                    var c = s[i] - s[i + 1] - s[i + n] + s[i + n + 1];
                    checker += c * c;
                    total += 4 * s[i] * s[i];
                }
            }
        }
        return total <= 0 ? 0 : checker / total;
    }

    [Fact]
    public void The_tent_downsample_has_less_checker_energy_than_the_2x_box()
    {
        // Default one-texel hairs on the herringbone tile (diagonal hairs, both ways).
        var (_, source, edit) = BrowTile();
        const int n = 512;
        double Share(BrowStrandOptions options)
        {
            var strands = BrowStrands.Render(n, FaceTexelMm, [source], Herringbone, edit, 1, options);
            return CheckerShare(BrowRemovalMeasures.Quantize(BrowStrands.Apply(FlatNormal(n), NormalConvention.DirectX, strands, options.Strength, edit)));
        }
        var tent = Share(BrowStrandOptions.Default);
        var box = Share(new BrowStrandOptions { Supersample = 2, Downsample = BrowStrandOptions.Box });
        var box4 = Share(new BrowStrandOptions { Supersample = 4, Downsample = BrowStrandOptions.Box });
        output.WriteLine($"checker share: tent 4x {tent:0.0000}, box 2x (the first build) {box:0.0000}, box 4x {box4:0.0000}");
        Assert.True(tent < 0.7 * box, $"tent {tent:0.0000} vs box {box:0.0000}");
    }

    // --- the job ------------------------------------------------------------------------------

    private static JobFile GenerateJob(TempDir temp, string folder, int seed, params (string Name, JsonNode Value)[] parameters)
    {
        var (figure, uv, rules, diffuse) = BrowFlowTests.FaceFiles(temp);
        var normalPath = temp.File(Path.Combine("textures", "face_N.png"));
        if (!File.Exists(normalPath))
        {
            var random = new Random(5);
            var noise = new float[512 * 512];
            for (var i = 0; i < noise.Length; i++)
                noise[i] = (float)random.NextDouble();
            ImageIO.SavePng(NormalSlopes.Encode(NormalSlopes.FromHeight(Gaussian.Blur(noise, 512, 512, 1f), 512, 512, 1.5f)), normalPath);
        }
        var job = new JobFile { Type = BrowRemoveJob.TypeName, Output = temp.File(folder), Inputs = [figure, uv, diffuse, normalPath], Seed = seed };
        job.Parameters["rules"] = rules;
        job.Parameters["minAreaMm2"] = 5;
        job.Parameters["mode"] = "generate";
        job.Parameters["debug"] = true;
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value;
        return job;
    }

    private static string File1(JobResult result, string prefix) =>
        result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;

    [Fact]
    public void Job_generate_repeats_byte_for_byte_and_another_seed_differs()
    {
        using var temp = new TempDir();
        var first = JobRunner.Run(GenerateJob(temp, "a", 7), temp.Path);
        var second = JobRunner.Run(GenerateJob(temp, "b", 7), temp.Path);
        var other = JobRunner.Run(GenerateJob(temp, "c", 8), temp.Path);
        static List<string> Outputs(JobResult result) =>
            result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        var a = Outputs(first);
        var b = Outputs(second);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));

        var brows = File.ReadAllBytes(File1(first, "face_N_brows_"));
        Assert.NotEqual(brows, File.ReadAllBytes(File1(other, "face_N_brows_")));

        var report = JsonNode.Parse(File.ReadAllText(File1(first, "face_brow_remove_")))!;
        output.WriteLine(report["strands"]!.ToJsonString());
        Assert.Equal("generate", (string)report["mode"]!);
        Assert.Equal(7, (int)report["strands"]!["seed"]!);
        foreach (var brow in report["strands"]!["brows"]!.AsArray())
            Assert.True((int)brow!["drawn"]! > 0);
    }

    /// <summary>
    /// The maps of a small synthetic generate job (seed 7, debug) as the T4-4 build (commit 16643cf)
    /// wrote them, pinned by their decoded pixels: per map and channel, the sum of the integer texel
    /// values and the sum of their squares (8 or 16 bit). Not the file bytes: the PNG encoder is the
    /// system's (WIC), and another Windows build compresses the same pixels into other bytes (seen on
    /// CI: every file differed, every decoded map matched). Later items that add options must leave
    /// these pixels alone while their options are off. The report (JSON) is left out: it may gain fields.
    /// </summary>
    private static readonly Dictionary<string, (long Sum, long Squares)[]> T44Golden = new()
    {
        ["face_N_brows"] = [(33424080, 4281778082), (33424350, 4282195884), (66703330, 16972995042)],
        ["face_N_nobrow"] = [(33424098, 4281694666), (33424386, 4281847560), (66705167, 16973921637)],
        ["face_brow_L"] = [(137190, 34983450)],
        ["face_brow_R"] = [(137190, 34983450)],
        ["face_brow_alpha"] = [(412080, 105080400)],
        ["face_brow_donor-exclusion"] = [(1610070, 410567850)],
        ["face_brow_edit"] = [(412080, 105080400)],
        ["face_brow_strands"] = [(18525333, 751586437423)],
    };

    /// <summary>
    /// The tolerance: as if up to <see cref="GoldenTexels"/> texels per channel were 1 LSB off (a
    /// different float rounding somewhere). The strength × 1.1 mutant moves the blue channel of
    /// face_N_brows by 358 in the sum and 179 000 in the squares, far outside.
    /// </summary>
    private const int GoldenTexels = 16;

    private static (long Sum, long Squares)[] PixelSums(string path, out int max)
    {
        var loaded = ImageIO.Load(path);
        var top = loaded.BitDepth == 16 ? 65535 : 255;
        max = top;
        var result = new (long, long)[loaded.Image.Channels];
        for (var c = 0; c < result.Length; c++)
        {
            long sum = 0, squares = 0;
            foreach (var v in loaded.Image[c])
            {
                var q = (long)MathF.Round(v * top);
                sum += q;
                squares += q * q;
            }
            result[c] = (sum, squares);
        }
        return result;
    }

    [Fact]
    public void Job_generate_maps_are_pinned_to_the_T4_4_build()
    {
        using var temp = new TempDir();
        var result = JobRunner.Run(GenerateJob(temp, "out", 7), temp.Path);
        var maps = result.Files.Select(f => f.Path).Where(p => p.EndsWith(".png", StringComparison.Ordinal))
            .ToDictionary(p => Path.GetFileName(p)[..Path.GetFileName(p).LastIndexOf('_')], p => p);
        Assert.Equal(T44Golden.Keys.Order(StringComparer.Ordinal), maps.Keys.Order(StringComparer.Ordinal));
        var failures = new List<string>();
        foreach (var (name, path) in maps.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var actual = PixelSums(path, out var max);
            output.WriteLine($"        [\"{name}\"] = [{string.Join(", ", actual.Select(a => $"({a.Sum}, {a.Squares})"))}],");
            var expected = T44Golden[name];
            if (actual.Length != expected.Length)
            {
                failures.Add($"{name}: {actual.Length} channels, expected {expected.Length}");
                continue;
            }
            for (var c = 0; c < actual.Length; c++)
            {
                long dSum = Math.Abs(actual[c].Sum - expected[c].Sum), dSquares = Math.Abs(actual[c].Squares - expected[c].Squares);
                if (dSum > GoldenTexels || dSquares > GoldenTexels * (2L * max + 1))
                    failures.Add($"{name} channel {c}: sum off by {dSum}, squares by {dSquares}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [Fact]
    public void Job_generate_changes_normals_outside_the_written_edit_mask_under_half_a_degree()
    {
        using var temp = new TempDir();
        var result = JobRunner.Run(GenerateJob(temp, "out", 7), temp.Path);
        var input = ImageIO.Load(temp.File(Path.Combine("textures", "face_N.png"))).Image;
        var brows = ImageIO.Load(File1(result, "face_N_brows_")).Image;
        var cleaned = ImageIO.Load(File1(result, "face_N_nobrow_")).Image;
        // The edit mask the job writes: the fill's footprint, every texel it may change.
        var edit = ImageIO.Load(File1(result, "face_brow_edit_")).Image[0];

        var fromStrands = Angles(cleaned, brows);
        var fromInput = Angles(input, brows);
        double MaxOutside(float[] angles, float[] mask)
        {
            double worst = 0;
            for (var i = 0; i < mask.Length; i++)
            {
                if (!(mask[i] > 0.5f))
                    worst = Math.Max(worst, angles[i]);
            }
            return worst;
        }
        var inside = fromStrands.Where((_, i) => edit[i] > 0.5f).Max();
        var vsCleaned = MaxOutside(fromStrands, edit);
        var vsInput = MaxOutside(fromInput, edit);
        output.WriteLine($"inside the edit up to {inside:0.00} deg; outside it vs the cleaned map {vsCleaned:0.000} deg, vs the input {vsInput:0.000} deg");
        Assert.True(inside > 2, "the strands changed nothing in the brow");
        Assert.True(vsCleaned < 0.5, $"vs the cleaned map {vsCleaned:0.000} deg");
        Assert.True(vsInput < 0.5, $"vs the input {vsInput:0.000} deg");

        // Control: the mask before the fill's own growth (the brow grown by editDilatePx only, the
        // edit mask the job used to write) leaves the fill's band outside, and the check fails.
        var report = JsonNode.Parse(File.ReadAllText(File1(result, "face_brow_remove_")))!;
        var narrow = Morphology.Erode(edit, 512, 512, (float)(double)report["dilate"]!);
        var vsInputNarrow = MaxOutside(fromInput, narrow);
        output.WriteLine($"control: outside the edit shrunk by the fill's dilate, vs the input {vsInputNarrow:0.000} deg");
        Assert.True(vsInputNarrow > 0.5, "control: the narrower mask passed; the check couldn't fail");
    }

    [Theory]
    [InlineData("density", "-1")]
    [InlineData("lengthMinMm", "NaN")]
    [InlineData("strength", "11")]
    [InlineData("supersample", "9")]
    [InlineData("fidelity", "2")]
    public void Job_generate_rejects_bad_strand_and_flow_parameters_before_reading_inputs(string name, string value)
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("in"));
        var inputs = new[] { "a.dsf", "b.dsf", "c.png", "d.png" }.Select(f => temp.File(Path.Combine("in", f))).ToList();
        foreach (var file in inputs)
            File.WriteAllText(file, "");
        var job = new JobFile { Type = BrowRemoveJob.TypeName, Output = temp.File("out"), Inputs = inputs, Seed = 1 };
        job.Parameters["mode"] = "generate";
        job.Parameters[name] = JsonValue.Create(value);
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains(name, e.Message);
        Assert.StartsWith(BrowRemoveJob.TypeName, e.Message, StringComparison.Ordinal);
    }
}
