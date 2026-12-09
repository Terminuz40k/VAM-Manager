using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T3-4: the seam fix-up (SPEC 5.3 step 7) on a hand-built tile with two islands joined by one seam.
/// The step is measured independently of the algorithm: raw texel means right next to the seam on
/// both sides, paired through the seam table, normals compared in one tangent frame.
/// </summary>
public class SeamFixupTests(ITestOutputHelper output)
{
    [Fact]
    public void An_edit_on_one_side_of_a_seam_is_leveled_to_the_untouched_partner()
    {
        var set = SeamPair.Create(oneTile: true);
        var filled = set.Edit(set.Source, aOffset: 1f, bOffset: 0f);
        var before = set.Measure(filled.Images);
        var source = set.Measure(set.Source);

        var fix = SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source)], Options);
        var after = set.Measure(fix.Images[0]);
        Report("filled", before, source);
        Report("fixed", after, source);

        Assert.True(fix.Samples.Length > 10, $"only {fix.Samples.Length} samples touched");
        Assert.Equal(0, fix.SkippedSamples);
        var centre = SeamPair.Samples / 2;
        Assert.True(before.Diffuse[centre] > 20, $"the edit should leave a step: {before.Diffuse[centre]:0.0} levels");
        Assert.True(before.Normal[centre] > 8, $"the edit should tilt the normals: {before.Normal[centre]:0.0} degrees");
        for (var k = 0; k < SeamPair.Samples; k++)
        {
            // No step left beyond what the clean source has (its band straddles a gentle gradient).
            Assert.True(after.Diffuse[k] <= source.Diffuse[k] + 2f, $"sample {k}: diffuse step {after.Diffuse[k]:0.00} levels (source {source.Diffuse[k]:0.00})");
            Assert.True(after.Specular[k] <= source.Specular[k] + 2f, $"sample {k}: specular step {after.Specular[k]:0.00} levels (source {source.Specular[k]:0.00})");
            Assert.True(after.Normal[k] <= source.Normal[k] + 1f, $"sample {k}: normal step {after.Normal[k]:0.00} degrees (source {source.Normal[k]:0.00})");
        }
        foreach (var stats in fix.Maps)
            Assert.True(stats.MeanAfter < 0.2 * stats.MeanBefore, $"{stats.Kind}: {stats.MeanBefore:0.00} -> {stats.MeanAfter:0.00}");

        // Outside the edit and the fix-up's footprint every texel is bit-identical; side B (not edited) doesn't change at all.
        for (var m = 0; m < filled.Images.Count; m++)
        {
            var input = filled.Images[m];
            var result = fix.Images[0][m];
            for (var i = 0; i < input.PixelCount; i++)
            {
                for (var c = 0; c < input.Channels; c++)
                {
                    if (fix.Footprints[0][i] == 0)
                        Assert.Equal(input[c][i], result[c][i]);
                    if (set.Islands[i] == 1)
                        Assert.Equal(input[c][i], result[c][i]);
                }
            }
        }
        // The footprint stays within the falloff (plus the re-pad width) of side A's seam column.
        for (var i = 0; i < fix.Footprints[0].Length; i++)
        {
            if (fix.Footprints[0][i] == 0)
                continue;
            var x = i % SeamPair.Size;
            Assert.InRange(x, SeamPair.AX1 - 1 - (int)Options.Falloff! - 1, SeamPair.AX1 + Options.PadRadius!.Value);
            Assert.True(set.Islands[i] != 1, "the partner island is never touched");
        }
        Assert.True(fix.PaddedTexels > 0, "the gutter next to the corrected texels is re-padded");
    }

    [Fact]
    public void Two_edited_sides_meet_at_their_mean()
    {
        var set = SeamPair.Create(oneTile: true);
        var filled = set.Edit(set.Source, aOffset: 1f, bOffset: -1f);
        var fix = SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source)], Options);
        var source = set.Measure(set.Source);
        var before = set.Measure(filled.Images);
        var after = set.Measure(fix.Images[0]);
        Report("both, fixed", after, source);
        var centre = SeamPair.Samples / 2;
        Assert.True(before.Diffuse[centre] > 40);
        Assert.True(after.Diffuse[centre] <= source.Diffuse[centre] + 2f, $"step {after.Diffuse[centre]:0.00}");
        // Each side moved about half way: the A side's mean at the seam is back near the source's.
        var (aSource, _) = set.SideMeans(set.Source[0], centre);
        var (aBefore, bBefore) = set.SideMeans(filled.Images[0], centre);
        var (aAfter, bAfter) = set.SideMeans(fix.Images[0][0], centre);
        output.WriteLine($"A: source {aSource * 255:0.0}, filled {aBefore * 255:0.0}, fixed {aAfter * 255:0.0}; B: filled {bBefore * 255:0.0}, fixed {bAfter * 255:0.0}");
        Assert.InRange((aAfter - aSource) * 255, -3, 3);
        Assert.True(MathF.Abs(bAfter - bBefore) * 255 > 10, "side B moves too");
    }

    [Fact]
    public void Normals_are_compared_through_the_frame_map_across_a_mirrored_seam()
    {
        var set = SeamPair.Create(oneTile: true);
        var filled = set.Edit(set.Source, aOffset: 1f, bOffset: 0f);
        var source = set.Measure(set.Source);
        var withFrame = set.Measure(SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source)], Options).Images[0]);
        var noFrame = set.Measure(SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source, frame: false)], Options).Images[0]);
        var centre = SeamPair.Samples / 2;
        output.WriteLine($"normal step at the centre: source {source.Normal[centre]:0.00}, with frame {withFrame.Normal[centre]:0.00}, without {noFrame.Normal[centre]:0.00} degrees");
        Assert.True(withFrame.Normal[centre] <= source.Normal[centre] + 1f);
        // Side B's V runs the other way: without the frame map, B's slopes are read in the wrong frame.
        Assert.True(noFrame.Normal[centre] > 5f, "the control run without the frame map should miss the mirrored V");
    }

    [Fact]
    public void Normals_are_compared_through_the_frame_map_across_a_rotated_seam()
    {
        // B's frame is A's turned 90°: the frame map is a rotation, so using it transposed (or
        // inverted) turns B's slopes the wrong way, which a mirrored seam can't show.
        var set = SeamPair.Create(oneTile: true, rotatedB: true);
        var source = set.Measure(set.Source);
        var filled = set.Edit(set.Source, aOffset: 1f, bOffset: 0f);
        var before = set.Measure(filled.Images);
        var fix = SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source)], Options);
        var after = set.Measure(fix.Images[0]);
        var noFrame = set.Measure(SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source, frame: false)], Options).Images[0]);
        Report("rotated, fixed", after, source);
        var centre = SeamPair.Samples / 2;
        output.WriteLine($"normal step at the centre: source {source.Normal[centre]:0.00}, filled {before.Normal[centre]:0.00}, " +
            $"with frame {after.Normal[centre]:0.00}, without {noFrame.Normal[centre]:0.00} degrees");
        Assert.True(source.Normal.Max() < 2f, $"the turned source should have no normal step beyond the gradient across the band: {source.Normal.Max():0.00} degrees");
        Assert.True(before.Normal[centre] > 8, $"the edit should tilt the normals: {before.Normal[centre]:0.0} degrees");
        for (var k = 0; k < SeamPair.Samples; k++)
            Assert.True(after.Normal[k] <= source.Normal[k] + 1f, $"sample {k}: normal step {after.Normal[k]:0.00} degrees (source {source.Normal[k]:0.00})");
        Assert.True(noFrame.Normal[centre] > 5f, "the control run without the frame map should miss the turned frame");

        // The map itself: B (+U = +Y, +V = +X) to A (+U = +X, +V = −Y) carries (p, q) to (q, −p).
        var m = SeamFixup.FrameMap(set.Frame, 64 * SeamPair.Size + SeamPair.BX0, set.Frame, 64 * SeamPair.Size + SeamPair.AX1 - 1)!;
        Assert.Equal([0f, 1f, -1f, 0f], m);
    }

    [Fact]
    public void A_step_the_source_already_had_is_never_leveled()
    {
        // The clean source has a step of 10 levels on diffuse (B brighter). An edit that moves A by
        // one level towards B shrinks it to 9: that is the edit's doing, so it stays; an edit that
        // moves A one level away grows it to 11: the fix-up takes it back to the source's 10.
        var set = SeamPair.Create(oneTile: true, sourceStepB: 10f);
        var source = set.Measure(set.Source);
        var centre = SeamPair.Samples / 2;
        var (aSource, _) = set.SideMeans(set.Source[0], centre);
        Assert.InRange(source.Diffuse[centre], 8f, 12f);
        const float oneLevel = 1f / (0.12f * 255f); // Edit adds 0.12 × offset to diffuse

        var toward = set.Edit(set.Source, aOffset: oneLevel, bOffset: 0f);
        var towardFix = SeamFixup.Fix(set.Table, [set.Tile(0, toward.Images, set.Source)], Options);
        var towardBefore = set.Measure(toward.Images);
        var towardAfter = set.Measure(towardFix.Images[0]);
        var (aToward, _) = set.SideMeans(towardFix.Images[0][0], centre);
        output.WriteLine($"towards B: step source {source.Diffuse[centre]:0.00}, edited {towardBefore.Diffuse[centre]:0.00}, fixed {towardAfter.Diffuse[centre]:0.00}; " +
            $"A moved {(aToward - aSource) * 255:0.00} levels");
        Assert.InRange(towardBefore.Diffuse[centre] - source.Diffuse[centre], -1.2f, -0.8f);
        // The diffuse islands are as the edit left them: the source's step isn't leveled any further.
        for (var i = 0; i < set.Islands.Length; i++)
        {
            if (set.Islands[i] < 0)
                continue;
            for (var c = 0; c < 3; c++)
                Assert.Equal(toward.Images[0][c][i], towardFix.Images[0][0][c][i]);
        }

        var away = set.Edit(set.Source, aOffset: -oneLevel, bOffset: 0f);
        var awayFix = SeamFixup.Fix(set.Table, [set.Tile(0, away.Images, set.Source)], Options);
        var awayBefore = set.Measure(away.Images);
        var awayAfter = set.Measure(awayFix.Images[0]);
        var (aAway, _) = set.SideMeans(awayFix.Images[0][0], centre);
        output.WriteLine($"away from B: step source {source.Diffuse[centre]:0.00}, edited {awayBefore.Diffuse[centre]:0.00}, fixed {awayAfter.Diffuse[centre]:0.00}; " +
            $"A moved {(aAway - aSource) * 255:0.00} levels");
        Assert.InRange(awayBefore.Diffuse[centre] - source.Diffuse[centre], 0.8f, 1.2f);
        // The source's step is kept (not leveled towards 0), and A is back at its source value.
        Assert.InRange(awayAfter.Diffuse[centre] - source.Diffuse[centre], -0.35f, 0.35f);
        Assert.InRange((aAway - aSource) * 255, -0.35f, 0.35f);
    }

    [Fact]
    public void Excess_is_the_part_of_the_step_the_edit_added()
    {
        Assert.Equal(0f, SeamFixup.Excess(9f, 10f));   // shrunk: left
        Assert.Equal(1f, SeamFixup.Excess(11f, 10f));  // grown: back to the source's
        Assert.Equal(-2f, SeamFixup.Excess(-2f, 10f)); // flipped: back to 0, not past it
        Assert.Equal(-1f, SeamFixup.Excess(-11f, -10f));
        Assert.Equal(3f, SeamFixup.Excess(3f, 0f));    // no source step: all of it
    }

    [Fact]
    public void A_seam_between_two_tiles_is_leveled_when_both_tiles_are_given()
    {
        var set = SeamPair.Create(oneTile: false);
        var filled = set.Edit(set.Source, aOffset: 1f, bOffset: 0f);
        var source = set.Measure(set.Source);
        var fix = SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source), set.Tile(1, filled.Images, null)], Options);
        var after = set.Measure(fix.Images[0], fix.Images[1]);
        Report("two tiles, fixed", after, source);
        var centre = SeamPair.Samples / 2;
        Assert.True(after.Diffuse[centre] <= source.Diffuse[centre] + 2f);
        Assert.True(after.Normal[centre] <= source.Normal[centre] + 1f);
        // The partner tile wasn't edited: it comes back as it went in.
        for (var m = 0; m < filled.Images.Count; m++)
        {
            for (var c = 0; c < filled.Images[m].Channels; c++)
                Assert.Equal(filled.Images[m][c], fix.Images[1][m][c]);
        }
        Assert.All(fix.Footprints[1], v => Assert.Equal(0f, v));

        // Without the partner tile the cross-tile samples are counted and left alone.
        var alone = SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source)], Options);
        Assert.Empty(alone.Samples);
        Assert.True(alone.SkippedSamples > 10);
        for (var m = 0; m < filled.Images.Count; m++)
            Assert.Same(filled.Images[m], alone.Images[0][m]);
    }

    [Fact]
    public void Nothing_changes_when_the_edit_misses_the_seam()
    {
        var set = SeamPair.Create(oneTile: true);
        var filled = set.Edit(set.Source, aOffset: 1f, bOffset: 0f, centreX: 30);
        var fix = SeamFixup.Fix(set.Table, [set.Tile(0, filled.Images, set.Source)], Options);
        Assert.Empty(fix.Samples);
        Assert.Equal(0, fix.FixedTexels);
        for (var m = 0; m < filled.Images.Count; m++)
            Assert.Same(filled.Images[m], fix.Images[0][m]);
    }

    [Fact]
    public void Bad_options_and_tiles_are_refused()
    {
        var set = SeamPair.Create(oneTile: true);
        var tile = set.Tile(0, set.Source, null);
        Assert.Throws<ArgumentException>(() => SeamFixup.Fix(set.Table, [tile], new SeamFixOptions { Band = -1 }));
        Assert.Throws<ArgumentException>(() => SeamFixup.Fix(set.Table, [tile], new SeamFixOptions { Falloff = 1000 }));
        Assert.Throws<ArgumentException>(() => SeamFixup.Fix(set.Table, [tile, tile]));
        Assert.Throws<ArgumentException>(() => SeamFixup.Fix(set.Table, [set.Tile(5, set.Source, null)]));
        Assert.Throws<ArgumentException>(() => new SeamFixTile(0, new int[3], [new FillMap(FillMapKind.Diffuse, set.Source[0])]));
    }

    internal static readonly SeamFixOptions Options = new() { Band = 3, Falloff = 12, Smoothing = 1, PadRadius = 2 };

    private void Report(string label, SeamPair.Steps steps, SeamPair.Steps source)
    {
        var c = SeamPair.Samples / 2;
        output.WriteLine($"{label}: centre diffuse {steps.Diffuse[c]:0.00} (source {source.Diffuse[c]:0.00}) levels, specular {steps.Specular[c]:0.00}, " +
            $"normal {steps.Normal[c]:0.00} (source {source.Normal[c]:0.00}) deg; max diffuse {steps.Diffuse.Max():0.00}, max normal {steps.Normal.Max():0.00}");
    }

}

/// <summary>
/// A 128 × 128 tile with two islands sewn together by one seam: A (x 16..59) and B (x 68..111),
/// rows 16..111. On the surface (mm, one texel = 1 mm) A is X = −44..0, B is X = 0..44, and the
/// seam is X = 0. B is laid out upside down (its +V points the other way in 3D), as mirrored UV
/// layouts are. Every map is a smooth function of the 3D point, so the clean source has no step.
/// With <c>oneTile</c> false, A is on tile 0 and B on tile 1 (same texel positions). With
/// <c>rotatedB</c>, B's tangent frame is turned 90° instead (+U = +Y, +V = +X: the same handedness
/// as A's, so the frame map is a rotation, not a mirror). <c>sourceStepB</c> (8-bit levels) is
/// added to B's diffuse, so the clean source has that step at the seam.
/// </summary>
internal sealed class SeamPair
{
    public const int Size = 128;
    public const int AX0 = 16, AX1 = 60, BX0 = 68, BX1 = 112, Y0 = 16, Y1 = 112;
    public const int Samples = Y1 - Y0;

    public required SeamTable Table { get; init; }
    public required int[] Islands { get; init; }
    public required int[] IslandsB { get; init; }
    public required bool OneTile { get; init; }
    public bool RotatedB { get; init; }
    public required PlanarImage Frame { get; init; }
    public required IReadOnlyList<PlanarImage> Source { get; init; }

    /// <summary>The 3D point (mm) of a texel centre and its island (0 = A, 1 = B), or null in the gutter.</summary>
    public static (float X, float Y, int Island)? Surface(int x, int y)
    {
        if (y < Y0 || y >= Y1)
            return null;
        if (x >= AX0 && x < AX1)
            return (x + 0.5f - AX1, y + 0.5f - Y0, 0);
        if (x >= BX0 && x < BX1)
            return (x + 0.5f - BX0, Y1 - (y + 0.5f), 1);
        return null;
    }

    public static float Height(float x, float y) => 2f * MathF.Cos(x / 14f) * MathF.Sin(y / 17f);

    public static SeamPair Create(bool oneTile, bool rotatedB = false, float sourceStepB = 0f)
    {
        const int n = Size * Size;
        var islands = new int[n];
        var islandsB = new int[n];
        Array.Fill(islands, -1);
        Array.Fill(islandsB, -1);
        var frame = new PlanarImage(Size, Size, 7);
        var diffuse = new PlanarImage(Size, Size, 3);
        var specular = new PlanarImage(Size, Size, 1);
        var slopes = new PlanarImage(Size, Size, 2);
        var random = new Random(7);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                var s = Surface(x, y);
                var noise = (float)(random.NextDouble() - 0.5) * 0.01f;
                if (s is null)
                {
                    diffuse[0][i] = diffuse[1][i] = diffuse[2][i] = 0f;
                    slopes[0][i] = slopes[1][i] = 0f;
                    continue;
                }
                var (sx, sy, island) = s.Value;
                if (oneTile || island == 0)
                    islands[i] = island;
                if (!oneTile && island == 1)
                    islandsB[i] = 1;
                diffuse[0][i] = 0.55f + 0.08f * MathF.Sin(sy / 25f) + 0.04f * MathF.Cos(sx / 40f) + noise;
                diffuse[1][i] = 0.42f + 0.05f * MathF.Sin(sy / 31f + 1f) + noise;
                diffuse[2][i] = 0.36f + 0.04f * MathF.Cos(sy / 20f + sx / 60f) + noise;
                if (island == 1)
                {
                    for (var c = 0; c < 3; c++)
                        diffuse[c][i] += sourceStepB / 255f;
                }
                specular[0][i] = 0.3f + 0.1f * MathF.Sin(sy / 22f) + noise;
                // Height gradient in 3D; slopes along each side's own +U and +V.
                const float e = 0.01f;
                var gx = (Height(sx + e, sy) - Height(sx - e, sy)) / (2 * e);
                var gy = (Height(sx, sy + e) - Height(sx, sy - e)) / (2 * e);
                // A: +U = +X, +V = −Y (v grows up the image, Y grows down it). B: +U = +X, +V = +Y.
                var vSign = island == 0 ? -1f : 1f;
                slopes[0][i] = gx;
                slopes[1][i] = vSign * gy;
                frame[0][i] = 1f;
                frame[4][i] = vSign;
                frame[6][i] = 1f;
                if (rotatedB && island == 1)
                {
                    // B turned: +U = +Y, +V = +X, so p is the Y slope and q the X slope.
                    slopes[0][i] = gy;
                    slopes[1][i] = gx;
                    frame[0][i] = 0f;
                    frame[1][i] = 1f;
                    frame[3][i] = 1f;
                    frame[4][i] = 0f;
                }
            }
        }
        var normal = NormalSlopes.Encode(slopes);

        var tileNames = oneTile ? new[] { "torso" } : ["torso", "limbs"];
        var table = new SeamTable(Size, tileNames, ["Torso"],
            [new Seam(0, "test", "torso|" + tileNames[^1], null, Seam.Center, 0, oneTile ? 0 : 1, 0, Samples, Samples, Samples, null)], Samples);
        for (var k = 0; k < Samples; k++)
        {
            var t = k + 0.5f; // Y in mm along the seam
            table.SampleSeam[k] = 0;
            table.TileA[k] = 0;
            table.TileB[k] = oneTile ? 0 : 1;
            table.UvA[2 * k] = AX1 / (float)Size;
            table.UvA[2 * k + 1] = 1f - (Y0 + t) / Size;
            table.UvB[2 * k] = BX0 / (float)Size;
            table.UvB[2 * k + 1] = 1f - (Y1 - t) / Size;
            table.ArcLengthMm[k] = t;
            table.IslandA[k] = 0;
            table.IslandB[k] = 1;
            table.PositionCm[3 * k + 1] = t / 10f;
        }
        table.Validate();
        return new SeamPair { Table = table, Islands = islands, IslandsB = islandsB, OneTile = oneTile, RotatedB = rotatedB, Frame = frame, Source = [diffuse, normal, specular] };
    }

    public SeamFixTile Tile(int tile, IReadOnlyList<PlanarImage> images, IReadOnlyList<PlanarImage>? sources, bool frame = true) =>
        new(tile, OneTile || tile == 0 ? Islands : IslandsB,
            [new FillMap(FillMapKind.Diffuse, images[0]), new FillMap(FillMapKind.Normal, images[1]), new FillMap(FillMapKind.Specular, images[2])],
            sources, frame ? Frame : null);

    public sealed record Edited(IReadOnlyList<PlanarImage> Images, float[] EditA, float[] EditB);

    /// <summary>
    /// What a fill does near the seam: a smooth offset in a disk (full inside radius 8, fading to 0 at
    /// 14) on diffuse, specular and normal slopes, on side A (centred at row 64, column
    /// <paramref name="centreX"/>) and/or the matching spot on side B.
    /// </summary>
    public Edited Edit(IReadOnlyList<PlanarImage> source, float aOffset, float bOffset, int centreX = AX1 - 3)
    {
        var diffuse = source[0].Clone();
        var specular = source[2].Clone();
        var slopes = NormalSlopes.Decode(source[1]);
        var editA = new float[Size * Size];
        var editB = new float[Size * Size];
        var changed = new float[Size * Size];
        const int cy = 64;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                if (Surface(x, y) is not { } s)
                    continue;
                var onA = s.Island == 0;
                var r = onA
                    ? MathF.Sqrt((x - centreX) * (x - centreX) + (y - cy) * (y - cy))
                    : MathF.Sqrt((x - (BX0 + 2)) * (x - (BX0 + 2)) + (y - (Y1 + Y0 - 1 - cy)) * (y - (Y1 + Y0 - 1 - cy)));
                var t = Math.Clamp((r - 8f) / 6f, 0f, 1f);
                var b = r < 14f ? 1f - t * t * (3f - 2f * t) : 0f;
                var amount = onA ? aOffset : bOffset;
                if (b <= 0 || amount == 0)
                    continue;
                (onA ? editA : editB)[i] = b;
                changed[i] = 1f;
                for (var c = 0; c < 3; c++)
                    diffuse[c][i] = Math.Clamp(diffuse[c][i] + 0.12f * amount * b, 0f, 1f);
                specular[0][i] = Math.Clamp(specular[0][i] + 0.15f * amount * b, 0f, 1f);
                slopes[0][i] += 0.2f * amount * b;
                // Against the grain of the height's V slope on side A, so reading side B in the wrong
                // frame (V not flipped) asks for a correction the wrong way.
                slopes[1][i] -= 0.15f * amount * b;
            }
        }
        var normal = NormalMap.Decode(source[1]).EncodeEdited(slopes, changed);
        return new Edited([diffuse, normal, specular], editA, editB);
    }

    public sealed record Steps(float[] Diffuse, float[] Specular, float[] Normal);

    /// <summary>
    /// The step per seam sample from raw texels, independent of the fix-up: the mean of the three
    /// texels next to the seam on each side (A: columns 57..59, B: 68..70, the rows the seam table
    /// pairs). Diffuse and specular: largest channel difference in 8-bit levels. Normals: angle
    /// between the two sides' mean normals, B's slopes turned into A's frame (V flipped).
    /// </summary>
    public Steps Measure(IReadOnlyList<PlanarImage> a, IReadOnlyList<PlanarImage>? b = null)
    {
        b ??= a;
        var diffuse = new float[Samples];
        var specular = new float[Samples];
        var normal = new float[Samples];
        var slopesA = NormalSlopes.Decode(a[1]);
        var slopesB = NormalSlopes.Decode(b[1]);
        for (var k = 0; k < Samples; k++)
        {
            float d = 0;
            for (var c = 0; c < 3; c++)
            {
                var (ma, mb) = Means(a[0][c], b[0][c], k);
                d = Math.Max(d, MathF.Abs(ma - mb));
            }
            diffuse[k] = d * 255f;
            var (sa, sb) = Means(a[2][0], b[2][0], k);
            specular[k] = MathF.Abs(sa - sb) * 255f;
            var (pa, pb) = Means(slopesA[0], slopesB[0], k);
            var (qa, qb) = Means(slopesA[1], slopesB[1], k);
            // B's tilt in 3D, written in A's frame (+U = +X, +V = −Y): mirrored B is (pb, −qb);
            // turned B (+U = +Y, +V = +X) tilts by pb·Y + qb·X, which is (qb, −pb) in A's frame.
            normal[k] = RotatedB
                ? (float)NormalSlopes.AngleDegrees(pa, qa, qb, -pb)
                : (float)NormalSlopes.AngleDegrees(pa, qa, pb, -qb);
        }
        return new Steps(diffuse, specular, normal);
    }

    public (float A, float B) SideMeans(PlanarImage image, int k) => Means(image[0], image[0], k);

    private static (float A, float B) Means(float[] a, float[] b, int k)
    {
        int rowA = Y0 + k, rowB = Y1 - 1 - k;
        float sa = 0, sb = 0;
        for (var d = 1; d <= 3; d++)
        {
            sa += a[rowA * Size + AX1 - d];
            sb += b[rowB * Size + BX0 + d - 1];
        }
        return (sa / 3, sb / 3);
    }
}
