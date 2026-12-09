using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T4-5 diffuse-driven detail and diffuse strand layer (docs/phase2/SPEC.md 9.4 steps 6–7). Both
/// are measured on the written maps with <see cref="BrowStrandLayerMeasures"/> (own Lab, own
/// high-pass, own slope decode); each check has a control that fails it.
/// </summary>
public class BrowStrandLayerTests(ITestOutputHelper output)
{
    private static float[] Fill(int count, float value)
    {
        var plane = new float[count];
        Array.Fill(plane, value);
        return plane;
    }

    private static PlanarImage FlatNormal(int n) => PlanarImage.FromPlanes(n, n, Fill(n * n, 0.5f), Fill(n * n, 0.5f), Fill(n * n, 1f));

    // --- diffuse-driven detail -----------------------------------------------------------------

    private sealed record DetailScene(PlanarImage Diffuse, BrowDetection Detection, BrowFlowField Field, float[] Edit, BrowStrandResult Strands,
        bool[] Coherent, bool[] Incoherent, float[] Darkness);

    private static DetailScene? _detail;

    /// <summary>
    /// The T4-3 synthetic face at 2048: each brow is painted with clear strands toward its head and
    /// white noise toward its tail (as dark as the strands), so the flow's w is high on the first and
    /// about 0 on the second. Strands are drawn as the job does, inside the brow mask grown by 12 px × s.
    /// </summary>
    private static DetailScene Detail()
    {
        lock (typeof(BrowStrandLayerTests))
        {
            if (_detail is not null)
                return _detail;
            const int n = BrowFlowTests.Resolution;
            var scene = BrowFlowTests.Build(false);
            var diffuse = BrowRemovalMeasures.Quantize(BrowFlowTests.Paint(scene.Maps));
            var detection = BrowFlowTests.Detect(scene, diffuse);
            var field = BrowFlow.Compute(diffuse, scene.Maps, detection);
            var browMask = new float[n * n];
            foreach (var brow in detection.Brows)
            {
                for (var i = 0; i < browMask.Length; i++)
                    browMask[i] = Math.Max(browMask[i], brow.Mask[i]);
            }
            var edit = BrowRemoval.EditMask(browMask, n, n, scene.Maps.Island, 12f * n / 4096f);
            var strands = BrowStrands.Render(detection, field, edit, 11);
            var coherent = new bool[n * n];
            var incoherent = new bool[n * n];
            for (var i = 0; i < coherent.Length; i++)
            {
                if (!(browMask[i] > 0.5f))
                    continue;
                var k = field.IndexOf(i % n, i / n);
                if (k < 0 || field.Owner[k] == 0)
                    continue;
                coherent[i] = field.Weight[k] >= 0.5f;
                incoherent[i] = field.Weight[k] <= 0.05f;
            }
            var darkness = BrowStrandLayerMeasures.Darkness(diffuse, 1);
            return _detail = new DetailScene(diffuse, detection, field, edit, strands, coherent, incoherent, darkness);
        }
    }

    private static PlanarImage Normal(DetailScene s, BrowStrandResult strands) =>
        BrowRemovalMeasures.Quantize(BrowStrands.Apply(FlatNormal(s.Diffuse.Width), NormalConvention.DirectX, strands, BrowStrandOptions.Default.Strength, s.Edit));

    [Fact]
    public void Diffuse_detail_follows_the_painted_darkness_where_the_flow_is_coherent_and_not_where_it_is_not()
    {
        var s = Detail();
        var flat = FlatNormal(s.Diffuse.Width);
        var on = new BrowStrandOptions { DiffuseDetail = 1f };
        var off = Normal(s, s.Strands);
        var mixed = Normal(s, BrowStrandLayers.MixDiffuseDetail(s.Strands, s.Diffuse, s.Field, s.Edit, on, BrowFlowTests.Build(false).Maps));
        double C(PlanarImage map, bool[] area) => BrowStrandLayerMeasures.ReliefCorrelation(flat, map, s.Darkness, area);
        double coherentOff = C(off, s.Coherent), coherentOn = C(mixed, s.Coherent);
        double incoherentOff = C(off, s.Incoherent), incoherentOn = C(mixed, s.Incoherent);
        output.WriteLine($"coherent ({s.Coherent.Count(v => v)} texels): off {coherentOff:0.000}, on {coherentOn:0.000}; " +
            $"incoherent ({s.Incoherent.Count(v => v)} texels): off {incoherentOff:0.000}, on {incoherentOn:0.000}");
        Assert.True(s.Coherent.Count(v => v) > 2000 && s.Incoherent.Count(v => v) > 2000);
        Assert.True(coherentOn > 0.6, $"coherent: the relief follows the painted darkness only {coherentOn:0.000}");
        Assert.True(coherentOn > coherentOff + 0.4, $"coherent: on {coherentOn:0.000}, off {coherentOff:0.000}");
        Assert.True(Math.Abs(incoherentOn - incoherentOff) < 0.1, $"incoherent: on {incoherentOn:0.000}, off {incoherentOff:0.000}");

        // Nothing outside the edit moves.
        var changed = BrowStrandLayerMeasures.Changed(off, mixed);
        Assert.DoesNotContain(changed.Where((c, i) => c && !(s.Edit[i] > 0.5f)), c => c);

        // Control: the same mix with w = 1 everywhere follows the noise as well, and the check fails.
        var field = s.Field;
        var ones = field.Owner.Select(o => o == 0 ? 0f : 1f).ToArray();
        var unweighted = Normal(s, BrowStrandLayers.MixDiffuseDetail(s.Strands, s.Diffuse, ones, (field.X, field.Y, field.Width, field.Height), s.Edit, on));
        var incoherentUnweighted = C(unweighted, s.Incoherent);
        output.WriteLine($"control, w = 1 everywhere: incoherent {incoherentUnweighted:0.000}");
        Assert.True(Math.Abs(incoherentUnweighted - incoherentOff) > 0.3, "control: the unweighted mix left the noise alone; the check couldn't fail");
    }

    [Fact]
    public void Diffuse_detail_off_returns_the_strands_unchanged()
    {
        var s = Detail();
        var result = BrowStrandLayers.MixDiffuseDetail(s.Strands, s.Diffuse, s.Field, s.Edit, BrowStrandOptions.Default);
        Assert.Same(s.Strands, result);
    }

    // --- diffuse strand layer ------------------------------------------------------------------

    private const int Size = 512;

    /// <summary>Wide straight hairs (0.5 mm at 0.05 mm per texel = 10 px), so their insides are fully covered.</summary>
    private static readonly BrowStrandOptions Wide = new()
    {
        Density = 3f,
        PoissonSpacing = 0.5f,
        WidthMm = 0.5f,
        AngleJitter = 0,
        Bend = 0,
        HeightMin = 1,
        HeightMax = 1,
        Strength = 0.5f,
        RootFeatherDensity = 0,
        LengthMinMm = 3,
        LengthMaxMm = 5,
    };

    private static bool Flow(float x, float y, out float dx, out float dy)
    {
        (dx, dy) = (MathF.Cos(0.3f), MathF.Sin(0.3f));
        return true;
    }

    /// <summary>A skin-coloured tile with a little noise; roots in a strip; hairs allowed in a box round it.</summary>
    private static (PlanarImage Skin, BrowStrandSource Source, float[] Allowed) DarkenTile()
    {
        var random = new Random(2);
        var r = new float[Size * Size];
        var g = new float[Size * Size];
        var b = new float[Size * Size];
        for (var i = 0; i < r.Length; i++)
        {
            var v = 0.03f * ((float)random.NextDouble() - 0.5f);
            (r[i], g[i], b[i]) = (0.82f + v, 0.62f + v, 0.52f + v);
        }
        var skin = BrowRemovalMeasures.Quantize(PlanarImage.FromPlanes(Size, Size, r, g, b));
        var mask = new float[Size * Size];
        for (var y = 60; y < 450; y++)
        {
            for (var x = 60; x < 72; x++)
                mask[y * Size + x] = 1f;
        }
        var allowed = new float[Size * Size];
        for (var y = 30; y < 480; y++)
        {
            for (var x = 30; x < 140; x++)
                allowed[y * Size + x] = 1f;
        }
        return (skin, new BrowStrandSource { Side = 1, Mask = mask, AreaMm2 = mask.Count(v => v > 0) * 0.05f * 0.05f }, allowed);
    }

    private sealed record DarkenNumbers(double InteriorMedian, double MaxDrop, int ChangedOffHair, int ChangedOutside, int Interior);

    /// <summary>Measures a darkened diffuse against the skin; the hairs are segmented from the normal map they were drawn into.</summary>
    private static DarkenNumbers MeasureDarken(PlanarImage skin, PlanarImage darkened, PlanarImage normal, float[] region)
    {
        var angle = BrowStrandTests.Angles(FlatNormal(Size), normal);
        // A hair's crest is flat: close the slope mask across it, then take the inside 2 px in from its edge.
        var slope = angle.Select(a => a > 1f ? 1f : 0f).ToArray();
        var hair = Morphology.Close(slope, Size, Size, 3f);
        var interior = Morphology.Erode(hair, Size, Size, 2f);
        var near = Morphology.Dilate(hair, Size, Size, 2f);
        var before = BrowStrandLayerMeasures.Lightness(skin);
        var after = BrowStrandLayerMeasures.Lightness(darkened);
        var changed = BrowStrandLayerMeasures.Changed(skin, darkened);
        var drops = new List<double>();
        double max = 0;
        int offHair = 0, outside = 0;
        for (var i = 0; i < changed.Length; i++)
        {
            var drop = before[i] - after[i];
            max = Math.Max(max, drop);
            if (interior[i] > 0.5f)
                drops.Add(drop);
            if (changed[i] && !(near[i] > 0.5f))
                offHair++;
            if (changed[i] && !(region[i] > 0.5f))
                outside++;
        }
        drops.Sort();
        return new DarkenNumbers(drops.Count == 0 ? 0 : drops[drops.Count / 2], max, offHair, outside, drops.Count);
    }

    [Fact]
    public void Diffuse_layer_darkens_hairs_by_the_set_amount_only_inside_the_edit()
    {
        var (skin, source, allowed) = DarkenTile();
        var strands = BrowStrands.Render(Size, 0.05f, [source], Flow, allowed, 3, Wide);
        Assert.True(strands.Strands.Count > 15, $"{strands.Strands.Count} strands");
        var normal = BrowRemovalMeasures.Quantize(BrowStrands.Apply(FlatNormal(Size), NormalConvention.DirectX, strands, Wide.Strength, allowed));
        foreach (var k in new[] { 8f, 20f })
        {
            var darkened = BrowRemovalMeasures.Quantize(BrowStrandLayers.Darken(skin, strands, k, allowed));
            var m = MeasureDarken(skin, darkened, normal, allowed);
            output.WriteLine($"k {k}: hair interior ({m.Interior} texels) median drop {m.InteriorMedian:0.00} L*, max {m.MaxDrop:0.00}; " +
                $"changed off the hairs {m.ChangedOffHair}, outside the edit {m.ChangedOutside}");
            Assert.True(m.Interior > 500);
            Assert.InRange(m.InteriorMedian, k - 0.6, k + 0.6);
            Assert.True(m.MaxDrop < k + 0.6, $"max drop {m.MaxDrop:0.00}");
            Assert.Equal(0, m.ChangedOffHair);
            Assert.Equal(0, m.ChangedOutside);
        }

        // Off: k = 0 copies the diffuse.
        Assert.Equal(ImageIO.EncodePng(skin), ImageIO.EncodePng(BrowRemovalMeasures.Quantize(BrowStrandLayers.Darken(skin, strands, 0, allowed))));

        // Control: hairs drawn and darkened with nothing to confine them reach past the edit, and the check fails.
        var everywhere = Fill(Size * Size, 1f);
        var free = BrowStrands.Render(Size, 0.05f, [source], Flow, everywhere, 3, Wide);
        var loose = BrowRemovalMeasures.Quantize(BrowStrandLayers.Darken(skin, free, 20, everywhere));
        var freeNormal = BrowRemovalMeasures.Quantize(BrowStrands.Apply(FlatNormal(Size), NormalConvention.DirectX, free, Wide.Strength, everywhere));
        var control = MeasureDarken(skin, loose, freeNormal, allowed);
        output.WriteLine($"control, unconfined: changed outside the edit {control.ChangedOutside}");
        Assert.True(control.ChangedOutside > 0, "control: unconfined hairs stayed inside the edit; the check couldn't fail");
    }

    // --- the job ------------------------------------------------------------------------------

    private static JobFile Job(TempDir temp, string folder, params (string Name, JsonNode Value)[] parameters)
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
        var job = new JobFile { Type = BrowRemoveJob.TypeName, Output = temp.File(folder), Inputs = [figure, uv, diffuse, normalPath], Seed = 7 };
        job.Parameters["rules"] = rules;
        job.Parameters["minAreaMm2"] = 5;
        job.Parameters["mode"] = "generate";
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value;
        return job;
    }

    private static List<string> Outputs(JobResult result) =>
        result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();

    private static string File1(JobResult result, string prefix) =>
        result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(prefix, StringComparison.Ordinal)).Path;

    [Fact]
    public void Job_layers_off_by_default_give_the_same_maps_as_explicit_zeros()
    {
        using var temp = new TempDir();
        var plain = JobRunner.Run(Job(temp, "plain"), temp.Path);
        var zeros = JobRunner.Run(Job(temp, "zeros", ("diffuseDetail", 0), ("diffuseDarken", 0)), temp.Path);
        Assert.DoesNotContain(Outputs(plain), p => Path.GetFileName(p).StartsWith("face_brows_", StringComparison.Ordinal) || Path.GetFileName(p).StartsWith("face_nobrow_", StringComparison.Ordinal));
        var a = Outputs(plain).Where(p => p.EndsWith(".png", StringComparison.Ordinal)).ToList();
        var b = Outputs(zeros).Where(p => p.EndsWith(".png", StringComparison.Ordinal)).ToList();
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));
        var parameters = JsonNode.Parse(File.ReadAllText(File1(plain, "face_brow_remove_")))!["strands"]!["parameters"]!;
        Assert.Equal(0, (double)parameters["diffuseDetail"]!);
        Assert.Equal(0, (double)parameters["diffuseDarken"]!);
    }

    [Fact]
    public void Job_layers_on_repeat_byte_for_byte_and_touch_the_diffuse_only_inside_the_edit()
    {
        using var temp = new TempDir();
        static (string, JsonNode)[] Layers() => [("diffuseDetail", 0.8), ("diffuseDarken", 15), ("debug", true)];
        var first = JobRunner.Run(Job(temp, "a", Layers()), temp.Path);
        var second = JobRunner.Run(Job(temp, "b", Layers()), temp.Path);
        var off = JobRunner.Run(Job(temp, "off", ("debug", true)), temp.Path);
        var a = Outputs(first);
        var b = Outputs(second);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));

        var input = ImageIO.Load(temp.File(Path.Combine("textures", "face.png"))).Image;
        var darkened = ImageIO.Load(File1(first, "face_brows_")).Image;
        var edit = ImageIO.Load(File1(first, "face_brow_edit_")).Image[0];
        var changed = BrowStrandLayerMeasures.Changed(input, darkened);
        var inside = changed.Where((c, i) => c && edit[i] > 0.5f).Count();
        var outside = changed.Where((c, i) => c && !(edit[i] > 0.5f)).Count();
        output.WriteLine($"diffuse texels changed inside the edit {inside}, outside {outside}");
        Assert.True(inside > 100);
        Assert.Equal(0, outside);

        // The mix moves the normal map inside the edit only; the layers-off run is the reference.
        var normalOn = ImageIO.Load(File1(first, "face_N_brows_")).Image;
        var normalOff = ImageIO.Load(File1(off, "face_N_brows_")).Image;
        var normalChanged = BrowStrandLayerMeasures.Changed(normalOff, normalOn);
        var normalInside = normalChanged.Where((c, i) => c && edit[i] > 0.5f).Count();
        output.WriteLine($"normal texels the mix changed inside the edit {normalInside}");
        Assert.True(normalInside > 0); // the 512 px synthetic face reads few coherent texels; the wiring is what is checked here
        Assert.DoesNotContain(normalChanged.Where((c, i) => c && !(edit[i] > 0.5f)), c => c);

        var parameters = JsonNode.Parse(File.ReadAllText(File1(first, "face_brow_remove_")))!["strands"]!["parameters"]!;
        Assert.Equal(0.8, (double)parameters["diffuseDetail"]!, 5);
        Assert.Equal(15, (double)parameters["diffuseDarken"]!);
    }

    [Theory]
    [InlineData("diffuseDetail", "1.5")]
    [InlineData("diffuseDetail", "-0.1")]
    [InlineData("diffuseDetailSigmaPx", "0")]
    [InlineData("diffuseDetailRefL", "NaN")]
    [InlineData("diffuseDarken", "101")]
    public void Job_rejects_bad_layer_parameters_before_reading_inputs(string name, string value)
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
    }
}
