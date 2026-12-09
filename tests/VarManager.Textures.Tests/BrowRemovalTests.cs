using VarManager.Textures.Brows;
using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-2 brow removal (docs/phase2/SPEC.md 9.2) on a procedural brow: skin micro-relief everywhere,
/// a brow ridge (a smooth bump the brow sits on) and raised strands in an elliptical brow. The
/// acceptance numbers come from <see cref="BrowRemovalMeasures"/>, which re-measures the written
/// maps from scratch; each measure also gets a control that has to fail it.
/// </summary>
public class BrowRemovalTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowRemovalTests>>
{
    /// <summary>The relit relief inside the brow, over the skin's round it: at most this after removal.</summary>
    public const double MaxReliefRatioAfter = 1.3;

    /// <summary>What the unedited map must exceed for the relief check to count as able to fail.</summary>
    public const double MinReliefRatioBefore = 1.6;

    internal sealed class Fixture
    {
        public required int Size { get; init; }
        public required PlanarImage Normal { get; init; }
        public required PlanarImage Diffuse { get; init; }
        public required float[] BrowMask { get; init; }
        public required float[] Ridge { get; init; }
    }

    /// <summary>
    /// A 1024 px "face": skin height noise (pores), a brow ridge along a gentle arc and, inside an
    /// elliptical brow, raised herringbone strands 1–1.5 px wide that reach a little past the painted
    /// brow. The diffuse is skin with dark strands and a darker brow base.
    /// </summary>
    internal static Fixture Create(int size = 1024, int seed = 7)
    {
        var n = size * size;
        var s = size / 1024f;
        var random = new Random(seed);
        float cx = 512 * s, cy = 470 * s, ax = 180 * s, ay = 30 * s;
        float ArcY(float x) => cy - 0.0006f / s * (x - cx) * (x - cx);

        // Skin: white noise blurred to pore size.
        var noise = new float[n];
        for (var i = 0; i < n; i++)
            noise[i] = (float)(random.NextDouble() - 0.5);
        var skin = Gaussian.Blur(noise, size, size, 1.2f * s);

        // The ridge: a Gaussian across the arc, σ 16 px, fading out along it.
        var ridge = new float[n];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var d = y - (ArcY(x) + 6 * s);
                var along = (x - cx) / (260 * s);
                ridge[y * size + x] = 7f * s * MathF.Exp(-d * d / (2 * 16 * 16 * s * s)) * MathF.Exp(-along * along);
            }
        }

        // The brow: an ellipse along the arc.
        var brow = new float[n];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                float dx = (x - cx) / ax, dy = (y - ArcY(x)) / ay;
                if (dx * dx + dy * dy <= 1)
                    brow[y * size + x] = 1f;
            }
        }

        // Strands: rooted in the brow, herringbone (below the arc up and out, above down and out),
        // 10–24 px long; they may run up to 3 px past the brow's edge.
        var strands = new float[n];
        var reach = Morphology.Dilate(brow, size, size, 3 * s);
        for (var k = 0; k < (int)(1400 * s * s); k++)
        {
            float rx, ry;
            do
            {
                rx = cx + ax * (2 * (float)random.NextDouble() - 1);
                ry = ArcY(rx) + ay * (2 * (float)random.NextDouble() - 1);
            }
            while (brow[(int)ry * size + (int)rx] == 0);
            var outward = rx >= cx ? 1f : -1f;
            var below = ry > ArcY(rx);
            var angle = (below ? -25f : 20f) + 10f * ((float)random.NextDouble() - 0.5f);
            var rad = angle * MathF.PI / 180f;
            float dx = outward * MathF.Cos(rad), dy = MathF.Sin(rad);
            var length = (10f + 14f * (float)random.NextDouble()) * s;
            var width = (0.5f + 0.25f * (float)random.NextDouble()) * Math.Max(1f, s);
            for (var t = 0f; t <= length; t += 0.25f)
            {
                float px = rx + dx * t, py = ry + dy * t;
                var taper = 1f - 0.6f * t / length;
                for (var oy = -2; oy <= 2; oy++)
                {
                    for (var ox = -2; ox <= 2; ox++)
                    {
                        int x = (int)px + ox, y = (int)py + oy;
                        if (x < 0 || y < 0 || x >= size || y >= size || reach[y * size + x] == 0)
                            continue;
                        var dist = MathF.Sqrt((x + 0.5f - px) * (x + 0.5f - px) + (y + 0.5f - py) * (y + 0.5f - py));
                        var r = width * taper;
                        if (dist < r)
                            strands[y * size + x] = Math.Max(strands[y * size + x], MathF.Sqrt(1 - dist * dist / (r * r)));
                    }
                }
            }
        }

        var height = new float[n];
        for (var i = 0; i < n; i++)
            height[i] = 0.5f * skin[i] + ridge[i] + 0.45f * strands[i];
        var normal = NormalSlopes.Encode(NormalSlopes.FromHeight(height, size, size, 1f));

        var diffuse = new PlanarImage(size, size, 3);
        float[] skinColour = [0.80f, 0.62f, 0.52f], hair = [0.22f, 0.16f, 0.12f];
        var tone = Gaussian.Blur(brow, size, size, 4 * s);
        for (var i = 0; i < n; i++)
        {
            var dark = Math.Max(0.35f * tone[i], strands[i] * 0.9f);
            for (var c = 0; c < 3; c++)
                diffuse[c][i] = Math.Clamp(skinColour[c] * (1 + 0.6f * skin[i]) * (1 - dark) + hair[c] * dark, 0f, 1f);
        }
        return new Fixture { Size = size, Normal = BrowRemovalMeasures.Quantize(normal), Diffuse = BrowRemovalMeasures.Quantize(diffuse), BrowMask = brow, Ridge = ridge };
    }

    private static readonly ClassCache<Fixture> Shared = new(() => Create());

    private static readonly ClassCache<BrowRemovalResult> Removed = new(() =>
    {
        var f = Shared.Value;
        return BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal, Diffuse = f.Diffuse }, f.BrowMask, null, Seeded(1));
    });

    private static BrowRemovalOptions Seeded(int seed, bool diffuse = false, BasePolicy policy = BasePolicy.Keep) => new()
    {
        RemoveDiffuse = diffuse,
        NormalPolicy = policy,
        Fill = new MultiMapFillOptions { PatchMatch = new PatchMatchOptions { Seed = seed } },
    };

    /// <summary>
    /// The relief ratio: relit fine detail over the whole edit (the brow and its growth band, where
    /// strands reach past the painted brow) over that of the skin 20–60 px × s round the edit.
    /// </summary>
    private static (double Brow, double Skin, double Ratio) Relief(Fixture f, PlanarImage normal, float[] edit)
    {
        var s = f.Size / 1024f;
        var browArea = edit.Select(v => v > 0.5f).ToArray();
        var ring = BrowRemovalMeasures.Ring(edit, f.Size, f.Size, 20 * s, 60 * s);
        var box = Math.Max(1, (int)MathF.Round(3 * s));
        var brow = BrowRemovalMeasures.ReliefRms(BrowRemovalMeasures.Quantize(normal), browArea, box);
        var skin = BrowRemovalMeasures.ReliefRms(BrowRemovalMeasures.Quantize(normal), ring, box);
        return (brow, skin, brow / skin);
    }

    [Fact]
    public void Relit_relief_in_the_brow_drops_to_the_skin_round_it_and_the_unedited_map_fails_the_check()
    {
        var f = Shared.Value;
        var result = Removed.Value;
        var before = Relief(f, f.Normal, result.EditMask);
        var after = Relief(f, result.Normal, result.EditMask);
        output.WriteLine($"relief before: brow {before.Brow:0.0000} skin {before.Skin:0.0000} ratio {before.Ratio:0.000}");
        output.WriteLine($"relief after:  brow {after.Brow:0.0000} skin {after.Skin:0.0000} ratio {after.Ratio:0.000}");
        Assert.True(before.Ratio > MinReliefRatioBefore, $"control: the unedited brow's relief ratio is only {before.Ratio:0.000}; the check couldn't fail");
        Assert.True(after.Ratio < MaxReliefRatioAfter, $"strand relief left in the brow: ratio {after.Ratio:0.000}");
        Assert.True(after.Ratio > 0.6, $"the brow came out flatter than skin: ratio {after.Ratio:0.000}");
    }

    [Fact]
    public void The_base_layer_moves_under_one_degree_and_a_replace_fill_fails_the_check()
    {
        var f = Shared.Value;
        var result = Removed.Value;
        var sigma = NormalSlopes.ShapeSigma(f.Size);
        var area = result.Fill.Region.Select(v => v > 0).ToArray();
        var keep = BrowRemovalMeasures.MaxBaseAngle(f.Normal, BrowRemovalMeasures.Quantize(result.Normal), area, null, sigma);

        // Control: the same removal with base policy replace (a membrane across the ridge).
        var replaced = BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal }, f.BrowMask, null, Seeded(1, policy: BasePolicy.Replace));
        var replace = BrowRemovalMeasures.MaxBaseAngle(f.Normal, BrowRemovalMeasures.Quantize(replaced.Normal), area, null, sigma);
        output.WriteLine($"base shift: keep {keep:0.000} deg, replace (control) {replace:0.000} deg; the fill's own number {result.Fill.NormalBaseShiftDegrees:0.000}");
        Assert.True(keep < 1.0, $"the brow ridge moved by {keep:0.000} degrees");
        Assert.True(replace > 1.0, $"control: a replace fill moved the base only {replace:0.000} degrees; the check couldn't fail");
    }

    [Fact]
    public void Only_the_edit_changes_and_the_edit_is_the_brow_grown_by_12_px()
    {
        var f = Shared.Value;
        var result = Removed.Value;
        var footprint = result.Fill.Footprint;
        for (var c = 0; c < f.Normal.Channels; c++)
        {
            for (var i = 0; i < footprint.Length; i++)
            {
                if (footprint[i] == 0)
                    Assert.Equal(f.Normal[c][i], result.Normal[c][i]);
            }
        }
        Assert.Null(result.Diffuse);

        // The edit: the brow grown by 12 px × s, nothing more.
        var s = f.Size / 4096f;
        var distance = DistanceTransform.Compute(f.BrowMask, f.Size, f.Size).Distance;
        for (var i = 0; i < result.EditMask.Length; i++)
        {
            if (f.BrowMask[i] > 0.5f)
                Assert.Equal(1f, result.EditMask[i]);
            if (result.EditMask[i] > 0)
                Assert.True(distance[i] <= 12 * s + 0.5f);
        }
    }

    [Fact]
    public void The_diffuse_option_lightens_the_brow_to_the_skin_and_shares_the_correspondence()
    {
        var f = Shared.Value;
        var result = BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal, Diffuse = f.Diffuse }, f.BrowMask, null, Seeded(1, diffuse: true));
        Assert.NotNull(result.Diffuse);
        var s = f.Size / 1024f;
        var ring = BrowRemovalMeasures.Ring(result.EditMask, f.Size, f.Size, 20 * s, 60 * s);
        double Mean(PlanarImage image, Func<int, bool> where)
        {
            double sum = 0;
            var count = 0;
            for (var i = 0; i < image.PixelCount; i++)
            {
                if (!where(i))
                    continue;
                sum += 0.2126 * image[0][i] + 0.7152 * image[1][i] + 0.0722 * image[2][i];
                count++;
            }
            return sum / count;
        }
        var skin = Mean(f.Diffuse, i => ring[i]);
        var before = Mean(f.Diffuse, i => f.BrowMask[i] > 0.5f);
        var after = Mean(result.Diffuse!, i => f.BrowMask[i] > 0.5f);
        output.WriteLine($"luminance: skin {skin:0.000}, brow before {before:0.000}, after {after:0.000}");
        Assert.True(before < 0.8 * skin, "control: the brow isn't darker than the skin");
        Assert.InRange(after, 0.95 * skin, 1.05 * skin);

        // Same relief result as the normal-only run's criteria.
        Assert.True(Relief(f, result.Normal, result.EditMask).Ratio < MaxReliefRatioAfter);
    }

    [Fact]
    public void Specular_is_filled_with_the_diffuse_from_the_same_donors()
    {
        var f = Create(256, seed: 11);
        // A specular map that is a known function of the diffuse: wherever both were copied from
        // the same donor texel, the relation still holds.
        var specular = new PlanarImage(f.Size, f.Size, 1);
        for (var i = 0; i < specular.PixelCount; i++)
            specular[0][i] = 0.1f + 0.8f * f.Diffuse[1][i];
        var result = BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal, Diffuse = f.Diffuse, Specular = specular }, f.BrowMask, null,
            Seeded(2, diffuse: true));
        Assert.NotNull(result.Specular);
        var donor = result.Fill.Match.Correspondence.Donor;
        var alpha = result.Fill.Alpha;
        int copied = 0, matched = 0, changed = 0;
        for (var i = 0; i < donor.Length; i++)
        {
            if (result.Specular![0][i] != specular[0][i])
                changed++;
            if (donor[i] < 0 || alpha[i] < 1f)
                continue;
            copied++;
            // Both replace-policy maps: membrane base + the donor's detail. The relation is linear,
            // so the filled specular is that function of the filled diffuse (to rounding and clamping).
            var expected = 0.1f + 0.8f * result.Diffuse![1][i];
            if (MathF.Abs(result.Specular![0][i] - expected) < 2e-3f)
                matched++;
        }
        output.WriteLine($"specular: {changed} texels changed, {matched} of {copied} fully filled texels match the diffuse's donor");
        Assert.True(copied > 0);
        Assert.True(changed > 0, "the specular wasn't edited");
        Assert.True(matched >= 0.99 * copied, $"only {matched} of {copied} specular texels follow the diffuse's correspondence");
    }

    [Fact]
    public void Same_seed_gives_identical_maps()
    {
        var f = Create(256, seed: 3);
        var a = BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal }, f.BrowMask, null, Seeded(5));
        var b = BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal }, f.BrowMask, null, Seeded(5));
        Assert.Equal(ImageIO.EncodePng(a.Normal), ImageIO.EncodePng(b.Normal));
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        var f = Create(128, seed: 3);
        Assert.Throws<ArgumentException>(() => BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal }, f.BrowMask, null, new BrowRemovalOptions { RemoveDiffuse = true }));
        Assert.Throws<ArgumentException>(() => BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal, Specular = f.Diffuse }, f.BrowMask));
        Assert.Throws<ArgumentException>(() => BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal }, new float[f.BrowMask.Length]));
        Assert.Throws<ArgumentException>(() => BrowRemoval.Remove(new BrowRemovalMaps { Normal = f.Normal }, f.BrowMask, null, new BrowRemovalOptions { EditDilatePx = -1 }));
    }

    [Fact]
    public void The_edit_mask_stays_on_the_brows_island()
    {
        const int size = 64;
        var islands = new int[size * size];
        for (var i = 0; i < islands.Length; i++)
            islands[i] = i % size < 30 ? 0 : i % size < 34 ? -1 : 1;
        var brow = new float[size * size];
        for (var y = 20; y < 30; y++)
        {
            for (var x = 20; x < 28; x++)
                brow[y * size + x] = 1;
        }
        var edit = BrowRemoval.EditMask(brow, size, size, islands, 10);
        for (var i = 0; i < edit.Length; i++)
        {
            if (edit[i] > 0)
                Assert.Equal(0, islands[i]);
        }
        Assert.True(edit.Count(v => v > 0) > brow.Count(v => v > 0));
    }

    // --- the job ------------------------------------------------------------------------------

    private static JobFile Job(TempDir temp, params (string Key, object Value)[] parameters)
    {
        var dsfA = temp.File("in/figure.dsf");
        var dsfB = temp.File("in/uv.dsf");
        Directory.CreateDirectory(Path.GetDirectoryName(dsfA)!);
        File.WriteAllText(dsfA, "{}");
        File.WriteAllText(dsfB, "{}");
        var image = new PlanarImage(32, 32, 3);
        var d = temp.File("in/face_D.png");
        var nPath = temp.File("in/face_N.png");
        ImageIO.SavePng(image, d);
        ImageIO.SavePng(image, nPath);
        var job = new JobFile { Type = BrowRemoveJob.TypeName, Output = temp.File("out"), Inputs = [dsfA, dsfB, d, nPath], Seed = 1 };
        foreach (var (key, value) in parameters)
            job.Parameters[key] = System.Text.Json.Nodes.JsonValue.Create(value);
        return job;
    }

    [Fact]
    public void The_job_is_registered_and_refuses_bad_parameters_before_writing_anything()
    {
        Assert.Contains(BrowRemoveJob.TypeName, JobRegistry.CreateDefault().Types);
        using var temp = new TempDir();
        void Refused(string expected, params (string, object)[] parameters)
        {
            var e = Assert.Throws<JobException>(() => JobRunner.Run(Job(temp, parameters), temp.Path));
            Assert.Contains(expected, e.Message);
        }
        Refused("density", ("mode", "generate"), ("density", -1));
        Refused("not \"sideways\"", ("mode", "sideways"));
        Refused("one per image", ("roles", "diffuse"));
        Refused("isn't a role", ("roles", "diffuse,bump"));
        Refused("face diffuse", ("roles", "normal,gloss"));
        Refused("editDilatePx", ("editDilatePx", -2));
        Refused("normalPolicy", ("normalPolicy", "melt"));
        Refused("eyeDonorMarginCm", ("eyeDonorMarginCm", 99));
        Refused("normalConvention", ("normalConvention", "sideways"));
        Assert.False(Directory.Exists(temp.File("out")) && Directory.EnumerateFiles(temp.File("out")).Any());
    }

    [Fact]
    public void Specular_without_the_diffuse_option_is_refused()
    {
        using var temp = new TempDir();
        var job = Job(temp, ("roles", "diffuse,normal,specular"));
        var extra = temp.File("in/face_S.png");
        ImageIO.SavePng(new PlanarImage(32, 32, 1), extra);
        job.Inputs.Add(extra);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains("removeDiffuse", e.Message);
    }
}
