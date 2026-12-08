using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "fill": fills the masked texels of an image and writes <c>&lt;image&gt;_fill_&lt;hash&gt;.png</c>.
/// Texels outside the mask are copied bit-identical.
/// </summary>
/// <remarks>
/// Inputs: the image, the mask, optionally the valid plane (island mask), and, for <c>patchmatch</c>,
/// optionally a donor region. A mask, valid plane or donor region is a grey PNG (times alpha when
/// present), or colour (the mean of R, G and B, times alpha when present); above 0.5 counts.
/// Parameters:
/// <list type="bullet">
/// <item><c>method</c>: <c>harmonic</c> (default), the membrane fill (<see cref="HarmonicFill"/>); or
/// <c>patchmatch</c>, membrane fill of the base plus PatchMatch completion of the detail
/// (<see cref="PatchFill"/>), with islands from the connected components of the valid plane.</item>
/// <item><c>tolerance</c>: the membrane solver's relative residual (default 1e-7).</item>
/// <item><c>bitDepth</c>: 8 or 16; default the image's own, so unmasked texels survive the round trip.</item>
/// </list>
/// <c>patchmatch</c> only (the job's <c>seed</c> drives its random search; same job and seed, same bytes):
/// <list type="bullet">
/// <item><c>patchSize</c>: patch width in texels, 3 to 63, made odd; default 9 px × s.</item>
/// <item><c>donorRadius</c>: in texels; default 10% of the image width. Ignored with a donor region.</item>
/// <item><c>emIterations</c>, <c>searchIterations</c>: per pyramid level, 1 to 64 (defaults 4 and 4).</item>
/// <item><c>coarsestSize</c>: the pyramid stops when the hole is this thick, 4 to 4096 (default 4).</item>
/// <item><c>baseSigma</c>: σ of the base/detail split in texels; default 24 px × s.</item>
/// <item>Always writes <c>_fill-report</c> (.json): targets, filled, unfilled (texels whose island has no
/// allowed donor; they get the smooth base only), violations, pyramid levels and the base solve. A job
/// whose every target is unfilled is refused.</item>
/// <item><c>debug</c>: true also writes <c>_donors</c> (green valid, red violation, yellow unfilled) and
/// <c>_offsets</c> (donor offsets as colour) maps.</item>
/// </list>
/// The frame angle rule needs the tile's frame map; this single-map job has none, so the cleanup job
/// (T3-3), which knows the tile, applies it.
/// <para>
/// A developer primitive for one map: it doesn't re-pad UV islands (texture rule 4) or edit the
/// other maps of the tile with it (rule 6). The cleanup job of T3-3 owns both.
/// </para>
/// </remarks>
public sealed class FillJob : IJobHandler
{
    public const string TypeName = "fill";

    public static readonly IReadOnlyList<string> Methods = ["harmonic", "patchmatch"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["method", "tolerance", "bitDepth", "patchSize", "donorRadius", "emIterations", "searchIterations", "coarsestSize", "baseSigma", "debug"];

    private static readonly string[] PatchMatchOnly = ["patchSize", "donorRadius", "emIterations", "searchIterations", "coarsestSize", "baseSigma", "debug"];

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        var method = (p.GetString("method", "harmonic") ?? "harmonic").ToLowerInvariant();
        if (!Methods.Contains(method))
            throw new JobException($"fill: method is {string.Join(", ", Methods)}, not \"{method}\".");
        var tolerance = p.GetDouble("tolerance", HarmonicFillOptions.DefaultTolerance);
        if (!(tolerance is > 0 and < 1))
            throw new JobException($"fill: tolerance is above 0 and below 1, not {tolerance}.");
        var inputs = context.Inputs;
        if (method == "patchmatch")
        {
            if (inputs.Count is not (2 or 3 or 4))
                throw new JobException("fill: give the image, the mask, optionally the valid (island) mask and optionally the donor region.");
        }
        else
        {
            if (inputs.Count is not (2 or 3))
                throw new JobException("fill: give the image, the mask and optionally the valid (island) mask.");
            if (PatchMatchOnly.FirstOrDefault(name => context.Job.Parameters.Any(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))) is { } stray)
                throw new JobException($"fill: \"{stray}\" is a patchmatch parameter; method is \"{method}\".");
        }

        var loaded = inputs[0].LoadImage();
        var image = loaded.Image;
        var bitDepth = p.GetInt("bitDepth", loaded.BitDepth);
        if (bitDepth is not (8 or 16))
            throw new JobException($"fill: bitDepth is 8 or 16, not {bitDepth}.");
        var mask = MaskPlane(inputs[1], image);
        var valid = inputs.Count >= 3 ? MaskPlane(inputs[2], image) : null;

        if (method == "patchmatch")
        {
            var region = inputs.Count == 4 ? MaskPlane(inputs[3], image) : null;
            RunPatchMatch(context, inputs[0].Name, image, mask, valid, region, tolerance, bitDepth);
            return;
        }

        var fill = HarmonicFill.Create(mask, image.Width, image.Height, valid, new HarmonicFillOptions { Tolerance = tolerance });
        var filled = fill.Fill(image, out var worst);
        if (!fill.Converged(worst))
            throw new JobException($"fill: the solve stopped at residual {worst.RelativeResidual:g3} after {worst.Iterations} iterations, above the tolerance {tolerance:g3}; nothing written.");
        context.Output.WritePng(inputs[0].Name + "_fill", filled, bitDepth);
    }

    private static void RunPatchMatch(JobContext context, string name, PlanarImage image, float[] mask, float[]? valid, float[]? region, double tolerance, int bitDepth)
    {
        var p = context.Parameters;
        var patchSize = p.GetInt("patchSize", 0);
        if (patchSize != 0 && patchSize is < 3 or > PatchMatchOptions.MaxPatchSize)
            throw new JobException($"fill: patchSize is 3 to {PatchMatchOptions.MaxPatchSize} texels, not {patchSize}.");
        var radius = p.GetDouble("donorRadius", 0);
        if (!double.IsFinite(radius) || radius < 0 || radius > 1e6)
            throw new JobException($"fill: donorRadius is 0 (10% of the width) or a positive number of texels, not {radius}.");
        var em = p.GetInt("emIterations", 4);
        var search = p.GetInt("searchIterations", 4);
        if (em is < 1 or > PatchMatchOptions.MaxIterations || search is < 1 or > PatchMatchOptions.MaxIterations)
            throw new JobException($"fill: emIterations and searchIterations are 1 to {PatchMatchOptions.MaxIterations}, not {em} and {search}.");
        var coarsest = p.GetInt("coarsestSize", PatchMatchOptions.DefaultCoarsestSize);
        if (coarsest is < 4 or > 4096)
            throw new JobException($"fill: coarsestSize is 4 to 4096 texels, not {coarsest}.");
        var sigma = p.GetDouble("baseSigma", 0);
        if (!double.IsFinite(sigma) || sigma < 0 || sigma > 1024)
            throw new JobException($"fill: baseSigma is 0 (24 px × s) to 1024 texels, not {sigma}.");
        var debug = p.GetBool("debug", false);

        var options = new PatchFillOptions
        {
            BaseSigma = (float)sigma,
            Harmonic = new HarmonicFillOptions { Tolerance = tolerance },
            PatchMatch = new PatchMatchOptions
            {
                PatchSize = patchSize,
                EmIterations = em,
                SearchIterations = search,
                CoarsestSize = coarsest,
                Seed = context.Seed,
            },
        };
        var constraints = new DonorConstraints { DonorRadius = (float)radius, DonorRegion = region };
        PatchFillResult result;
        try
        {
            result = PatchFill.Fill(image, mask, valid, constraints, options);
        }
        catch (ArgumentException ex)
        {
            throw new JobException($"fill: {ex.Message}", ex);
        }
        if (!result.BaseConverged)
            throw new JobException($"fill: the base layer's solve stopped at residual {result.BaseStats.RelativeResidual:g3} after {result.BaseStats.Iterations} iterations, above the tolerance {tolerance:g3}; nothing written.");
        var check = result.Match.Check;
        if (check.Violations > 0)
            throw new JobException($"fill: {check.Violations} texels got a donor that breaks a donor rule; nothing written.");
        var match = result.Match;
        if (match.Targets > 0 && match.Unfilled == match.Targets)
            throw new JobException($"fill: none of the {match.Targets} masked texels has a texel that may donate to it (check the valid mask, donor region and donorRadius); nothing written.");

        context.Output.WritePng(name + "_fill", Clamp(result.Image), bitDepth);
        // The fill's statistics, unfilled targets included (those got the smooth base only).
        var report = new JsonObject
        {
            ["targets"] = match.Targets,
            ["filled"] = match.Targets - match.Unfilled,
            ["unfilled"] = match.Unfilled,
            ["violations"] = check.Violations,
            ["levels"] = match.Levels,
            ["patchSize"] = match.PatchSize,
            ["donorRadius"] = match.DonorRadius,
            ["baseSigma"] = result.BaseSigma,
            ["baseIterations"] = result.BaseStats.Iterations,
            ["baseResidual"] = result.BaseStats.RelativeResidual,
        };
        context.Output.Write(name + "_fill-report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        if (debug)
        {
            context.Output.WritePng(name + "_donors", DonorDebug.Render(check, image.Width, image.Height, image));
            context.Output.WritePng(name + "_offsets", DonorDebug.Offsets(result.Match.Correspondence, result.Match.DonorRadius, image));
        }
    }

    /// <summary>A copy clamped to 0–1 (base + detail can overshoot a little); texels already inside stay bit-identical.</summary>
    private static PlanarImage Clamp(PlanarImage image)
    {
        var result = image.Clone();
        foreach (var plane in result.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = Math.Clamp(plane[i], 0f, 1f);
        }
        return result;
    }

    /// <summary>One plane from a mask image: grey as is, colour as the mean of R, G, B (times alpha).</summary>
    public static float[] MaskPlane(PlanarImage mask)
    {
        if (mask.Channels == 2)
        {
            var grey = new float[mask.PixelCount];
            for (var i = 0; i < grey.Length; i++)
                grey[i] = mask[0][i] * mask[1][i];
            return grey;
        }
        if (mask.Channels < 3)
            return mask[0];
        var result = new float[mask.PixelCount];
        for (var i = 0; i < result.Length; i++)
        {
            var v = (mask[0][i] + mask[1][i] + mask[2][i]) / 3f;
            result[i] = mask.Channels >= 4 ? v * mask[3][i] : v;
        }
        return result;
    }

    private static float[] MaskPlane(JobInput input, PlanarImage image)
    {
        var mask = input.LoadImage().Image;
        if (!mask.SameSize(image))
            throw new JobException($"fill: \"{input.Source}\" is {mask.Width}×{mask.Height}; the image is {image.Width}×{image.Height}.");
        return MaskPlane(mask);
    }
}
