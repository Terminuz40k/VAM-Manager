using System.Text.Json.Nodes;
using VarManager.Core.TextureSets;
using VarManager.Textures.Color;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Looks;

namespace VarManager.Textures.Tests;

/// <summary>
/// T11-8c on the procedural layout of <see cref="GenitalMaskTests"/>: a darker, less saturated torso set
/// (D, S, G, N) and a donor (VaM's genitalsD of the fixture, with its own S, G, N). The ring outside the
/// opening zone stays the torso's in every map, the donor's S, G and N islands are pasted unchanged,
/// the diffuse paste is toned to the torso, mucosa keeps more of its colour, the job is reproducible,
/// and the tile goes into a generated look's preset with VaM's auto-blend off.
/// </summary>
public class GenitalTileTests : IDisposable
{
    private const int N = GenitalMaskTests.N;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A darker, less saturated skin than the fixture's, with a little texture, so the statistics have spread.</summary>
    internal static PlanarImage TargetTorso()
    {
        var image = new PlanarImage(N, N, 3);
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                var i = y * N + x;
                var noise = 0.02f * (float)Math.Sin(x * 0.37 + y * 0.61) * (float)Math.Cos(x * 0.13 - y * 0.29);
                image[0][i] = 0.58f + 0.04f * x / N + noise;
                image[1][i] = 0.47f + 0.03f * y / N + noise;
                image[2][i] = 0.42f + noise;
            }
        }
        return image;
    }

    /// <summary>A grey (1 plane) or colour map with a pattern from <paramref name="seed"/>.</summary>
    private static PlanarImage Pattern(int channels, float baseValue, int seed)
    {
        var image = new PlanarImage(N, N, channels);
        for (var c = 0; c < channels; c++)
        {
            for (var i = 0; i < N * N; i++)
                image[c][i] = Math.Clamp(baseValue + 0.15f * (float)Math.Sin((i % N) * 0.05 * (seed + c + 1) + (i / N) * 0.07 * seed), 0f, 1f);
        }
        return image;
    }

    /// <summary>A normal map: (0.5, 0.5, 1) tilted by a pattern, normalized.</summary>
    private static PlanarImage NormalMap(int seed)
    {
        var image = new PlanarImage(N, N, 3);
        for (var i = 0; i < N * N; i++)
        {
            double nx = 0.2 * Math.Sin((i % N) * 0.04 * seed), ny = 0.2 * Math.Cos((i / N) * 0.05 * seed), nz = 1;
            var length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            image[0][i] = (float)((nx / length + 1) / 2);
            image[1][i] = (float)((ny / length + 1) / 2);
            image[2][i] = (float)((nz / length + 1) / 2);
        }
        return image;
    }

    private sealed record Setup(string Template, string FemaleBase, Dictionary<string, string> Torso, Dictionary<string, string> Donor);

    /// <summary>The template, a FemaleBase folder (torsoD, genitalsD and genitalsS), the torso set and the donor set as files.</summary>
    private Setup Files(bool donorSgn = true, bool torsoSgn = true)
    {
        var (template, _, _) = GenitalMaskTests.WriteInputs(_temp.File("in"));
        var femaleBase = _temp.File(Path.Combine("in", "FemaleBase"));
        ImageIO.SavePng(Pattern(1, 0.3f, 9), Path.Combine(femaleBase, "genitalsS.png"));

        var torsoFolder = Directory.CreateDirectory(_temp.File("torso")).FullName;
        var torso = new Dictionary<string, string> { [TextureSlots.Diffuse] = Path.Combine(torsoFolder, "Look_torso_D.png") };
        ImageIO.SavePng(TargetTorso(), torso[TextureSlots.Diffuse]);
        if (torsoSgn)
        {
            torso[TextureSlots.Specular] = Path.Combine(torsoFolder, "Look_torso_S.png");
            torso[TextureSlots.Gloss] = Path.Combine(torsoFolder, "Look_torso_G.png");
            torso[TextureSlots.Normal] = Path.Combine(torsoFolder, "Look_torso_N.png");
            ImageIO.SavePng(Pattern(1, 0.5f, 1), torso[TextureSlots.Specular]);
            ImageIO.SavePng(Pattern(1, 0.6f, 2), torso[TextureSlots.Gloss]);
            ImageIO.SavePng(NormalMap(3), torso[TextureSlots.Normal]);
        }

        var donorFolder = Directory.CreateDirectory(_temp.File("donor")).FullName;
        var donor = new Dictionary<string, string> { [TextureSlots.Diffuse] = Path.Combine(donorFolder, "genitalsD.png") };
        ImageIO.SavePng(GenitalMaskTests.Genitals(), donor[TextureSlots.Diffuse]);
        if (donorSgn)
        {
            donor[TextureSlots.Specular] = Path.Combine(donorFolder, "genitalsS.png");
            donor[TextureSlots.Gloss] = Path.Combine(donorFolder, "genitalsG.png");
            donor[TextureSlots.Normal] = Path.Combine(donorFolder, "genitalsN.png");
            ImageIO.SavePng(Pattern(1, 0.7f, 4), donor[TextureSlots.Specular]);
            ImageIO.SavePng(Pattern(1, 0.2f, 5), donor[TextureSlots.Gloss]);
            ImageIO.SavePng(NormalMap(7), donor[TextureSlots.Normal]);
        }
        return new Setup(template, femaleBase, torso, donor);
    }

    private JobResult Run(Setup setup, string output, Action<JobFile>? edit = null)
    {
        var job = GenitalsTileJob.Create(setup.Template, setup.Torso, setup.Donor, "test-donor", setup.FemaleBase, _temp.File("cache"));
        job.Output = _temp.File(output);
        edit?.Invoke(job);
        return JobRunner.Run(job, _temp.Path);
    }

    private static string Output(JobResult result, string suffix) =>
        result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("Look_genitals_" + suffix + "_", StringComparison.Ordinal)).Path;

    private static GenitalMaskSet Masks() => GenitalMaskBuilder.Build(GenitalMaskTests.Template(), GenitalMaskTests.Torso(), GenitalMaskTests.Genitals());

    [Fact]
    public void Ring_outside_the_opening_zone_is_the_torso_and_the_SGN_islands_are_the_donor()
    {
        var setup = Files();
        var result = Run(setup, "out");
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);

        foreach (var (map, suffix) in GenitalsTileJob.MapTypes)
        {
            var torso = ImageIO.Load(setup.Torso[map]).Image;
            var tile = ImageIO.Load(Output(result, suffix)).Image;
            Assert.Equal(torso.Channels, tile.Channels);
            long ring = 0;
            for (var i = 0; i < N * N; i++)
            {
                // The ring outside the dilated opening zone, and everything the paste and its pad don't reach.
                var outside = masks.Ring[i] > 0.5f && masks.Opening[i] <= 0f;
                if (!outside && (layout.Alpha[i] > 0f || layout.PadKeep[i]))
                    continue;
                ring += outside ? 1 : 0;
                for (var c = 0; c < torso.Channels; c++)
                    Assert.True(torso[c][i] == tile[c][i], $"{map} texel ({i % N},{i / N}) channel {c} differs from the torso");
            }
            Assert.True(ring > 1000, $"{map}: only {ring} ring texels outside the zone");
        }

        foreach (var (map, suffix) in GenitalsTileJob.MapTypes.Skip(1))
        {
            var donor = ImageIO.Load(setup.Donor[map]).Image;
            var tile = ImageIO.Load(Output(result, suffix)).Image;
            long islands = 0;
            for (var i = 0; i < N * N; i++)
            {
                // Graft texels at full strength (the vulva opening is gutter: padded from the ring).
                if (layout.Alpha[i] < 1f || masks.Graft[i] <= 0.5f)
                    continue;
                islands++;
                for (var c = 0; c < donor.Channels; c++)
                    Assert.True(donor[c][i] == tile[c][i], $"{map} texel ({i % N},{i / N}) differs from the donor");
            }
            Assert.True(islands > 5000, $"{map}: only {islands} island texels");
        }

        // The pad round the inner islands takes the islands' colour, not the torso's.
        var diffuse = ImageIO.Load(Output(result, "D")).Image;
        var torsoD = ImageIO.Load(setup.Torso[TextureSlots.Diffuse]).Image;
        var (x0, y0, x1, y1) = GenitalMaskTests.InnerA;
        var pad = Enumerable.Range(0, N * N).Where(i => layout.PadKeep[i] && GenitalMaskTests.Inside((x0 - 4, y0 - 4, x1 + 4, y1 + 4), i % N, i / N)).ToList();
        Assert.True(pad.Count > 100, $"{pad.Count} padded texels round inner island A");
        Assert.True(pad.Count(i => torsoD[1][i] != diffuse[1][i]) > pad.Count / 2);
    }

    [Fact]
    public void Diffuse_paste_is_toned_to_the_torso_skin()
    {
        var result = Run(Files(), "out");
        var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".json", StringComparison.Ordinal) && Path.GetFileName(f.Path).StartsWith("Look_genitals_report", StringComparison.Ordinal)).Path))!;
        var tone = report["tone"]!;

        Assert.True((double)tone["ringSkinDeltaEBefore"]! > 10, $"before {tone["ringSkinDeltaEBefore"]}");
        Assert.True((double)tone["ringSkinDeltaE"]! < 3, $"after {tone["ringSkinDeltaE"]}");
        Assert.True((double)tone["edgeDeltaE"]! < (double)tone["edgeDeltaEBefore"]!);
        Assert.True((long)tone["mucosaTexels"]! > 0);
        Assert.Equal("test-donor", (string)report["donor"]!);
        Assert.StartsWith("Look_genitals_D_", (string)report["slots"]!["genitalsDiffuseUrl"]!);
        Assert.StartsWith("Look_genitals_N_", (string)report["slots"]!["genitalsNormalUrl"]!);
        Assert.Contains(result.Files, f => Path.GetFileName(f.Path).StartsWith("Look_genitals_review_", StringComparison.Ordinal));
    }

    [Fact]
    public void Mucosa_keeps_more_of_its_colour_than_with_the_plain_transfer()
    {
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);
        var torso = TargetTorso();
        var donor = GenitalMaskTests.Genitals();
        var kept = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, GenitalTileOptions.Default with { Dither = false });
        var plain = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, GenitalTileOptions.Default with { Dither = false, FeatureChroma = 0, FeatureDarkness = 0 });

        Assert.True(plain.Report.ChromaRatio < 1, $"the fixture should lower the chroma (k {plain.Report.ChromaRatio})");
        double keptChroma = 0, plainChroma = 0;
        var count = 0;
        var keptLab = ColorSpace.SrgbToLab(kept.Image);
        var plainLab = ColorSpace.SrgbToLab(plain.Image);
        for (var i = 0; i < N * N; i++)
        {
            if (masks.Inner[i] < 1f || kept.Mucosa[i] < 1f)
                continue;
            keptChroma += Math.Sqrt(keptLab[1][i] * keptLab[1][i] + keptLab[2][i] * keptLab[2][i]);
            plainChroma += Math.Sqrt(plainLab[1][i] * plainLab[1][i] + plainLab[2][i] * plainLab[2][i]);
            count++;
        }
        Assert.True(count > 5000);
        Assert.True(keptChroma / count > plainChroma / count + 1, $"mucosa chroma {keptChroma / count:0.0} with the keep, {plainChroma / count:0.0} without");

        // Skin-like texels (no mucosa weight) are the same either way.
        for (var i = 0; i < N * N; i++)
        {
            if (layout.Alpha[i] > 0f && kept.Mucosa[i] == 0f)
            {
                for (var c = 0; c < 3; c++)
                    Assert.Equal(plain.Image[c][i], kept.Image[c][i]);
            }
        }
    }

    [Fact]
    public void Torso_gutter_in_the_feather_is_not_blended_in_and_the_ring_outside_stays()
    {
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);
        var donor = GenitalMaskTests.Genitals();
        var clean = TargetTorso();
        // A torso made for VaM's own layout: gutter grey on part of the graft, across the feather and a little beyond
        // (a little, so the ring skin's statistics stay the skin's).
        var torso = clean.Clone();
        var feather = new List<int>();
        var outside = new List<int>();
        for (var i = 0; i < N * N; i++)
        {
            if (masks.Graft[i] <= 0.5f || masks.Inner[i] > 0.5f || i / N < N / 2)
                continue;
            var a = layout.Alpha[i];
            if (a > 0f && a < 0.9f)
                feather.Add(i);
            else if (a <= 0f && outside.Count < 200)
                outside.Add(i);
            else
                continue;
            torso[0][i] = 0.37f;
            torso[1][i] = 0.35f;
            torso[2][i] = 0.30f;
        }
        Assert.True(feather.Count > 50, $"feather gutter texels {feather.Count}");
        var options = GenitalTileOptions.Default with { Dither = false };
        var filled = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options);
        var blended = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { FillTorsoGaps = false });
        var reference = GenitalTileBuilder.BuildDiffuse(clean, donor, masks, layout, options);

        Assert.True(filled.Report.GapTexels >= feather.Count, $"gaps {filled.Report.GapTexels}");
        Assert.True(filled.Report.GapTexelsOutside > 0);
        double filledError = 0, blendedError = 0;
        foreach (var i in feather)
        {
            Assert.Equal(1f, filled.Alpha[i]);
            var r = ColorSpace.SrgbToLab(reference.Image[0][i], reference.Image[1][i], reference.Image[2][i]);
            filledError += ColorSpace.DeltaE76(ColorSpace.SrgbToLab(filled.Image[0][i], filled.Image[1][i], filled.Image[2][i]), r);
            blendedError += ColorSpace.DeltaE76(ColorSpace.SrgbToLab(blended.Image[0][i], blended.Image[1][i], blended.Image[2][i]), r);
        }
        Assert.True(filledError / feather.Count + 5 < blendedError / feather.Count,
            $"dE to the clean torso's tile: {filledError / feather.Count:0.0} filled, {blendedError / feather.Count:0.0} blended");
        // Outside the zone the tile is still the torso's copy, gutter and all.
        foreach (var i in outside)
        {
            for (var c = 0; c < 3; c++)
                Assert.Equal(torso[c][i], filled.Image[c][i]);
        }
    }

    [Fact]
    public void Placeholder_paint_on_the_ring_is_replaced_and_kept_out_of_the_statistics()
    {
        // A torso that leaves the genitals area unpainted: a flat grey-blue block over the top of the ring fan
        // (outside the opening zone) and over half of the hip patch, running off the graft there.
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);
        var donor = GenitalMaskTests.Genitals();
        var clean = TargetTorso();
        var torso = clean.Clone();
        var block = new List<int>();
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                if (!(x >= 170 && x <= 340 && y >= 244 && y <= 280) && !(x <= 56 && y >= 320 && y <= 384))
                    continue;
                var i = y * N + x;
                torso[0][i] = 0.47f;
                torso[1][i] = 0.50f;
                torso[2][i] = 0.60f;
                block.Add(i);
            }
        }
        var grey = ColorSpace.SrgbToLab(0.47f, 0.50f, 0.60f);
        var options = GenitalTileOptions.Default with { Dither = false };
        var built = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options);
        var kept = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { ReplacePlaceholders = false });
        var reference = GenitalTileBuilder.BuildDiffuse(clean, donor, masks, layout, options);

        Assert.Equal(2, built.Report.ReplacedIslands);
        Assert.True(built.Report.PlaceholderTexels >= block.Count(i => masks.Ring[i] > 0.5f), $"placeholder texels {built.Report.PlaceholderTexels}");
        Assert.Equal(0, reference.Report.ReplacedIslands);

        // No block texel on the graft keeps the grey; with the option off, the ones outside the zone do.
        long onGraft = 0;
        foreach (var i in block)
        {
            if (masks.Ring[i] <= 0.5f)
                continue;
            onGraft++;
            var tile = ColorSpace.SrgbToLab(built.Image[0][i], built.Image[1][i], built.Image[2][i]);
            Assert.True(GenitalTileBuilder.IsTorsoSkin(tile), $"texel ({i % N},{i / N}) isn't skin: L {tile.L:0.0} a {tile.A:0.0} b {tile.B:0.0}");
            Assert.True(ColorSpace.DeltaE76(tile, grey) > 10);
            Assert.Equal(1f, built.Alpha[i]);
            if (masks.Opening[i] <= 0f)
                Assert.Equal(torso[2][i], kept.Image[2][i]);
        }
        Assert.True(onGraft > 3000, $"block texels on the graft {onGraft}");
        // Off the graft, beyond the pad's reach, the block stays the torso's: those texels aren't on the mesh.
        for (var y = 330; y < 375; y++)
        {
            for (var x = 0; x < 10; x++)
            {
                var i = y * N + x;
                Assert.True(masks.Graft[i] <= 0.5f && !layout.WithAlpha(built.Alpha).PadKeep[i]);
                for (var c = 0; c < 3; c++)
                    Assert.Equal(torso[c][i], built.Image[c][i]);
            }
        }

        // The grey never enters the torso's statistics: the target and the tone match are the clean torso's.
        Assert.True(ColorSpace.DeltaE76(Lab(built.Report.TorsoSkin), Lab(reference.Report.TorsoSkin)) < 1.5,
            $"torso skin {Lab(built.Report.TorsoSkin)} vs clean {Lab(reference.Report.TorsoSkin)}");
        Assert.True(built.Report.DeltaE < 3, $"ring skin dE {built.Report.DeltaE:0.00}");
        // The replaced islands meet the torso at their outer border: within 2 px of it the tile is close to the clean torso.
        double seam = 0;
        long seamCount = 0;
        var graft = masks.Graft.Select(v => v > 0.5f).ToArray();
        var distance = Filters.DistanceTransform.Compute(graft.Select(g => !g).ToArray(), N, N).Distance;
        for (var i = 0; i < N * N; i++)
        {
            if (!graft[i] || masks.Inner[i] > 0.5f || masks.Opening[i] > 0f || distance[i] > 2f || (i / N > 300 && i % N > 100))
                continue;
            var tile = ColorSpace.SrgbToLab(built.Image[0][i], built.Image[1][i], built.Image[2][i]);
            seam += ColorSpace.DeltaE76(tile, ColorSpace.SrgbToLab(clean[0][i], clean[1][i], clean[2][i]));
            seamCount++;
        }
        Assert.True(seamCount > 200, $"seam texels {seamCount}");
        Assert.True(seam / seamCount < 3, $"seam dE {seam / seamCount:0.00}");
    }

    private static Lab Lab(double[] v) => new(v[0], v[1], v[2]);

    [Fact]
    public void Where_the_feather_lies_on_replaced_islands_the_graft_edge_is_reported_as_not_measured()
    {
        // The placeholder block of the test above, through the job: the fan is taken from the donor, so the
        // opening zone's feather has no torso skin to meet. The edge measure is null with a note, never NaN.
        var setup = Files();
        var torso = TargetTorso();
        for (var y = 0; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                if (!(x >= 170 && x <= 340 && y >= 244 && y <= 280) && !(x <= 56 && y >= 320 && y <= 384))
                    continue;
                var i = y * N + x;
                torso[0][i] = 0.47f;
                torso[1][i] = 0.50f;
                torso[2][i] = 0.60f;
            }
        }
        ImageIO.SavePng(torso, setup.Torso[TextureSlots.Diffuse]);
        var direct = GenitalTileBuilder.BuildDiffuse(torso, GenitalMaskTests.Genitals(), Masks(), GenitalTileLayout.For(Masks()), GenitalTileOptions.Default with { Dither = false });
        var result = Run(setup, "out");
        var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("Look_genitals_report_", StringComparison.Ordinal)).Path))!;
        var tone = report["tone"]!;

        Assert.True(direct.Report.ReplacedIslands > 0);
        Assert.Equal(0L, direct.Report.EdgeTexels);
        Assert.Equal(0L, (long)tone["edgeTexels"]!);
        Assert.Null(tone["edgeDeltaE"]);
        Assert.Null(tone["edgeDeltaEBefore"]);
        Assert.Contains(report["notes"]!.AsArray(), n => ((string)n!).Contains("graft edge isn't measured", StringComparison.Ordinal));
        Assert.Contains(direct.Report.Lines(), l => l.StartsWith("graft edge dE: n/a", StringComparison.Ordinal));
        Assert.Equal("n/a", direct.Report.EdgeSummary);
        Assert.DoesNotContain(direct.Report.Lines(), l => l.Contains("NaN", StringComparison.Ordinal));
        Assert.DoesNotContain("NaN", File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("Look_genitals_report_", StringComparison.Ordinal)).Path), StringComparison.Ordinal);
        Assert.True((long)tone["seamTexels"]! == 0 ? tone["seamDeltaE"] is null : (double)tone["seamDeltaE"]! >= 0);
    }

    [Fact]
    public void A_report_with_nothing_measured_says_n_a_not_NaN()
    {
        var report = new GenitalToneReport { TorsoSkin = [70, 10, 2], DonorSkin = [60, 16, 18], TonedSkin = [70, 10, 2] };
        Assert.Equal("n/a", report.EdgeSummary);
        Assert.Equal("n/a", report.SeamSummary);
        Assert.DoesNotContain(report.Lines(), l => l.Contains("NaN", StringComparison.Ordinal));
    }

    [Fact]
    public void Mucosa_takes_only_a_share_of_the_hue_turn_on_a_torso_of_another_hue()
    {
        // A pink torso (hue near 10 degrees, far from the fixture donor's): the transfer turns the hue a long way.
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);
        var donor = GenitalMaskTests.Genitals();
        var torso = new PlanarImage(N, N, 3);
        for (var i = 0; i < N * N; i++)
        {
            int x = i % N, y = i / N;
            var noise = 1.5 * Math.Sin(x * 0.37 + y * 0.61) * Math.Cos(x * 0.13 - y * 0.29);
            var (r, g, b) = ColorSpace.LabToSrgb(new Lab(72 + 2 * noise, 11 + noise, 2 + 0.5 * noise));
            torso[0][i] = (float)r;
            torso[1][i] = (float)g;
            torso[2][i] = (float)b;
        }
        var options = GenitalTileOptions.Default with { Dither = false };
        var full = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { MucosaHueShift = 1 });
        var half = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options);
        var none = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { MucosaHueShift = 0 });
        var turn = full.Report.HueShift;
        Assert.True(Math.Abs(turn) > 15, $"the fixture should turn the hue a long way (turn {turn:0.0})");
        Assert.Equal(0.5, GenitalTileOptions.Default.MucosaHueShift);

        static double Hue(PlanarImage image, int i)
        {
            var x = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
            return Math.Atan2(x.B, x.A) * 180 / Math.PI;
        }
        static double Chroma(PlanarImage image, int i)
        {
            var x = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
            return Math.Sqrt(x.A * x.A + x.B * x.B);
        }
        double fullHue = 0, halfHue = 0, noneHue = 0, fullChroma = 0, halfChroma = 0;
        var count = 0;
        for (var i = 0; i < N * N; i++)
        {
            if (masks.Inner[i] < 1f || full.Mucosa[i] < 1f)
                continue;
            fullHue += Hue(full.Image, i);
            halfHue += Hue(half.Image, i);
            noneHue += Hue(none.Image, i);
            fullChroma += Chroma(full.Image, i);
            halfChroma += Chroma(half.Image, i);
            count++;
        }
        Assert.True(count > 5000);
        fullHue /= count;
        halfHue /= count;
        noneHue /= count;
        // Half the turn sits half way; none keeps the donor's mucosa hue (as toned, before the turn).
        Assert.True(Math.Abs(halfHue - fullHue - (-turn / 2)) < 3, $"mucosa hue {fullHue:0.0} (full), {halfHue:0.0} (half), turn {turn:0.0}");
        Assert.True(Math.Abs(noneHue - fullHue - (-turn)) < 4, $"mucosa hue {fullHue:0.0} (full), {noneHue:0.0} (none), turn {turn:0.0}");
        // Only the hue moves: chroma (and lightness) stay the reduced rule's.
        Assert.True(Math.Abs(halfChroma - fullChroma) / count < 1, $"mucosa chroma {fullChroma / count:0.0} (full), {halfChroma / count:0.0} (half)");

        // Skin-like texels (no mucosa weight) are the same whatever the share.
        for (var i = 0; i < N * N; i++)
        {
            if (layout.Alpha[i] > 0f && half.Mucosa[i] == 0f)
            {
                for (var c = 0; c < 3; c++)
                    Assert.Equal(full.Image[c][i], half.Image[c][i]);
            }
        }
    }

    [Fact]
    public void Where_the_zone_reaches_the_graft_border_the_paste_meets_the_torso_there_and_the_gutter_is_not_pasted()
    {
        // The zone runs over the ring's lower border into the gutter (as round VaM's anus patch): the feather
        // lies off the mesh, so the paste is at full strength right up to where the graft meets the body.
        var built = Masks();
        var opening = (float[])built.Opening.Clone();
        for (var y = 400; y < 480; y++)
        {
            for (var x = 140; x < 372; x++)
                opening[y * N + x] = 1f;
        }
        var masks = new GenitalMaskSet(N, built.Graft, built.Inner, built.Ring, opening, built.Islands, built.Holes);
        var layout = GenitalTileLayout.For(masks);
        // A torso that gets darker towards the bottom, so its level at the seam isn't the ring skin's mean.
        var torso = TargetTorso();
        for (var y = 380; y < N; y++)
        {
            for (var x = 0; x < N; x++)
            {
                for (var c = 0; c < 3; c++)
                    torso[c][y * N + x] -= 0.04f * (y - 380) / (N - 380);
            }
        }
        var donor = GenitalMaskTests.Genitals();
        var options = GenitalTileOptions.Default with { Dither = false };
        var anchored = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options);
        var loose = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { SeamBand = 0 });

        Assert.True(anchored.Report.SeamTexels > 100, $"seam texels {anchored.Report.SeamTexels}");
        Assert.True(anchored.Report.SeamDeltaE < 1.5, $"seam dE {anchored.Report.SeamDeltaE:0.00} with the seam band, {loose.Report.SeamDeltaE:0.00} without");
        Assert.True(anchored.Report.SeamDeltaE + 1 < loose.Report.SeamDeltaE,
            $"seam dE {anchored.Report.SeamDeltaE:0.00} with the seam band, {loose.Report.SeamDeltaE:0.00} without");

        // Off the graft the donor isn't pasted: gutter texels beyond the pad's reach keep the torso's value.
        long gutter = 0;
        for (var i = 0; i < N * N; i++)
        {
            if (masks.Graft[i] > 0.5f || masks.Inner[i] > 0.5f)
                continue;
            Assert.Equal(0f, layout.Alpha[i]);
            if (opening[i] <= 0f || layout.PadKeep[i])
                continue;
            gutter++;
            for (var c = 0; c < 3; c++)
                Assert.Equal(torso[c][i], anchored.Image[c][i]);
        }
        Assert.True(gutter > 100, $"gutter texels in the zone beyond the pad: {gutter}");
    }

    /// <summary>T5-6: on a torso clearly paler than the donor, the mucosa gets the choice's living colour; the skin-like paste stays.</summary>
    [Fact]
    public void A_feature_colour_gives_the_mucosa_a_living_colour_on_a_paler_torso()
    {
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);
        var torso = ToneMatchTests.Tan(TargetTorso(), c => new Lab(c.L + 30, c.A, c.B));
        var donor = ToneMatchTests.Tan(GenitalMaskTests.Genitals(), c => new Lab(c.L - 15, c.A, c.B));
        var options = GenitalTileOptions.Default with { Dither = false };
        var plain = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options);
        var same = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { FeatureColour = "skin" });
        var natural = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { FeatureColour = "natural" });
        var vibrant = GenitalTileBuilder.BuildDiffuse(torso, donor, masks, layout, options with { FeatureColour = "vibrant" });
        Assert.Equal(plain.Image[0], same.Image[0]);

        (double L, double C) Inner(PlanarImage image)
        {
            var lab = ColorSpace.SrgbToLab(image);
            double l = 0, c = 0;
            var n = 0;
            for (var i = 0; i < N * N; i++)
            {
                if (masks.Inner[i] < 1f)
                    continue;
                l += lab[0][i];
                c += Math.Sqrt(lab[1][i] * lab[1][i] + lab[2][i] * lab[2][i]);
                n++;
            }
            return (l / n, c / n);
        }
        var (p, q, v) = (Inner(plain.Image), Inner(natural.Image), Inner(vibrant.Image));
        Assert.True(q.L < p.L && v.C > q.C + 3 && q.C >= p.C - 0.5, $"plain {p}, natural {q}, vibrant {v}");

        // Outside the paste and its pad nothing changes.
        for (var i = 0; i < N * N; i++)
        {
            if (layout.Alpha[i] <= 0f && !layout.PadKeep[i])
                Assert.Equal(plain.Image[0][i], vibrant.Image[0][i]);
        }

        // A torso no paler than the donor: nothing to bring back.
        var level = GenitalTileBuilder.BuildDiffuse(TargetTorso(), GenitalMaskTests.Genitals(), masks, layout, options with { FeatureColour = "vibrant" });
        Assert.Equal(GenitalTileBuilder.BuildDiffuse(TargetTorso(), GenitalMaskTests.Genitals(), masks, layout, options).Image[0], level.Image[0]);
        Assert.Throws<ArgumentException>(() => (options with { FeatureColour = "look" }).Validate());
    }

    [Fact]
    public void Same_job_gives_the_same_bytes()
    {
        var setup = Files();
        var first = Run(setup, "a");
        var second = Run(setup, "b");

        // The job copy next to the outputs names its own output folder; everything else is the same.
        var a = first.Files.Select(f => Path.GetFileName(f.Path)).Where(f => !f.StartsWith("job_", StringComparison.Ordinal)).Order().ToList();
        var b = second.Files.Select(f => Path.GetFileName(f.Path)).Where(f => !f.StartsWith("job_", StringComparison.Ordinal)).Order().ToList();
        Assert.Equal(a, b); // hash names: same bytes
        Assert.Equal(5, first.Files.Count(f => f.Path.EndsWith(".png", StringComparison.Ordinal))); // D, S, G, N and the review sheet
    }

    [Fact]
    public void A_donor_without_specular_takes_the_islands_from_FemaleBase_and_a_torso_without_one_writes_none()
    {
        var setup = Files(donorSgn: false);
        var result = Run(setup, "out");
        var masks = Masks();
        var layout = GenitalTileLayout.For(masks);
        var femaleBaseS = ImageIO.Load(Path.Combine(setup.FemaleBase, "genitalsS.png")).Image;
        var torsoG = ImageIO.Load(setup.Torso[TextureSlots.Gloss]).Image;
        var specular = ImageIO.Load(Output(result, "S")).Image;
        var gloss = ImageIO.Load(Output(result, "G")).Image;
        for (var i = 0; i < N * N; i++)
        {
            if (layout.Alpha[i] >= 1f && masks.Graft[i] > 0.5f)
                Assert.Equal(femaleBaseS[0][i], specular[0][i]);
            Assert.Equal(torsoG[0][i], gloss[0][i]); // no gloss anywhere for the islands: the torso's, unchanged
        }
        var report = JsonNode.Parse(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".json", StringComparison.Ordinal) && Path.GetFileName(f.Path).StartsWith("Look_genitals_report", StringComparison.Ordinal)).Path))!;
        var notes = report["notes"]!.AsArray().Select(n => (string)n!).ToList();
        Assert.Contains(notes, n => n.Contains("FemaleBase genitalsS.png"));
        Assert.Contains(notes, n => n.Contains("genitals gloss map is the torso's unchanged"));

        var bareSetup = Files(donorSgn: true, torsoSgn: false);
        var bare = Run(bareSetup, "bare");
        var maps = bare.Files.Select(f => Path.GetFileName(f.Path)).Where(f => f.StartsWith("Look_genitals_", StringComparison.Ordinal) && !f.Contains("review") && f.EndsWith(".png", StringComparison.Ordinal)).ToList();
        Assert.Single(maps);
        Assert.StartsWith("Look_genitals_D_", maps[0]);
    }

    [Fact]
    public void A_torso_map_as_donor_is_refused_and_outputs_stay_out_of_the_inputs()
    {
        var setup = Files(donorSgn: false);
        var torsoAsDonor = setup with { Donor = new() { [TextureSlots.Diffuse] = setup.Torso[TextureSlots.Diffuse] } };
        var error = Assert.Throws<JobException>(() => Run(torsoAsDonor, "out"));
        Assert.Contains("can't be used", error.Message);

        var job = GenitalsTileJob.Create(setup.Template, setup.Torso, setup.Donor, "x", setup.FemaleBase);
        job.Output = Path.Combine(setup.FemaleBase, "out");
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, _temp.Path));
        job.Output = Path.Combine(Path.GetDirectoryName(setup.Torso[TextureSlots.Diffuse])!, "out");
        Assert.Throws<JobRefusedException>(() => JobRunner.Run(job, _temp.Path));
    }

    [Theory]
    [InlineData("G8_Look_torso_D", "G8_Look_genitals")]
    [InlineData("torsoD", "genitals")]
    [InlineData("skin", "genitals")]
    public void Output_names_follow_the_torso(string torso, string expected) =>
        Assert.Equal(expected, GenitalsTileJob.OutputName(null, torso));

    [Fact]
    public void The_tile_goes_into_the_look_preset_with_VaMs_auto_blend_off()
    {
        var setup = Files();
        var tile = Run(setup, "tile");
        var preset = Path.Combine(Directory.CreateDirectory(_temp.File("preset")).FullName, "Look.vap");
        File.WriteAllText(preset, """
            { "setUnlistedParamsToDefault" : "true", "storables" : [
              { "id" : "geometry", "character" : "Female 1" },
              { "id" : "textures", "torsoDiffuseUrl" : "", "autoBlendGenitalTextures" : "true", "autoBlendGenitalSpecGlossNormalTextures" : "true" } ] }
            """);
        var maps = new List<KeyValuePair<string, string>>
        {
            new("torsoDiffuse", setup.Torso[TextureSlots.Diffuse]),
            new("genitalsDiffuse", Output(tile, "D")),
            new("genitalsNormal", Output(tile, "N")),
        };

        var withTile = Textures(RunLook(LookJob.Create(preset, "Tester", "Tile", maps, genitalsTile: true), "look"));
        var folder = "Custom/Atom/Person/Textures/VarManager/Tester/Tile/";
        Assert.StartsWith(folder + "genitalsDiffuse_", (string)withTile["genitalsDiffuseUrl"]!);
        Assert.StartsWith(folder + "genitalsNormal_", (string)withTile["genitalsNormalUrl"]!);
        Assert.Equal("false", (string)withTile["autoBlendGenitalTextures"]!);
        Assert.Equal("false", (string)withTile["autoBlendGenitalSpecGlossNormalTextures"]!);

        // A tile with only the diffuse leaves VaM's specular, gloss and normal blend on (the ring follows the torso's).
        var diffuseOnly = Textures(RunLook(LookJob.Create(preset, "Tester", "Tile", maps.Take(2), genitalsTile: true), "look-d"));
        Assert.Equal("false", (string)diffuseOnly["autoBlendGenitalTextures"]!);
        Assert.Equal("true", (string)diffuseOnly["autoBlendGenitalSpecGlossNormalTextures"]!);

        // Without the switch the preset's blend settings stay as they were.
        var without = Textures(RunLook(LookJob.Create(preset, "Tester", "Tile", maps), "look-plain"));
        Assert.Equal("true", (string)without["autoBlendGenitalTextures"]!);
        Assert.StartsWith(folder + "genitalsDiffuse_", (string)without["genitalsDiffuseUrl"]!);

        // T11-8d: the run's report gives the four genitals slots, in VaM's order, for the look job.
        var slots = GenitalsTileJob.Slots(tile);
        Assert.Equal(["genitalsDiffuseUrl", "genitalsSpecularUrl", "genitalsGlossUrl", "genitalsNormalUrl"], slots.Select(s => s.Key));
        Assert.Equal(Output(tile, "D"), slots[0].Value);
        Assert.Equal(Output(tile, "N"), slots[3].Value);
        var fromSlots = Textures(RunLook(LookJob.Create(preset, "Tester", "Slots", [new("torsoDiffuseUrl", setup.Torso[TextureSlots.Diffuse]), .. slots], genitalsTile: true), "look-slots"));
        Assert.Equal("false", (string)fromSlots["autoBlendGenitalSpecGlossNormalTextures"]!);
        Assert.Empty(GenitalsTileJob.Slots(new JobResult(new JobFile(), _temp.Path, [])));
    }

    private string RunLook(JobFile job, string output)
    {
        job.Output = _temp.File(output);
        var result = JobRunner.Run(job, _temp.Path);
        return File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("Preset_", StringComparison.Ordinal)).Path);
    }

    private static JsonObject Textures(string preset) =>
        JsonNode.Parse(preset)!["storables"]!.AsArray().Select(s => s!.AsObject()).Single(s => (string)s["id"]! == "textures");
}
