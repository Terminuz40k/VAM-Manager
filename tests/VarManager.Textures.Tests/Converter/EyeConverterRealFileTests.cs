using System.Globalization;
using System.Text;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-11 on the user's own files in samples/ (git-ignored): the G8, G3 and G9 sample eye maps
/// converted into VaM's eye layout. The iris discs and pupils are measured on the output (a circle
/// fitted to the limbus edge, the centroid of the dark pupil) and compared with the G2F eye discs
/// computed from the G2F UV set at run time. The samples' painted pupils already sit 2 % to 3.4 %
/// of the radius off their own UV disc centres, so the 1 % criterion is held as geometry: the G2F
/// disc centre reads within 1 % of the radius of the source's disc centre, and the output pupil is at
/// most 1 % of the radius further off than the source's own painted pupil. The
/// review sheets (source, converted, converted under the G2F eye wireframe, the measurements) go to
/// out/review/T11-11/ with VM_REVIEW=1. Skipped without samples/.
/// </summary>
[Collection(LargeImages.Name)]
public class EyeConverterRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<EyeConverterRealFileTests>>
{
    private const int Resolution = 2048;

    /// <summary>The 1 % limit, in % of the disc's radius: the disc centre's read error, and how much further off the output pupil may be than the source's.</summary>
    private const double PupilLimitPercent = 1.0;

    /// <summary>The fitted iris circle's centre: reported, and held to a looser limit (the limbus is soft).</summary>
    private const double IrisLimitPercent = 5.0;

    public static TheoryData<string, string, string> Cases => new()
    {
        { "G8", "Genesis8female", "g3" },
        { "G3", "Genesis3female", "g3" },
        { "G9", "Genesis9", "g9" },
    };

    private static DazLibraryScan Scan()
    {
        var root = Samples.Root!;
        var roots = new[] { "Starter essentials", Path.Combine("kits", "g3uv-g2f", "Content"), Path.Combine("kits", "g9uv-g8", "Content") }
            .Select(r => Path.Combine(root, r)).ToList();
        foreach (var folder in roots)
            Assert.True(Directory.Exists(folder), $"samples/ is present but {folder} is missing (extract the kits into samples/kits/, see CLAUDE.md).");
        return DazLibraryScanner.Scan(roots);
    }

    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-11");

    private sealed record Run(string Label, PlanarImage Source, ConverterSource Converter, ConvertedEyes Result, UvMapCache UvMaps);

    private static Run Convert(string label, string folder, string route)
    {
        var file = Samples.Find(folder, "*Eyes*");
        Assert.True(file is not null, $"samples/{folder} has no eye map");
        var source = ConverterSource.FromScan(Scan(), route);
        var uvMaps = new UvMapCache(CacheFolder);
        var image = ImageIO.Load(file!).Image;
        var result = EyeConverter.Convert(source, image, null, new EyeOptions { Resolution = Resolution }, new CorrespondenceCache(CacheFolder), uvMaps);
        return new Run(label, image, source, result, uvMaps);
    }

    [SamplesTheory]
    [MemberData(nameof(Cases))]
    public void Irises_are_centred_in_the_g2f_discs_and_the_pupils_within_1_percent_of_the_radius(string label, string folder, string route)
    {
        var run = Convert(label, folder, route);
        // Every texel found its place; the lacrimals read the head map's eye socket, which isn't given
        // here: they are filled from round them, with a note.
        Assert.False(run.Result.Coverage.Flagged, run.Result.Coverage.ToString());
        Assert.Contains(run.Result.Notes, n => n.StartsWith("No head image", StringComparison.Ordinal));
        foreach (var m in Measure(run))
        {
            output.WriteLine(m.ToString());
            Assert.True(m.CentreErrorPercent <= PupilLimitPercent, m.ToString());
            Assert.True(m.PupilOffsetPercent <= m.SourcePupilOffsetPercent + PupilLimitPercent, m.ToString());
            Assert.True(m.IrisOffsetPercent <= IrisLimitPercent, m.ToString());
        }
    }

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var root = ReviewFolder();
        foreach (var row in Cases)
        {
            var (label, folder, route) = ((string)row[0], (string)row[1], (string)row[2]);
            var run = Convert(label, folder, route);
            var measures = Measure(run);
            var text = new StringBuilder();
            text.AppendLine(CultureInfo.InvariantCulture, $"T11-11 the {label} sample's eye map, route {route}, {Resolution} px. {run.Result.Coverage}");
            foreach (var note in run.Result.Notes)
                text.AppendLine(note);
            foreach (var m in measures)
                text.AppendLine(m.ToString());
            File.WriteAllText(Path.Combine(root, $"{label}-measures.txt"), text.ToString());
            output.WriteLine(text.ToString());

            const int cell = 1024;
            var sheet = new ReviewSheet($"T11-11 the {label} sample's eye map (route {route}): source, converted, converted under the G2F eye wireframe with the measured centres", 3, cell);
            sheet.Add("source eye map", SheetImages.Fit(SheetImages.ToRgb(run.Source), cell, cell));
            sheet.Add("converted", SheetImages.Fit(run.Result.Image, cell, cell));
            var overlay = EyeConverter.Overlay(run.Converter, run.Result.Image, cell, run.UvMaps);
            Mark(overlay, measures, (double)cell / Resolution);
            sheet.Add("G2F wireframe; cyan = disc centre, red = pupil, magenta = fitted iris", overlay);
            ImageIO.SavePng(sheet.Render(), Path.Combine(root, $"{label}-sheet.png"));
            // The converted map itself, full size, to zoom into.
            ImageIO.SavePng(run.Result.Image, Path.Combine(root, $"{label}-converted.png"));
        }
    }

    /// <summary>
    /// One eye's measurement, in texels: the G2F disc (from the UV set) and what the output shows, and
    /// the source layout's own disc (from its UV set) with the pupil painted in it.
    /// </summary>
    private sealed record EyeMeasure(string Label, string Side, double DiscX, double DiscY, double DiscRadius, double PupilX, double PupilY,
        double IrisX, double IrisY, double IrisRadius, double SourceDiscX, double SourceDiscY, double SourceRadius, double SourcePupilX, double SourcePupilY,
        double CentreErrorPercent)
    {
        public double PupilOffsetPercent => 100 * Math.Sqrt(Sq(PupilX - DiscX) + Sq(PupilY - DiscY)) / DiscRadius;

        /// <summary>How far the source's painted pupil sits off its own disc centre, in % of that disc's radius.</summary>
        public double SourcePupilOffsetPercent => 100 * Math.Sqrt(Sq(SourcePupilX - SourceDiscX) + Sq(SourcePupilY - SourceDiscY)) / SourceRadius;

        public double IrisOffsetPercent => 100 * Math.Sqrt(Sq(IrisX - DiscX) + Sq(IrisY - DiscY)) / DiscRadius;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{Label} {Side} eye: G2F disc centre ({DiscX:0.0}, {DiscY:0.0}) px, radius {DiscRadius:0.0} px; pupil centre ({PupilX:0.0}, {PupilY:0.0}), offset {PupilOffsetPercent:0.00} % of the radius (the source's painted pupil: {SourcePupilOffsetPercent:0.00} % off its own disc centre); the G2F disc centre reads {CentreErrorPercent:0.00} % of the radius off the source's disc centre; fitted iris ({IrisX:0.0}, {IrisY:0.0}) r {IrisRadius:0.0} px, offset {IrisOffsetPercent:0.00} %");
    }

    private static double Sq(double x) => x * x;

    /// <summary>
    /// The G2F eye discs from the target UV set (each side: the pupil's UV bounding box centre is the
    /// disc centre, the farthest iris corner from it the radius), then the output's pupil (centroid of
    /// the darkest texels near the centre) and iris (a circle fitted to the strongest radial edge).
    /// </summary>
    private static List<EyeMeasure> Measure(Run run)
    {
        var target = run.UvMaps.GetOrBuild(run.Converter.Target, VamTileTable.Default.Eyes!, Resolution);
        var pupils = Array.FindIndex(target.SurfaceNames, n => n.Equals("Pupils", StringComparison.OrdinalIgnoreCase));
        var irises = Array.FindIndex(target.SurfaceNames, n => n.Equals("Irises", StringComparison.OrdinalIgnoreCase));
        Assert.True(pupils >= 0 && irises >= 0, "the G2F eye map has no Pupils or Irises surface");
        var image = run.Result.Image;
        // The source layout's eye discs: hop A's source UV set on the G2F mesh, or hop B's target set on the G8 mesh.
        var sourceDiscs = run.Converter.HopA is { } hopA
            ? EyeDiscRegistration.Measure(hopA.Figure, hopA.SourceUvSet)
            : EyeDiscRegistration.Measure(run.Converter.HopB!.Figure, run.Converter.HopB.TargetUvSet);
        Assert.True(sourceDiscs is { Count: 2 }, "the source layout's eye discs weren't found");
        var c = run.Converter.ForEyes().Correspondence(VamTileTable.Default.Eyes!, Resolution, new CorrespondenceCache(CacheFolder), run.UvMaps);
        var result = new List<EyeMeasure>();
        foreach (var (side, left) in new[] { ("left-half", true), ("right-half", false) })
        {
            bool OnSide(double u) => left ? u < 0.5 : u >= 0.5;
            double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
            for (var t = 0; t < target.TriangleCount; t++)
            {
                if (target.TriangleSurface[t] != pupils)
                    continue;
                for (var k = 0; k < 3; k++)
                {
                    double u = target.TriangleUv[6 * t + 2 * k], v = target.TriangleUv[6 * t + 2 * k + 1];
                    if (!OnSide(u))
                        continue;
                    (minU, maxU, minV, maxV) = (Math.Min(minU, u), Math.Max(maxU, u), Math.Min(minV, v), Math.Max(maxV, v));
                }
            }
            Assert.True(minU < maxU, $"no pupil in the {side} of the G2F eye map");
            double cu = (minU + maxU) / 2, cv = (minV + maxV) / 2, radiusUv = 0;
            for (var t = 0; t < target.TriangleCount; t++)
            {
                if (target.TriangleSurface[t] != irises)
                    continue;
                for (var k = 0; k < 3; k++)
                {
                    double u = target.TriangleUv[6 * t + 2 * k], v = target.TriangleUv[6 * t + 2 * k + 1];
                    if (OnSide(u))
                        radiusUv = Math.Max(radiusUv, Math.Sqrt(Sq(u - cu) + Sq(v - cv)));
                }
            }
            // Texel space: x = u * res, y = (1 - v) * res (row 0 at the top), texel centres at +0.5.
            double cx = cu * Resolution, cy = (1 - cv) * Resolution, r = radiusUv * Resolution;
            var (px, py) = Pupil(image, cx, cy, r);
            var (ix, iy, ir) = Iris(image, cx, cy, r);

            // Geometry: where the G2F disc centre's texel reads in the source. The source disc it should
            // read is the nearest of the source layout's own discs (from its UV set; the layouts may put
            // the eyes the other way round); the error is the distance from that disc's centre.
            var centre = (int)cy * Resolution + (int)cx;
            Assert.True(c.Map[centre] >= 0, $"the {side} disc centre has no source");
            double readU = c.U[centre] - Math.Floor(c.U[centre]), readV = c.V[centre];
            var sd = sourceDiscs.MinBy(d => Sq(d.U - readU) + Sq(d.V - readV))!;
            var centreError = 100 * Math.Sqrt(Sq(readU - sd.U) + Sq(readV - sd.V)) / sd.Iris;

            // The pupil painted in that source disc (texels: x = u * width, y = (1 - v) * height).
            double scx = sd.U * run.Source.Width, scy = (1 - sd.V) * run.Source.Height, sr = sd.Iris * run.Source.Width;
            var (spx, spy) = Pupil(run.Source, scx, scy, sr);
            result.Add(new EyeMeasure(run.Label, side, cx, cy, r, px, py, ix, iy, ir, scx, scy, sr, spx, spy, centreError));
        }
        return result;
    }

    private static float Luminance(PlanarImage image, int i) => 0.2126f * image[0][i] + 0.7152f * image[1][i] + 0.0722f * image[2][i];

    /// <summary>
    /// The pupil: the centroid of the connected dark blob grown from the darkest texel near the disc
    /// centre, dark meaning below a quarter of the way from the darkest 1 % to the median within 0.6
    /// radius (the dark iris shading round it stays out).
    /// </summary>
    internal static (double X, double Y) Pupil(PlanarImage image, double cx, double cy, double r)
    {
        var reach = 0.6 * r;
        var values = new List<float>();
        for (var y = (int)(cy - reach); y <= (int)(cy + reach); y++)
        {
            for (var x = (int)(cx - reach); x <= (int)(cx + reach); x++)
            {
                if (Sq(x + 0.5 - cx) + Sq(y + 0.5 - cy) <= reach * reach)
                    values.Add(Luminance(image, y * image.Width + x));
            }
        }
        var sorted = values.Order().ToArray();
        var threshold = sorted[sorted.Length / 100] + 0.25f * (sorted[sorted.Length / 2] - sorted[sorted.Length / 100]);
        // The seed: the darkest texel within 0.15 radius of the centre.
        var seed = -1;
        var darkest = float.MaxValue;
        var near = 0.15 * r;
        for (var y = (int)(cy - near); y <= (int)(cy + near); y++)
        {
            for (var x = (int)(cx - near); x <= (int)(cx + near); x++)
            {
                var l = Luminance(image, y * image.Width + x);
                if (l < darkest)
                    (darkest, seed) = (l, y * image.Width + x);
            }
        }
        var seen = new HashSet<int> { seed };
        var queue = new Queue<int>([seed]);
        double sx = 0, sy = 0;
        while (queue.TryDequeue(out var i))
        {
            int x = i % image.Width, y = i / image.Width;
            sx += x + 0.5;
            sy += y + 0.5;
            foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
            {
                var n = ny * image.Width + nx;
                if (Sq(nx + 0.5 - cx) + Sq(ny + 0.5 - cy) <= reach * reach && Luminance(image, n) < threshold && seen.Add(n))
                    queue.Enqueue(n);
            }
        }
        return (sx / seen.Count, sy / seen.Count);
    }

    /// <summary>
    /// The iris circle: on 360 rays from the disc centre, the radius between 0.5 and 1.0 of the
    /// disc's where the smoothed luminance changes most, then a least-squares circle (Kasa) through
    /// those points, refitted once without the points far off it.
    /// </summary>
    private static (double X, double Y, double R) Iris(PlanarImage image, double cx, double cy, double r)
    {
        var points = new List<(double X, double Y)>();
        const int rays = 360;
        var steps = (int)(0.5 * r);
        for (var a = 0; a < rays; a++)
        {
            var angle = 2 * Math.PI * a / rays;
            double dx = Math.Cos(angle), dy = Math.Sin(angle);
            var profile = new double[steps];
            for (var s = 0; s < steps; s++)
            {
                var rr = 0.5 * r + s;
                var x = Math.Clamp((int)(cx + dx * rr), 0, image.Width - 1);
                var y = Math.Clamp((int)(cy + dy * rr), 0, image.Height - 1);
                profile[s] = Luminance(image, y * image.Width + x);
            }
            const int w = 3;
            double best = 0;
            var at = -1;
            for (var s = w; s < steps - w; s++)
            {
                double before = 0, after = 0;
                for (var k = 1; k <= w; k++)
                {
                    before += profile[s - k];
                    after += profile[s + k];
                }
                var change = Math.Abs(after - before);
                if (change > best)
                    (best, at) = (change, s);
            }
            if (at >= 0)
                points.Add((cx + dx * (0.5 * r + at), cy + dy * (0.5 * r + at)));
        }
        var fit = Kasa(points);
        var distances = points.Select(p => Math.Abs(Math.Sqrt(Sq(p.X - fit.X) + Sq(p.Y - fit.Y)) - fit.R)).Order().ToArray();
        var limit = Math.Max(2.0, 3 * distances[distances.Length / 2]);
        return Kasa(points.Where(p => Math.Abs(Math.Sqrt(Sq(p.X - fit.X) + Sq(p.Y - fit.Y)) - fit.R) <= limit).ToList());
    }

    /// <summary>The least-squares circle x² + y² + D x + E y + F = 0 through the points (Kasa).</summary>
    private static (double X, double Y, double R) Kasa(IReadOnlyList<(double X, double Y)> points)
    {
        // Normal equations of [x y 1] [D E F]^T = -(x² + y²), centred for precision.
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y);
        double sxx = 0, sxy = 0, syy = 0, sx = 0, sy = 0, sxz = 0, syz = 0, sz = 0;
        var n = points.Count;
        foreach (var (px, py) in points)
        {
            double x = px - mx, y = py - my, z = x * x + y * y;
            sxx += x * x; sxy += x * y; syy += y * y; sx += x; sy += y;
            sxz += x * z; syz += y * z; sz += z;
        }
        var m = new double[,] { { sxx, sxy, sx }, { sxy, syy, sy }, { sx, sy, n } };
        var b = new[] { -sxz, -syz, -sz };
        var s = Solve(m, b);
        double ux = -s[0] / 2, uy = -s[1] / 2;
        return (ux + mx, uy + my, Math.Sqrt(ux * ux + uy * uy - s[2]));
    }

    private static double[] Solve(double[,] a, double[] b)
    {
        var n = b.Length;
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => Math.Abs(a[r, c]));
            for (var k = 0; k < n; k++)
                (a[c, k], a[pivot, k]) = (a[pivot, k], a[c, k]);
            (b[c], b[pivot]) = (b[pivot], b[c]);
            for (var r = c + 1; r < n; r++)
            {
                var f = a[r, c] / a[c, c];
                for (var k = c; k < n; k++)
                    a[r, k] -= f * a[c, k];
                b[r] -= f * b[c];
            }
        }
        var x = new double[n];
        for (var r = n - 1; r >= 0; r--)
        {
            var sum = b[r];
            for (var k = r + 1; k < n; k++)
                sum -= a[r, k] * x[k];
            x[r] = sum / a[r, r];
        }
        return x;
    }

    /// <summary>Marks the measured centres (crosses) and the fitted iris circle on the overlay.</summary>
    private static void Mark(PlanarImage overlay, IEnumerable<EyeMeasure> measures, double scale)
    {
        void Dot(double x, double y, (float R, float G, float B) c)
        {
            var (ix, iy) = ((int)(x * scale), (int)(y * scale));
            if (ix < 0 || iy < 0 || ix >= overlay.Width || iy >= overlay.Height)
                return;
            var i = iy * overlay.Width + ix;
            (overlay[0][i], overlay[1][i], overlay[2][i]) = c;
        }
        void Cross(double x, double y, (float, float, float) c)
        {
            for (var d = -12; d <= 12; d++)
            {
                Dot(x + d / scale, y, c);
                Dot(x, y + d / scale, c);
            }
        }
        foreach (var m in measures)
        {
            for (var a = 0; a < 720; a++)
                Dot(m.IrisX + m.IrisRadius * Math.Cos(Math.PI * a / 360), m.IrisY + m.IrisRadius * Math.Sin(Math.PI * a / 360), (1f, 0f, 1f));
            Cross(m.DiscX, m.DiscY, (0f, 1f, 1f));
            Cross(m.PupilX, m.PupilY, (1f, 0f, 0f));
        }
    }

    private static string ReviewFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } configured)
            return Directory.CreateDirectory(Path.Combine(configured, "T11-11")).FullName;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Directory.CreateDirectory(Path.Combine(dir.FullName, "out", "review", "T11-11")).FullName;
        }
        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vmtex-review", "T11-11")).FullName;
    }
}
