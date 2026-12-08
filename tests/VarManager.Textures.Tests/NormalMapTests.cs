using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

public class NormalMapTests(ITestOutputHelper output)
{
    /// <summary>A Gaussian bump of the given amplitude (height units) and σ at (cx, cy), plus optional seeded noise.</summary>
    internal static float[] BumpHeight(int w, int h, float cx, float cy, float sigma, float amplitude, float noise = 0f, int seed = 1)
    {
        var random = new Random(seed);
        var plane = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var d2 = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                plane[y * w + x] = amplitude * MathF.Exp(-d2 / (2 * sigma * sigma)) + noise * (float)random.NextDouble();
            }
        }
        return plane;
    }

    /// <summary>An 8-bit normal map (values k/255) from a height plane.</summary>
    private static PlanarImage Quantized(PlanarImage rgb)
    {
        var copy = rgb.Clone();
        foreach (var plane in copy.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return copy;
    }

    private static PlanarImage RandomRgb(int w, int h, int channels, int seed)
    {
        var random = new Random(seed);
        var image = new PlanarImage(w, h, channels);
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = random.Next(256) / 255f;
        }
        return image;
    }

    [Theory]
    [InlineData(3, NormalConvention.OpenGL)]
    [InlineData(4, NormalConvention.OpenGL)]
    [InlineData(3, NormalConvention.DirectX)]
    [InlineData(4, NormalConvention.DirectX)]
    public void Untouched_8_bit_map_round_trips_bit_identical(int channels, NormalConvention convention)
    {
        // Random bytes include gutter black, nz < 0 and far-from-unit vectors: the worst case.
        var random = RandomRgb(97, 61, channels, 3);
        var fromHeight = Quantized(NormalSlopes.Encode(NormalSlopes.FromHeight(BumpHeight(97, 61, 40, 30, 8, 20, 0.5f), 97, 61, 1f), convention,
            channels == 4 ? random[3] : null));
        foreach (var source in new[] { random, fromHeight })
        {
            var bytes = ImageIO.EncodePng(source);
            using var dir = new TempDir();
            File.WriteAllBytes(dir.File("n.png"), bytes);
            var loaded = ImageIO.Load(dir.File("n.png")).Image;

            var map = NormalMap.Decode(loaded, convention);
            var encoded = map.Encode(map.Slopes());

            Assert.Equal(bytes, ImageIO.EncodePng(encoded));
        }
    }

    [Fact]
    public void Untouched_16_bit_map_round_trips_bit_identical()
    {
        var source = NormalSlopes.Encode(NormalSlopes.FromHeight(BumpHeight(64, 64, 30, 30, 6, 10, 0.2f), 64, 64, 1f));
        var bytes = ImageIO.EncodePng(source, 16);
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("n.png"), bytes);
        var loaded = ImageIO.Load(dir.File("n.png"));
        Assert.Equal(16, loaded.BitDepth);
        var map = NormalMap.Decode(loaded.Image);
        Assert.Equal(bytes, ImageIO.EncodePng(map.Encode(map.Slopes()), 16));
    }

    [Fact]
    public void Only_edited_texels_change_and_they_come_out_unit_length()
    {
        const int w = 64, h = 48;
        var source = RandomRgb(w, h, 3, 5);
        var map = NormalMap.Decode(source, NormalConvention.OpenGL);
        var slopes = map.Slopes();
        for (var y = 10; y < 20; y++)
        {
            for (var x = 10; x < 30; x++)
            {
                slopes.Set(0, x, y, 0.3f);
                slopes.Set(1, x, y, -0.2f);
            }
        }
        var encoded = map.Encode(slopes);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var edited = y is >= 10 and < 20 && x is >= 10 and < 30;
                if (!edited)
                {
                    for (var c = 0; c < 3; c++)
                        Assert.Equal(source.Get(c, x, y), encoded.Get(c, x, y));
                    continue;
                }
                var nx = 2 * encoded.Get(0, x, y) - 1;
                var ny = 2 * encoded.Get(1, x, y) - 1;
                var nz = 2 * encoded.Get(2, x, y) - 1;
                Assert.Equal(1f, MathF.Sqrt(nx * nx + ny * ny + nz * nz), 1e-5f);
                Assert.Equal(0.3f, -nx / nz, 1e-5f);
                Assert.Equal(-0.2f, -ny / nz, 1e-5f);
            }
        }
    }

    [Fact]
    public void Edit_mask_keeps_source_texels_outside_it_even_when_slopes_drift()
    {
        const int w = 40, h = 40;
        var source = RandomRgb(w, h, 4, 6);
        var map = NormalMap.Decode(source);
        var slopes = map.Slopes();
        for (var i = 0; i < slopes[0].Length; i++)
            slopes[0][i] += 1e-6f; // e.g. float noise from split and recombine
        var mask = new float[w * h];
        mask[5 * w + 5] = 1f;
        var encoded = map.Encode(slopes, mask);
        for (var i = 0; i < mask.Length; i++)
        {
            if (i == 5 * w + 5)
                continue;
            for (var c = 0; c < 4; c++)
                Assert.Equal(source[c][i], encoded[c][i]);
        }
        Assert.Equal(source[3][5 * w + 5], encoded[3][5 * w + 5]); // alpha always from the source
    }

    [Fact]
    public void VaM_normal_maps_default_to_green_down_everywhere()
    {
        // SPEC O5: real VaM skins are integrable only with green = -V.
        Assert.Equal(NormalConvention.DirectX, NormalDefaults.VaM);
        Assert.Equal("directx", NormalDefaults.VaMName);

        // A surface that rises toward the top of the image (+v) tilts its normals toward -v, down
        // the image: with green = -V the green channel is above 0.5, and the plain Decode/Encode
        // defaults must agree with that.
        var slopes = new PlanarImage(4, 4, 2);
        Array.Fill(slopes[1], 0.5f); // q = dh/dv > 0
        var encoded = NormalSlopes.Encode(slopes);
        Assert.All(encoded[1], g => Assert.True(g > 0.5f, $"green {g}"));
        Assert.Equal(encoded[1], NormalSlopes.Encode(slopes, NormalConvention.DirectX)[1]);
        Assert.Equal(0.5f, NormalSlopes.Decode(encoded)[1][0], 3);
        Assert.Equal(0.5f, NormalMap.Decode(encoded).Slopes()[1][0], 3);
        Assert.Equal(NormalConvention.DirectX, new VarManager.Textures.Fill.FillMap(VarManager.Textures.Fill.FillMapKind.Normal, encoded).Convention);
    }

    [Fact]
    public void Decode_follows_the_spec_formulas_and_clamps_nz()
    {
        var rgb = new PlanarImage(2, 1, 3);
        // Texel 0: n = (0.2, -0.4, 0.6) (not unit length; slopes are ratios). Texel 1: gutter black.
        rgb.Set(0, 0, 0, 0.6f);
        rgb.Set(1, 0, 0, 0.3f);
        rgb.Set(2, 0, 0, 0.8f);
        var slopes = NormalSlopes.Decode(rgb, NormalConvention.OpenGL);
        Assert.Equal(-0.2f / 0.6f, slopes.Get(0, 0, 0), 1e-6f);
        Assert.Equal(0.4f / 0.6f, slopes.Get(1, 0, 0), 1e-6f);
        Assert.Equal(1f / NormalSlopes.MinNz, slopes.Get(0, 1, 0), 1e-4f);
        Assert.Equal(1f / NormalSlopes.MinNz, slopes.Get(1, 1, 0), 1e-4f);

        var dx = NormalSlopes.Decode(rgb, NormalConvention.DirectX);
        Assert.Equal(slopes.Get(0, 0, 0), dx.Get(0, 0, 0));
        Assert.Equal(-slopes.Get(1, 0, 0), dx.Get(1, 0, 0));
    }

    [Fact]
    public void DirectX_map_is_the_OpenGL_map_with_green_flipped()
    {
        var slopes = NormalSlopes.FromHeight(BumpHeight(50, 50, 25, 25, 6, 10), 50, 50, 1f);
        var gl = NormalSlopes.Encode(slopes, NormalConvention.OpenGL);
        var dx = NormalSlopes.Encode(slopes, NormalConvention.DirectX);
        for (var i = 0; i < gl[1].Length; i++)
        {
            Assert.Equal(gl[0][i], dx[0][i]);
            Assert.Equal(1f - gl[1][i], dx[1][i], 1e-6f);
            Assert.Equal(gl[2][i], dx[2][i]);
        }
        Assert.Equal(NormalSlopes.Decode(gl, NormalConvention.OpenGL)[1], NormalSlopes.Decode(dx, NormalConvention.DirectX)[1], new FloatTolerance(1e-5f));
    }

    [Fact]
    public void A_bump_tilts_its_normals_outward_in_the_OpenGL_convention()
    {
        // Right of the bump the normal points +x (red > 0.5); above it (+v, smaller row) it points +v (green > 0.5).
        var rgb = NormalSlopes.Encode(NormalSlopes.FromHeight(BumpHeight(60, 60, 30, 30, 6, 10), 60, 60, 1f), NormalConvention.OpenGL);
        Assert.True(rgb.Get(0, 36, 30) > 0.6f);
        Assert.True(rgb.Get(0, 24, 30) < 0.4f);
        Assert.True(rgb.Get(1, 30, 24) > 0.6f);
        Assert.True(rgb.Get(1, 30, 36) < 0.4f);
        Assert.Equal(1f, rgb.Get(2, 30, 30), 1e-6f); // flat on top
    }

    [Fact]
    public void Renormalize_gives_unit_vectors_in_the_same_direction()
    {
        var source = RandomRgb(30, 20, 3, 9);
        for (var i = 0; i < source[2].Length; i++)
            source[2][i] = 0.6f + 0.4f * source[2][i]; // keep nz > 0 so no clamping
        var unit = NormalSlopes.Renormalize(source);
        var before = NormalSlopes.Decode(source);
        var after = NormalSlopes.Decode(unit);
        for (var i = 0; i < unit[0].Length; i++)
        {
            float x = 2 * unit[0][i] - 1, y = 2 * unit[1][i] - 1, z = 2 * unit[2][i] - 1;
            Assert.Equal(1f, MathF.Sqrt(x * x + y * y + z * z), 1e-5f);
            Assert.True(NormalSlopes.AngleDegrees(before[0][i], before[1][i], after[0][i], after[1][i]) < 1e-3);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Split_into_base_and_detail_then_recombine_stays_under_half_a_degree(bool masked)
    {
        const int w = 256, h = 256;
        var height = BumpHeight(w, h, 100, 140, 30, 60, noise: 1.5f, seed: 4); // shape plus pore-like noise
        var add = BumpHeight(w, h, 190, 60, 3, 4); // a small mole
        for (var i = 0; i < height.Length; i++)
            height[i] += add[i];
        var source = Quantized(NormalSlopes.Encode(NormalSlopes.FromHeight(height, w, h, 1f)));
        float[]? weight = null;
        if (masked)
        {
            weight = new float[w * h];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                    weight[y * w + x] = x is > 20 and < 120 || y > 150 ? 1f : 0f; // two islands touching, rest gutter
            }
        }
        var map = NormalMap.Decode(source);
        var slopes = map.Slopes();
        var layers = NormalSlopes.Split(slopes, weight, NormalSlopes.ShapeSigma(w * 16)); // σ_shape of a 4096 tile
        var detailEnergy = layers.Detail[0].Select(MathF.Abs).Average();
        Assert.True(detailEnergy > 0.05f, $"detail holds the noise ({detailEnergy})");
        var recombined = FrequencySeparation.Recombine(layers);

        var floatError = NormalSlopes.AngleDegrees(slopes, recombined).Max();
        // In 8-bit: re-encode only the texels whose slopes moved by float error, as an edit would.
        var encoded = map.Encode(recombined);
        var reloaded = NormalSlopes.Decode(Quantized(encoded));
        var byteError = NormalSlopes.AngleDegrees(slopes, reloaded).Max();
        output.WriteLine($"max angle error: float {floatError:0.000000} deg, after 8-bit encode {byteError:0.000} deg");
        Assert.True(floatError < 0.5, $"float {floatError}");
        Assert.True(byteError < 0.5, $"8-bit {byteError}");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1.5f)]
    public void Curvature_with_a_weight_ignores_black_gutter_at_island_edges(float sigma)
    {
        const int w = 128, h = 96;
        var source = Quantized(NormalSlopes.Encode(NormalSlopes.FromHeight(BumpHeight(w, h, 64f, 48f, 5f, 10f), w, h, 1f)));
        var weight = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var inside = x >= 16 && x < 112;
                weight[y * w + x] = inside ? 1f : 0f;
                if (!inside)
                    for (var c = 0; c < 3; c++)
                        source[c][y * w + x] = 0f; // black gutter: decodes to steep slopes
            }

        var kappa = NormalSlopes.Curvature(NormalSlopes.Decode(source), sigma, weight);

        var mole = MathF.Abs(kappa[48 * w + 64]);
        for (var y = 0; y < h; y++)
            foreach (var x in new[] { 14, 15, 16, 17, 110, 111, 112, 113 })
                Assert.True(MathF.Abs(kappa[y * w + x]) < 0.25f * mole, $"edge κ {kappa[y * w + x]} at ({x}, {y}) vs mole {mole}");
    }

    [Theory]
    [InlineData(70f, 40f, 10f, -1)] // dome: negative curvature
    [InlineData(30f, 60f, -10f, 1)] // pit: positive curvature
    public void Curvature_of_a_dome_is_a_single_blob_at_the_right_place(float cx, float cy, float amplitude, int sign)
    {
        const int w = 128, h = 96;
        const float sigma = 5f;
        var source = Quantized(NormalSlopes.Encode(NormalSlopes.FromHeight(BumpHeight(w, h, cx, cy, sigma, amplitude), w, h, 1f)));
        var kappa = NormalSlopes.Curvature(NormalSlopes.Decode(source));

        var peak = kappa.Select(MathF.Abs).Max();
        var blob = kappa.Select(k => MathF.Abs(k) > 0.5f * peak ? 1f : 0f).ToArray();
        var components = Morphology.Label(blob, w, h);
        Assert.Equal(1, components.Count);

        double sx = 0, sy = 0, n = 0;
        for (var i = 0; i < blob.Length; i++)
        {
            if (blob[i] == 0f)
                continue;
            Assert.Equal(sign, Math.Sign(kappa[i]));
            sx += i % w;
            sy += i / w;
            n++;
        }
        output.WriteLine($"blob of {n} texels at ({sx / n:0.00}, {sy / n:0.00}), peak {peak:0.000}");
        Assert.Equal(cx, sx / n, 0.5);
        Assert.Equal(cy, sy / n, 0.5);
        // Laplacian of the bump at its centre: −2A/σ².
        Assert.Equal(-2 * amplitude / (sigma * sigma), kappa[(int)cy * w + (int)cx], 0.1 * Math.Abs(2 * amplitude / (sigma * sigma)));
    }

    [Fact]
    public void Smoothed_curvature_finds_a_mole_under_pore_noise()
    {
        const int w = 128, h = 128;
        var height = BumpHeight(w, h, 80, 50, 4, 6, noise: 0.6f, seed: 12);
        var source = Quantized(NormalSlopes.Encode(NormalSlopes.FromHeight(height, w, h, 1f)));
        var kappa = NormalSlopes.Curvature(NormalSlopes.Decode(source), sigma: 2f);
        var min = 0;
        for (var i = 1; i < kappa.Length; i++)
        {
            if (kappa[i] < kappa[min])
                min = i;
        }
        Assert.InRange(min % w, 78, 82);
        Assert.InRange(min / w, 48, 52);
    }

    [Fact]
    public void Rotation_by_90_degrees_turns_a_u_ramp_into_a_v_ramp()
    {
        const int w = 20, h = 20;
        var ramp = new float[w * h];
        for (var i = 0; i < ramp.Length; i++)
            ramp[i] = (i % w) * 0.1f; // h rises along +u
        var rampV = new float[w * h];
        for (var i = 0; i < rampV.Length; i++)
            rampV[i] = (h - 1 - i / w) * 0.1f; // h rises along +v (up the image)
        var rotated = NormalSlopes.Rotate(NormalSlopes.FromHeight(ramp, w, h, 1f), MathF.PI / 2);
        var expected = NormalSlopes.FromHeight(rampV, w, h, 1f);
        Assert.Equal(expected[0], rotated[0], new FloatTolerance(1e-6f));
        Assert.Equal(expected[1], rotated[1], new FloatTolerance(1e-6f));
    }

    [Fact]
    public void Rotated_detail_matches_the_slopes_of_the_rotated_surface()
    {
        // An elongated bump, turned by 30 degrees counterclockwise in the image. Its slopes, measured from
        // its height, equal the unturned bump's slopes (at the matching point) rotated by 30 degrees.
        const int w = 96, h = 96;
        const float cx = 48, cy = 48, a = 12, b = 4, phi = MathF.PI / 6;
        var (sin, cos) = MathF.SinCos(phi);
        float Bump(float u, float v) => 10f * MathF.Exp(-(u * u / (2 * a * a) + v * v / (2 * b * b)));

        var turned = new float[w * h];
        var unturnedSlopes = new PlanarImage(w, h, 2);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                // (u, v) relative to the centre, v up; the inverse rotation finds the matching point.
                float u = x - cx, v = cy - y;
                float u0 = cos * u + sin * v, v0 = -sin * u + cos * v;
                turned[y * w + x] = Bump(u0, v0);
                var hv = Bump(u0, v0);
                unturnedSlopes.Set(0, x, y, -hv * u0 / (a * a)); // analytic ∂h/∂u at the matching point
                unturnedSlopes.Set(1, x, y, -hv * v0 / (b * b));
            }
        }
        var measured = NormalSlopes.FromHeight(turned, w, h, 1f);
        var rotated = NormalSlopes.Rotate(unturnedSlopes, phi);
        var error = NormalSlopes.AngleDegrees(measured, rotated);
        var interior = Enumerable.Range(0, w * h).Where(i => i % w is > 2 and < w - 3 && i / w is > 2 and < h - 3);
        var maxError = interior.Max(i => error[i]);
        output.WriteLine($"max angle error {maxError:0.000} deg");
        Assert.True(maxError < 1.5, $"{maxError}"); // central differences on a 4 px wide ridge

        var wrong = NormalSlopes.AngleDegrees(measured, NormalSlopes.Rotate(unturnedSlopes, -phi));
        Assert.True(interior.Max(i => wrong[i]) > 10, "the opposite rotation must not match");
    }

    [Fact]
    public void Rotate_forward_then_back_is_the_identity_and_per_texel_angles_work()
    {
        var slopes = PlanarImage.FromPlanes(16, 8, GaussianTests.RandomPlane(16, 8, 1), GaussianTests.RandomPlane(16, 8, 2));
        var back = NormalSlopes.Rotate(NormalSlopes.Rotate(slopes, 0.7f), -0.7f);
        Assert.Equal(slopes[0], back[0], new FloatTolerance(1e-6f));
        Assert.Equal(slopes[1], back[1], new FloatTolerance(1e-6f));

        var angles = Enumerable.Range(0, 128).Select(i => i * 0.05f).ToArray();
        var perTexel = NormalSlopes.Rotate(slopes, angles);
        for (var i = 0; i < 128; i += 17)
        {
            var one = NormalSlopes.Rotate(PlanarImage.FromPlanes(1, 1, [slopes[0][i]], [slopes[1][i]]), angles[i]);
            Assert.Equal(one[0][0], perTexel[0][i]);
            Assert.Equal(one[1][0], perTexel[1][i]);
        }
    }

    [Fact]
    public void Shape_sigma_scales_with_the_tile()
    {
        Assert.Equal(40f, NormalSlopes.ShapeSigma(4096));
        Assert.Equal(20f, NormalSlopes.ShapeSigma(2048));
    }

    private sealed class FloatTolerance(float tolerance) : IEqualityComparer<float>
    {
        public bool Equals(float x, float y) => MathF.Abs(x - y) <= tolerance;

        public int GetHashCode(float obj) => 0;
    }
}
