using System.Globalization;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;
using VarManager.Textures.NeckSeam;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tone;

/// <summary>One part of a checked seam (a seam table label, such as <c>torso|limbs/shoulder/left</c>).</summary>
/// <param name="Label">The seam's label in the seam table.</param>
/// <param name="Samples">Seam samples measured.</param>
/// <param name="MeanBefore">Mean ΔE76 across the seam in the new set.</param>
/// <param name="MeanAfter">Mean ΔE76 across the seam in the output.</param>
public sealed record ToneSeamPart(string Label, int Samples, double MeanBefore, double MeanAfter)
{
    /// <summary>After − before: positive when the tone match made this part of the seam worse.</summary>
    public double Added => MeanAfter - MeanBefore;
}

/// <summary>
/// The check of one inter-tile seam name (docs/phase2/SPEC.md 6.3): every seam with that name in the
/// seam table, all samples together, or why it couldn't be measured.
/// </summary>
/// <param name="Name">The seam name, <c>torso|limbs</c> or <c>torso|genitals</c>.</param>
/// <param name="NotMeasured">Null when measured; otherwise why not (a tile missing from the job, no UV data).</param>
/// <param name="AddedP90">The 90th percentile over the samples of the per-sample increase (after − before, both smoothed along the seam).</param>
public sealed record ToneSeamResult(string Name, int Samples, double MeanBefore, double MeanAfter, IReadOnlyList<ToneSeamPart> Parts, string? NotMeasured, double AddedP90 = double.NaN)
{
    public bool Measured => NotMeasured is null;

    /// <summary>After − before over all samples of the name: positive when the seam got worse.</summary>
    public double Added => MeanAfter - MeanBefore;

    /// <summary>
    /// Why the seam fails, empty when it passes (or isn't measured). Three gates, so a local step
    /// can't hide in the mean over a long seam: the name's mean increase, each part's mean increase
    /// (both at most <see cref="ToneSeamCheck.MaxAdded"/>), and the 90th percentile of the per-sample
    /// increase (at most <see cref="ToneSeamCheck.MaxLocalAdded"/>).
    /// </summary>
    public IReadOnlyList<string> Failures
    {
        get
        {
            var failures = new List<string>();
            if (!Measured)
                return failures;
            var limit = ToneSeamCheck.MaxAdded.ToString("0.0", CultureInfo.InvariantCulture);
            if (Added > ToneSeamCheck.MaxAdded)
                failures.Add(Invariant($"the mean is worse by {Added:0.000} (more than {limit})"));
            foreach (var part in Parts.Where(p => p.Added > ToneSeamCheck.MaxAdded))
                failures.Add(Invariant($"{part.Label} is worse by {part.Added:0.000} (more than {limit})"));
            if (AddedP90 > ToneSeamCheck.MaxLocalAdded)
                failures.Add(Invariant($"a tenth of the seam is worse by {AddedP90:0.000} or more (P90; more than {ToneSeamCheck.MaxLocalAdded:0.00})"));
            return failures;
        }
    }

    /// <summary>True when not measured, or every gate of <see cref="Failures"/> passes.</summary>
    public bool Passed => Failures.Count == 0;

    /// <summary>One line for the job log.</summary>
    public string Describe() => Measured
        ? Invariant($"{Name}: new set dE {MeanBefore:0.00}, output dE {MeanAfter:0.00} ({Added:+0.000;-0.000;+0.000}, P90 of the per-sample increase {AddedP90:+0.000;-0.000;+0.000}) over {Samples} samples: ") +
          (Passed ? "ok" : "WORSE: " + string.Join("; ", Failures))
        : $"{Name}: not measured: {NotMeasured}";

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The tone match's inter-tile seam check (docs/phase2/SPEC.md 6.3): the mean ΔE across the
/// <c>torso|limbs</c> and <c>torso|genitals</c> seams, in the new set (N) and in the output; the
/// output must not be worse than N by more than <see cref="MaxAdded"/>. The step is measured with
/// <see cref="SeamCheck"/>: per seam sample, the mean of <c>depth</c> texels inward on each side's
/// tile (after the first, see <see cref="Skip"/>), in Lab, averaged along the seam over <see cref="Window"/> samples on either side, and
/// the CIE76 ΔE between the two sides.
/// </summary>
/// <remarks>
/// The average along the seam makes it a tone step: per sample, two different textures meet, and the
/// ΔE of single texels is mostly their detail (pores, fine hair), which a spread scale above 1 in the
/// global transform raises everywhere, seam or not. Averaged over a stretch of seam the detail cancels
/// and what is left is the colour step a viewer sees as a seam.
/// </remarks>
/// <remarks>
/// <para>Tiles are added one at a time (<see cref="Add"/>), so the job keeps one tile in memory: each tile
/// leaves only the Lab colour of its side of every checked seam sample, before and after.</para>
/// </remarks>
public sealed class ToneSeamCheck
{
    /// <summary>The largest increase of a seam's mean ΔE the output may have over the new set (SPEC 6.3).</summary>
    public const double MaxAdded = 0.5;

    /// <summary>
    /// The largest 90th percentile of the per-sample increase (after − before, smoothed along the
    /// seam): a step over a tenth of the seam or more, which the means over a long seam would dilute.
    /// </summary>
    public const double MaxLocalAdded = 0.75;

    /// <summary>The seams checked, by seam table name (<c>seam-names.json</c>).</summary>
    public static readonly IReadOnlyList<string> SeamNames = ["torso|limbs", "torso|genitals"];

    private readonly SeamTable? _table;
    private readonly string? _noTable;
    private readonly IReadOnlyCollection<string> _jobTiles;
    private readonly Dictionary<(int Seam, bool SideA), (Lab[] Before, Lab[] After)> _sides = [];

    /// <param name="table">The seam table of the UV set, or null when there is none (<paramref name="noTable"/> says why).</param>
    /// <param name="jobTiles">The body tiles the job edits.</param>
    /// <param name="depth">Texels measured inward on each side.</param>
    public ToneSeamCheck(SeamTable? table, IReadOnlyCollection<string> jobTiles, int depth, string? noTable = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
        _table = table;
        _noTable = noTable ?? "there is no seam table";
        _jobTiles = jobTiles;
        Depth = depth;
    }

    public int Depth { get; }

    /// <summary>
    /// Texels skipped next to the seam before the <see cref="Depth"/> measured: the bilinear read of
    /// the first one reaches into the gutter, and the new set's gutter may not be padded while the
    /// output's is, which would count as a step that isn't there.
    /// </summary>
    public const int Skip = 1;

    /// <summary>Samples averaged along the seam on either side of each one: 16 × s, at least 3 (s = table resolution / 4096).</summary>
    public int Window => _table is null ? 3 : Math.Max(3, (int)MathF.Round(16 * _table.Resolution / 4096f));

    /// <summary>The checked seams of the table (both names), in table order.</summary>
    private IEnumerable<Seam> Checked => _table is null
        ? []
        : _table.Seams.Where(s => s.CrossTile && SeamNames.Contains(s.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Measures one tile's side of every checked seam on it: <paramref name="before"/> is the new
    /// set's tile, <paramref name="after"/> the output as written. A tile no checked seam touches is ignored.
    /// </summary>
    public void Add(string tile, UvTileMaps maps, PlanarImage before, PlanarImage after)
    {
        if (_table is null)
            return;
        if (!before.SameSize(after) || before.Width != maps.Resolution || before.Height != maps.Resolution)
            throw new ArgumentException($"The {tile} tile's images and UV maps differ in size.");
        var index = _table.TileIndex(tile);
        if (index < 0)
            return;
        foreach (var seam in Checked)
        {
            foreach (var sideA in new[] { true, false })
            {
                if ((sideA ? seam.TileA : seam.TileB) != index)
                    continue;
                var samples = _table.SamplesOf(seam).ToArray();
                var placement = SeamPlacement.Build(maps, _table, samples, sideA);
                _sides[(seam.Id, sideA)] = (SeamCheck.SideLab(placement, before, Depth, Skip), SeamCheck.SideLab(placement, after, Depth, Skip));
            }
        }
    }

    /// <summary>The check of each name in <see cref="SeamNames"/>, from the tiles added so far.</summary>
    public IReadOnlyList<ToneSeamResult> Results()
    {
        var results = new List<ToneSeamResult>();
        foreach (var name in SeamNames)
        {
            var tiles = name.Split('|');
            var missing = tiles.Where(t => !_jobTiles.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
            if (missing.Count > 0)
            {
                results.Add(NotMeasured(name, $"the job has no {string.Join(" or ", missing)} tile"));
                continue;
            }
            if (_table is null)
            {
                results.Add(NotMeasured(name, _noTable!));
                continue;
            }
            var seams = Checked.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (seams.Count == 0)
            {
                results.Add(NotMeasured(name, tiles.Any(t => t == "genitals")
                    ? "the genitals tile has no UV data yet (open check O7), so the seam table has no torso|genitals seam"
                    : $"the UV set's seam table has no {name} seam"));
                continue;
            }
            var parts = new List<ToneSeamPart>();
            var increases = new List<double>();
            double sumBefore = 0, sumAfter = 0;
            var count = 0;
            foreach (var seam in seams)
            {
                if (!_sides.TryGetValue((seam.Id, true), out var a) || !_sides.TryGetValue((seam.Id, false), out var b))
                    throw new InvalidOperationException($"The seam check of {seam.Label} is missing a tile; add every tile of the job first.");
                double partBefore = 0, partAfter = 0;
                var n = 0;
                Lab[] aBefore = Smooth(a.Before, Window), bBefore = Smooth(b.Before, Window);
                Lab[] aAfter = Smooth(a.After, Window), bAfter = Smooth(b.After, Window);
                for (var k = 0; k < aBefore.Length; k++)
                {
                    var before = ColorSpace.DeltaE76(aBefore[k], bBefore[k]);
                    var after = ColorSpace.DeltaE76(aAfter[k], bAfter[k]);
                    if (!double.IsFinite(before) || !double.IsFinite(after))
                        continue;
                    partBefore += before;
                    partAfter += after;
                    increases.Add(after - before);
                    n++;
                }
                if (n == 0)
                    continue;
                parts.Add(new ToneSeamPart(seam.Label, n, partBefore / n, partAfter / n));
                sumBefore += partBefore;
                sumAfter += partAfter;
                count += n;
            }
            results.Add(count == 0
                ? NotMeasured(name, $"no {name} seam sample could be measured")
                : new ToneSeamResult(name, count, sumBefore / count, sumAfter / count, parts, null, Percentile(increases, 0.9)));
        }
        return results;
    }

    /// <summary>The <paramref name="q"/> quantile (linear between ranks).</summary>
    private static double Percentile(List<double> values, double q)
    {
        values.Sort();
        var position = q * (values.Count - 1);
        var low = (int)Math.Floor(position);
        var high = Math.Min(values.Count - 1, low + 1);
        return values[low] + (position - low) * (values[high] - values[low]);
    }

    /// <summary>The mean of each value and its <paramref name="radius"/> neighbours on either side (fewer at the ends), skipping non-finite ones.</summary>
    private static Lab[] Smooth(Lab[] values, int radius)
    {
        var n = values.Length;
        var result = new Lab[n];
        for (var k = 0; k < n; k++)
        {
            double l = 0, a = 0, b = 0;
            var count = 0;
            for (int j = Math.Max(0, k - radius), end = Math.Min(n - 1, k + radius); j <= end; j++)
            {
                var v = values[j];
                if (!double.IsFinite(v.L) || !double.IsFinite(v.A) || !double.IsFinite(v.B))
                    continue;
                l += v.L;
                a += v.A;
                b += v.B;
                count++;
            }
            result[k] = count == 0 ? new Lab(double.NaN, double.NaN, double.NaN) : new Lab(l / count, a / count, b / count);
        }
        return result;
    }

    private static ToneSeamResult NotMeasured(string name, string why) => new(name, 0, double.NaN, double.NaN, [], why);
}
