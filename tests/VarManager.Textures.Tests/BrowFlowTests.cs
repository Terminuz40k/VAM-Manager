using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Brows;
using VarManager.Textures.Daz;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// The brow flow field (T4-3) on the synthetic body (<see cref="SyntheticBody"/>). A thick brow band
/// is painted above each eye. Its medial half carries painted strands along a known direction field
/// (rays from a point under the brow, or circles around it), its lateral half isotropic noise. The
/// checks compare the flow against the painted field's own geometry, never against numbers the
/// algorithm produced: where the strands are clear the flow is the painted direction; where the
/// texture has no direction it is the template. Controls: fidelity 0 (template only) misses the
/// painted field, and turning the painted strands by 90° turns the flow with them.
/// </summary>
[Collection(LargeImages.Name)]
public class BrowFlowTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<BrowFlowTests>>
{
    internal const int Resolution = 2048;

    private const float HeadX = SyntheticBody.EyeX - 1.3f, TailX = SyntheticBody.EyeX + 1.3f;

    private const float BandY = SyntheticBody.EyeY + 1.85f, BandHalf = 0.45f;

    /// <summary>The stripes give way to noise this far (cm) from the head along the band.</summary>
    private const float Split = 1.3f;

    private const float SkinL = 70f, BrowL = 40f, StrandAmplitude = 10f, NoiseAmplitude = 8f;

    /// <summary>Painted strands start this many texels under (in the image, +y) the band's centre, and their count around it.</summary>
    private const float CenterDrop = 80f;

    private const int Rays = 120;

    private static MaskRuleSet Rules() =>
        MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticBody.Rules)), "synthetic-rules.json", ["body"]);

    internal sealed record Scene(UvTileMaps Maps, float[] Left, float[] Right, float[] Exclude);

    private static readonly CacheDictionary<bool, Scene> Scenes = [];

    internal static Scene Build(bool mirrorLayout)
    {
        lock (Scenes)
        {
            if (Scenes.TryGetValue(mirrorLayout, out var scene))
                return scene;
            var (geometry, uvSet) = SyntheticBody.Load();
            if (mirrorLayout)
            {
                for (var i = 0; i < uvSet.UvCount; i++)
                    uvSet.Uvs[2 * i] = 1f - uvSet.Uvs[2 * i];
            }
            var maps = UvTileMapBuilder.Build(geometry, uvSet, SyntheticBody.Tile, Resolution);
            var generator = new RegionMaskGenerator(geometry, Rules(), SyntheticBody.SkinGroups);
            var left = generator.Generate(maps, "brow_L")[0];
            var right = generator.Generate(maps, "brow_R")[0];
            var exclude = BrowDetector.EyeExclusion(maps, generator.Landmarks.Get("eye", 1), generator.Landmarks.Get("eye", -1),
                BrowDetectionOptions.Default.EyeMarginCm, left.Zip(right, Math.Max).ToArray());
            return Scenes[mirrorLayout] = new Scene(maps, left, right, exclude);
        }
    }

    private static bool InBand(Vector3 p, out float a)
    {
        a = MathF.Abs(p.X) - HeadX;
        return a >= 0 && a <= TailX - HeadX && MathF.Abs(p.Y - BandY) <= BandHalf;
    }

    /// <summary>Where the painted strands of each side radiate from (texels): under the band's texel centroid.</summary>
    private static Dictionary<int, (float X, float Y)> Centers(UvTileMaps maps)
    {
        var sums = new Dictionary<int, (double X, double Y, int N)> { [1] = (0, 0, 0), [-1] = (0, 0, 0) };
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (!BrowDetector.TexelPosition(maps, i % Resolution, i / Resolution, out var p) || !InBand(p, out _))
                continue;
            var side = Math.Sign(p.X);
            var (sx, sy, n) = sums[side];
            sums[side] = (sx + i % Resolution, sy + i / Resolution, n + 1);
        }
        return sums.ToDictionary(kv => kv.Key, kv => ((float)(kv.Value.X / kv.Value.N), (float)(kv.Value.Y / kv.Value.N + CenterDrop)));
    }

    /// <summary>The painted strand direction (a line, unsigned) at texel (x, y): along the ray from the centre, or along the circle round it.</summary>
    private static (float X, float Y) Painted(float x, float y, (float X, float Y) center, bool circles)
    {
        float dx = x - center.X, dy = y - center.Y;
        var r = MathF.Sqrt(dx * dx + dy * dy);
        (dx, dy) = (dx / r, dy / r);
        return circles ? (-dy, dx) : (dx, dy);
    }

    internal static PlanarImage Paint(UvTileMaps maps, bool circles = false, bool strands = true, float amplitude = StrandAmplitude)
    {
        var centers = Centers(maps);
        var plane = new float[maps.TexelCount];
        Parallel.For(0, Resolution, y =>
        {
            for (var x = 0; x < Resolution; x++)
            {
                var i = y * Resolution + x;
                var lightness = SkinL;
                if (BrowDetector.TexelPosition(maps, x, y, out var p) && InBand(p, out var a))
                {
                    lightness = BrowL;
                    if (a < Split && strands)
                    {
                        var c = centers[Math.Sign(p.X)];
                        float dx = x - c.X, dy = y - c.Y;
                        // Rays: the phase runs round the centre; circles: it runs outward (period 7 px).
                        var phase = circles ? 2 * MathF.PI * MathF.Sqrt(dx * dx + dy * dy) / 7f : Rays * MathF.Atan2(dy, dx);
                        lightness += amplitude * MathF.Cos(phase);
                    }
                    else if (a >= Split)
                    {
                        lightness += NoiseAmplitude * (2 * Hash(x, y) - 1);
                    }
                }
                plane[i] = Grey(lightness);
            }
        });
        return PlanarImage.FromPlanes(Resolution, Resolution, plane, (float[])plane.Clone(), (float[])plane.Clone());
    }

    /// <summary>Deterministic white noise in 0 .. 1.</summary>
    private static float Hash(int x, int y)
    {
        var h = (uint)(x * 73856093) ^ (uint)(y * 19349663);
        h ^= h >> 13;
        h *= 0x5bd1e995;
        h ^= h >> 15;
        return (h & 0xFFFFFF) / (float)0xFFFFFF;
    }

    private static float Grey(float lightness)
    {
        var f = (lightness + 16) / 116.0;
        return (float)Color.ColorSpace.LinearToSrgb(f * f * f);
    }

    internal static BrowDetection Detect(Scene scene, PlanarImage image)
    {
        var detection = BrowDetector.Detect(image, scene.Maps, scene.Left, scene.Right, null, scene.Exclude);
        Assert.All(detection.Brows, b => Assert.True(b.Found, b.NotFound));
        return detection;
    }

    /// <summary>
    /// Mask texels at least <paramref name="inset"/> texels from the mask's edge, inside the painted
    /// band and clear of the stripes/noise boundary: (index into the field, tile x, y, side, a).
    /// </summary>
    private static List<(int I, int X, int Y, int Side, float A)> Interior(Scene scene, BrowDetection detection, BrowFlowField field, float inset)
    {
        var result = new List<(int, int, int, int, float)>();
        foreach (var brow in detection.Brows)
        {
            var outside = brow.Mask.Select(v => v <= 0.5f).ToArray();
            var distance = DistanceTransform.Compute(outside, Resolution, Resolution).Distance;
            for (var y = field.Y; y < field.Y + field.Height; y++)
            {
                for (var x = field.X; x < field.X + field.Width; x++)
                {
                    var j = y * Resolution + x;
                    if (distance[j] < inset || !BrowDetector.TexelPosition(scene.Maps, x, y, out var p) || !InBand(p, out var a))
                        continue;
                    if (MathF.Abs(a - Split) < 0.25f || a < 0.2f || a > TailX - HeadX - 0.2f)
                        continue;
                    var i = field.IndexOf(x, y);
                    if (i >= 0 && field.Owner[i] == brow.Side)
                        result.Add((i, x, y, brow.Side, a));
                }
            }
        }
        return result;
    }

    private static float LineError(float ax, float ay, float bx, float by) =>
        MathF.Acos(Math.Clamp(MathF.Abs(ax * bx + ay * by), 0f, 1f)) * 180f / MathF.PI;

    private static float Percentile(List<float> values, double p)
    {
        var sorted = values.Order().ToList();
        return sorted[Math.Clamp((int)(p * (sorted.Count - 1)), 0, sorted.Count - 1)];
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PaintedStrands_AreFollowed_AndNoiseFallsBackToTheTemplate(bool mirrorLayout, bool circles)
    {
        var scene = Build(mirrorLayout);
        var image = Paint(scene.Maps, circles);
        var detection = Detect(scene, image);
        // Without the perpendicular fade: this measures how well every painted angle is read,
        // including those nearly across the template (see PerpendicularLines_FadeToTheTemplate).
        var field = BrowFlow.Compute(image, scene.Maps, detection, NoFade);
        var template = BrowFlow.Compute(image, scene.Maps, detection, new BrowFlowOptions { Fidelity = 0 });
        var centers = Centers(scene.Maps);

        var interior = Interior(scene, detection, field, 12f);
        var strands = interior.Where(t => t.A < Split).ToList();
        var noise = interior.Where(t => t.A >= Split).ToList();
        Assert.True(strands.Count > 2000 && noise.Count > 2000, $"{strands.Count} strand and {noise.Count} noise texels");

        // Strands: the flow is the painted direction (as a line), and its sign agrees with the template.
        var errors = new List<float>();
        var templateErrors = new List<float>();
        var coherent = 0;
        foreach (var (i, x, y, side, _) in strands)
        {
            var (px, py) = Painted(x, y, centers[side], circles);
            errors.Add(LineError(field.DirectionX[i], field.DirectionY[i], px, py));
            templateErrors.Add(LineError(template.DirectionX[i], template.DirectionY[i], px, py));
            coherent += field.Weight[i] >= 0.99f ? 1 : 0;
            Assert.True(field.DirectionX[i] * field.TemplateX[i] + field.DirectionY[i] * field.TemplateY[i] >= 0);
        }
        var share = coherent / (double)strands.Count;
        output.WriteLine($"strands: {strands.Count} texels, w = 1 on {share:P1}, error mean {errors.Average():0.00}°, " +
            $"95th {Percentile(errors, 0.95):0.00}°; template only mean {templateErrors.Average():0.0}°");
        Assert.True(share > 0.9, $"Only {share:P1} of the strand texels are coherent.");
        Assert.True(errors.Average() < 4f, $"Mean error {errors.Average():0.00}°.");
        Assert.True(Percentile(errors, 0.95) < 10f, $"95th percentile error {Percentile(errors, 0.95):0.00}°.");

        // Noise: no direction to read, so the flow is the template.
        var turns = noise.Select(t => LineError(field.DirectionX[t.I], field.DirectionY[t.I], field.TemplateX[t.I], field.TemplateY[t.I])).ToList();
        var measured = noise.Count(t => field.Weight[t.I] >= 0.5f) / (double)noise.Count;
        output.WriteLine($"noise: {noise.Count} texels, mean coherence {noise.Average(t => field.Coherence[t.I]):0.000}, " +
            $"w >= 0.5 on {measured:P1}, turn from the template mean {turns.Average():0.00}°, 95th {Percentile(turns, 0.95):0.00}°");
        // White noise has a few chance streaks (coherence about 0.5 in a few percent of texels), so
        // the mean turn isn't 0, but the typical texel keeps the template.
        Assert.True(turns.Average() < 5f, $"The flow turns {turns.Average():0.00}° from the template on noise.");
        Assert.True(Percentile(turns, 0.5) < 1f, $"Median turn {Percentile(turns, 0.5):0.00}° on noise.");
        Assert.True(measured < 0.05, $"{measured:P1} of the noise texels follow the measurement.");

        // Control: the template alone does not match the painted rays, so the match above is the measurement's.
        if (!circles)
            Assert.True(templateErrors.Average() > 20f, $"The template alone is {templateErrors.Average():0.0}° from the rays: the test can't tell.");
    }

    private static readonly BrowFlowOptions NoFade = new() { PerpendicularFade = 0 };

    [Fact]
    public void PerpendicularLines_FadeToTheTemplate()
    {
        // Painted rays cross the template at every angle. Where they are within 55 degrees of it the
        // flow is the paint; nearly across it (sign a coin toss), the flow stays near the template.
        var scene = Build(false);
        var image = Paint(scene.Maps);
        var detection = Detect(scene, image);
        var field = BrowFlow.Compute(image, scene.Maps, detection);
        var unfaded = BrowFlow.Compute(image, scene.Maps, detection, NoFade);
        var centers = Centers(scene.Maps);
        List<float> nearErrors = [], acrossTurns = [], unfadedTurns = [];
        foreach (var (i, x, y, side, _) in Interior(scene, detection, field, 12f).Where(t => t.A < Split))
        {
            var (px, py) = Painted(x, y, centers[side], false);
            var offTemplate = LineError(field.TemplateX[i], field.TemplateY[i], px, py);
            if (offTemplate < 55f)
                nearErrors.Add(LineError(field.DirectionX[i], field.DirectionY[i], px, py));
            else if (offTemplate > 85f)
            {
                acrossTurns.Add(LineError(field.DirectionX[i], field.DirectionY[i], field.TemplateX[i], field.TemplateY[i]));
                unfadedTurns.Add(LineError(unfaded.DirectionX[i], unfaded.DirectionY[i], unfaded.TemplateX[i], unfaded.TemplateY[i]));
            }
        }
        output.WriteLine($"within 55°: {nearErrors.Count} texels, error mean {nearErrors.Average():0.00}°; " +
            $"beyond 85°: {acrossTurns.Count} texels, turn from the template mean {acrossTurns.Average():0.00}° (without the fade {unfadedTurns.Average():0.00}°)");
        Assert.True(nearErrors.Count > 300 && acrossTurns.Count > 100);
        Assert.True(nearErrors.Average() < 4f);
        // The fade goes to 0 at 90 degrees: the turn there is small, and far below the unfaded one.
        Assert.True(acrossTurns.Average() < 20f);
        Assert.True(acrossTurns.Average() < 0.25 * unfadedTurns.Average());
    }

    [Fact]
    public void TurningThePaintedStrands_TurnsTheFlow()
    {
        // Rays and circles cross at right angles everywhere: the flow on one is about 90° from the
        // other's, so the flow reads the paint, not the brow's shape.
        var scene = Build(false);
        var rays = Paint(scene.Maps, circles: false);
        var circles = Paint(scene.Maps, circles: true);
        var a = BrowFlow.Compute(rays, scene.Maps, Detect(scene, rays), NoFade);
        var detection = Detect(scene, circles);
        var b = BrowFlow.Compute(circles, scene.Maps, detection, NoFade);
        var strands = Interior(scene, detection, b, 12f).Where(t => t.A < Split).ToList();
        var angles = strands.Select(t => LineError(a.DirectionX[a.IndexOf(t.X, t.Y)], a.DirectionY[a.IndexOf(t.X, t.Y)], b.DirectionX[t.I], b.DirectionY[t.I])).ToList();
        output.WriteLine($"rays vs circles: mean {angles.Average():0.0}°, 5th percentile {Percentile(angles, 0.05):0.0}°");
        Assert.True(angles.Average() > 80f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Template_IsAHerringbone_OnTheBody(bool mirrorLayout)
    {
        // A uniform brow (nothing to measure) and fidelity 0. The checks are in 3D through the
        // frame map: up on the body is +y, lateral is away from the midline.
        var scene = Build(mirrorLayout);
        var image = Paint(scene.Maps, strands: false);
        var detection = Detect(scene, image);
        var field = BrowFlow.Compute(image, scene.Maps, detection, new BrowFlowOptions { Fidelity = 0 });
        var texelMm = detection.TexelMm;
        int below = 0, above = 0, head = 0, tail = 0;
        foreach (var brow in detection.Brows)
        {
            var spine = brow.Spine!;
            for (var y = field.Y; y < field.Y + field.Height; y++)
            {
                for (var x = field.X; x < field.X + field.Width; x++)
                {
                    var i = field.IndexOf(x, y);
                    if (field.Owner[i] != brow.Side || brow.Mask[y * Resolution + x] <= 0.5f)
                        continue;
                    var (t, d) = spine.Project(x, y);
                    var triangle = scene.Maps.Triangle[y * Resolution + x];
                    var fu = new Vector3(scene.Maps.FrameU[3 * triangle], scene.Maps.FrameU[3 * triangle + 1], scene.Maps.FrameU[3 * triangle + 2]);
                    var fv = new Vector3(scene.Maps.FrameV[3 * triangle], scene.Maps.FrameV[3 * triangle + 1], scene.Maps.FrameV[3 * triangle + 2]);
                    // Texel +x is +U, texel +y is −V.
                    var direction = field.DirectionX[i] * fu - field.DirectionY[i] * fv;
                    var up = direction.Y;
                    var lateral = brow.Side * direction.X;
                    var dMm = d * texelMm;
                    if (t is > 0.3f and < 0.7f && dMm < -1.5f)
                    {
                        Assert.True(up > 0 && lateral > 0, $"{brow.SideName} below the spine at t {t:0.00}: up {up:0.00}, lateral {lateral:0.00}");
                        below++;
                    }
                    else if (t is > 0.3f and < 0.7f && dMm > 1.5f)
                    {
                        Assert.True(up < 0 && lateral > 0, $"{brow.SideName} above the spine at t {t:0.00}: up {up:0.00}, lateral {lateral:0.00}");
                        above++;
                    }
                    else if (t < 0.04f)
                    {
                        Assert.True(up > 0 && up > MathF.Abs(lateral), $"{brow.SideName} head at t {t:0.00}: up {up:0.00}, lateral {lateral:0.00}");
                        head++;
                    }
                    else if (t > 0.92f)
                    {
                        Assert.True(lateral > 0 && up < 0 && MathF.Abs(up) < lateral, $"{brow.SideName} tail at t {t:0.00}: up {up:0.00}, lateral {lateral:0.00}");
                        tail++;
                    }
                }
            }
        }
        output.WriteLine($"below {below}, above {above}, head {head}, tail {tail}");
        Assert.True(below > 500 && above > 500 && head > 20 && tail > 20);
    }

    [Fact]
    public void TemplateAngle_FollowsTheZones_AndIsContinuousAlongTheSpine()
    {
        var o = BrowFlowOptions.Default;
        Assert.Equal(o.HeadAngleMedial, BrowFlow.TemplateAngle(o, 0, 0, 1), 3);
        Assert.Equal(o.BodyAngleBelow, BrowFlow.TemplateAngle(o, 0.5f, -10, 1), 3);
        Assert.Equal(o.BodyAngleAbove, BrowFlow.TemplateAngle(o, 0.5f, 10, 1), 3);
        Assert.Equal((o.BodyAngleAbove + o.BodyAngleBelow) / 2, BrowFlow.TemplateAngle(o, 0.5f, 0, 1), 3);
        Assert.Equal(o.TailAngleEnd, BrowFlow.TemplateAngle(o, 1, 5, 1), 3);
        var tailMid = BrowFlow.TemplateAngle(o, 0.92f, -5, 1);
        Assert.InRange(tailMid, o.TailAngleEnd, o.TailAngleStart);
        foreach (var d in new[] { -5f, 0f, 5f })
        {
            var previous = BrowFlow.TemplateAngle(o, 0, d, 1);
            for (var k = 1; k <= 1000; k++)
            {
                var a = BrowFlow.TemplateAngle(o, k / 1000f, d, 1);
                Assert.True(MathF.Abs(a - previous) < 1.5f, $"jump of {a - previous:0.00}° at t {k / 1000f:0.000}, distance {d}");
                previous = a;
            }
        }
    }

    [Fact]
    public void MeasuredWeight_RisesWithCoherenceAndContrast_ScaledByFidelity()
    {
        var o = BrowFlowOptions.Default;
        Assert.Equal(0f, BrowFlow.MeasuredWeight(o, 0.3f, 5));
        Assert.Equal(0.5f, BrowFlow.MeasuredWeight(o, 0.5f, 5), 5);
        Assert.Equal(1f, BrowFlow.MeasuredWeight(o, 0.9f, 5));
        Assert.Equal(0.25f, BrowFlow.MeasuredWeight(new BrowFlowOptions { Fidelity = 0.5f }, 0.5f, 5), 5);
        Assert.Equal(0f, BrowFlow.MeasuredWeight(o, float.NaN, 5));
        // Faint streaks: coherent but below the contrast floor.
        Assert.Equal(0f, BrowFlow.MeasuredWeight(o, 0.9f, o.ContrastLow));
        Assert.Equal(0.5f, BrowFlow.MeasuredWeight(o, 0.9f, o.ContrastLow + o.ContrastRange / 2), 5);
        Assert.Equal(1f, BrowFlow.MeasuredWeight(new BrowFlowOptions { ContrastLow = 0, ContrastRange = 0 }, 0.9f, 0));
        Assert.Equal(1f, BrowFlow.PerpendicularFade(o, 50 * MathF.PI / 180));
        Assert.Equal(0f, BrowFlow.PerpendicularFade(o, MathF.PI / 2), 5);
        Assert.Equal(1f, BrowFlow.PerpendicularFade(NoFade, MathF.PI / 2));
    }

    [Fact]
    public void FaintStrands_KeepTheTemplate()
    {
        // The same rays painted at a tenth of the contrast: as coherent, but too faint to be strands.
        var scene = Build(false);
        var image = Paint(scene.Maps, amplitude: StrandAmplitude / 10);
        var detection = Detect(scene, image);
        var field = BrowFlow.Compute(image, scene.Maps, detection);
        var strands = Interior(scene, detection, field, 12f).Where(t => t.A < Split).ToList();
        var coherent = strands.Count(t => field.Coherence[t.I] > 0.7f) / (double)strands.Count;
        var turns = strands.Select(t => LineError(field.DirectionX[t.I], field.DirectionY[t.I], field.TemplateX[t.I], field.TemplateY[t.I])).ToList();
        output.WriteLine($"faint rays: coherence > 0.7 on {coherent:P1}, turn from the template mean {turns.Average():0.00}°");
        Assert.True(coherent > 0.9);
        Assert.True(turns.Average() < 1f);
    }

    [Fact]
    public void Flow_IsDeterministic_AndDefinedOnlyNearTheBrows()
    {
        var scene = Build(false);
        var image = Paint(scene.Maps);
        var detection = Detect(scene, image);
        var a = BrowFlow.Compute(image, scene.Maps, detection);
        var b = BrowFlow.Compute(image, scene.Maps, detection);
        Assert.Equal(a.DirectionX, b.DirectionX);
        Assert.Equal(a.DirectionY, b.DirectionY);
        Assert.Equal(a.Weight, b.Weight);

        var reachPx = BrowFlowOptions.Default.ReachMm / detection.TexelMm;
        foreach (var brow in detection.Brows)
        {
            var distance = DistanceTransform.Compute(brow.Mask, Resolution, Resolution).Distance;
            for (var y = a.Y; y < a.Y + a.Height; y++)
            {
                for (var x = a.X; x < a.X + a.Width; x++)
                {
                    var i = a.IndexOf(x, y);
                    if (a.Owner[i] == brow.Side)
                    {
                        Assert.True(distance[y * Resolution + x] <= reachPx + 0.01f);
                        var length = a.DirectionX[i] * a.DirectionX[i] + a.DirectionY[i] * a.DirectionY[i];
                        Assert.Equal(1f, length, 3);
                    }
                    else if (brow.Mask[y * Resolution + x] > 0.5f)
                    {
                        Assert.Fail($"{brow.SideName}: mask texel ({x}, {y}) has no flow.");
                    }
                }
            }
        }
        Assert.True(a.TryGetDirection(detection.Left.Spine!.Evaluate(0.5f).X, detection.Left.Spine!.Evaluate(0.5f).Y, out _, out _));
        Assert.False(a.TryGetDirection(a.X - 5, a.Y - 5, out _, out _));
    }

    [Theory]
    [InlineData("fidelity", 1.5f)]
    [InlineData("headEnd", float.NaN)]
    [InlineData("tailStart", 0.1f)]
    [InlineData("coherenceRange", 0f)]
    [InlineData("reachMm", -1f)]
    [InlineData("bodyAngleAbove", 120f)]
    public void Options_RejectBadValues(string name, float value)
    {
        var options = name switch
        {
            "fidelity" => new BrowFlowOptions { Fidelity = value },
            "headEnd" => new BrowFlowOptions { HeadEnd = value },
            "tailStart" => new BrowFlowOptions { TailStart = value },
            "coherenceRange" => new BrowFlowOptions { CoherenceRange = value },
            "reachMm" => new BrowFlowOptions { ReachMm = value },
            _ => new BrowFlowOptions { BodyAngleAbove = value },
        };
        var e = Assert.Throws<ArgumentException>(options.Validate);
        Assert.Contains(name, e.Message);
    }

    // The job ------------------------------------------------------------------------------

    private const string FaceRules = """
        {
          "landmarks": { "eye": { "method": "opening", "sided": true, "groups": [ "Sclera" ] } },
          "masks": [
            { "name": "brow_search", "tiles": [ "face" ], "sided": true, "feather": 0.4,
              "regions": [ [ { "box": "eye", "lateral": [ -1.5, 1.5 ], "up": [ 1.2, 2.5 ] }, { "group": [ "Face" ] } ] ] }
          ]
        }
        """;

    internal static (string Figure, string UvSet, string Rules, string Diffuse) FaceFiles(TempDir temp)
    {
        var (figure, uv) = SyntheticBody.Json();
        figure = figure.Replace("\"Torso\", \"Nipples\", \"Sclera\", \"Ears\"", "\"Face\", \"Lips\", \"Sclera\", \"Nostrils\"", StringComparison.Ordinal);
        Directory.CreateDirectory(temp.File("daz"));
        var figurePath = temp.File(Path.Combine("daz", "SyntheticFace.dsf"));
        var uvPath = temp.File(Path.Combine("daz", "SyntheticUv.dsf"));
        File.WriteAllText(figurePath, figure);
        File.WriteAllText(uvPath, uv);
        var rules = temp.File("face-rules.json");
        File.WriteAllText(rules, FaceRules);

        var geometry = DsfReader.LoadGeometry(figurePath);
        var maps = UvTileMapBuilder.Build(geometry, DsfReader.LoadUvSet(uvPath), VamTileTable.Default["face"], 512);
        var plane = new float[maps.TexelCount];
        for (var i = 0; i < plane.Length; i++)
        {
            var inBand = BrowDetector.TexelPosition(maps, i % 512, i / 512, out var p) && InBand(p, out _);
            plane[i] = Grey(inBand ? BrowL + StrandAmplitude * MathF.Cos(i % 512 * 1.3f) : SkinL);
        }
        var diffuse = temp.File(Path.Combine("textures", "face.png"));
        Directory.CreateDirectory(Path.GetDirectoryName(diffuse)!);
        ImageIO.SavePng(PlanarImage.FromPlanes(512, 512, plane, (float[])plane.Clone(), (float[])plane.Clone()), diffuse);
        return (figurePath, uvPath, rules, diffuse);
    }

    private static JobFile Job(string output, IEnumerable<string> inputs, params (string Name, JsonNode Value)[] parameters)
    {
        var job = new JobFile { Type = BrowFlowJob.TypeName, Output = output, Inputs = [.. inputs] };
        foreach (var (name, value) in parameters)
            job.Parameters[name] = value;
        return job;
    }

    [Fact]
    public void Job_IsRegistered()
    {
        Assert.Contains(BrowFlowJob.TypeName, JobRegistry.CreateDefault().Types);
    }

    [Fact]
    public void Job_WritesOverlaysFlowMapAndRecord_AndRepeatsByteForByte()
    {
        using var temp = new TempDir();
        var (figure, uv, rules, diffuse) = FaceFiles(temp);
        var job = Job(temp.File("out"), [figure, uv, diffuse], ("rules", rules), ("minAreaMm2", 5), ("fidelity", 0.8));
        var first = JobRunner.Run(job, temp.Path);
        var names = first.Files.Select(f => Path.GetFileName(f.Path)).ToList();
        foreach (var prefix in new[] { "face_brow_flow_overlay_", "face_brow_flow_template_", "face_brow_flow_" })
            Assert.Contains(names, n => n.StartsWith(prefix, StringComparison.Ordinal));

        var record = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => f.Path.EndsWith(".json", StringComparison.Ordinal)
            && Path.GetFileName(f.Path).StartsWith("face_brow_flow_", StringComparison.Ordinal)).Path))!;
        Assert.Equal(0.8, record["parameters"]!["fidelity"]!.GetValue<double>(), 5);
        foreach (var brow in record["brows"]!.AsArray())
        {
            Assert.True(brow!["found"]!.GetValue<bool>(), brow["notFound"]?.ToString());
            Assert.True(brow["maskTexels"]!.GetValue<int>() > 0);
        }

        var map = ImageIO.Load(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("face_brow_flow_", StringComparison.Ordinal)
            && !Path.GetFileName(f.Path).StartsWith("face_brow_flow_overlay", StringComparison.Ordinal)
            && !Path.GetFileName(f.Path).StartsWith("face_brow_flow_template", StringComparison.Ordinal)
            && f.Path.EndsWith(".png", StringComparison.Ordinal)).Path).Image;
        Assert.Equal(512, map.Width);
        var defined = Enumerable.Range(0, map.PixelCount).Where(i => MathF.Abs(map[0][i] - 0.5f) > 0.01f || MathF.Abs(map[1][i] - 0.5f) > 0.01f).ToList();
        Assert.NotEmpty(defined);
        Assert.All(defined.Take(200), i =>
        {
            float x = 2 * map[0][i] - 1, y = 2 * map[1][i] - 1;
            Assert.InRange(x * x + y * y, 0.98f, 1.02f);
        });

        job.Output = temp.File("out2");
        var second = JobRunner.Run(job, temp.Path);
        static List<string> Outputs(JobResult result) =>
            result.Files.Select(f => f.Path).Where(p => !Path.GetFileName(p).StartsWith("job_", StringComparison.Ordinal)).ToList();
        var a = Outputs(first);
        var b = Outputs(second);
        Assert.Equal(a.Select(Path.GetFileName), b.Select(Path.GetFileName));
        for (var k = 0; k < a.Count; k++)
            Assert.Equal(File.ReadAllBytes(a[k]), File.ReadAllBytes(b[k]));
    }

    [Theory]
    [InlineData("fidelity", "2")]
    [InlineData("coherenceLow", "NaN")]
    [InlineData("threshold", "NaN")]
    [InlineData("reachMm", "-1")]
    public void Job_RejectsBadParameters(string name, string value)
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(temp.File("in"));
        var inputs = new[] { "a.dsf", "b.dsf", "c.png" }.Select(f => temp.File(Path.Combine("in", f))).ToArray();
        foreach (var file in inputs)
            File.WriteAllText(file, "");
        var job = Job(temp.File("out"), inputs, (name, JsonValue.Create(value)));
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, temp.Path));
        Assert.Contains(name, e.Message);
        Assert.StartsWith(BrowFlowJob.TypeName, e.Message, StringComparison.Ordinal);
    }
}
