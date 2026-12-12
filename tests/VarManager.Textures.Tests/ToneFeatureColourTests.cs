using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;

namespace VarManager.Textures.Tests;

/// <summary>
/// T5-6: the feature colour step (<see cref="ToneFeatureColour"/>) on procedural maps: a torso with two brown
/// areolas and a mole on tanned skin, and a genitals tile with a red inner piece, a red opening and a brown
/// anus, each toned to a pale skin by scaling the colour the way the chroma transfer does.
/// </summary>
public class ToneFeatureColourTests : IDisposable
{
    private const int Size = 512;

    private static readonly Lab Tan = new(68, 18, 26), Pale = new(84, 9, 12.5);
    private static readonly Lab Brown = new(54, 25, 27), Red = new(52, 30, 22), DarkBrown = new(46, 20, 24);

    /// <summary>The nipples' places, as shares of the tile, close to where a G2F torso has them.</summary>
    private static readonly (double X, double Y)[] Centres = [(0.43, 0.45), (0.57, 0.45)];

    private const double Unit = 0.07 * Size, MoleX = 0.43 * Size + 0.62 * Unit, MoleY = 0.45 * Size;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static double Noise(int x, int y) => 0.8 * Math.Sin(x * 1.7 + y * 2.3) * Math.Cos(x * 0.9 - y * 1.1);

    private static PlanarImage Image(Func<double, double, Lab> colour)
    {
        var image = new PlanarImage(Size, Size, 3);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var c = colour(x + 0.5, y + 0.5);
                var (r, g, b) = ColorSpace.LabToSrgb(new Lab(c.L + Noise(x, y), c.A, c.B));
                var i = y * Size + x;
                image[0][i] = (float)Math.Clamp(r, 0, 1);
                image[1][i] = (float)Math.Clamp(g, 0, 1);
                image[2][i] = (float)Math.Clamp(b, 0, 1);
            }
        }
        return image;
    }

    private static double Distance(double x, double y, double cx, double cy) => Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));

    /// <summary>Two areolas of <paramref name="radius"/> (in units of half the nipple distance), shifted a little, and a mole next to the left one.</summary>
    private static PlanarImage Torso(Lab areola, double radius = 0.25, double shift = 0) => Image((x, y) =>
    {
        foreach (var (cx, cy) in Centres)
        {
            if (Distance(x, y, cx * Size + shift * Unit, cy * Size) < radius * Unit)
                return areola;
        }
        return Distance(x, y, MoleX, MoleY) < 2.5 ? new Lab(38, 14, 18) : Tan;
    });

    /// <summary>The inner piece, the opening and the anus on skin; a white background on the left and right edge strips.</summary>
    private static PlanarImage Genitals(bool painted = true) => Image((x, y) =>
    {
        if (x < 40 || x >= Size - 40)
            return new Lab(100, 0, 0);
        if (painted && Distance(x, y, 0.5 * Size, 0.6 * Size) < 0.9 * Unit)
            return Red;
        if (painted && Distance(x, y, 0.5 * Size, 0.85 * Size) < 0.2 * Unit)
            return Red;
        return painted && Distance(x, y, 0.5 * Size, 0.91 * Size) < 0.12 * Unit ? DarkBrown : Tan;
    });

    /// <summary>The tone match as the chroma transfer does it: L scaled round the skin, chroma halved.</summary>
    private static PlanarImage Toned(PlanarImage source, Lab from, Lab to)
    {
        var result = source.Clone();
        var k = Math.Sqrt(to.A * to.A + to.B * to.B) / Math.Sqrt(from.A * from.A + from.B * from.B);
        for (var i = 0; i < source.PixelCount; i++)
        {
            var x = ColorSpace.SrgbToLab(source[0][i], source[1][i], source[2][i]);
            if (x.L > 97)
                continue;
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(to.L + 0.7 * (x.L - from.L), k * x.A, k * x.B));
            result[0][i] = (float)Math.Clamp(r, 0, 1);
            result[1][i] = (float)Math.Clamp(g, 0, 1);
            result[2][i] = (float)Math.Clamp(b, 0, 1);
        }
        return result;
    }

    private static (double L, double C, double H) Mean(PlanarImage image, double cx, double cy, double radius)
    {
        double l = 0, a = 0, b = 0;
        var n = 0;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (Distance(x + 0.5, y + 0.5, cx, cy) > radius)
                    continue;
                var v = ColorSpace.SrgbToLab(image[0][y * Size + x], image[1][y * Size + x], image[2][y * Size + x]);
                l += v.L;
                a += v.A;
                b += v.B;
                n++;
            }
        }
        return (l / n, Math.Sqrt(a * a + b * b) / n, Math.Atan2(b, a) * 180 / Math.PI);
    }

    private static bool Same(PlanarImage a, PlanarImage b, int i) => a[0][i] == b[0][i] && a[1][i] == b[1][i] && a[2][i] == b[2][i];

    [Theory]
    [InlineData(0.25, 0)]
    [InlineData(0.14, 0)]
    [InlineData(0.42, 0)]
    [InlineData(0.25, 0.08)]
    public void Areolas_of_any_size_reach_the_target_and_the_skin_and_a_mole_next_to_them_stay(double radius, double shift)
    {
        var source = Torso(Brown, radius, shift);
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        var target = ToneFeatureStyle.NaturalStyle.Nipple;

        var results = ToneFeatureColour.ApplyNipples(source, output, Centres, target, 1);

        Assert.Equal(2, results.Count);
        var (l, c, h) = Mean(output, Centres[0].X * Size + shift * Unit, Centres[0].Y * Size, 0.7 * radius * Unit);
        var skin = Math.Sqrt(Pale.A * Pale.A + Pale.B * Pale.B);
        Assert.InRange(l, Pale.L - target.Darker - 5, Pale.L - target.Darker + 2);
        Assert.InRange(c, skin + target.MoreChroma - 2, skin + target.MoreChroma + 2);
        Assert.InRange(h, target.Hue - 3, target.Hue + 4);

        // Past 1.7 radii, every texel keeps the tone match's value exactly; so does the mole, when it is clear of the areola.
        for (var i = 0; i < source.PixelCount; i++)
        {
            double x = i % Size + 0.5, y = i / Size + 0.5;
            if (Centres.All(p => Distance(x, y, p.X * Size + shift * Unit, p.Y * Size) > (1.85 * radius + 2 * shift + 0.1) * Unit))
                Assert.True(Same(toned, output, i), $"texel {x}, {y} changed");
        }
    }

    [Fact]
    public void The_areolas_texture_survives()
    {
        var source = Torso(Brown);
        var output = Toned(source, Tan, Pale);
        ToneFeatureColour.ApplyNipples(source, output, Centres, ToneFeatureStyle.VibrantStyle.Nipple, 1);

        static double Spread(PlanarImage image)
        {
            var values = new List<double>();
            for (var y = -4; y <= 4; y++)
                for (var x = -4; x <= 4; x++)
                {
                    var i = ((int)(Centres[0].Y * Size) + y) * Size + (int)(Centres[0].X * Size) + x;
                    values.Add(ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]).L);
                }
            var mean = values.Average();
            return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
        }
        Assert.InRange(Spread(output) / Spread(source), 0.9, 1.1);
    }

    [Fact]
    public void A_vivid_set_is_not_overdriven()
    {
        var vivid = new Lab(56, 50, 20); // chroma 54, hue 22: past every target after the match too
        var source = Torso(vivid);
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        ToneFeatureColour.ApplyNipples(source, output, Centres, new ToneFeatureTarget(13, 8, 34), 1);

        var before = Mean(toned, Centres[0].X * Size, Centres[0].Y * Size, 0.15 * Unit);
        var after = Mean(output, Centres[0].X * Size, Centres[0].Y * Size, 0.15 * Unit);
        Assert.Equal(before.C, after.C, 0.5);
        Assert.InRange(after.H, 20, 35);
    }

    [Fact]
    public void Nothing_happens_without_a_clear_lightening_to_a_pale_skin()
    {
        Assert.Equal(1, ToneFeatureColour.Amount(Tan, Pale));
        Assert.Equal(0, ToneFeatureColour.Amount(Pale, Tan)); // toward a darker look
        Assert.Equal(0, ToneFeatureColour.Amount(new Lab(82, 9, 12), Pale)); // hardly lighter
        Assert.Equal(0, ToneFeatureColour.Amount(new Lab(40, 14, 18), new Lab(62, 16, 22))); // lighter, but not pale
        Assert.Equal(1, ToneFeatureColour.Amount(Pale, Tan, anySkin: true)); // the look's own colours fit any skin

        var source = Torso(Brown);
        var output = source.Clone();
        Assert.Empty(ToneFeatureColour.ApplyNipples(source, output, Centres, ToneFeatureStyle.NaturalStyle.Nipple, 0));
        Assert.All(Enumerable.Range(0, 3), c => Assert.Equal(source[c], output[c]));
    }

    private static Lab Mix(Lab a, Lab b, double t) => new(a.L + t * (b.L - a.L), a.A + t * (b.A - a.A), a.B + t * (b.B - a.B));

    private static PlanarImage Torso(Lab left, Lab right) => Image((x, y) =>
        Distance(x, y, Centres[0].X * Size, Centres[0].Y * Size) < 0.25 * Unit ? left
        : Distance(x, y, Centres[1].X * Size, Centres[1].Y * Size) < 0.25 * Unit ? right : Tan);

    /// <summary>The chroma the step adds at each nipple.</summary>
    private static double[] Added(PlanarImage source)
    {
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        ToneFeatureColour.ApplyNipples(source, output, Centres, ToneFeatureStyle.NaturalStyle.Nipple, 1);
        return [.. Centres.Select(c => Mean(output, c.X * Size, c.Y * Size, 0.15 * Unit).C - Mean(toned, c.X * Size, c.Y * Size, 0.15 * Unit).C)];
    }

    /// <summary>A faint areola gets part of the step: no contrast at which it switches on at once.</summary>
    [Fact]
    public void The_step_grows_steadily_with_the_areolas_contrast()
    {
        var added = Enumerable.Range(0, 26).Select(k => Added(Torso(Mix(Tan, Brown, 0.04 * k), Mix(Tan, Brown, 0.04 * k)))[0]).ToArray();
        Assert.Equal(0, added[1], 0.2);
        Assert.True(added[^1] > 10, $"{added[^1]}");
        for (var k = 1; k < added.Length; k++)
            Assert.True(Math.Abs(added[k] - added[k - 1]) < 4.5, string.Join(" ", added.Select(a => a.ToString("0.0"))));
    }

    [Fact]
    public void Two_sides_of_unlike_contrast_get_the_same_share()
    {
        var added = Added(Torso(Mix(Tan, Brown, 0.24), Mix(Tan, Brown, 0.40)));
        Assert.True(added[0] > 2 && added[1] > 2, $"{added[0]}, {added[1]}");
        Assert.Equal(added[0], added[1], 3.0);
    }

    /// <summary>A body set without nipples, with a soft shadow under each breast: darker, not redder, no round spot.</summary>
    [Fact]
    public void A_soft_shadow_without_redness_is_not_a_nipple()
    {
        var source = Image((x, y) =>
        {
            double depth = 0;
            foreach (var (cx, cy) in Centres)
            {
                // A crescent below the place, and the shade fading out from it.
                var d = Distance(x, y, cx * Size, cy * Size) / Unit;
                if (y > cy * Size)
                    depth = Math.Max(depth, 8 * Math.Exp(-Math.Pow((d - 0.35) / 0.12, 2)) * (y - cy * Size) / Math.Max(1, d * Unit));
            }
            return new Lab(Tan.L - depth, Tan.A, Tan.B);
        });
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        Assert.Empty(ToneFeatureColour.ApplyNipples(source, output, Centres, ToneFeatureStyle.VibrantStyle.Nipple, 1));
        Assert.All(Enumerable.Range(0, 3), c => Assert.Equal(toned[c], output[c]));
    }

    /// <summary>Very dark areolas are hardly redder than the skin: their round shape counts.</summary>
    [Fact]
    public void Very_dark_areolas_without_redness_are_still_found()
    {
        var k = 0.75;
        var added = Added(Torso(new Lab(Tan.L - 22, Tan.A * k, Tan.B * k), new Lab(Tan.L - 22, Tan.A * k, Tan.B * k)));
        Assert.All(added, a => Assert.True(a > 8, $"{a}"));
    }

    /// <summary>A brown anus that fades into the skin keeps its creases and its soft edge: no even disc.</summary>
    [Fact]
    public void A_brown_anus_is_coloured_in_proportion_to_its_darkness()
    {
        var plain = Genitals();
        var source = Image((x, y) =>
        {
            double r = Distance(x, y, 0.5 * Size, 0.905 * Size) / Unit, angle = Math.Atan2(y - 0.905 * Size, x - 0.5 * Size);
            if (r < 0.45)
                return new Lab(Tan.L - 32 * Math.Exp(-Math.Pow(r / 0.17, 2)) * (0.85 + 0.15 * Math.Cos(8 * angle)), Tan.A, Tan.B);
            var i = (int)y * Size + (int)x;
            var at = ColorSpace.SrgbToLab(plain[0][i], plain[1][i], plain[2][i]);
            return new Lab(at.L - Noise((int)x, (int)y), at.A, at.B);
        });
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        Assert.NotNull(ToneFeatureColour.ApplyMucosa(source, output, ToneFeatureColour.PlacesFrom(Centres, Size), ToneMasks.FlatBackground(source), Tan, Pale,
            ToneFeatureStyle.VibrantStyle.Mucosa, 1, out var weight));

        double At(double r) => Enumerable.Range(0, 24).Average(k => weight![
            (int)(0.905 * Size + r * Unit * Math.Sin(k * Math.PI / 12)) * Size + (int)(0.5 * Size + r * Unit * Math.Cos(k * Math.PI / 12))]);
        // No plateau of full weight, and half way out half the darkness has about half the weight.
        Assert.InRange(At(0), 0.5, 0.8);
        Assert.InRange(At(0.12), 0.25, 0.6);
        Assert.InRange(At(0.16), 0.1, 0.4);
        Assert.True(At(0.32) < 0.05, $"{At(0.32)}");
        Assert.True(Mean(output, 0.5 * Size, 0.905 * Size, 0.05 * Unit).L < Mean(output, 0.5 * Size, 0.905 * Size + 0.25 * Unit, 0.05 * Unit).L - 8, "the centre is no longer darker");
    }

    [Fact]
    public void Faint_mucosa_gets_part_of_the_step()
    {
        double Moved(double share)
        {
            var source = Image((x, y) => Distance(x, y, 0.5 * Size, 0.6 * Size) < 0.9 * Unit ? Mix(Tan, Red, share) : Tan);
            var toned = Toned(source, Tan, Pale);
            var output = toned.Clone();
            ToneFeatureColour.ApplyMucosa(source, output, ToneFeatureColour.PlacesFrom(Centres, Size), null, Tan, Pale, ToneFeatureStyle.NaturalStyle.Mucosa, 1, out _);
            return Mean(output, 0.5 * Size, 0.6 * Size, 0.5 * Unit).C - Mean(toned, 0.5 * Size, 0.6 * Size, 0.5 * Unit).C;
        }
        var moved = Enumerable.Range(0, 21).Select(k => Moved(0.05 * k)).ToArray();
        Assert.Equal(0, moved[1], 0.2);
        Assert.True(moved[^1] > 6);
        for (var k = 1; k < moved.Length; k++)
            Assert.True(Math.Abs(moved[k] - moved[k - 1]) < 3.5, string.Join(" ", moved.Select(a => a.ToString("0.0"))));
    }

    [Fact]
    public void A_torso_without_areolas_is_left_alone()
    {
        var source = Torso(Tan);
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        Assert.Empty(ToneFeatureColour.ApplyNipples(source, output, Centres, ToneFeatureStyle.NaturalStyle.Nipple, 1));
        Assert.All(Enumerable.Range(0, 3), c => Assert.Equal(toned[c], output[c]));
        Assert.Null(ToneFeatureColour.MeasureNipples(source, Centres));
    }

    [Fact]
    public void Mucosa_opening_and_anus_reach_the_target_and_the_skin_and_background_stay()
    {
        var source = Genitals();
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        var background = ToneMasks.FlatBackground(source);
        Assert.NotNull(background);
        var target = ToneFeatureStyle.NaturalStyle.Mucosa;

        var result = ToneFeatureColour.ApplyMucosa(source, output, ToneFeatureColour.PlacesFrom(Centres, Size), background, Tan, Pale, target, 1, out var weight);

        Assert.NotNull(result);
        Assert.NotNull(weight);
        var skin = Math.Sqrt(Pale.A * Pale.A + Pale.B * Pale.B);
        // The brown anus, hardly redder than the skin, gets less than the red parts: its weight is capped.
        foreach (var (y, r, least) in new[] { (0.6, 0.7, 9), (0.85, 0.1, 9), (0.91, 0.05, 7) })
        {
            var (l, c, h) = Mean(output, 0.5 * Size, y * Size, r * Unit);
            Assert.InRange(c, skin + least, skin + target.MoreChroma + 5);
            Assert.InRange(h, 12, 33);
            Assert.InRange(l, 52, 72);
        }
        for (var i = 0; i < source.PixelCount; i++)
        {
            double x = i % Size + 0.5, y = i / Size + 0.5;
            var near = Distance(x, y, 0.5 * Size, 0.6 * Size) < 1.1 * Unit || Distance(x, y, 0.5 * Size, 0.85 * Size) < 0.45 * Unit || Distance(x, y, 0.5 * Size, 0.91 * Size) < 0.35 * Unit;
            if (!near || background![i] > 0.5f)
                Assert.True(Same(toned, output, i), $"texel {x}, {y} changed");
        }
    }

    /// <summary>Seen on real sets: the skin round the opening is often ruddier than the body's, and has specks.</summary>
    [Fact]
    public void Ruddy_skin_and_specks_round_the_opening_are_not_coloured()
    {
        var plain = Genitals();
        var source = Image((x, y) =>
        {
            var i = (int)y * Size + (int)x;
            var at = ColorSpace.SrgbToLab(plain[0][i], plain[1][i], plain[2][i]);
            if (y < 0.765 * Size || at.L > 97 || Math.Abs(at.A - Tan.A) > 1.5)
                return new Lab(at.L - Noise((int)x, (int)y), at.A, at.B);
            return Distance(x, y, 0.5 * Size + 0.33 * Unit, 0.875 * Size) < 1.8 ? Red : new Lab(65, 24, 22);
        });
        var toned = Toned(source, Tan, Pale);
        var output = toned.Clone();
        var result = ToneFeatureColour.ApplyMucosa(source, output, ToneFeatureColour.PlacesFrom(Centres, Size), ToneMasks.FlatBackground(source), Tan, Pale,
            ToneFeatureStyle.VibrantStyle.Mucosa, 1, out _);

        Assert.NotNull(result);
        Assert.True(Mean(output, 0.5 * Size, 0.85 * Size, 0.1 * Unit).C > Mean(toned, 0.5 * Size, 0.85 * Size, 0.1 * Unit).C + 8);
        foreach (var (x, y) in new[] { (0.5 * Size + 0.33 * Unit, 0.875 * Size), (0.5 * Size - 0.36 * Unit, 0.91 * Size), (0.5 * Size - 0.45 * Unit, 0.85 * Size), (0.5 * Size + 0.3 * Unit, 0.94 * Size) })
            Assert.Equal(Mean(toned, x, y, 0.05 * Unit).C, Mean(output, x, y, 0.05 * Unit).C, 1.0);
    }

    [Fact]
    public void A_genitals_tile_without_mucosa_is_left_alone()
    {
        var source = Genitals(painted: false);
        var output = Toned(source, Tan, Pale);
        var places = ToneFeatureColour.PlacesFrom(Centres, Size);
        Assert.Null(ToneFeatureColour.ApplyMucosa(source, output, places, ToneMasks.FlatBackground(source), Tan, Pale, ToneFeatureStyle.NaturalStyle.Mucosa, 1, out var weight));
        Assert.Null(weight);
        Assert.Null(ToneFeatureColour.MeasureMucosa(source, places, null, Tan));
    }

    [Fact]
    public void A_looks_own_colours_are_measured_relative_to_its_skin()
    {
        var nipple = ToneFeatureColour.MeasureNipples(Torso(Brown), Centres)!;
        Assert.Equal(Tan.L - Brown.L, nipple.Darker, 1.5);
        Assert.Equal(Math.Atan2(Brown.B, Brown.A) * 180 / Math.PI, nipple.Hue, 2.0);

        var mucosa = ToneFeatureColour.MeasureMucosa(Genitals(), ToneFeatureColour.PlacesFrom(Centres, Size), null, Tan);
        Assert.NotNull(mucosa);
        Assert.Equal(Tan.L - Red.L, mucosa.Darker, 1.5);
    }

    [Fact]
    public void The_mucosa_is_padded_into_the_flat_background_next_to_it_only()
    {
        const int n = 64;
        var image = new PlanarImage(n, n, 3);
        var background = new float[n * n];
        var weight = new float[n * n];
        for (var i = 0; i < n * n; i++)
        {
            var x = i % n;
            background[i] = x < 32 ? 1f : 0f;
            weight[i] = x >= 32 && i / n < 20 ? 1f : 0f;
            for (var c = 0; c < 3; c++)
                image[c][i] = x < 32 ? 1f : 0.4f;
        }
        ToneFeatureColour.PadMucosa(image, weight, background);

        Assert.Equal(0.4f, image[0][10 * n + 31]); // next to mucosa
        Assert.Equal(1f, image[0][10 * n + 20]); // beyond the padding
        Assert.Equal(1f, image[0][50 * n + 31]); // next to ordinary skin
    }

    [Fact]
    public void The_nipples_places_are_the_two_parts_of_the_region_mask()
    {
        const int n = 100;
        var mask = new float[n * n];
        for (var i = 0; i < mask.Length; i++)
        {
            if (Distance(i % n + 0.5, i / n + 0.5, 40, 45) < 4 || Distance(i % n + 0.5, i / n + 0.5, 60, 45) < 4)
                mask[i] = 1;
        }
        var centres = ToneFeatureColour.NippleCentres(mask, n);
        Assert.NotNull(centres);
        Assert.Equal(0.40, centres[0].X, 3);
        Assert.Equal(0.60, centres[1].X, 3);
        Assert.Equal(0.45, centres[0].Y, 3);
        Assert.Null(ToneFeatureColour.NippleCentres(new float[n * n], n));
    }

    [Fact]
    public void The_job_refuses_values_and_uses_it_cannot_honour_and_skin_writes_the_same_bytes_as_none()
    {
        var (inputs, _) = ToneMatchTests.WriteSets(_temp.File("sets"));
        JobResult Run(string folder, string? colour, string? direction = null)
        {
            var job = new JobFile { Type = ToneMatchJob.TypeName, Output = _temp.File(folder), Inputs = [.. inputs], Seed = 42 };
            job.Parameters["tiles"] = "torso,limbs,genitals";
            job.Parameters["withoutUvSet"] = true;
            if (colour is not null)
                job.Parameters["featureColour"] = colour;
            if (direction is not null)
                job.Parameters["direction"] = direction;
            return JobRunner.Run(job, _temp.Path);
        }
        Assert.Equal(ToneMatchTests.Hashes(Run("none", null)), ToneMatchTests.Hashes(Run("skin", "skin")));
        Assert.Contains("featureColour is skin, natural, vibrant, look", Assert.Throws<JobException>(() => Run("bad", "purple")).Message);
        Assert.Contains("needs the UV set", Assert.Throws<JobException>(() => Run("uv", "natural")).Message);
        Assert.Contains("direction face", Assert.Throws<JobException>(() => Run("face", "natural", "face")).Message);
    }
}
