using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T3-4 in the cleanup-fill job: a real fill across a UV seam inside the torso tile of a synthetic
/// .dsf, with the seam fix-up on (the default with .dsf inputs) and off.
/// </summary>
public class CleanupFillSeamTests(ITestOutputHelper output) : IDisposable
{
    private const int Size = 128;
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_fill_across_a_seam_leaves_no_step_and_changes_nothing_else()
    {
        var (figure, uvSet) = SeamSheet.Write(_temp.File("daz"));
        var maps = SeamSheet.Maps(Size);
        var folder = Directory.CreateDirectory(_temp.File("in")).FullName;
        string Save(string name, PlanarImage image)
        {
            var path = Path.Combine(folder, name);
            ImageIO.SavePng(image, path);
            return path;
        }
        var mask = new float[Size * Size];
        foreach (var (x, y) in new[] { SeamSheet.Texel(-0.6f, SeamSheet.MidY), SeamSheet.Texel(0.6f, SeamSheet.MidY) })
        {
            var disk = HarmonicFillTests.Disk(Size, Size, x, y, 8);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = Math.Max(mask[i], disk[i]);
        }
        string[] inputs = [figure, uvSet, Save("diffuse.png", maps[0]), Save("normal.png", maps[1]), Save("specular.png", maps[2]), Save("mask.png", PlanarImage.FromPlanes(Size, Size, mask))];

        JobResult Run(string name, bool? seamFix)
        {
            var job = new JobFile { Type = CleanupFillJob.TypeName, Output = _temp.File(name), Inputs = [.. inputs], Seed = 3 };
            job.Parameters["roles"] = "diffuse,normal,specular,mask";
            job.Parameters["tile"] = "torso";
            job.Parameters["donorRadius"] = 40;
            job.Parameters["padding"] = 2;
            if (seamFix is { } on)
                job.Parameters["seamFix"] = on;
            if (seamFix != false)
            {
                job.Parameters["seamBand"] = 3;
                job.Parameters["seamFalloff"] = 10;
                job.Parameters["seamSmoothing"] = 1;
            }
            return JobRunner.Run(job, _temp.Path);
        }
        var on = Run("on", null);
        var off = Run("off", false);
        var report = Report(on);
        output.WriteLine(report["seamFix"]!.ToJsonString());
        Assert.Null(Report(off)["seamFix"]);
        var fix = report["seamFix"]!;
        Assert.True((int)fix["samples"]! > 5);
        Assert.Equal(0, (int)fix["crossTileSkipped"]!);
        Assert.True((int)fix["fixedTexels"]! > 0);

        PlanarImage[] Load(JobResult result) =>
            new[] { "diffuse_clean_", "normal_clean_", "specular_clean_" }.Select(p => ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(p)).Path).Image).ToArray();
        var fixedMaps = Load(on);
        var filledMaps = Load(off);
        var sourceMaps = inputs[2..5].Select(p => ImageIO.Load(p).Image).ToArray();

        // The step, measured on the written PNGs from raw texels next to the seam on both sides.
        var source = SeamSheet.Steps(sourceMaps);
        var filled = SeamSheet.Steps(filledMaps);
        var leveled = SeamSheet.Steps(fixedMaps);
        // Over the rows where the fill made a step (beyond 3 levels): how far the step is from the source's.
        double filledSum = 0, fixedSum = 0;
        float worstFixed = 0, worstNormalFilled = 0, worstNormalFixed = 0;
        var rows = 0;
        for (var k = 0; k < source.Rows; k++)
        {
            worstNormalFilled = Math.Max(worstNormalFilled, filled.Normal[k] - source.Normal[k]);
            worstNormalFixed = Math.Max(worstNormalFixed, leveled.Normal[k] - source.Normal[k]);
            if (filled.Excess(source, k) <= 3)
                continue;
            rows++;
            filledSum += filled.Excess(source, k);
            fixedSum += leveled.Excess(source, k);
            worstFixed = Math.Max(worstFixed, leveled.Excess(source, k));
        }
        output.WriteLine($"{rows} rows with a step: diffuse step above the source's, mean: filled {filledSum / rows:0.00}, fixed {fixedSum / rows:0.00} levels " +
            $"(worst fixed {worstFixed:0.00}); normal worst: filled {worstNormalFilled:0.00}, fixed {worstNormalFixed:0.00} degrees");
        Assert.True(rows >= 5 && filledSum / rows > 6, "the fill should leave a step at the seam");
        Assert.True(fixedSum / rows < 1, $"a step of {fixedSum / rows:0.00} levels is left on average");
        Assert.True(worstFixed < 2.5f, $"a step of {worstFixed:0.00} levels is left");
        Assert.True(worstNormalFixed <= Math.Max(1.0, worstNormalFilled), $"normal step {worstNormalFixed:0.00} degrees");

        // Fix-up on or off, the maps differ only near the seam, next to the edit.
        for (var m = 0; m < fixedMaps.Length; m++)
        {
            for (var i = 0; i < Size * Size; i++)
            {
                for (var c = 0; c < fixedMaps[m].Channels; c++)
                {
                    if (ImageIO.Quantize8(fixedMaps[m][c][i]) == ImageIO.Quantize8(filledMaps[m][c][i]))
                        continue;
                    int x = i % Size, y = i / Size;
                    var nearSeam = (x >= SeamSheet.SeamXA - 14 && x <= SeamSheet.SeamXA + 2) || (x >= SeamSheet.SeamXB - 2 && x <= SeamSheet.SeamXB + 14);
                    Assert.True(nearSeam && Math.Abs(y - Size / 2) <= 16, $"map {m} texel {x},{y} changed away from the seam");
                }
            }
        }
    }

    [Fact]
    public void The_seam_fix_up_needs_the_dsf_inputs()
    {
        var maps = SeamSheet.Maps(64);
        var folder = Directory.CreateDirectory(_temp.File("in")).FullName;
        var diffuse = Path.Combine(folder, "d.png");
        var mask = Path.Combine(folder, "m.png");
        ImageIO.SavePng(maps[0], diffuse);
        ImageIO.SavePng(PlanarImage.FromPlanes(64, 64, HarmonicFillTests.Disk(64, 64, 20, 30, 4)), mask);
        foreach (var (name, value) in new (string, JsonNode)[] { ("seamFix", true), ("seamBand", 3) })
        {
            var job = new JobFile { Type = CleanupFillJob.TypeName, Output = _temp.File("out"), Inputs = [diffuse, mask], Seed = 1 };
            job.Parameters["roles"] = "diffuse,mask";
            job.Parameters[name] = value;
            var e = Assert.ThrowsAny<Exception>(() => JobRunner.Run(job, _temp.Path));
            output.WriteLine(e.Message);
            Assert.Contains("seam", e.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static JsonNode Report(JobResult result) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).Contains("_clean-report_")).Path))!;
}

/// <summary>
/// A synthetic .dsf torso: a flat 40 × 40 cm sheet (X −20..20, Y 0..40) cut down the middle in UV.
/// The left half is island A at u 0.05..0.45 (v up with Y); the right half is island B at u
/// 0.55..0.95, upside down (v down with Y), so the two sides of the seam X = 0 have opposite +V.
/// </summary>
internal static class SeamSheet
{
    private const int Columns = 16, Rows = 16;
    public const float MidY = 20f;
    public const int SeamXA = 57, SeamXB = 70;
    private const int Size = 128;

    public static (float U, float V) Uv(float x, float y) => x <= 0
        ? (0.05f + 0.4f * (x + 20f) / 20f, 0.05f + 0.9f * y / 40f)
        : (0.55f + 0.4f * x / 20f, 0.95f - 0.9f * y / 40f);

    /// <summary>The texel at a sheet point (x &lt; 0 is side A, x &gt; 0 side B) on a 128 tile.</summary>
    public static (int X, int Y) Texel(float x, float y)
    {
        var (u, v) = Uv(x, y);
        return ((int)MathF.Floor(u * Size), (int)MathF.Floor((1 - v) * Size));
    }

    /// <summary>The sheet point at a texel centre, or null in the gutter.</summary>
    public static (float X, float Y, int Side)? Point(int x, int y, int size)
    {
        float u = (x + 0.5f) / size, v = 1f - (y + 0.5f) / size;
        if (v < 0.05f || v > 0.95f)
            return null;
        if (u >= 0.05f && u <= 0.45f)
            return ((u - 0.05f) / 0.4f * 20f - 20f, (v - 0.05f) / 0.9f * 40f, 0);
        if (u >= 0.55f && u <= 0.95f)
            return ((u - 0.55f) / 0.4f * 20f, (0.95f - v) / 0.9f * 40f, 1);
        return null;
    }

    /// <summary>Diffuse, normal and specular, each a function of the sheet point, so the clean maps have no step.</summary>
    public static PlanarImage[] Maps(int size)
    {
        var diffuse = new PlanarImage(size, size, 3);
        var specular = new PlanarImage(size, size, 1);
        var slopes = new PlanarImage(size, size, 2);
        var random = new Random(11);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = y * size + x;
                var noise = (float)(random.NextDouble() - 0.5) * 0.012f;
                if (Point(x, y, size) is not { } p)
                    continue;
                // A steep tone ramp across the seam: a membrane fill can't carry it to the seam.
                diffuse[0][i] = 0.55f + 0.3f * p.X / 20f + noise;
                diffuse[1][i] = 0.42f + 0.25f * p.X / 20f + noise;
                diffuse[2][i] = 0.36f + 0.2f * p.X / 20f + noise;
                specular[0][i] = 0.4f + 0.25f * p.X / 20f + noise;
                float gx = 0.15f * MathF.Sin(p.Y / 4f), gy = 0.1f + 0.1f * p.X / 20f;
                slopes[0][i] = gx;
                slopes[1][i] = p.Side == 0 ? gy : -gy;
            }
        }
        return [diffuse, NormalSlopes.Encode(slopes), specular];
    }

    /// <param name="Diffuse">Per row, the signed B − A step of each channel in 8-bit levels (3 values).</param>
    public sealed record SeamSteps(float[] Diffuse, float[] Normal)
    {
        public int Rows => Normal.Length;

        /// <summary>The largest channel difference between this step and another's at a row, in levels.</summary>
        public float Excess(SeamSteps baseline, int row) =>
            Enumerable.Range(0, 3).Max(c => MathF.Abs(Diffuse[3 * row + c] - baseline.Diffuse[3 * row + c]));
    }

    /// <summary>
    /// Per texel row of side A along the seam: the step between the means of the 3 × 3 texels next to
    /// the seam on each side (diffuse signed per channel in 8-bit levels; normals in degrees, side B's
    /// slopes turned into side A's frame).
    /// </summary>
    public static SeamSteps Steps(PlanarImage[] maps)
    {
        var slopes = NormalSlopes.Decode(maps[1]);
        var diffuse = new List<float>();
        var normal = new List<float>();
        for (var ya = 0; ya < Size; ya++)
        {
            if (ya < 1 || ya >= Size - 1 || Point(SeamXA, ya, Size) is not { } p)
                continue;
            var (_, yb) = Texel(0.01f, p.Y);
            if (yb < 1 || yb >= Size - 1 || Point(SeamXB, yb - 1, Size) is null || Point(SeamXB, yb + 1, Size) is null || Point(SeamXA, ya - 1, Size) is null || Point(SeamXA, ya + 1, Size) is null)
                continue;
            // 3 × 3 texels: the three columns next to the seam, the row and its neighbours.
            float Mean(float[] plane, int x0, int y)
            {
                float sum = 0;
                for (var dy = -1; dy <= 1; dy++)
                    sum += plane[(y + dy) * Size + x0] + plane[(y + dy) * Size + x0 + 1] + plane[(y + dy) * Size + x0 + 2];
                return sum / 9f;
            }
            for (var c = 0; c < 3; c++)
                diffuse.Add((Mean(maps[0][c], SeamXB, yb) - Mean(maps[0][c], SeamXA - 2, ya)) * 255f);
            normal.Add((float)NormalSlopes.AngleDegrees(Mean(slopes[0], SeamXA - 2, ya), Mean(slopes[1], SeamXA - 2, ya),
                Mean(slopes[0], SeamXB, yb), -Mean(slopes[1], SeamXB, yb)));
        }
        return new SeamSteps(diffuse.ToArray(), normal.ToArray());
    }

    public static (string Figure, string UvSet) Write(string folder)
    {
        Directory.CreateDirectory(folder);
        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        var vertices = new List<(float X, float Y)>();
        var uvs = new List<(float U, float V)>();
        for (var j = 0; j <= Rows; j++)
        {
            for (var i = 0; i <= Columns; i++)
            {
                float x = -20f + 40f * i / Columns, y = 40f * j / Rows;
                vertices.Add((x, y));
                uvs.Add(Uv(x, y));
            }
        }
        // The seam column's second UVs (side B's layout), used by the right half's polygons.
        var seamUv = uvs.Count;
        for (var j = 0; j <= Rows; j++)
            uvs.Add(Uv(1e-6f, 40f * j / Rows));
        int V(int i, int j) => j * (Columns + 1) + i;
        var polygons = new List<int[]>();
        var overrides = new List<int[]>();
        for (var j = 0; j < Rows; j++)
        {
            for (var i = 0; i < Columns; i++)
            {
                var polygon = polygons.Count;
                polygons.Add([0, 0, V(i, j), V(i + 1, j), V(i + 1, j + 1), V(i, j + 1)]);
                if (i == Columns / 2)
                {
                    overrides.Add([polygon, V(i, j), seamUv + j]);
                    overrides.Add([polygon, V(i, j + 1), seamUv + j + 1]);
                }
            }
        }
        var geometry = Path.Combine(folder, "Sheet.dsf");
        var uvSet = Path.Combine(folder, "SheetUv.dsf");
        File.WriteAllText(geometry, $$"""
            { "geometry_library": [ { "id": "Sheet",
              "vertices": { "values": [ {{string.Join(", ", vertices.Select(v => $"[{F(v.X)}, {F(v.Y)}, 0]"))}} ] },
              "polygon_groups": { "values": [ "abdomen" ] },
              "polygon_material_groups": { "values": [ "Torso", "Ears", "Head", "Hips", "Neck", "Nipples" ] },
              "polylist": { "values": [ {{string.Join(", ", polygons.Select(p => "[" + string.Join(", ", p) + "]"))}} ] } } ] }
            """, Encoding.UTF8);
        File.WriteAllText(uvSet, $$"""
            { "uv_set_library": [ { "id": "SheetUv", "vertex_count": {{vertices.Count}},
              "uvs": { "values": [ {{string.Join(", ", uvs.Select(u => $"[{F(u.U)}, {F(u.V)}]"))}} ] },
              "polygon_vertex_indices": [ {{string.Join(", ", overrides.Select(o => "[" + string.Join(", ", o) + "]"))}} ] } ] }
            """, Encoding.UTF8);
        return (geometry, uvSet);
    }
}
