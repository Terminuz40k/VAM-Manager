using VarManager.Textures.Imaging;

namespace VarManager.Textures.Review;

/// <summary>
/// The part of a tile a preview shows (T9-3), as fractions of the image (0 to 1, x and y from the top
/// left), so maps of one tile at different sizes (a 4096 normal map, a 2048 diffuse) give the same place.
/// </summary>
public readonly record struct PreviewRect(double X, double Y, double Width, double Height)
{
    /// <summary>The whole tile.</summary>
    public static readonly PreviewRect Whole = new(0, 0, 1, 1);

    /// <summary>
    /// The rectangle in texels of an image <paramref name="width"/> × <paramref name="height"/>: the origin
    /// and the size each rounded to whole texels (so panning never changes the size), clipped to the image.
    /// </summary>
    public (int X, int Y, int Width, int Height) Texels(int width, int height)
    {
        var (x0, w) = Axis(X, Width, width);
        var (y0, h) = Axis(Y, Height, height);
        return (x0, y0, w, h);
    }

    private static (int Start, int Length) Axis(double start, double length, int size)
    {
        var n = Math.Clamp((int)Math.Round(length * size), 1, size);
        var s = Math.Clamp((int)Math.Round(start * size), 0, size - n);
        return (s, n);
    }
}

/// <summary>
/// The previews' fast path (T9-3, docs/phase2/SPEC.md section 11): a crop of a tile, downsampled to the
/// size on screen, and the relit preview of such a crop. Rendering works on the crop only, so a light
/// or region change on a 4096 tile costs about what a 1024 image does. The shading is
/// <see cref="Relight.Render"/>'s own; at 1:1 a relit crop is exactly the crop of the relit tile.
/// </summary>
public static class PreviewCrop
{
    /// <summary>The largest crop rendered, per side: about 1024 px, which renders in well under a second.</summary>
    public const int MaxSize = 1024;

    /// <summary>
    /// The size to render a crop of <paramref name="texelWidth"/> × <paramref name="texelHeight"/> texels
    /// for a view at most <paramref name="maxWidth"/> × <paramref name="maxHeight"/> pixels: 1:1 when it fits,
    /// otherwise shrunk by the smallest whole factor that fits, so each pixel averages n × n texels.
    /// </summary>
    public static (int Width, int Height) OutputSize(int texelWidth, int texelHeight, int maxWidth, int maxHeight)
    {
        maxWidth = Math.Clamp(maxWidth, 1, MaxSize);
        maxHeight = Math.Clamp(maxHeight, 1, MaxSize);
        if (texelWidth <= maxWidth && texelHeight <= maxHeight)
            return (Math.Max(1, texelWidth), Math.Max(1, texelHeight));
        var n = Math.Max((texelWidth + maxWidth - 1) / maxWidth, (texelHeight + maxHeight - 1) / maxHeight);
        return ((texelWidth + n - 1) / n, (texelHeight + n - 1) / n);
    }

    /// <summary>
    /// The <paramref name="rect"/> of <paramref name="image"/> resampled to <paramref name="width"/> ×
    /// <paramref name="height"/>: each output pixel is the mean of the texels its footprint covers
    /// (a box filter: the same values as <see cref="SheetImages.Shrink"/> for a whole factor), or the
    /// nearest texel when the crop is enlarged. Every plane is kept. Reads only the crop.
    /// </summary>
    public static PlanarImage Sample(PlanarImage image, PreviewRect rect, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var (x0, y0, tw, th) = rect.Texels(image.Width, image.Height);
        var xs = Footprints(x0, tw, width, image.Width);
        var ys = Footprints(y0, th, height, image.Height);
        var result = new PlanarImage(width, height, image.Channels);
        int sw = image.Width;
        for (var c = 0; c < image.Channels; c++)
        {
            float[] src = image[c], dst = result[c];
            Parallel.For(0, height, oy =>
            {
                var (ya, yb) = ys[oy];
                for (var ox = 0; ox < width; ox++)
                {
                    var (xa, xb) = xs[ox];
                    if (xb - xa == 1 && yb - ya == 1)
                    {
                        dst[oy * width + ox] = src[ya * sw + xa];
                        continue;
                    }
                    double sum = 0;
                    for (var y = ya; y < yb; y++)
                    {
                        var row = y * sw;
                        for (var x = xa; x < xb; x++)
                            sum += src[row + x];
                    }
                    dst[oy * width + ox] = (float)(sum / ((yb - ya) * (xb - xa)));
                }
            });
        }
        return result;
    }

    /// <summary>
    /// The relit preview of a crop: <paramref name="slopes"/> (2 planes, see <see cref="Normals.NormalSlopes.Decode"/>)
    /// sampled like <see cref="Sample"/>, then <see cref="Relight.Render"/> lit from
    /// <paramref name="azimuthDegrees"/> at <paramref name="elevationDegrees"/>, optionally over
    /// <paramref name="albedo"/> (any size: the same place is sampled to the same size). Returns 3-plane sRGB.
    /// </summary>
    public static PlanarImage Relit(PlanarImage slopes, PreviewRect rect, int width, int height, double azimuthDegrees, double elevationDegrees,
        PlanarImage? albedo = null, RelightOptions? options = null)
    {
        options = (options ?? new RelightOptions()) with { ElevationDegrees = Math.Clamp(elevationDegrees, 1, 90) };
        var s = Sample(slopes, rect, width, height);
        var a = albedo is null ? null : Sample(albedo, rect, width, height);
        return Relight.Render(s, azimuthDegrees, a, options);
    }

    /// <summary>For each output pixel along one axis, the texels [start, end) it averages (or the one it repeats).</summary>
    private static (int Start, int End)[] Footprints(int origin, int texels, int pixels, int size)
    {
        var result = new (int, int)[pixels];
        var scale = texels / (double)pixels;
        for (var i = 0; i < pixels; i++)
        {
            int a, b;
            if (scale <= 1)
            {
                a = origin + (int)Math.Floor((i + 0.5) * scale);
                b = a + 1;
            }
            else
            {
                a = origin + (int)Math.Floor(i * scale + 1e-6);
                b = origin + (int)Math.Ceiling((i + 1) * scale - 1e-6);
            }
            a = Math.Clamp(a, 0, size - 1);
            b = Math.Clamp(b, a + 1, size);
            result[i] = (a, b);
        }
        return result;
    }
}
