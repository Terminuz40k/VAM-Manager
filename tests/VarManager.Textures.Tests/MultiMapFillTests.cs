using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>T3-3 multi-map sync: <see cref="MultiMapFill"/> on procedural tiles (SPEC 5.3).</summary>
public class MultiMapFillTests(ITestOutputHelper output)
{
    private const int Size = 256;

    // --- base exclusion (T7-4) -------------------------------------------------------------------

    [Fact]
    public void A_base_exclusion_keeps_a_bright_neighbour_out_of_the_replace_base()
    {
        // Flat grey skin with a hole and a bright disc touching it. Without the exclusion the
        // membrane takes the disc as boundary and brightens the hole's side next to it; with the
        // disc excluded the hole fills grey. The disc never donates (exclusion) either way.
        const float grey = 0.5f;
        var image = new PlanarImage(Size, Size, 3);
        foreach (var plane in image.Planes)
            Array.Fill(plane, grey);
        var hole = HarmonicFillTests.Disk(Size, Size, 128, 128, 16);
        var bright = HarmonicFillTests.Disk(Size, Size, 152, 128, 12);
        for (var i = 0; i < bright.Length; i++)
        {
            if (bright[i] > 0.5f && hole[i] <= 0.5f)
            {
                foreach (var plane in image.Planes)
                    plane[i] = 1f;
            }
        }
        var constraints = new DonorConstraints { Exclusion = bright };
        double Worst(MultiMapFillOptions options)
        {
            var result = MultiMapFill.Fill([new FillMap(FillMapKind.Diffuse, image)], hole, constraints, options);
            var worst = 0.0;
            for (var i = 0; i < hole.Length; i++)
            {
                if (hole[i] > 0.5f && bright[i] <= 0.5f)
                    worst = Math.Max(worst, Math.Abs(result.Images[0][0][i] - grey));
            }
            return worst;
        }
        var without = Worst(Options());
        var with = Worst(Options() with { BaseExclusion = bright });
        output.WriteLine($"largest change from grey in the hole: {without:0.0000} without the base exclusion, {with:0.0000} with it");
        Assert.True(without > 0.05, "the bright disc didn't tint the base; the test sets nothing up");
        Assert.True(with < 0.01, $"the excluded disc still tints the base by {with:0.0000}");
    }

    // --- texture rule 3: nothing outside the grown mask changes ----------------------------------

    [Fact]
    public void Texels_outside_the_dilated_mask_are_bit_identical_in_every_map()
    {
        var tile = ProceduralTile.Create(Size, seed: 3);
        var result = MultiMapFill.Fill(tile.Maps(), tile.Mask, new DonorConstraints { Islands = tile.Islands }, Options());

        Assert.Equal(0, result.Match.Check.Violations);
        Assert.Equal(0, result.Match.Unfilled);
        var region = result.Region;
        var islandOutside = 0;
        var gutterOutside = 0;
        for (var k = 0; k < tile.Sources.Length; k++)
        {
            PlanarImage before = tile.Sources[k], after = result.Images[k];
            Assert.Equal(before.Channels, after.Channels);
            for (var i = 0; i < before.PixelCount; i++)
            {
                if (region[i] > 0)
                    continue;
                if (tile.Islands[i] >= 0)
                {
                    // Island texels outside the grown mask: always bit-identical.
                    for (var c = 0; c < before.Channels; c++)
                        Assert.Equal(BitConverter.SingleToInt32Bits(before[c][i]), BitConverter.SingleToInt32Bits(after[c][i]));
                    islandOutside++;
                }
                else if (result.Footprint[i] == 0)
                {
                    // Gutter texels beyond the re-pad ring round the edit: bit-identical too.
                    for (var c = 0; c < before.Channels; c++)
                        Assert.Equal(BitConverter.SingleToInt32Bits(before[c][i]), BitConverter.SingleToInt32Bits(after[c][i]));
                    gutterOutside++;
                }
            }
        }
        // The mask reaches the island edge, so the gutter next to it was re-padded (texture rule 4),
        // only within the pad radius of the edit.
        Assert.True(result.PaddedTexels > 0);
        var reach = Morphology.Dilate(region, Size, Size, result.PadRadius, StructuringElement.Square);
        for (var i = 0; i < region.Length; i++)
        {
            if (result.Footprint[i] > 0 && region[i] == 0)
            {
                Assert.True(tile.Islands[i] < 0 && reach[i] > 0.5f);
                Assert.NotEqual(0f, result.Images[0][1][i]); // the black gutter took island colour
            }
            Assert.True(region[i] == 0 || tile.Islands[i] >= 0);
        }
        output.WriteLine($"region {region.Count(v => v > 0)} texels, padded {result.PaddedTexels}, unchanged island {islandOutside / 4}, unchanged gutter {gutterOutside / 4} per map");
    }

    [Fact]
    public void The_dilated_mask_and_feather_are_as_set()
    {
        var tile = ProceduralTile.Create(Size, seed: 3);
        var result = MultiMapFill.Fill(tile.Maps(), tile.Mask, new DonorConstraints { Islands = tile.Islands }, Options() with { Dilate = 3, Feather = 4 });
        var hole = tile.Mask.Select((v, i) => v > 0.5f && tile.Islands[i] >= 0 ? 1f : 0f).ToArray();
        var grown = Morphology.Dilate(hole, Size, Size, 3);
        for (var i = 0; i < hole.Length; i++)
        {
            Assert.Equal(grown[i] > 0.5f && tile.Islands[i] >= 0 ? 1f : 0f, result.Region[i]);
            if (hole[i] > 0)
                Assert.Equal(1f, result.Alpha[i]);
            else if (result.Region[i] == 0)
                Assert.Equal(0f, result.Alpha[i]);
            else
                Assert.InRange(result.Alpha[i], 0f, 1f);
        }
        // The ring blends: some texels part-way.
        Assert.Contains(result.Alpha, a => a is > 0.05f and < 0.95f);
    }

    // --- policies ------------------------------------------------------------------------------

    [Fact]
    public void With_policy_keep_the_normal_base_layer_is_unchanged_inside_the_mask()
    {
        // SPEC 5.2's base layer: the slopes masked-blurred at σ_shape over the island. Measured on
        // the output as written (8-bit PNG), against the source, inside the mask.
        var tile = ProceduralTile.Create(Size, seed: 5);
        const float shape = 16f;
        var constraints = new DonorConstraints { Islands = tile.Islands };
        var keep = MultiMapFill.Fill(tile.Maps(normalPolicy: BasePolicy.Keep), tile.Mask, constraints, Options() with { ShapeSigma = shape });
        var uncorrected = MultiMapFill.Fill(tile.Maps(normalPolicy: BasePolicy.Keep), tile.Mask, constraints, Options() with { ShapeSigma = shape, BaseCorrectionPasses = 0 });
        var replace = MultiMapFill.Fill(tile.Maps(normalPolicy: BasePolicy.Replace), tile.Mask, constraints, Options() with { ShapeSigma = shape });

        var keepShift = ResplitBaseChange(tile, Png8(keep.Images[1]), shape);
        var uncorrectedShift = ResplitBaseChange(tile, Png8(uncorrected.Images[1]), shape);
        var replaceShift = ResplitBaseChange(tile, Png8(replace.Images[1]), shape);
        // The strands are gone: the slopes inside the mask changed a lot.
        var detailChange = NormalSlopes.AngleDegrees(NormalSlopes.Decode(tile.Normal), NormalSlopes.Decode(keep.Images[1]))
            .Where((_, i) => tile.Mask[i] > 0.5f && tile.Islands[i] >= 0).Max();
        output.WriteLine($"normal base shift inside the mask (re-split of the 8-bit output at sigma {shape}): keep {keepShift:0.0000} deg " +
            $"(engine's own check {keep.NormalBaseShiftDegrees:0.0000}), keep without correction {uncorrectedShift:0.000} deg, replace {replaceShift:0.000} deg; " +
            $"largest texel change (keep) {detailChange:0.0} deg");
        Assert.True(keepShift < 0.1, $"keep moved the base by {keepShift:0.0000} degrees");
        Assert.True(keep.NormalBaseShiftDegrees < 0.1);
        Assert.True(uncorrectedShift > keepShift);
        Assert.True(replaceShift > 1, $"replace should flatten the bump under the hole, moved it {replaceShift:0.0000} degrees");
        Assert.True(detailChange > 10);
    }

    [Fact]
    public void Internal_consistency_output_is_base_plus_blended_donor_detail_without_correction()
    {
        // Not an acceptance measure (it holds by construction): with the base correction off, the
        // output minus the detail the fill put in is the source's base, so the composite, blend and
        // encode don't distort it.
        var tile = ProceduralTile.Create(Size, seed: 5);
        const float shape = 16f;
        var keep = MultiMapFill.Fill(tile.Maps(normalPolicy: BasePolicy.Keep), tile.Mask, new DonorConstraints { Islands = tile.Islands },
            Options() with { ShapeSigma = shape, BaseCorrectionPasses = 0 });
        var angle = RecoveredBaseChange(tile, keep, shape);
        output.WriteLine($"recovered base vs source base: {angle:0.000000} deg");
        Assert.True(angle < 0.001);
    }

    [Fact]
    public void One_correspondence_drives_every_map()
    {
        // Specular and gloss are copies of diffuse R and G: with the same policy and σ, they must
        // come out as the same copies (one correspondence, no bald-but-bumpy skin).
        var tile = ProceduralTile.Create(Size, seed: 7);
        var diffuse = tile.Diffuse;
        var spec = PlanarImage.FromPlanes(Size, Size, (float[])diffuse[0].Clone());
        var gloss = PlanarImage.FromPlanes(Size, Size, (float[])diffuse[1].Clone());
        var maps = new List<FillMap>
        {
            new(FillMapKind.Diffuse, diffuse),
            new(FillMapKind.Normal, tile.Normal),
            new(FillMapKind.Specular, spec),
            new(FillMapKind.Gloss, gloss),
        };
        var result = MultiMapFill.Fill(maps, tile.Mask, new DonorConstraints { Islands = tile.Islands }, Options());
        var maxDiff = 0f;
        for (var i = 0; i < diffuse.PixelCount; i++)
        {
            maxDiff = Math.Max(maxDiff, Math.Abs(result.Images[2][0][i] - result.Images[0][0][i]));
            maxDiff = Math.Max(maxDiff, Math.Abs(result.Images[3][0][i] - result.Images[0][1][i]));
        }
        output.WriteLine($"largest specular/gloss vs diffuse difference: {maxDiff:g3}");
        Assert.True(maxDiff < 1e-5f);
    }

    // --- normal rotation -----------------------------------------------------------------------

    [Fact]
    public void Normal_detail_is_rotated_by_the_frame_angle_between_donor_and_target()
    {
        var tile = ProceduralTile.Create(Size, seed: 9, islands: false);
        const float degrees = 15f;
        var phi = degrees * MathF.PI / 180f;
        // Top half: frame (x, y). Bottom half: turned 15 degrees about the normal.
        var frame = Frame(Size, i => i / Size < Size / 2 ? 0f : phi);
        // The hole is in the top half; every other top-half texel is excluded, so donors come from below.
        var exclusion = Enumerable.Range(0, Size * Size).Select(i => i / Size < Size / 2 + 4 ? 1f : 0f).ToArray();
        var mask = HarmonicFillTests.Disk(Size, Size, Size / 2, Size / 2 - 30, 12);
        var constraints = new DonorConstraints { Frame = frame, Exclusion = exclusion, DonorRadius = 120 };
        var maps = new List<FillMap> { new(FillMapKind.Normal, tile.Normal, BasePolicy.Keep) };
        // Rotation is off by default; this checks the option. Base correction off, so the output is
        // exactly base + (rotated) donor detail.
        var options = Options() with { ShapeSigma = 8, BaseCorrectionPasses = 0 };
        var rotated = MultiMapFill.Fill(maps, mask, constraints, options with { RotateNormals = true });
        var plain = MultiMapFill.Fill(maps, mask, constraints, options);

        Assert.Equal(0, rotated.Match.Check.Violations);
        Assert.Equal(0, rotated.Match.Unfilled);
        Assert.Equal(degrees, rotated.MaxRotationDegrees, 2);
        Assert.Equal(0f, plain.MaxRotationDegrees);
        // Same correspondence either way; the rotation is the only difference.
        Assert.Equal(rotated.Match.Correspondence.Donor, plain.Match.Correspondence.Donor);

        var source = NormalSlopes.Decode(tile.Normal);
        var island = Enumerable.Repeat(1f, Size * Size).ToArray();
        var layers = NormalSlopes.Split(source, island, 8);
        var outRotated = NormalSlopes.Decode(rotated.Images[0]);
        var outPlain = NormalSlopes.Decode(plain.Images[0]);
        var donor = rotated.Match.Correspondence.Donor;
        var (sin, cos) = MathF.SinCos(phi);
        float errRotated = 0, errPlain = 0;
        var checkedTexels = 0;
        for (var i = 0; i < donor.Length; i++)
        {
            if (mask[i] <= 0.5f)
                continue;
            var d = donor[i];
            float dp = layers.Detail[0][d], dq = layers.Detail[1][d];
            float ep = layers.Base[0][i] + dp * cos - dq * sin, eq = layers.Base[1][i] + dp * sin + dq * cos;
            errRotated = Math.Max(errRotated, Math.Max(Math.Abs(outRotated[0][i] - ep), Math.Abs(outRotated[1][i] - eq)));
            errPlain = Math.Max(errPlain, Math.Max(Math.Abs(outPlain[0][i] - layers.Base[0][i] - dp), Math.Abs(outPlain[1][i] - layers.Base[1][i] - dq)));
            checkedTexels++;
        }
        output.WriteLine($"{checkedTexels} texels: rotated detail error {errRotated:g3}, unrotated detail error {errPlain:g3}");
        Assert.True(errRotated < 1e-3f, $"rotated detail off by {errRotated}");
        Assert.True(errPlain < 1e-3f, $"unrotated detail off by {errPlain}");
        // And the two differ: rotation did something measurable.
        var spread = Enumerable.Range(0, donor.Length).Where(i => mask[i] > 0.5f)
            .Max(i => Math.Abs(outRotated[0][i] - outPlain[0][i]) + Math.Abs(outRotated[1][i] - outPlain[1][i]));
        Assert.True(spread > 0.01f);
    }

    [Fact]
    public void Frame_angle_is_signed_counterclockwise()
    {
        var frame = Frame(2, i => i == 0 ? 0f : 0.3f);
        Assert.Equal(0.3f, MultiMapFill.FrameAngle(frame, 0, 1), 4);
        Assert.Equal(-0.3f, MultiMapFill.FrameAngle(frame, 1, 0), 4);
        Assert.Equal(0f, MultiMapFill.FrameAngle(frame, 1, 1), 6);
    }

    // --- donor rules: frame map, other edit masks, exclusion masks ----------------------------

    [Fact]
    public void A_donor_across_a_frame_turn_is_refused()
    {
        var tile = ProceduralTile.Create(Size, seed: 11, islands: false);
        // A fold at x = Size/2: right of it +U turns 90 degrees out of the surface plane.
        var frame = FoldFrame(Size);
        var mask = HarmonicFillTests.Disk(Size, Size, Size / 2 - 12, Size / 2, 9);
        var maps = tile.Maps();
        var options = Options();
        var withFrame = MultiMapFill.Fill(maps, mask, new DonorConstraints { Frame = frame, DonorRadius = 60 }, options);
        var without = MultiMapFill.Fill(maps, mask, new DonorConstraints { DonorRadius = 60 }, options);

        int Across(MultiMapFillResult r) => r.Match.Correspondence.Donor.Count(d => d >= 0 && d % Size >= Size / 2);
        output.WriteLine($"donors across the fold: with frame map {Across(withFrame)}, without {Across(without)} (of {withFrame.Match.Targets})");
        Assert.Equal(0, withFrame.Match.Check.Violations);
        Assert.Equal(0, withFrame.Match.Unfilled);
        Assert.Equal(0, Across(withFrame));
        Assert.True(Across(without) > 0, "the control run should take some donors across the fold, or this test proves nothing");
        // And the rule checker agrees: the unconstrained correspondence breaks the frame rule.
        var rules = new DonorRules(Size, Size, withFrame.Region, new DonorConstraints { Frame = frame, DonorRadius = 60 });
        Assert.True(rules.Check(without.Match.Correspondence).Violations > 0);
    }

    [Fact]
    public void No_donor_lies_in_another_edit_mask_or_an_exclusion_mask()
    {
        var tile = ProceduralTile.Create(Size, seed: 13, islands: false);
        var mask = HarmonicFillTests.Disk(Size, Size, 128, 128, 10);
        var otherEdit = HarmonicFillTests.Disk(Size, Size, 150, 128, 14);
        var exclusionA = HarmonicFillTests.Plane(Size, Size, (x, y) => y < 120 ? 1f : 0f);
        var exclusionB = HarmonicFillTests.Plane(Size, Size, (x, y) => x < 110 ? 1f : 0f);
        var combined = new float[Size * Size];
        foreach (var plane in new[] { otherEdit, exclusionA, exclusionB })
        {
            for (var i = 0; i < combined.Length; i++)
                combined[i] = Math.Max(combined[i], plane[i]);
        }
        var result = MultiMapFill.Fill(tile.Maps(), mask, new DonorConstraints { Exclusion = combined, DonorRadius = 60 }, Options());
        var free = MultiMapFill.Fill(tile.Maps(), mask, new DonorConstraints { DonorRadius = 60 }, Options());

        int InMasks(MultiMapFillResult r) => r.Match.Correspondence.Donor.Count(d => d >= 0 && (otherEdit[d] > 0.5f || exclusionA[d] > 0.5f || exclusionB[d] > 0.5f));
        output.WriteLine($"donors in edit/exclusion masks: with them passed {InMasks(result)}, without {InMasks(free)}");
        Assert.Equal(0, result.Match.Unfilled);
        Assert.Equal(0, InMasks(result));
        Assert.True(InMasks(free) > 0);
    }

    [Fact]
    public void The_per_island_split_matches_a_whole_tile_masked_blur_up_to_the_island_edge()
    {
        // Regression (found by the keep test): the split used to crop at the island's own edge, and
        // the blur's clamped border then repeated edge texels where the tile has gutter.
        var tile = ProceduralTile.Create(Size, seed: 17);
        var hole = tile.Mask.Select((v, i) => v > 0.5f && tile.Islands[i] >= 0 ? 1f : 0f).ToArray();
        var rules = new DonorRules(Size, Size, hole, new DonorConstraints { Islands = tile.Islands });
        var known = Enumerable.Range(0, hole.Length).Select(i => tile.Islands[i] >= 0 && hole[i] == 0 ? 1f : 0f).ToArray();
        const float sigma = 6f;
        var split = PatchFill.SplitPerIsland(tile.Diffuse, known, rules, sigma, 9);
        var weight = Enumerable.Range(0, hole.Length).Select(i => tile.Islands[i] == 0 ? known[i] : 0f).ToArray();
        var whole = MaskedGaussian.Blur(tile.Diffuse, weight, sigma);
        var compared = 0;
        var worst = 0f;
        for (var i = 0; i < hole.Length; i++)
        {
            if (tile.Islands[i] != 0 || split.Base[0][i] == 0)
                continue;
            compared++;
            for (var c = 0; c < 3; c++)
                worst = Math.Max(worst, Math.Abs(split.Base[c][i] - whole[c][i]));
        }
        output.WriteLine($"{compared} texels compared, largest difference {worst:g3}");
        Assert.True(compared > 1000);
        Assert.True(worst < 1e-5f);
    }

    [Fact]
    public void The_mask_grows_on_its_own_island_only_not_across_a_narrow_gutter()
    {
        const int size = 64;
        // Two islands with a 2-texel gutter (x 31, 32); the mask touches the left island's edge.
        var islands = Enumerable.Range(0, size * size).Select(i => (i % size) switch { < 31 => 0, > 32 => 1, _ => -1 }).ToArray();
        var tile = ProceduralTile.Create(size, seed: 19, islands: false);
        var mask = HarmonicFillTests.Disk(size, size, 28, 32, 4);
        var result = MultiMapFill.Fill(tile.Maps(), mask, new DonorConstraints { Islands = islands, DonorRadius = 30 }, Options() with { Dilate = 4, Feather = 2 });
        var onRight = Enumerable.Range(0, size * size).Count(i => islands[i] == 1 && result.Region[i] > 0);
        var grownLeft = Enumerable.Range(0, size * size).Count(i => islands[i] == 0 && result.Region[i] > 0 && mask[i] <= 0.5f);
        output.WriteLine($"grown texels: left island {grownLeft}, right island {onRight}");
        Assert.Equal(0, onRight);
        Assert.True(grownLeft > 0);
        for (var k = 0; k < tile.Sources.Length; k++)
        {
            for (var i = 0; i < size * size; i++)
            {
                if (islands[i] != 1)
                    continue;
                for (var c = 0; c < tile.Sources[k].Channels; c++)
                    Assert.Equal(BitConverter.SingleToInt32Bits(tile.Sources[k][c][i]), BitConverter.SingleToInt32Bits(result.Images[k][c][i]));
            }
        }
    }

    // --- determinism and validation -----------------------------------------------------------

    [Fact]
    public void Same_seed_same_result()
    {
        var tile = ProceduralTile.Create(128, seed: 15);
        var a = MultiMapFill.Fill(tile.Maps(), tile.Mask, new DonorConstraints { Islands = tile.Islands }, Options());
        var b = MultiMapFill.Fill(tile.Maps(), tile.Mask, new DonorConstraints { Islands = tile.Islands }, Options());
        for (var k = 0; k < a.Images.Count; k++)
        {
            for (var c = 0; c < a.Images[k].Channels; c++)
                Assert.Equal(a.Images[k][c], b.Images[k][c]);
        }
    }

    [Fact]
    public void Bad_inputs_and_parameters_are_refused()
    {
        var tile = ProceduralTile.Create(32, seed: 1, islands: false);
        var maps = tile.Maps();
        var mask = tile.Mask;
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill([], mask));
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill(maps, new float[10]));
        var nanMask = (float[])mask.Clone();
        nanMask[3] = float.NaN;
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill(maps, nanMask));
        var nanMap = tile.Diffuse.Clone();
        nanMap[1][5] = float.NaN;
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill([new FillMap(FillMapKind.Diffuse, nanMap)], mask));
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill([new FillMap(FillMapKind.Diffuse, tile.Diffuse), new FillMap(FillMapKind.Diffuse, tile.Diffuse)], mask));
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill([new FillMap(FillMapKind.Diffuse, tile.Diffuse), new FillMap(FillMapKind.Gloss, new PlanarImage(16, 16, 1))], mask));
        Assert.Throws<ArgumentException>(() => MultiMapFill.Fill([new FillMap(FillMapKind.Normal, new PlanarImage(32, 32, 1))], mask));
        foreach (var bad in new[]
        {
            new MultiMapFillOptions { Dilate = float.NaN },
            new MultiMapFillOptions { Dilate = -1 },
            new MultiMapFillOptions { Feather = float.PositiveInfinity },
            new MultiMapFillOptions { Feather = 300 },
            new MultiMapFillOptions { PadRadius = -1 },
            new MultiMapFillOptions { PadRadius = 65 },
            new MultiMapFillOptions { BaseSigma = float.NaN },
            new MultiMapFillOptions { ShapeSigma = -2 },
            new MultiMapFillOptions { NormalWeight = float.NaN },
            new MultiMapFillOptions { ChromaWeight = -1 },
            new MultiMapFillOptions { LuminanceWeight = 0, ChromaWeight = 0, NormalWeight = 0, ScalarWeight = 0 },
            new MultiMapFillOptions { Harmonic = new HarmonicFillOptions { Tolerance = double.NaN } },
            new MultiMapFillOptions { BaseCorrectionPasses = -1 },
            new MultiMapFillOptions { BaseCorrectionPasses = 129 },
        })
        {
            Assert.Throws<ArgumentException>(() => MultiMapFill.Fill(maps, mask, options: bad));
        }
    }

    // --- helpers -------------------------------------------------------------------------------

    private static MultiMapFillOptions Options() => new() { PatchMatch = new PatchMatchOptions { Seed = 1 } };

    /// <summary>
    /// The largest angle, inside the mask, between the source's normal base layer and the output's
    /// slopes minus the detail the fill put in: alpha · donor detail + (1 − alpha) · own detail.
    /// </summary>
    private static double RecoveredBaseChange(ProceduralTile tile, MultiMapFillResult result, float sigma)
    {
        // The mask is on island 0; the fill splits each island on its own.
        var weight = tile.Islands.Select(id => id == 0 ? 1f : 0f).ToArray();
        var layers = NormalSlopes.Split(NormalSlopes.Decode(tile.Normal), weight, sigma);
        var after = NormalSlopes.Decode(result.Images[1]);
        var donor = result.Match.Correspondence.Donor;
        var worst = 0.0;
        for (var i = 0; i < donor.Length; i++)
        {
            if (tile.Mask[i] <= 0.5f || tile.Islands[i] < 0)
                continue;
            var d = donor[i];
            Assert.True(d >= 0);
            var a = result.Alpha[i];
            var p = after[0][i] - a * layers.Detail[0][d] - (1 - a) * layers.Detail[0][i];
            var q = after[1][i] - a * layers.Detail[1][d] - (1 - a) * layers.Detail[1][i];
            worst = Math.Max(worst, NormalSlopes.AngleDegrees(layers.Base[0][i], layers.Base[1][i], p, q));
        }
        return worst;
    }

    /// <summary>The map as an 8-bit PNG would hold it.</summary>
    private static PlanarImage Png8(PlanarImage image) => ImageIO.Load(new MemoryStream(ImageIO.EncodePng(image))).Image;

    /// <summary>The largest angle between the input's and the output's re-split base layers inside the mask.</summary>
    private static double ResplitBaseChange(ProceduralTile tile, PlanarImage outNormal, float sigma)
    {
        var weight = tile.Islands.Select(id => id == 0 ? 1f : 0f).ToArray();
        var before = NormalSlopes.Split(NormalSlopes.Decode(tile.Normal), weight, sigma).Base;
        var after = NormalSlopes.Split(NormalSlopes.Decode(outNormal), weight, sigma).Base;
        var angles = NormalSlopes.AngleDegrees(before, after);
        return Enumerable.Range(0, angles.Length).Where(i => tile.Mask[i] > 0.5f && tile.Islands[i] >= 0).Max(i => angles[i]);
    }

    /// <summary>A frame map whose +U and +V are the x and y axes turned by angle(i) about z.</summary>
    internal static PlanarImage Frame(int size, Func<int, float> angle)
    {
        var frame = new PlanarImage(size, size, 7);
        for (var i = 0; i < size * size; i++)
        {
            var (sin, cos) = MathF.SinCos(angle(i));
            frame[0][i] = cos;
            frame[1][i] = sin;
            frame[3][i] = -sin;
            frame[4][i] = cos;
            frame[6][i] = 1;
        }
        return frame;
    }

    /// <summary>Left half +U = x; right half +U = z (the surface folds 90 degrees at x = size/2). +V = y throughout.</summary>
    internal static PlanarImage FoldFrame(int size)
    {
        var frame = new PlanarImage(size, size, 7);
        for (var i = 0; i < size * size; i++)
        {
            var right = i % size >= size / 2;
            frame[0][i] = right ? 0 : 1;
            frame[2][i] = right ? 1 : 0;
            frame[4][i] = 1;
            frame[6][i] = 1;
        }
        return frame;
    }
}

/// <summary>
/// A procedural tile with all four maps: skin-like diffuse, an 8-bit normal map with a broad bump
/// (shape), pores and a patch of raised hair strands, and specular and gloss that follow the same
/// height. The mask covers the strands. With islands: two islands with a black gutter, the strands
/// on the left island's right edge.
/// </summary>
internal sealed class ProceduralTile
{
    public required PlanarImage Diffuse { get; init; }
    public required PlanarImage Normal { get; init; }
    public required PlanarImage Specular { get; init; }
    public required PlanarImage Gloss { get; init; }
    public required float[] Mask { get; init; }
    public required int[] Islands { get; init; }

    public PlanarImage[] Sources => [Diffuse, Normal, Specular, Gloss];

    public List<FillMap> Maps(BasePolicy? normalPolicy = null) =>
    [
        new(FillMapKind.Diffuse, Diffuse),
        new(FillMapKind.Normal, Normal, normalPolicy),
        new(FillMapKind.Specular, Specular),
        new(FillMapKind.Gloss, Gloss),
    ];

    public static ProceduralTile Create(int size, int seed, bool islands = true)
    {
        var n = size * size;
        var island = new int[n];
        var gutter = Math.Max(4, size / 32);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                int id;
                if (!islands)
                    id = 0;
                else if (y < gutter || y >= size - gutter)
                    id = -1;
                else if (x >= gutter && x < size / 2 - gutter)
                    id = 0;
                else if (x >= size / 2 + gutter && x < size - gutter)
                    id = 1;
                else
                    id = -1;
                island[y * size + x] = id;
            }
        }

        // Hair: short raised strands, all leaning the same way, in a disk.
        float cx = islands ? size / 2 - gutter - size / 16f : size / 2f, cy = size / 2f + size / 10f, r = size / 12f;
        var hair = new float[n];
        var random = new Random(seed);
        for (var s = 0; s < size / 2; s++)
        {
            var a = (float)(random.NextDouble() * 2 * Math.PI);
            var rr = r * MathF.Sqrt((float)random.NextDouble());
            float sx = cx + rr * MathF.Cos(a), sy = cy + rr * MathF.Sin(a);
            var length = size / 40f + (float)random.NextDouble() * size / 40f;
            for (var t = 0f; t <= length; t += 0.5f)
            {
                int x = (int)(sx + 0.8f * t), y = (int)(sy - 0.6f * t);
                if (x >= 0 && y >= 0 && x < size && y < size && (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r)
                    hair[y * size + x] = 1f;
            }
        }

        var height = new float[n];
        var pores = new float[n];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = y * size + x;
                float bx = x - cx - r, by = y - cy;
                var bump = size / 6f * MathF.Exp(-(bx * bx + by * by) / (2 * (size / 5f) * (size / 5f)));
                pores[i] = Noise(x / 2.5f, y / 2.5f, seed) - 0.5f;
                height[i] = bump + 0.6f * pores[i] + 1.2f * hair[i];
            }
        }
        var slopes = NormalSlopes.FromHeight(height, size, size, 1f);
        var normal = Quantize(NormalSlopes.Encode(slopes));
        var diffuse = Quantize(PatchMatchTests.ProceduralSkin(size, size, seed));
        var spec = new PlanarImage(size, size, 1);
        var gloss = new PlanarImage(size, size, 1);
        for (var i = 0; i < n; i++)
        {
            for (var c = 0; c < 3; c++)
                diffuse[c][i] *= 1f - 0.6f * hair[i];
            spec[0][i] = 0.35f + 0.2f * pores[i] - 0.15f * hair[i];
            gloss[0][i] = 0.55f + 0.1f * pores[i] - 0.3f * hair[i];
            if (island[i] < 0)
            {
                foreach (var image in new[] { diffuse, normal, spec, gloss })
                {
                    for (var c = 0; c < image.Channels; c++)
                        image[c][i] = 0f;
                }
            }
        }
        var mask = HarmonicFillTests.Disk(size, size, cx, cy, r + 2);
        return new ProceduralTile
        {
            Diffuse = Quantize(diffuse),
            Normal = normal,
            Specular = Quantize(spec),
            Gloss = Quantize(gloss),
            Mask = mask,
            Islands = island,
        };
    }

    /// <summary>Rounds to 8-bit steps, as a map loaded from a PNG would be.</summary>
    internal static PlanarImage Quantize(PlanarImage image)
    {
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return image;
    }

    internal static float Noise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed), c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
    }

    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            var h = (uint)(x * 374761393 + y * 668265263 + seed * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177;
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }
    }
}
