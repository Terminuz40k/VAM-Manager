using VarManager.Textures.Imaging;

namespace VarManager.Textures.Fill;

/// <summary>
/// Debug maps of a fill (backlog T3-2: "no donor texel violates a constraint"): which targets got a
/// valid donor, and where the donors are.
/// </summary>
public static class DonorDebug
{
    /// <summary>
    /// The donor check as an RGB image: valid targets green, violations red, unfilled targets yellow,
    /// and every other texel the background's luminance at half strength (black without a background).
    /// </summary>
    public static PlanarImage Render(DonorCheck check, int width, int height, PlanarImage? background = null)
    {
        if (check.States.Length != width * height)
            throw new ArgumentException("The check is for a different tile size.", nameof(check));
        var image = new PlanarImage(width, height, 3);
        for (var i = 0; i < check.States.Length; i++)
        {
            (float R, float G, float B) color = check.States[i] switch
            {
                DonorCheck.Valid => (0.1f, 0.8f, 0.2f),
                DonorCheck.Violation => (1f, 0f, 0f),
                DonorCheck.Unfilled => (1f, 0.9f, 0f),
                _ => Grey(background, i),
            };
            image[0][i] = color.R;
            image[1][i] = color.G;
            image[2][i] = color.B;
        }
        return image;
    }

    /// <summary>
    /// The offsets as colour: red is the horizontal offset and green the vertical one, 0.5 meaning
    /// none and 0 or 1 meaning <paramref name="radius"/> texels; blue 1 marks a filled texel. Smooth
    /// patches of one colour are coherent copies; many small specks mean a noisy, blurry match.
    /// </summary>
    public static PlanarImage Offsets(Correspondence correspondence, float radius, PlanarImage? background = null)
    {
        if (!(radius > 0) || !float.IsFinite(radius))
            throw new ArgumentException($"The radius is above 0, not {radius}.", nameof(radius));
        int w = correspondence.Width, h = correspondence.Height;
        var image = new PlanarImage(w, h, 3);
        for (var i = 0; i < w * h; i++)
        {
            if (!correspondence.IsFilled(i))
            {
                var g = Grey(background, i);
                image[0][i] = g.R;
                image[1][i] = g.G;
                image[2][i] = g.B;
                continue;
            }
            var (dx, dy) = correspondence.Offset(i);
            image[0][i] = Math.Clamp(0.5f + 0.5f * dx / radius, 0f, 1f);
            image[1][i] = Math.Clamp(0.5f + 0.5f * dy / radius, 0f, 1f);
            image[2][i] = 1f;
        }
        return image;
    }

    private static (float R, float G, float B) Grey(PlanarImage? background, int i)
    {
        if (background is null)
            return (0f, 0f, 0f);
        var l = background.Channels >= 3
            ? 0.2126f * background[0][i] + 0.7152f * background[1][i] + 0.0722f * background[2][i]
            : background[0][i];
        l = 0.5f * Math.Clamp(l, 0f, 1f);
        return (l, l, l);
    }
}
