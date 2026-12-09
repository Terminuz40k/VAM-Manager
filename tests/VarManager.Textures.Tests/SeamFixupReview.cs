using System.Diagnostics;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// T3-4 on real files: the G2F torso and limbs diffuse from samples/ (normal, specular and gloss
/// made from them as in the T3-3 sheets), on the real G2F UV layout and seam table. Three sites:
/// <list type="bullet">
/// <item>the back midline (<c>torso:Torso|Torso</c>, same tile, the two halves mirrored in UV): a
/// dark blotch painted across the seam, masked on both sides, filled by the cleanup-fill job;</item>
/// <item>the hips seam (<c>torso:Hips|Hips</c>, same tile): masked on one side only;</item>
/// <item>the left shoulder (<c>torso|limbs</c>, two tiles): each tile filled with
/// <see cref="MultiMapFill"/>, then one <see cref="SeamFixup"/> over both tiles.</item>
/// </list>
/// The [SamplesFact] runs at 1024 and checks the numbers; the [ReviewFact] writes sheets at 4096 to
/// out/review/T3-4/ (or VM_REVIEW_OUT/T3-4).
/// </summary>
[Collection(LargeImages.Name)]
public class SeamFixupReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<SeamFixupReview>>
{
    [SamplesFact]
    public void Real_seams_are_leveled_and_nothing_else_moves()
    {
        using var temp = new TempDir();
        var set = RealSeams.Create(1024, temp.File("in"));
        var (on, _) = set.RunJob(temp.File("on"), seamFix: true);
        var (off, _) = set.RunJob(temp.File("off"), seamFix: false);
        var report = Report(on);
        output.WriteLine(report["seamFix"]!.ToJsonString());
        Assert.True((int)report["seamFix"]!["samples"]! > 20);
        Assert.Equal(0, (int)report["violations"]!);

        var source = set.Torso.Maps;
        var filled = Outputs(off);
        var leveled = Outputs(on);
        foreach (var site in set.TorsoSites)
        {
            var (s, f, x) = (set.Step(set.Torso, source, site), set.Step(set.Torso, filled, site), set.Step(set.Torso, leveled, site));
            output.WriteLine($"{site.Name}: mean step source {s:0.00}, fill only {f:0.00}, fill + fix-up {x:0.00} levels over {site.Samples.Length} samples");
            Assert.True(x <= Math.Max(s + 1.0, 0.5 * f), $"{site.Name}: a step of {x:0.00} levels is left (source {s:0.00}, fill only {f:0.00})");
        }

        // With the fix-up on, maps differ from the fill-only run only near the touched seams.
        var near = set.NearSeams(set.Torso, set.TorsoSites, falloff: (float)(double)report["seamFix"]!["falloff"]! + 2 + (int)report["padding"]!);
        for (var m = 0; m < filled.Length; m++)
        {
            for (var i = 0; i < filled[m].PixelCount; i++)
            {
                for (var c = 0; c < filled[m].Channels; c++)
                {
                    if (ImageIO.Quantize8(filled[m][c][i]) != ImageIO.Quantize8(leveled[m][c][i]))
                        Assert.True(near[i], $"map {m}: texel {i % set.Size},{i / set.Size} changed away from the seams");
                }
            }
        }

        // Two tiles: the shoulder.
        var shoulder = set.Shoulder();
        output.WriteLine($"shoulder: {shoulder.Fix.Samples.Length} samples; mean step source {shoulder.Source:0.00}, fill only {shoulder.Filled:0.00}, fill + fix-up {shoulder.Fixed:0.00} levels");
        Assert.True(shoulder.Fix.Samples.Length > 10);
        Assert.True(shoulder.Fixed <= Math.Max(shoulder.Source + 1.0, 0.5 * shoulder.Filled));
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_seam_sheets()
    {
        var outDir = ReviewFolder();
        var inputs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(outDir)!, "T3-4-inputs")).FullName;
        var set = RealSeams.Create(4096, inputs);
        var (on, seconds) = set.RunJob(Path.Combine(outDir, "job"), seamFix: true);
        var (off, _) = set.RunJob(Path.Combine(outDir, "job-off"), seamFix: false);
        var report = Report(on);
        var source = set.Torso.Maps;
        var filled = Outputs(off);
        var leveled = Outputs(on);
        var footprint = ImageIO.Load(on.Files.Single(f => Path.GetFileName(f.Path).StartsWith("torso_mask_seamfix_")).Path).Image;
        var lines = new List<string>();

        foreach (var site in set.TorsoSites)
        {
            var steps = (set.Step(set.Torso, source, site), set.Step(set.Torso, filled, site), set.Step(set.Torso, leveled, site));
            lines.Add($"{site.Name}: mean step (independent: 4-texel disk means round each side's seam texel) source {steps.Item1:0.00}, fill only {steps.Item2:0.00}, fill + fix-up {steps.Item3:0.00} levels, {site.Samples.Length} samples");
            WriteSite(outDir, site, set.Torso, source, filled, leveled, footprint, steps);
        }

        var shoulder = set.Shoulder();
        lines.Add($"shoulder (torso|limbs, two tiles): {shoulder.Fix.Samples.Length} samples; mean step source {shoulder.Source:0.00}, fill only {shoulder.Filled:0.00}, fill + fix-up {shoulder.Fixed:0.00} levels");
        lines.Add("shoulder library stats: " + string.Join("; ", shoulder.Fix.Maps.Select(m => $"{m.Kind} {m.MeanSource:0.00}/{m.MeanBefore:0.00}/{m.MeanAfter:0.00}")));
        WriteShoulder(outDir, set, shoulder);

        var notes = $"""
            T3-4 seam fix-up on the G2F torso (job, {seconds:F1} s with the fix-up) and torso + limbs (library) at 4096
            report seamFix: {report["seamFix"]!.ToJsonString()}
            {string.Join(Environment.NewLine, lines)}
            Sheets, per site: <site>.png rows = side A crop, side B crop; columns = source, fill only, fill + fix-up, fix-up footprint (white) over the diffuse,
              normal relit (fill only), normal relit (fill + fix-up). <site>_strip.png = the seam straightened: per sample a column, side A above the
              middle line (depth 48 px to the seam), side B below (seam to 48 px); source / fill only / fill + fix-up stacked, diffuse then normal relit.
            Steps in the report are (source / after the fill / after the fix-up), band means smoothed along the seam: 8-bit levels, normals in degrees.
            """;
        File.WriteAllText(Path.Combine(outDir, "notes.txt"), notes);
        output.WriteLine(notes);
    }

    private static void WriteSite(string outDir, RealSeams.Site site, RealSeams.TileSet tile, PlanarImage[] source, PlanarImage[] filled, PlanarImage[] leveled,
        PlanarImage footprint, (double Source, double Filled, double Fixed) steps)
    {
        const int crop = 360;
        var sheet = new ReviewSheet($"T3-4 {site.Name}: mean step source {steps.Source:0.0}, fill only {steps.Filled:0.0}, fixed {steps.Fixed:0.0} levels", 6, crop);
        var relitFilled = NormalSlopes.Decode(filled[1]);
        var relitFixed = NormalSlopes.Decode(leveled[1]);
        foreach (var (label, centre) in new[] { ("A", site.CentreA), ("B", site.CentreB) })
        {
            int x0 = Math.Clamp(centre % tile.Size - crop / 2, 0, tile.Size - crop), y0 = Math.Clamp(centre / tile.Size - crop / 2, 0, tile.Size - crop);
            PlanarImage Crop(PlanarImage image) => SheetImages.Crop(image, x0, y0, crop, crop);
            sheet.Add($"side {label}: source", Crop(source[0]));
            sheet.Add("fill only", Crop(filled[0]));
            sheet.Add("fill + fix-up", Crop(leveled[0]));
            var overlay = Crop(leveled[0]).Clone();
            var mark = Crop(footprint);
            for (var i = 0; i < overlay.PixelCount; i++)
            {
                if (mark[0][i] > 0.5f)
                {
                    for (var c = 0; c < 3; c++)
                        overlay[c][i] = 0.5f * overlay[c][i] + 0.5f;
                }
            }
            sheet.Add("fix-up footprint", overlay);
            sheet.Add("normal relit, fill only", Relight.Render(Crop(relitFilled), Relight.CompareAzimuth));
            sheet.Add("normal relit, fixed", Relight.Render(Crop(relitFixed), Relight.CompareAzimuth));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(outDir, site.File + ".png"));

        var strips = new List<(string, PlanarImage)>();
        foreach (var (label, maps) in new[] { ("source", source), ("fill only", filled), ("fill + fix-up", leveled) })
            strips.Add(($"diffuse, {label}", tile.Strip(maps[0], site, StripDepth)));
        foreach (var (label, maps) in new[] { ("source", source), ("fill only", filled), ("fill + fix-up", leveled) })
            strips.Add(($"diffuse, contrast x4, {label}", Contrast(tile.Strip(maps[0], site, StripDepth), 4)));
        foreach (var (label, maps) in new[] { ("source", source), ("fill only", filled), ("fill + fix-up", leveled) })
            strips.Add(($"normal relit, {label}", Relight.Render(tile.Strip(NormalSlopes.Decode(maps[1]), site, StripDepth, slopesOf: tile), Relight.CompareAzimuth)));
        ImageIO.SavePng(Stack($"T3-4 {site.Name} straightened: side A above the dark middle line, side B below", strips), Path.Combine(outDir, site.File + "_strip.png"));
    }

    private static void WriteShoulder(string outDir, RealSeams set, RealSeams.ShoulderResult r)
    {
        const int crop = 360;
        var sheet = new ReviewSheet($"T3-4 shoulder (torso|limbs, two tiles): mean step source {r.Source:0.0}, fill only {r.Filled:0.0}, fixed {r.Fixed:0.0} levels", 5, crop);
        foreach (var (label, tile, t, centre) in new[] { ("torso", set.Torso, 0, r.Site.CentreA), ("limbs", r.Limbs, 1, r.Site.CentreB) })
        {
            int x0 = Math.Clamp(centre % set.Size - crop / 2, 0, set.Size - crop), y0 = Math.Clamp(centre / set.Size - crop / 2, 0, set.Size - crop);
            PlanarImage Crop(PlanarImage image) => SheetImages.Crop(image, x0, y0, crop, crop);
            sheet.Add($"{label}: source", Crop(tile.Maps[0]));
            sheet.Add("fill only", Crop(r.Filled2[t][0]));
            sheet.Add("fill + fix-up", Crop(r.Fix.Images[t][0]));
            var overlay = Crop(r.Fix.Images[t][0]).Clone();
            var mark = SheetImages.Crop(r.Fix.Footprints[t], set.Size, set.Size, x0, y0, crop, crop);
            for (var i = 0; i < overlay.PixelCount; i++)
            {
                if (mark[i] > 0.5f)
                {
                    for (var c = 0; c < 3; c++)
                        overlay[c][i] = 0.5f * overlay[c][i] + 0.5f;
                }
            }
            sheet.Add("fix-up footprint", overlay);
            sheet.Add("normal relit, fixed", Relight.Render(Crop(NormalSlopes.Decode(r.Fix.Images[t][1])), Relight.CompareAzimuth));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(outDir, "shoulder.png"));

        var strips = new List<(string, PlanarImage)>();
        foreach (var (label, a, b) in new[] { ("source", set.Torso.Maps[0], r.Limbs.Maps[0]), ("fill only", r.Filled2[0][0], r.Filled2[1][0]), ("fill + fix-up", r.Fix.Images[0][0], r.Fix.Images[1][0]) })
            strips.Add(($"diffuse, {label}", set.Torso.Strip(a, r.Site, StripDepth, partner: (r.Limbs, b))));
        foreach (var (label, a, b) in new[] { ("source", set.Torso.Maps[0], r.Limbs.Maps[0]), ("fill only", r.Filled2[0][0], r.Filled2[1][0]), ("fill + fix-up", r.Fix.Images[0][0], r.Fix.Images[1][0]) })
            strips.Add(($"diffuse, contrast x4, {label}", Contrast(set.Torso.Strip(a, r.Site, StripDepth, partner: (r.Limbs, b)), 4)));
        ImageIO.SavePng(Stack("T3-4 shoulder straightened: torso above the dark middle line, limbs below", strips), Path.Combine(outDir, "shoulder_strip.png"));
    }

    private const int StripDepth = 40;

    /// <summary>Contrast stretched by <paramref name="gain"/> round each channel's mean over the non-black texels.</summary>
    private static PlanarImage Contrast(PlanarImage image, float gain)
    {
        var result = image.Clone();
        for (var c = 0; c < image.Channels; c++)
        {
            var values = image[c].Where(v => v > 0.02f).ToArray();
            var mean = values.Length == 0 ? 0.5f : values.Average();
            for (var i = 0; i < image.PixelCount; i++)
            {
                if (image[c][i] > 0.02f)
                    result[c][i] = Math.Clamp(0.5f + gain * (image[c][i] - mean), 0f, 1f);
            }
        }
        return result;
    }

    /// <summary>Strips enlarged 3x, stacked with a caption above each.</summary>
    private static PlanarImage Stack(string title, IReadOnlyList<(string Label, PlanarImage Image)> strips)
    {
        const int scale = 3, caption = 22, gap = 8;
        var parts = strips.Select(s => (s.Label, Image: SheetImages.Enlarge(SheetImages.ToRgb(s.Image), scale))).ToList();
        var width = Math.Max(800, parts.Max(p => p.Image.Width)) + 2 * gap;
        var height = caption + gap + parts.Sum(p => caption + p.Image.Height + gap);
        var sheet = new PlanarImage(width, height, 3);
        foreach (var plane in sheet.Planes)
            Array.Fill(plane, 0.13f);
        void Text(string text, int x, int y)
        {
            var t = TextRaster.Render(text, 15);
            for (var ty = 0; ty < t.Height && y + ty < height; ty++)
            {
                for (var tx = 0; tx < t.Width && x + tx < width; tx++)
                {
                    var a = t.Coverage[ty * t.Width + tx];
                    for (var c = 0; c < 3; c++)
                        sheet[c][(y + ty) * width + x + tx] = sheet[c][(y + ty) * width + x + tx] * (1 - a) + a;
                }
            }
        }
        Text(title, gap, 2);
        var top = caption + gap;
        foreach (var (label, image) in parts)
        {
            Text(label, gap, top + 2);
            top += caption;
            for (var y = 0; y < image.Height; y++)
            {
                for (var c = 0; c < 3; c++)
                    Array.Copy(image[c], y * image.Width, sheet[c], (top + y) * width + gap, image.Width);
            }
            top += image.Height + gap;
        }
        return sheet;
    }

    private static PlanarImage[] Outputs(JobResult result) =>
        new[] { "torso_D_clean_", "torso_N_clean_", "torso_S_clean_", "torso_G_clean_" }
            .Select(p => ImageIO.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith(p)).Path).Image).ToArray();

    private static JsonNode Report(JobResult result) =>
        JsonNode.Parse(File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).Contains("_clean-report_")).Path))!;

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T3-4")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T3-4")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T3-4")).FullName;
    }
}

/// <summary>The real tiles, the seam table and the sites of <see cref="SeamFixupReview"/>.</summary>
internal sealed class RealSeams
{
    public required int Size { get; init; }
    public required SeamTable Table { get; init; }
    public required TileSet Torso { get; init; }
    public required Site[] TorsoSites { get; init; }
    public required string Figure { get; init; }
    public required string UvSet { get; init; }
    public required string Folder { get; init; }
    public required string[] MapFiles { get; init; }
    public required string MaskFile { get; init; }

    /// <param name="Samples">The seam table samples the edit reaches.</param>
    /// <param name="CentreA">Side A's seam texel at the site's centre.</param>
    public sealed record Site(string Name, string File, int Seam, int[] Samples, int CentreA, int CentreB);

    /// <summary>One tile: its UV maps, frame map and four maps (diffuse, normal, specular, gloss).</summary>
    public sealed class TileSet
    {
        public required int Index { get; init; }
        public required UvTileMaps Uv { get; init; }
        public required PlanarImage Frame { get; init; }
        public required PlanarImage[] Maps { get; init; }
        public int Size => Uv.Resolution;
        public int[] Islands => Uv.Island;

        public SeamFixTile FixTile(IReadOnlyList<PlanarImage> images, bool edited) =>
            new(Index, Islands, [new FillMap(FillMapKind.Diffuse, images[0]), new FillMap(FillMapKind.Normal, images[1]),
                new FillMap(FillMapKind.Specular, images[2]), new FillMap(FillMapKind.Gloss, images[3])], edited ? Maps : null, Frame);

        /// <summary>
        /// The seam straightened: per sample of the site's seam (the touched stretch plus as much again
        /// either side), a column; side A's texels from <paramref name="depth"/> in to the seam above
        /// the middle, side B's (from <paramref name="partner"/> when it is on another tile) below.
        /// Slopes are given in side A's frame on both halves when <paramref name="slopesOf"/> is set.
        /// </summary>
        public PlanarImage Strip(PlanarImage image, Site site, int depth, (TileSet Tile, PlanarImage Image)? partner = null, TileSet? slopesOf = null)
        {
            var table = Table!;
            var seam = table.Seams[site.Seam];
            int first = site.Samples.Min(), last = site.Samples.Max(), extra = last - first + 1;
            first = Math.Max(seam.SampleStart, first - extra);
            last = Math.Min(seam.SampleStart + seam.SampleCount - 1, last + extra);
            var width = last - first + 1;
            var strip = new PlanarImage(width, 2 * depth + 1, image.Channels);
            var other = partner?.Tile ?? this;
            var otherImage = partner?.Image ?? image;
            for (var k = first; k <= last; k++)
            {
                var col = k - first;
                Column(this, image, table.UvA[2 * k], table.UvA[2 * k + 1], table.IslandA[k], k, first, last, true, col);
                Column(other, otherImage, table.UvB[2 * k], table.UvB[2 * k + 1], table.IslandB[k], k, first, last, false, col);
            }
            // Mirror the B half's slopes into A's frame where the halves' +V run opposite ways (the
            // back midline): read them through the frame maps at each column's texels.
            if (slopesOf is not null && image.Channels == 2)
            {
                for (var k = first; k <= last; k++)
                {
                    var sa = SeamFixup.Seed(new SeamFixTile(Index, Islands, [new FillMap(FillMapKind.Diffuse, Maps[0])]), table.UvA[2 * k], table.UvA[2 * k + 1], table.IslandA[k]);
                    var sb = SeamFixup.Seed(new SeamFixTile(other.Index, other.Islands, [new FillMap(FillMapKind.Diffuse, other.Maps[0])]), table.UvB[2 * k], table.UvB[2 * k + 1], table.IslandB[k]);
                    if (sa < 0 || sb < 0 || SeamFixup.FrameMap(other.Frame, sb, Frame, sa) is not { } m)
                        continue;
                    for (var r = depth + 1; r < strip.Height; r++)
                    {
                        var i = r * width + (k - first);
                        float p = strip[0][i], q = strip[1][i];
                        strip[0][i] = m[0] * p + m[1] * q;
                        strip[1][i] = m[2] * p + m[3] * q;
                    }
                }
            }
            return strip;

            void Column(TileSet tile, PlanarImage from, float u, float v, int island, int k, int lo, int hi, bool above, int col)
            {
                // Inward: perpendicular to the seam in this side's UV, pointing onto the island.
                var uvs = above ? table.UvA : table.UvB;
                int k0 = Math.Max(lo, k - 2), k1 = Math.Min(hi, k + 2);
                float tx = (uvs[2 * k1] - uvs[2 * k0]) * tile.Size, ty = -(uvs[2 * k1 + 1] - uvs[2 * k0 + 1]) * tile.Size;
                var len = MathF.Sqrt(tx * tx + ty * ty);
                if (len < 1e-4f)
                    return;
                float nx = -ty / len, ny = tx / len;
                float fx = u * tile.Size - 0.5f, fy = (1 - v) * tile.Size - 0.5f;
                bool On(float sx, float sy)
                {
                    int x = (int)MathF.Round(sx), y = (int)MathF.Round(sy);
                    return x >= 0 && y >= 0 && x < tile.Size && y < tile.Size && tile.Islands[y * tile.Size + x] == island;
                }
                if (!On(fx + 3 * nx, fy + 3 * ny))
                {
                    nx = -nx;
                    ny = -ny;
                }
                for (var d = 1; d <= depth; d++)
                {
                    float sx = fx + d * nx, sy = fy + d * ny;
                    if (!On(sx, sy))
                        continue;
                    var i = (int)MathF.Round(sy) * tile.Size + (int)MathF.Round(sx);
                    var row = above ? depth - d : depth + d;
                    for (var c = 0; c < from.Channels; c++)
                        strip[c][row * strip.Width + col] = from[c][i];
                }
            }
        }

        public SeamTable? Table { get; set; }
    }

    public static RealSeams Create(int size, string folder)
    {
        var figure = Find("Genesis 2/Female/Genesis2Female.dsf");
        var uvSet = Find("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        var source = new UvMapSource(figure, uvSet);
        var table = SeamTableBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default, size);
        var torso = LoadTile(source, table, "torso", "TorsoD.jpg", size);
        var s = size / 4096f;

        // The back midline: a dark blotch across the seam, masked on both sides. The hips seam:
        // a mask on side A only, next to the seam.
        var back = Pick(table, "torso:Torso|Torso", torso, torso, 0.5f);
        var hips = Pick(table, "torso:Hips|Hips", torso, torso, 0.35f);
        var n = size * size;
        var mask = new float[n];
        var blotch = new float[n];
        void Disk(float[] plane, int texel, float r)
        {
            var disk = HarmonicFillTests.Disk(size, size, texel % size, texel / size, r);
            for (var i = 0; i < n; i++)
                plane[i] = Math.Max(plane[i], disk[i]);
        }
        Disk(mask, back.A, 70 * s);
        Disk(mask, back.B, 70 * s);
        Disk(blotch, back.A, 45 * s);
        Disk(blotch, back.B, 45 * s);
        Disk(mask, hips.A, 60 * s);
        var soft = Gaussian.Blur(blotch, size, size, 8 * s);
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < n; i++)
                torso.Maps[0][c][i] *= 1f - 0.35f * soft[i] * (c == 0 ? 0.8f : 1f);
        }

        Directory.CreateDirectory(folder);
        string Save(string name, PlanarImage image)
        {
            var path = Path.Combine(folder, name);
            ImageIO.SavePng(image, path);
            return path;
        }
        var files = new[] { Save("torso_D.png", torso.Maps[0]), Save("torso_N.png", torso.Maps[1]), Save("torso_S.png", torso.Maps[2]), Save("torso_G.png", torso.Maps[3]) };
        // Reload what the job will read (8-bit), so measurements compare like with like.
        torso = new TileSet { Index = torso.Index, Uv = torso.Uv, Frame = torso.Frame, Maps = files.Select(f => ImageIO.Load(f).Image).ToArray(), Table = table };
        var maskFile = Save("torso_mask.png", PlanarImage.FromPlanes(size, size, mask));
        var grown = Morphology.Dilate(mask.Select(v => v > 0.5f ? 1f : 0f).ToArray(), size, size, MultiMapFillOptions.DefaultDilate(size) + 1);
        return new RealSeams
        {
            Size = size,
            Table = table,
            Torso = torso,
            TorsoSites =
            [
                MakeSite("back midline (torso|torso, both sides masked)", "back_midline", back, torso, torso, grown, grown),
                MakeSite("hips (torso|torso, one side masked)", "hips", hips, torso, torso, grown, grown),
            ],
            Figure = figure,
            UvSet = uvSet,
            Folder = folder,
            MapFiles = files,
            MaskFile = maskFile,
        };
    }

    public (JobResult Result, double Seconds) RunJob(string outFolder, bool seamFix)
    {
        var job = new JobFile { Type = CleanupFillJob.TypeName, Output = outFolder, Inputs = [Figure, UvSet, .. MapFiles, MaskFile], Seed = 1 };
        job.Parameters["roles"] = "diffuse,normal,specular,gloss,mask";
        job.Parameters["tile"] = "torso";
        job.Parameters["seamFix"] = seamFix;
        job.Parameters["debug"] = true;
        var watch = Stopwatch.StartNew();
        var result = JobRunner.Run(job, outFolder);
        return (result, watch.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// The mean over the site's samples of the step between 4-texel-radius disk means (island texels
    /// only) round each side's seam texel: largest channel, 8-bit levels. Independent of the fix-up's
    /// own band means.
    /// </summary>
    public double Step(TileSet tile, PlanarImage[] maps, Site site, TileSet? partner = null, PlanarImage[]? partnerMaps = null)
    {
        partner ??= tile;
        partnerMaps ??= maps;
        double sum = 0;
        var count = 0;
        foreach (var k in site.Samples)
        {
            var a = DiskMean(tile, maps[0], Table.UvA[2 * k], Table.UvA[2 * k + 1], Table.IslandA[k]);
            var b = DiskMean(partner, partnerMaps[0], Table.UvB[2 * k], Table.UvB[2 * k + 1], Table.IslandB[k]);
            if (a is null || b is null)
                continue;
            sum += Enumerable.Range(0, 3).Max(c => Math.Abs(a[c] - b[c])) * 255;
            count++;
        }
        return count == 0 ? double.NaN : sum / count;
    }

    private static float[]? DiskMean(TileSet tile, PlanarImage image, float u, float v, int island)
    {
        float fx = u * tile.Size - 0.5f, fy = (1 - v) * tile.Size - 0.5f;
        var sums = new double[3];
        var count = 0;
        var r = Math.Max(2, 4 * tile.Size / 4096);
        for (var y = (int)fy - r; y <= (int)fy + r + 1; y++)
        {
            for (var x = (int)fx - r; x <= (int)fx + r + 1; x++)
            {
                if (x < 0 || y < 0 || x >= tile.Size || y >= tile.Size || (x - fx) * (x - fx) + (y - fy) * (y - fy) > r * r)
                    continue;
                var i = y * tile.Size + x;
                if (tile.Islands[i] != island)
                    continue;
                for (var c = 0; c < 3; c++)
                    sums[c] += image[c][i];
                count++;
            }
        }
        return count == 0 ? null : sums.Select(v2 => (float)(v2 / count)).ToArray();
    }

    /// <summary>Texels within <paramref name="falloff"/> of either side's seam texel of any of the sites' samples.</summary>
    public bool[] NearSeams(TileSet tile, IEnumerable<Site> sites, float falloff)
    {
        var sources = new bool[tile.Size * tile.Size];
        foreach (var site in sites)
        {
            var seam = Table.Seams[site.Seam];
            // The fix-up reaches a little past the sampled stretch: include the neighbours too.
            int first = Math.Max(seam.SampleStart, site.Samples.Min() - 8), last = Math.Min(seam.SampleStart + seam.SampleCount - 1, site.Samples.Max() + 8);
            for (var k = first; k <= last; k++)
            {
                foreach (var (u, v) in new[] { (Table.UvA[2 * k], Table.UvA[2 * k + 1]), (Table.UvB[2 * k], Table.UvB[2 * k + 1]) })
                {
                    int x = (int)(u * tile.Size), y = (int)((1 - v) * tile.Size);
                    if (x >= 0 && y >= 0 && x < tile.Size && y < tile.Size)
                        sources[y * tile.Size + x] = true;
                }
            }
        }
        var field = DistanceTransform.Compute(sources, tile.Size, tile.Size);
        return field.Distance.Select(d => d <= falloff).ToArray();
    }

    public sealed record ShoulderResult(Site Site, TileSet Limbs, SeamFixResult Fix, IReadOnlyList<IReadOnlyList<PlanarImage>> Filled2, double Source, double Filled, double Fixed);

    /// <summary>
    /// The left shoulder (torso|limbs): a mask on both tiles across the seam, each tile filled with
    /// <see cref="MultiMapFill"/>, then one fix-up over both tiles.
    /// </summary>
    public ShoulderResult Shoulder()
    {
        var source = new UvMapSource(Figure, UvSet);
        var limbs = LoadTile(source, Table, "limbs", "LimbsD.jpg", Size);
        var s = Size / 4096f;
        var picked = Pick(Table, "torso|limbs", Torso, limbs, 0.5f, label: "torso|limbs/shoulder/left");
        var maskT = HarmonicFillTests.Disk(Size, Size, picked.A % Size, picked.A / Size, 60 * s);
        var maskL = HarmonicFillTests.Disk(Size, Size, picked.B % Size, picked.B / Size, 60 * s);
        // A tone change on the limbs side that the fill removes there but the torso side keeps:
        // a lighter patch under the limbs mask.
        var patch = Gaussian.Blur(HarmonicFillTests.Disk(Size, Size, picked.B % Size, picked.B / Size, 40 * s), Size, Size, 8 * s);
        var limbsMaps = limbs.Maps.Select(m => m.Clone()).ToArray();
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < limbsMaps[0].PixelCount; i++)
                limbsMaps[0][c][i] = Math.Clamp(limbsMaps[0][c][i] + 0.12f * patch[i], 0f, 1f);
        }
        limbs = new TileSet { Index = limbs.Index, Uv = limbs.Uv, Frame = limbs.Frame, Maps = limbsMaps, Table = Table };
        var options = new MultiMapFillOptions { PatchMatch = new PatchMatchOptions { Seed = 1 } };
        IReadOnlyList<PlanarImage> Fill(TileSet t, float[] mask) =>
            MultiMapFill.Fill([new FillMap(FillMapKind.Diffuse, t.Maps[0]), new FillMap(FillMapKind.Normal, t.Maps[1]), new FillMap(FillMapKind.Specular, t.Maps[2]), new FillMap(FillMapKind.Gloss, t.Maps[3])],
                mask, new DonorConstraints { Islands = t.Islands, Frame = t.Frame }, options).Images;
        var filledT = Fill(Torso, maskT);
        var filledL = Fill(limbs, maskL);
        var fix = SeamFixup.Fix(Table, [Torso.FixTile(filledT, edited: true), limbs.FixTile(filledL, edited: true)]);
        var grownT = Morphology.Dilate(maskT.Select(v => v > 0.5f ? 1f : 0f).ToArray(), Size, Size, MultiMapFillOptions.DefaultDilate(Size) + 1);
        var grownL = Morphology.Dilate(maskL.Select(v => v > 0.5f ? 1f : 0f).ToArray(), Size, Size, MultiMapFillOptions.DefaultDilate(Size) + 1);
        var site = MakeSite("left shoulder (torso|limbs)", "shoulder", picked, Torso, limbs, grownT, grownL);
        return new ShoulderResult(site, limbs, fix, [filledT, filledL],
            Step(Torso, Torso.Maps, site, limbs, limbs.Maps), Step(Torso, filledT.ToArray(), site, limbs, filledL.ToArray()),
            Step(Torso, fix.Images[0].ToArray(), site, limbs, fix.Images[1].ToArray()));
    }

    private static TileSet LoadTile(UvMapSource source, SeamTable table, string name, string diffuseFile, int size)
    {
        var path = Samples.Find(Path.Combine("Genesis2female", "Diffuse"), diffuseFile)
            ?? throw new Xunit.Sdk.XunitException($"samples/Genesis2female/Diffuse/{diffuseFile} not found.");
        var diffuse = ImageIO.Load(path).Image;
        if (diffuse.Width != size)
            diffuse = SheetImages.Shrink(diffuse, diffuse.Width / size);
        var uv = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default[name], size);
        var s = size / 4096f;
        var n = size * size;
        var lum = PatchMatchTests.Luminance(diffuse);
        var blurred = Gaussian.Blur(lum, size, size, Math.Max(1f, 4f * s));
        var spec = new PlanarImage(size, size, 1);
        var gloss = new PlanarImage(size, size, 1);
        for (var i = 0; i < n; i++)
        {
            var detail = lum[i] - blurred[i];
            spec[0][i] = Math.Clamp(0.3f + 1.5f * detail, 0f, 1f);
            gloss[0][i] = Math.Clamp(0.45f + 1.0f * detail, 0f, 1f);
        }
        var normal = NormalSlopes.Encode(NormalSlopes.FromHeight(lum, size, size, 3f * Math.Max(1f, s)));
        return new TileSet { Index = table.TileIndex(name), Uv = uv, Frame = uv.FrameMap(), Maps = [diffuse, normal, spec, gloss], Table = table };
    }

    /// <summary>The seam with this label (or the first named so), and the side texels of its sample at <paramref name="at"/> of its length.</summary>
    private static (int Seam, int Sample, int A, int B) Pick(SeamTable table, string name, TileSet a, TileSet b, float at, string? label = null)
    {
        var seam = (label is not null ? table.Find(label) : null) ?? table.Seams.First(x => x.Label.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        for (var k = seam.SampleStart + (int)(at * seam.SampleCount); k < seam.SampleStart + seam.SampleCount; k++)
        {
            var sa = SeamFixup.Seed(new SeamFixTile(a.Index, a.Islands, [new FillMap(FillMapKind.Diffuse, a.Maps[0])]), table.UvA[2 * k], table.UvA[2 * k + 1], table.IslandA[k]);
            var sb = SeamFixup.Seed(new SeamFixTile(b.Index, b.Islands, [new FillMap(FillMapKind.Diffuse, b.Maps[0])]), table.UvB[2 * k], table.UvB[2 * k + 1], table.IslandB[k]);
            if (sa >= 0 && sb >= 0)
                return (seam.Id, k, sa, sb);
        }
        throw new Xunit.Sdk.XunitException($"No usable sample on {seam.Label}.");
    }

    /// <summary>The site: the samples of the seam whose side texel (either side) lies in the grown mask.</summary>
    private static Site MakeSite(string name, string file, (int Seam, int Sample, int A, int B) picked, TileSet a, TileSet b, float[] grownA, float[] grownB)
    {
        var table = a.Table!;
        var seam = table.Seams[picked.Seam];
        var samples = new List<int>();
        for (var k = seam.SampleStart; k < seam.SampleStart + seam.SampleCount; k++)
        {
            var sa = SeamFixup.Seed(new SeamFixTile(a.Index, a.Islands, [new FillMap(FillMapKind.Diffuse, a.Maps[0])]), table.UvA[2 * k], table.UvA[2 * k + 1], table.IslandA[k]);
            var sb = SeamFixup.Seed(new SeamFixTile(b.Index, b.Islands, [new FillMap(FillMapKind.Diffuse, b.Maps[0])]), table.UvB[2 * k], table.UvB[2 * k + 1], table.IslandB[k]);
            if ((sa >= 0 && grownA[sa] > 0.5f) || (sb >= 0 && grownB[sb] > 0.5f))
                samples.Add(k);
        }
        return new Site(name, file, picked.Seam, samples.ToArray(), picked.A, picked.B);
    }

    private static string Find(string suffix) =>
        Directory.EnumerateFiles(Samples.Root!, Path.GetFileName(suffix), SearchOption.AllDirectories)
            .Where(p => p.Replace(Path.DirectorySeparatorChar, '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? throw new Xunit.Sdk.XunitException($"{suffix} not found under samples/.");
}
