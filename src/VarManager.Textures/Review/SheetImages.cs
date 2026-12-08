using VarManager.Textures.Imaging;

namespace VarManager.Textures.Review;

/// <summary>Small image helpers for review sheets: RGB conversion, crops and integer-factor fitting.</summary>
public static class SheetImages
{
    /// <summary>A 3-plane copy: grey becomes three equal planes, alpha and extra planes are dropped.</summary>
    public static PlanarImage ToRgb(PlanarImage image)
    {
        var g = image.Channels >= 3 ? 1 : 0;
        var b = image.Channels >= 3 ? 2 : 0;
        return PlanarImage.FromPlanes(image.Width, image.Height,
            (float[])image[0].Clone(), (float[])image[g].Clone(), (float[])image[b].Clone());
    }

    /// <summary>The rectangle (x, y, width, height) of <paramref name="image"/>, clipped to the image.</summary>
    public static PlanarImage Crop(PlanarImage image, int x, int y, int width, int height)
    {
        var x0 = Math.Clamp(x, 0, image.Width - 1);
        var y0 = Math.Clamp(y, 0, image.Height - 1);
        var w = Math.Clamp(width - (x0 - x), 1, image.Width - x0);
        var h = Math.Clamp(height - (y0 - y), 1, image.Height - y0);
        var crop = new PlanarImage(w, h, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            for (var row = 0; row < h; row++)
                Array.Copy(image[c], (y0 + row) * image.Width + x0, crop[c], row * w, w);
        }
        return crop;
    }

    /// <summary>A plane cropped like <see cref="Crop(PlanarImage, int, int, int, int)"/>.</summary>
    public static float[] Crop(float[] plane, int planeWidth, int planeHeight, int x, int y, int width, int height) =>
        Crop(PlanarImage.FromPlanes(planeWidth, planeHeight, plane), x, y, width, height)[0];

    /// <summary>
    /// Scales <paramref name="image"/> to fit <paramref name="maxWidth"/> × <paramref name="maxHeight"/>
    /// by a whole factor: a larger image is averaged over n × n blocks, a smaller one is enlarged
    /// n times with each texel a square block, so single texels stay visible in close-up crops.
    /// </summary>
    public static PlanarImage Fit(PlanarImage image, int maxWidth, int maxHeight)
    {
        if (image.Width > maxWidth || image.Height > maxHeight)
        {
            var n = Math.Max((image.Width + maxWidth - 1) / maxWidth, (image.Height + maxHeight - 1) / maxHeight);
            return Shrink(image, n);
        }
        var m = Math.Min(maxWidth / image.Width, maxHeight / image.Height);
        return m > 1 ? Enlarge(image, m) : image;
    }

    /// <summary>Averages n × n blocks; blocks cut off by the edge average the texels they hold.</summary>
    public static PlanarImage Shrink(PlanarImage image, int n)
    {
        int w = (image.Width + n - 1) / n, h = (image.Height + n - 1) / n, sw = image.Width, sh = image.Height;
        var result = new PlanarImage(w, h, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            float[] src = image[c], dst = result[c];
            Parallel.For(0, h, y =>
            {
                int y0 = y * n, y1 = Math.Min(sh, y0 + n);
                for (var x = 0; x < w; x++)
                {
                    int x0 = x * n, x1 = Math.Min(sw, x0 + n);
                    double sum = 0;
                    for (var yy = y0; yy < y1; yy++)
                    {
                        for (var xx = x0; xx < x1; xx++)
                            sum += src[yy * sw + xx];
                    }
                    dst[y * w + x] = (float)(sum / ((y1 - y0) * (x1 - x0)));
                }
            });
        }
        return result;
    }

    /// <summary>Each texel becomes an n × n block.</summary>
    public static PlanarImage Enlarge(PlanarImage image, int n)
    {
        int w = image.Width * n, h = image.Height * n, sw = image.Width;
        var result = new PlanarImage(w, h, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            float[] src = image[c], dst = result[c];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                    dst[y * w + x] = src[(y / n) * sw + x / n];
            }
        }
        return result;
    }
}
