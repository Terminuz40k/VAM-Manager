using VarManager.Textures.Fill;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "fill": fills the masked texels of an image and writes <c>&lt;image&gt;_fill_&lt;hash&gt;.png</c>.
/// Texels outside the mask are copied bit-identical.
/// </summary>
/// <remarks>
/// Inputs: the image, the mask, and optionally the valid plane (island mask). A mask or valid plane
/// is a grey PNG (times alpha when present), or colour (the mean of R, G and B, times alpha when present); above 0.5 counts.
/// Parameters:
/// <list type="bullet">
/// <item><c>method</c>: <c>harmonic</c> (default), the membrane fill (<see cref="HarmonicFill"/>).</item>
/// <item><c>tolerance</c>: the solver's relative residual (default 1e-7).</item>
/// <item><c>bitDepth</c>: 8 or 16; default the image's own, so unmasked texels survive the round trip.</item>
/// </list>
/// <para>
/// A developer primitive for one map: it doesn't re-pad UV islands (texture rule 4) or edit the
/// other maps of the tile with it (rule 6). The cleanup job of T3-3 owns both.
/// </para>
/// </remarks>
public sealed class FillJob : IJobHandler
{
    public const string TypeName = "fill";

    public static readonly IReadOnlyList<string> Methods = ["harmonic"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["method", "tolerance", "bitDepth"];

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
        if (inputs.Count is not (2 or 3))
            throw new JobException("fill: give the image, the mask and optionally the valid (island) mask.");

        var loaded = inputs[0].LoadImage();
        var image = loaded.Image;
        var bitDepth = p.GetInt("bitDepth", loaded.BitDepth);
        if (bitDepth is not (8 or 16))
            throw new JobException($"fill: bitDepth is 8 or 16, not {bitDepth}.");
        var mask = MaskPlane(inputs[1], image);
        var valid = inputs.Count == 3 ? MaskPlane(inputs[2], image) : null;

        var fill = HarmonicFill.Create(mask, image.Width, image.Height, valid, new HarmonicFillOptions { Tolerance = tolerance });
        var filled = fill.Fill(image, out var worst);
        if (!fill.Converged(worst))
            throw new JobException($"fill: the solve stopped at residual {worst.RelativeResidual:g3} after {worst.Iterations} iterations, above the tolerance {tolerance:g3}; nothing written.");
        context.Output.WritePng(inputs[0].Name + "_fill", filled, bitDepth);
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
