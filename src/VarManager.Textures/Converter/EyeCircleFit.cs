using System.Globalization;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>
/// A circle in a source image (T11-12), in texels: (0, 0) is the image's top-left corner, so texel
/// (i, j) covers [i, i + 1] × [j, j + 1] and its centre is (i + 0.5, j + 0.5).
/// </summary>
public sealed record EyeCircle(double X, double Y, double R)
{
    /// <summary>The same circle with every value rounded to 0.01 texel: what a job stores, so a fitted circle and its stored copy are the same numbers.</summary>
    public EyeCircle Rounded() => new(Round(X), Round(Y), Round(R));

    /// <summary>The circle in an image <paramref name="sx"/> times as wide and <paramref name="sy"/> times as high (radius with the width).</summary>
    public EyeCircle Scaled(double sx, double sy) => new(X * sx, Y * sy, R * sx);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X:0.00}, {Y:0.00}) r {R:0.00}");

    private static double Round(double v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}

/// <summary>One eye of a source image (T11-12): its pupil and its iris (the limbus), each a circle of its own.</summary>
public sealed record SourceEye(EyeCircle Pupil, EyeCircle Iris)
{
    public SourceEye Rounded() => new(Pupil.Rounded(), Iris.Rounded());

    public SourceEye Scaled(double sx, double sy) => new(Pupil.Scaled(sx, sy), Iris.Scaled(sx, sy));

    public override string ToString() => $"pupil {Pupil}, iris {Iris}";
}

/// <summary>What <see cref="EyeCircleFit.Fit"/> found: the eyes left to right, and a score per eye (higher is clearer).</summary>
public sealed record EyeFitResult(IReadOnlyList<SourceEye> Eyes, IReadOnlyList<double> Scores, IReadOnlyList<string> Notes);

/// <summary>
/// T11-12: finds the irises and pupils in an eye image of any layout (a loose iris image, two irises
/// side by side, a DAZ-style eye map with iris discs and sclera discs) by their edges, so an eye map
/// from a figure no route knows can be mapped radially into VaM's iris discs.
/// </summary>
/// <remarks>
/// <para>Steps:</para>
/// <list type="number">
/// <item>Luminance, shrunk to at most <see cref="WorkSize"/> px and blurred a little.</item>
/// <item>Circle centres by a gradient Hough vote: every strong edge texel votes along its gradient,
/// both ways, at every radius; peaks of the vote are the centres of round things.</item>
/// <item>Per candidate centre: on <see cref="CandidateRays"/> rays, the radial contrast (luminance just
/// outside minus just inside) at each radius; the median over the rays is the circle's support, so
/// highlights, text or veins crossing a few rays don't count. The pupil is the radius where it gets
/// brightest outwards (dark inside); the iris the first strong ring of either sign at
/// <see cref="MinPupilShare"/> to <see cref="MaxPupilShare"/> times the pupil's radius out. The score
/// is the product of the two supports: a pupil inside a crisp, round iris.</item>
/// <item>The best candidate is an eye; a second one of about the same size beside it (a pair side by
/// side in one row) is the other eye. Candidates inside an eye already taken are the same eye.</item>
/// <item>Each circle refined at full size: on <see cref="RefineRays"/> rays the strongest edge near
/// the circle (sub-texel), then a least-squares circle (Kasa) refitted without the points far off it
/// (median absolute deviation), twice from the new centre. Pupil and iris get their own centres.</item>
/// </list>
/// Deterministic: no randomness, fixed orders, every sum in a fixed sequence.
/// </remarks>
public static class EyeCircleFit
{
    /// <summary>The working size of the candidate search, in texels (the longer side).</summary>
    public const int WorkSize = 512;

    /// <summary>The smallest pupil radius / iris radius the fit takes: a sclera disc's corneal hole is about 0.2 of the disc.</summary>
    public const double MinPupilShare = 0.24;

    /// <summary>The largest pupil radius / iris radius the fit takes.</summary>
    public const double MaxPupilShare = 0.7;

    /// <summary>The smallest iris radius the fit takes, as a share of the image's shorter side (a logo or a speck is not an eye).</summary>
    public const double MinIrisShare = 0.06;

    /// <summary>A second eye is taken when its score is at least this share of the best's.</summary>
    public const double SecondEyeShare = 0.3;

    public const int CandidateRays = 96;

    public const int RefineRays = 360;

    private const int MaxCandidates = 48;

    private const int MaxDarkCandidates = 16;

    private static readonly int[] BothSides = [-1, 1];

    /// <summary>Against the gradient: towards the darker side.</summary>
    private static readonly int[] DarkSide = [-1];

    /// <summary>How far from the candidate's radius the refinement looks, as a share of it.</summary>
    private const double RefineWindow = 0.12;

    /// <summary>The blur of the iris refinement's plane, as a share of the iris radius.</summary>
    private const double IrisRefineBlur = 0.015;

    /// <summary>Finds the eyes in <paramref name="image"/> (1, 3 or 4 channels, sRGB 0..1). No eye found: an empty list and a note.</summary>
    public static EyeFitResult Fit(PlanarImage image, CancellationToken cancel = default)
    {
        var lum = Luminance(image);
        int width = image.Width, height = image.Height;
        var factor = Math.Max(1, (Math.Max(width, height) + WorkSize - 1) / WorkSize);
        var (work, ww, wh) = Shrink(lum, width, height, factor);
        work = Gaussian.Blur(work, ww, wh, 1f);
        cancel.ThrowIfCancellationRequested();

        var rMin = Math.Max(3.0, 0.01 * Math.Min(ww, wh));
        var rMax = 0.5 * Math.Min(ww, wh);
        // Centres of round things (both ways along the gradient), and of dark discs in log luminance
        // (towards the dark side only): a pupil painted off-centre sits on the slope of its iris's
        // peak in the first vote, but peaks on its own in the second.
        var logWork = LogOf(work);
        var centres = Centres(work, ww, wh, rMin, rMax, false, MaxCandidates);
        foreach (var c in Centres(logWork, ww, wh, rMin, rMax, true, MaxDarkCandidates))
        {
            if (!centres.Contains(c))
                centres.Add(c);
        }
        cancel.ThrowIfCancellationRequested();

        var fine = new float[work.Length];
        var smooth = Gaussian.Blur(work, ww, wh, 2f);
        for (var i = 0; i < fine.Length; i++)
            fine[i] = Math.Abs(work[i] - smooth[i]);
        var planes = new Planes(work, logWork, Gaussian.Blur(fine, ww, wh, 1f), ww, wh);
        var candidates = new List<Candidate>();
        foreach (var (cx, cy) in centres)
        {
            if (Evaluate(planes, cx, cy, centres, rMin, rMax) is { } c)
                candidates.Add(c);
        }
        var notes = new List<string>();
        var chosen = Choose(candidates);
        if (chosen.Count == 0)
        {
            notes.Add("No iris was found: no round dark pupil inside a round iris. Give the circles by hand.");
            return new EyeFitResult([], [], notes);
        }
        cancel.ThrowIfCancellationRequested();

        // Refine at full size on a lightly blurred luminance (about one working texel).
        var full = factor > 1 ? Gaussian.Blur(lum, width, height, 0.5f * factor) : lum;
        var eyes = new List<SourceEye>();
        var scores = new List<double>();
        foreach (var c in chosen.OrderBy(c => c.IrisX))
        {
            cancel.ThrowIfCancellationRequested();
            var (x, y) = ((c.X + 0.5) * factor, (c.Y + 0.5) * factor);
            var pupil = Refine(full, width, height, new EyeCircle(x, y, c.Pupil * factor), 1);
            (x, y) = ((c.IrisX + 0.5) * factor, (c.IrisY + 0.5) * factor);
            // The iris on a plane blurred by about 1.5 % of its radius: its fibres fade, its rim stays.
            var irisPlane = Gaussian.Blur(lum, width, height, (float)Math.Max(0.5 * factor, IrisRefineBlur * c.Iris * factor));
            var iris = Refine(irisPlane, width, height, new EyeCircle(x, y, c.Iris * factor), c.IrisSign);
            eyes.Add(new SourceEye(pupil, iris).Rounded());
            scores.Add(c.Score);
        }
        notes.AddRange(Check(eyes));
        return new EyeFitResult(eyes, scores, notes);
    }

    /// <summary>
    /// What looks odd about a pack's circles (fitted or given): two irises of different sizes, a pupil
    /// outside the shares the fit takes. Depends on the circles alone, so a job re-run from its copy
    /// (circles stored) reports the same notes as the run that fitted them.
    /// </summary>
    public static List<string> Check(IReadOnlyList<SourceEye> eyes)
    {
        var notes = new List<string>();
        if (eyes.Count == 2 && Math.Abs(eyes[0].Iris.R - eyes[1].Iris.R) > 0.1 * Math.Max(eyes[0].Iris.R, eyes[1].Iris.R))
            notes.Add("The two irises differ in size by more than 10 %: check the circles.");
        foreach (var eye in eyes)
        {
            var share = eye.Pupil.R / eye.Iris.R;
            if (share is < MinPupilShare or > MaxPupilShare)
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"A pupil is {share:0.00} of its iris: check the circles."));
        }
        return notes;
    }

    private sealed record Candidate(double X, double Y, double Pupil, double IrisX, double IrisY, double Iris, int IrisSign, double Score);

    /// <summary>Rec. 709 luminance of the sRGB values (a grey image is its own luminance).</summary>
    internal static float[] Luminance(PlanarImage image)
    {
        if (image.Channels < 3)
            return (float[])image[0].Clone();
        var result = new float[image.PixelCount];
        float[] r = image[0], g = image[1], b = image[2];
        for (var i = 0; i < result.Length; i++)
            result[i] = 0.2126f * r[i] + 0.7152f * g[i] + 0.0722f * b[i];
        return result;
    }

    /// <summary>Averages <paramref name="n"/> × <paramref name="n"/> blocks (edge blocks average what they hold).</summary>
    private static (float[] Plane, int Width, int Height) Shrink(float[] plane, int width, int height, int n)
    {
        if (n == 1)
            return ((float[])plane.Clone(), width, height);
        int w = (width + n - 1) / n, h = (height + n - 1) / n;
        var result = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                double sum = 0;
                var count = 0;
                for (var yy = y * n; yy < Math.Min(height, (y + 1) * n); yy++)
                {
                    for (var xx = x * n; xx < Math.Min(width, (x + 1) * n); xx++)
                    {
                        sum += plane[yy * width + xx];
                        count++;
                    }
                }
                result[y * w + x] = (float)(sum / count);
            }
        }
        return (result, w, h);
    }

    /// <summary>The peaks of the gradient Hough vote, strongest first (texel centres of the working image).</summary>
    private static List<(double X, double Y)> Centres(float[] work, int w, int h, double rMin, double rMax, bool towardsDarkOnly, int count)
    {
        var gx = new float[w * h];
        var gy = new float[w * h];
        var mag = new float[w * h];
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                float a = work[i - w - 1], b = work[i - w], c = work[i - w + 1], d = work[i - 1], f = work[i + 1], g = work[i + w - 1], k = work[i + w], l = work[i + w + 1];
                gx[i] = (c + 2 * f + l - a - 2 * d - g) / 8;
                gy[i] = (g + 2 * k + l - a - 2 * b - c) / 8;
                mag[i] = MathF.Sqrt(gx[i] * gx[i] + gy[i] * gy[i]);
            }
        }
        // Edge texels: the strongest 15 % (and at least a small absolute step).
        var sorted = (float[])mag.Clone();
        Array.Sort(sorted);
        var threshold = Math.Max(0.004f, sorted[(int)(0.85 * (sorted.Length - 1))]);
        var acc = new float[w * h];
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                if (mag[i] < threshold)
                    continue;
                double dx = gx[i] / mag[i], dy = gy[i] / mag[i];
                foreach (var s in towardsDarkOnly ? DarkSide : BothSides)
                {
                    for (var r = rMin; r <= rMax; r += 1)
                    {
                        var px = (int)Math.Floor(x + 0.5 + s * r * dx);
                        var py = (int)Math.Floor(y + 0.5 + s * r * dy);
                        if (px < 0 || py < 0 || px >= w || py >= h)
                            break;
                        acc[py * w + px] += mag[i];
                    }
                }
            }
        }
        acc = Gaussian.Blur(acc, w, h, 1.5f);
        var window = (int)Math.Max(3, Math.Round(rMin));
        var peaks = new List<(float Value, int Index)>();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = acc[y * w + x];
                if (v <= 0)
                    continue;
                var peak = true;
                for (var yy = Math.Max(0, y - window); yy <= Math.Min(h - 1, y + window) && peak; yy++)
                {
                    for (var xx = Math.Max(0, x - window); xx <= Math.Min(w - 1, x + window); xx++)
                    {
                        var o = acc[yy * w + xx];
                        // Ties go to the first texel in scan order, so a flat top gives one peak.
                        if (o > v || (o == v && yy * w + xx < y * w + x))
                        {
                            peak = false;
                            break;
                        }
                    }
                }
                if (peak)
                    peaks.Add((v, y * w + x));
            }
        }
        return peaks.OrderByDescending(p => p.Value).ThenBy(p => p.Index).Take(count)
            .Select(p => (p.Index % w + 0.5, p.Index / w + 0.5)).ToList();
    }

    /// <summary>Bilinear luminance at continuous (x, y) (texel centres at +0.5), or NaN outside the image.</summary>
    private static double Sample(float[] plane, int w, int h, double x, double y)
    {
        x -= 0.5;
        y -= 0.5;
        if (x < 0 || y < 0 || x > w - 1 || y > h - 1)
            return double.NaN;
        int x0 = Math.Min(w - 2, (int)x), y0 = Math.Min(h - 2, (int)y);
        if (w == 1 || h == 1)
            return plane[Math.Clamp((int)Math.Round(y), 0, h - 1) * w + Math.Clamp((int)Math.Round(x), 0, w - 1)];
        double fx = x - x0, fy = y - y0;
        var i = y0 * w + x0;
        return (plane[i] * (1 - fx) + plane[i + 1] * fx) * (1 - fy) + (plane[i + w] * (1 - fx) + plane[i + w + 1] * fx) * fy;
    }

    /// <summary>The pupil's contrast step: luminance at r + h minus at r − h, h 10 % of r (a soft pupil edge spreads wide).</summary>
    private const double PupilStep = 0.1;

    /// <summary>The iris's contrast step, 5 % of r: a dark limbus ring and the disc's outline stay apart.</summary>
    private const double IrisStep = 0.05;

    /// <summary>The working planes: luminance, its log (dark steps count like bright ones) and its fine texture.</summary>
    private sealed record Planes(float[] Linear, float[] Log, float[] Texture, int Width, int Height);

    /// <summary>log(L + <see cref="LogFloor"/>): the pupil's step from black to a dark iris is as large as a dark iris's to a white sclera.</summary>
    private const float LogFloor = 0.03f;

    internal static float[] LogOf(float[] plane) => plane.Select(v => MathF.Log(Math.Max(0f, v) + LogFloor)).ToArray();

    /// <summary>The median over the rays of each radius's contrast (outside minus inside), from <paramref name="first"/> to <paramref name="last"/>; NaN where under 3/4 of the rays lie in the image.</summary>
    private static double[] Profile(float[] plane, int w, int h, double cx, double cy, int first, int last, bool absolute, double share)
    {
        var result = new double[last + 1];
        Array.Fill(result, double.NaN);
        var values = new double[CandidateRays];
        for (var r = first; r <= last; r++)
        {
            var hstep = Math.Max(1.5, share * r);
            var n = 0;
            for (var a = 0; a < CandidateRays; a++)
            {
                var angle = 2 * Math.PI * a / CandidateRays;
                double dx = Math.Cos(angle), dy = Math.Sin(angle);
                var outer = Sample(plane, w, h, cx + dx * (r + hstep), cy + dy * (r + hstep));
                var inner = Sample(plane, w, h, cx + dx * (r - hstep), cy + dy * (r - hstep));
                if (double.IsNaN(outer) || double.IsNaN(inner))
                    continue;
                values[n++] = absolute ? Math.Abs(outer - inner) : outer - inner;
            }
            if (n < CandidateRays * 3 / 4)
                break;
            result[r] = Median(values, n);
        }
        return result;
    }

    /// <summary>The median of <paramref name="plane"/> over the rays between radii <paramref name="from"/> and <paramref name="to"/> (4 rings).</summary>
    private static double BandMedian(float[] plane, int w, int h, double cx, double cy, double from, double to)
    {
        var values = new List<double>();
        for (var a = 0; a < CandidateRays; a++)
        {
            var angle = 2 * Math.PI * a / CandidateRays;
            for (var t = 0; t < 4; t++)
            {
                var r = from + (to - from) * (t + 0.5) / 4;
                var v = Sample(plane, w, h, cx + Math.Cos(angle) * r, cy + Math.Sin(angle) * r);
                if (!double.IsNaN(v))
                    values.Add(v);
            }
        }
        return values.Count == 0 ? double.NaN : Median([.. values], values.Count);
    }

    /// <summary>
    /// The candidate whose pupil is centred at (cx, cy): the pupil is the innermost ring there that
    /// gets clearly brighter outwards in log luminance (a near-black disc). Its iris may have a centre
    /// of its own (a pupil painted off-centre): every centre in <paramref name="centres"/> near the
    /// pupil is tried, and the iris is the ring there, within the pupil-to-iris shares, best by contrast
    /// times how much finer texture lies inside than outside (an iris is fibrous; the sclera ring or
    /// background round it is smoother), which keeps an iris's inner collarette and a disc's outline
    /// from passing for its limbus. Null when there is no such pair.
    /// </summary>
    private static Candidate? Evaluate(Planes planes, double cx, double cy, IReadOnlyList<(double X, double Y)> centres, double rMin, double rMax)
    {
        int w = planes.Width, h = planes.Height;
        var first = (int)Math.Ceiling(rMin);
        var steps = (int)Math.Floor(rMax);
        var lastPupil = (int)(steps * MaxPupilShare);
        var dark = Profile(planes.Log, w, h, cx, cy, first, lastPupil, absolute: false, PupilStep);
        double strongest = 0;
        for (var r = first; r <= lastPupil && !double.IsNaN(dark[r]); r++)
            strongest = Math.Max(strongest, dark[r]);
        var pupil = FirstPeak(dark, first, lastPupil, Math.Max(MinLogContrast, PupilShareOfStrongest * strongest));
        if (pupil < 0)
            return null;
        var from = (int)Math.Ceiling(pupil / MaxPupilShare);
        var to = Math.Min(steps, (int)Math.Floor(pupil / MinPupilShare));
        if (from >= to)
            return null;

        Candidate? best = null;
        foreach (var (ix, iy) in centres)
        {
            var offset = Math.Sqrt((ix - cx) * (ix - cx) + (iy - cy) * (iy - cy));
            if (offset > MaxPupilOffset * to)
                continue;
            if (Iris(planes, ix, iy, Math.Max(from, (int)Math.Ceiling(offset + pupil + 1)), to) is not { } iris)
                continue;
            // How dark the band between them is: an iris is darker than a sclera (whose discs also have
            // a dark hole in the middle in DAZ-style layouts).
            var band = BandMedian(planes.Linear, w, h, ix, iy, pupil + offset + 0.1 * (iris.R - pupil), iris.R - 0.1 * (iris.R - pupil));
            var darkness = double.IsNaN(band) ? 0.05 : Math.Max(0.05, 1 - band);
            var score = dark[pupil] * iris.Contrast * darkness * darkness;
            if (best is null || score > best.Score)
                best = new Candidate(cx - 0.5, cy - 0.5, Peak(dark, pupil), ix - 0.5, iy - 0.5, iris.R, iris.Sign, score);
        }
        return best;
    }

    /// <summary>How far an iris centre may lie from its pupil's, as a share of the largest iris radius tried.</summary>
    private const double MaxPupilOffset = 0.15;

    /// <summary>The iris ring at (cx, cy) between radii <paramref name="from"/> and <paramref name="to"/>, or null.</summary>
    private static (double R, double Contrast, int Sign)? Iris(Planes planes, double cx, double cy, int from, int to)
    {
        int w = planes.Width, h = planes.Height;
        if (from >= to)
            return null;
        var signed = Profile(planes.Linear, w, h, cx, cy, from, to, absolute: false, IrisStep);
        var absolute = signed.Select(v => double.IsNaN(v) ? v : Math.Abs(v)).ToArray();
        double best = 0;
        for (var r = from; r <= to && !double.IsNaN(absolute[r]); r++)
            best = Math.Max(best, absolute[r]);
        if (best < MinContrast)
            return null;
        var iris = -1;
        double irisScore = 0;
        for (var r = from; r <= to && !double.IsNaN(absolute[r]); r++)
        {
            var peak = absolute[r] >= absolute[Math.Max(from, r - 1)] && (r == to || double.IsNaN(absolute[r + 1]) || absolute[r] >= absolute[r + 1]);
            if (!peak || absolute[r] < Math.Max(MinContrast, IrisShareOfStrongest * best))
                continue;
            var inside = BandMedian(planes.Texture, w, h, cx, cy, 0.75 * r, 0.92 * r);
            var outside = BandMedian(planes.Texture, w, h, cx, cy, 1.08 * r, 1.25 * r);
            // The texture lost across the ring (at least a little, so a smooth iris on a veined sclera still counts).
            var drop = double.IsNaN(outside) ? 0.5 * inside : Math.Max(0.15 * inside, inside - outside);
            var score = absolute[r] * drop;
            if (score > irisScore)
                (iris, irisScore) = (r, score);
        }
        if (iris < 0 || iris < MinIrisShare * Math.Min(w, h))
            return null;
        var sign = signed[iris] < 0 ? -1 : 1;
        if (OuterRing(planes, cx, cy, iris, to, sign, absolute[iris]) is { } outer)
            return outer;
        return (Peak(absolute, iris), absolute[iris], sign);
    }

    /// <summary>
    /// A painted ring round the fibrous iris (a smooth band, darker or brighter the same way as the
    /// fibres' edge, then a second step the same way, such as fibres, a darker grey ring, then the
    /// black of the map): the iris as painted ends at the ring's outer edge, as a plain iris disc ends
    /// at its rim. A step the other way (iris to a white sclera, then the sclera's edge) is not a ring.
    /// Null when there is none.
    /// </summary>
    private static (double R, double Contrast, int Sign)? OuterRing(Planes planes, double cx, double cy, int iris, int to, int sign, double contrast)
    {
        int w = planes.Width, h = planes.Height;
        var from = (int)Math.Ceiling(OuterRingMin * iris);
        var last = Math.Min(to, (int)Math.Floor(OuterRingMax * iris));
        if (from >= last)
            return null;
        var signed = Profile(planes.Linear, w, h, cx, cy, iris + 1, last, absolute: false, IrisStep);
        var ring = -1;
        for (var r = from; r <= last && !double.IsNaN(signed[r]); r++)
        {
            var v = sign * signed[r];
            var peak = v >= sign * signed[r - 1] && (r == last || double.IsNaN(signed[r + 1]) || v >= sign * signed[r + 1]);
            if (peak && v >= Math.Max(MinContrast, OuterRingContrast * contrast) && (ring < 0 || v > sign * signed[ring]))
                ring = r;
        }
        if (ring < 0)
            return null;
        // Nothing the other way in between (a sclera, a highlight band), and the band smooth next to the fibres.
        for (var r = iris + 1; r < ring; r++)
        {
            if (!double.IsNaN(signed[r]) && -sign * signed[r] >= OuterRingContrast * contrast)
                return null;
        }
        var fibres = BandMedian(planes.Texture, w, h, cx, cy, 0.75 * iris, 0.92 * iris);
        var band = BandMedian(planes.Texture, w, h, cx, cy, iris + 0.15 * (ring - iris), ring - 0.15 * (ring - iris));
        if (double.IsNaN(fibres) || double.IsNaN(band) || band > OuterRingSmooth * fibres)
            return null;
        return (Peak(signed.Select(v => double.IsNaN(v) ? v : sign * v).ToArray(), ring), sign * signed[ring], sign);
    }

    /// <summary>A painted ring's outer edge lies between these shares of the fibres' edge.</summary>
    private const double OuterRingMin = 1.08, OuterRingMax = 1.5;

    /// <summary>A painted ring's outer step is at least this share of the fibres' edge (and nothing the other way in between reaches it).</summary>
    private const double OuterRingContrast = 0.5;

    /// <summary>A painted ring is smooth: its fine texture at most this share of the fibres'.</summary>
    private const double OuterRingSmooth = 0.5;

    /// <summary>The smallest log-luminance step a pupil edge must have.</summary>
    private const double MinLogContrast = 0.3;

    /// <summary>The smallest contrast (luminance step) a pupil or iris edge must have.</summary>
    private const double MinContrast = 0.02;

    /// <summary>The pupil's edge must reach this share of the strongest brighter-outwards ring.</summary>
    private const double PupilShareOfStrongest = 0.15;

    /// <summary>The iris's edge must reach this share of the strongest ring in its range.</summary>
    private const double IrisShareOfStrongest = 0.35;

    /// <summary>The first local peak in [from, to] at or above <paramref name="threshold"/>, or −1.</summary>
    private static int FirstPeak(double[] values, int from, int to, double threshold)
    {
        for (var r = from; r <= to; r++)
        {
            if (double.IsNaN(values[r]))
                return -1;
            if (values[r] < threshold)
                continue;
            if (values[r] >= values[Math.Max(from, r - 1)] && (r == to || double.IsNaN(values[r + 1]) || values[r] >= values[r + 1]))
                return r;
        }
        return -1;
    }

    private static double Peak(double[] values, int i)
    {
        if (i <= 0 || i >= values.Length - 1 || double.IsNaN(values[i - 1]) || double.IsNaN(values[i + 1]))
            return i;
        double a = values[i - 1], b = values[i], c = values[i + 1];
        var d = a - 2 * b + c;
        return d < 0 ? i + Math.Clamp(0.5 * (a - c) / d, -0.5, 0.5) : i;
    }

    private static double Median(double[] values, int n)
    {
        var copy = values.AsSpan(0, n).ToArray();
        Array.Sort(copy);
        return n % 2 == 1 ? copy[n / 2] : 0.5 * (copy[n / 2 - 1] + copy[n / 2]);
    }

    /// <summary>The best candidate, and a second eye of about its size beside it in the same row.</summary>
    private static List<Candidate> Choose(List<Candidate> candidates)
    {
        var ordered = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.IrisY).ThenBy(c => c.IrisX).ToList();
        var distinct = new List<Candidate>();
        foreach (var c in ordered)
        {
            if (distinct.All(d => Distance(c, d) > d.Iris))
                distinct.Add(c);
        }
        if (distinct.Count == 0)
            return [];
        var first = distinct[0];
        var second = distinct.Skip(1).FirstOrDefault(c => c.Score >= SecondEyeShare * first.Score
            && Math.Abs(c.Iris - first.Iris) <= 0.25 * first.Iris
            && Math.Abs(c.IrisY - first.IrisY) <= 0.5 * first.Iris
            && Math.Abs(c.IrisX - first.IrisX) >= 1.5 * first.Iris);
        return second is null ? [first] : [first, second];
    }

    private static double Distance(Candidate a, Candidate b) => Math.Sqrt((a.IrisX - b.IrisX) * (a.IrisX - b.IrisX) + (a.IrisY - b.IrisY) * (a.IrisY - b.IrisY));

    /// <summary>
    /// A circle refined at full size: on each ray the strongest edge of the circle's sign (+1 brighter
    /// outwards, −1 darker) within ±<see cref="RefineWindow"/> of the radius, then a robust
    /// least-squares circle; twice, from the new centre.
    /// </summary>
    private static EyeCircle Refine(float[] plane, int w, int h, EyeCircle start, int sign)
    {
        var circle = start;
        for (var pass = 0; pass < 2; pass++)
        {
            var points = new List<(double X, double Y)>();
            var hstep = Math.Max(1.0, 0.04 * circle.R);
            double lo = (1 - RefineWindow) * circle.R, hi = (1 + RefineWindow) * circle.R;
            var count = (int)Math.Ceiling((hi - lo) / 0.5) + 1;
            var d = new double[count];
            for (var a = 0; a < RefineRays; a++)
            {
                var angle = 2 * Math.PI * a / RefineRays;
                double dx = Math.Cos(angle), dy = Math.Sin(angle);
                var ok = true;
                for (var k = 0; k < count && ok; k++)
                {
                    var r = lo + 0.5 * k;
                    var outer = Sample(plane, w, h, circle.X + dx * (r + hstep), circle.Y + dy * (r + hstep));
                    var inner = Sample(plane, w, h, circle.X + dx * (r - hstep), circle.Y + dy * (r - hstep));
                    ok = !double.IsNaN(outer) && !double.IsNaN(inner);
                    d[k] = sign * (outer - inner);
                }
                if (!ok)
                    continue;
                var best = 0;
                for (var k = 1; k < count; k++)
                {
                    if (d[k] > d[best])
                        best = k;
                }
                if (d[best] <= MinRefineStep)
                    continue;
                // The wide step finds the edge; a narrow one places it (a ramp on one side, such as a
                // darkening limbus, would pull the wide step's peak inwards).
                // The edge's place: the centroid of the narrow step where it is above half its peak
                // (a sharp edge's peak, a soft edge's middle).
                var near = lo + 0.5 * best;
                var fine = new List<(double R, double V)>();
                for (var r = near - hstep; r <= near + hstep; r += 0.25)
                {
                    var outer = Sample(plane, w, h, circle.X + dx * (r + FineStep), circle.Y + dy * (r + FineStep));
                    var inner = Sample(plane, w, h, circle.X + dx * (r - FineStep), circle.Y + dy * (r - FineStep));
                    if (!double.IsNaN(outer) && !double.IsNaN(inner))
                        fine.Add((r, sign * (outer - inner)));
                }
                if (fine.Count == 0)
                    continue;
                var top = fine.Max(f => f.V);
                if (top <= 0)
                    continue;
                // The run of values above half the peak that holds the peak.
                var peakAt = fine.FindIndex(f => f.V == top);
                int a0 = peakAt, a1 = peakAt;
                while (a0 > 0 && fine[a0 - 1].V >= 0.5 * top)
                    a0--;
                while (a1 < fine.Count - 1 && fine[a1 + 1].V >= 0.5 * top)
                    a1++;
                double sw = 0, sr = 0;
                for (var k = a0; k <= a1; k++)
                {
                    var weight = fine[k].V - 0.5 * top;
                    sw += weight;
                    sr += weight * fine[k].R;
                }
                var at = sw > 0 ? sr / sw : fine[peakAt].R;
                points.Add((circle.X + dx * at, circle.Y + dy * at));
            }
            if (points.Count < 12)
                return circle;
            var fit = RobustCircle(points);
            if (fit is null || !double.IsFinite(fit.R) || fit.R <= 0)
                return circle;
            circle = fit;
        }
        return circle;
    }

    /// <summary>A ray whose best step is this small (luminance, or log luminance for a pupil) has no edge.</summary>
    private const double MinRefineStep = 0.005;

    /// <summary>The narrow step that places an edge on a ray, in texels.</summary>
    private const double FineStep = 1.0;

    /// <summary>Kasa circle, refitted three times without points further off than 2.5 robust sigmas (at least 1 texel).</summary>
    internal static EyeCircle? RobustCircle(List<(double X, double Y)> points)
    {
        var current = points;
        EyeCircle? fit = null;
        for (var pass = 0; pass < 4; pass++)
        {
            if (current.Count < 3)
                break;
            fit = Kasa(current);
            if (fit is null)
                return null;
            var f = fit;
            var residuals = points.Select(p => Math.Abs(Math.Sqrt((p.X - f.X) * (p.X - f.X) + (p.Y - f.Y) * (p.Y - f.Y)) - f.R)).ToArray();
            var sorted = (double[])residuals.Clone();
            Array.Sort(sorted);
            var limit = Math.Max(1.0, 2.5 * 1.4826 * sorted[sorted.Length / 2]);
            current = points.Where((_, i) => residuals[i] <= limit).ToList();
        }
        return fit;
    }

    /// <summary>The least-squares circle x² + y² + D x + E y + F = 0 through the points (Kasa).</summary>
    internal static EyeCircle? Kasa(IReadOnlyList<(double X, double Y)> points)
    {
        double mx = 0, my = 0;
        foreach (var p in points)
        {
            mx += p.X;
            my += p.Y;
        }
        mx /= points.Count;
        my /= points.Count;
        double sxx = 0, sxy = 0, syy = 0, sx = 0, sy = 0, sxz = 0, syz = 0, sz = 0;
        foreach (var (px, py) in points)
        {
            double x = px - mx, y = py - my, z = x * x + y * y;
            sxx += x * x; sxy += x * y; syy += y * y; sx += x; sy += y;
            sxz += x * z; syz += y * z; sz += z;
        }
        var m = new[,] { { sxx, sxy, sx }, { sxy, syy, sy }, { sx, sy, points.Count } };
        var b = new[] { -sxz, -syz, -sz };
        if (Solve(m, b) is not { } s)
            return null;
        double ux = -s[0] / 2, uy = -s[1] / 2;
        var r2 = ux * ux + uy * uy - s[2];
        return r2 > 0 ? new EyeCircle(ux + mx, uy + my, Math.Sqrt(r2)) : null;
    }

    private static double[]? Solve(double[,] a, double[] b)
    {
        var n = b.Length;
        for (var c = 0; c < n; c++)
        {
            var pivot = c;
            for (var r = c + 1; r < n; r++)
            {
                if (Math.Abs(a[r, c]) > Math.Abs(a[pivot, c]))
                    pivot = r;
            }
            if (Math.Abs(a[pivot, c]) < 1e-12)
                return null;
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

    /// <summary>
    /// The confirmation picture: the source at most <paramref name="size"/> px with each eye's fitted
    /// circles drawn on it (pupil red, iris green, centres as crosses), 3 channels.
    /// </summary>
    public static PlanarImage Overlay(PlanarImage source, IReadOnlyList<SourceEye> eyes, int size)
    {
        var picture = Review.SheetImages.ToRgb(Review.SheetImages.Fit(source, size, size)).Clone();
        var scale = (double)picture.Width / source.Width;
        var thickness = Math.Max(1.0, picture.Width / 400.0);
        foreach (var eye in eyes)
        {
            DrawCircle(picture, eye.Iris, scale, thickness, (0.2f, 1f, 0.3f));
            DrawCircle(picture, eye.Pupil, scale, thickness, (1f, 0.2f, 0.2f));
            DrawCross(picture, eye.Iris, scale, thickness, (0.2f, 1f, 0.3f));
            DrawCross(picture, eye.Pupil, scale, thickness, (1f, 0.2f, 0.2f));
        }
        return picture;
    }

    private static void DrawCircle(PlanarImage p, EyeCircle c, double scale, double thickness, (float R, float G, float B) color)
    {
        double cx = c.X * scale, cy = c.Y * scale, r = c.R * scale;
        var reach = r + thickness + 1;
        for (var y = Math.Max(0, (int)(cy - reach)); y <= Math.Min(p.Height - 1, (int)(cy + reach)); y++)
        {
            for (var x = Math.Max(0, (int)(cx - reach)); x <= Math.Min(p.Width - 1, (int)(cx + reach)); x++)
            {
                var d = Math.Abs(Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy)) - r);
                if (d <= thickness / 2 + 0.5)
                    Put(p, x, y, color);
            }
        }
    }

    private static void DrawCross(PlanarImage p, EyeCircle c, double scale, double thickness, (float R, float G, float B) color)
    {
        double cx = c.X * scale, cy = c.Y * scale;
        var arm = Math.Max(4, (int)(4 * thickness));
        var half = (int)Math.Floor(thickness / 2);
        for (var d = -arm; d <= arm; d++)
        {
            for (var t = -half; t <= half; t++)
            {
                Put(p, (int)Math.Floor(cx) + d, (int)Math.Floor(cy) + t, color);
                Put(p, (int)Math.Floor(cx) + t, (int)Math.Floor(cy) + d, color);
            }
        }
    }

    private static void Put(PlanarImage p, int x, int y, (float R, float G, float B) color)
    {
        if (x < 0 || y < 0 || x >= p.Width || y >= p.Height)
            return;
        var i = y * p.Width + x;
        (p[0][i], p[1][i], p[2][i]) = color;
    }
}
