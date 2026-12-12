using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Preview;

/// <summary>
/// One slot map for the desktop preview (T13-5): 8-bit BGRA at a capped size with a box-filtered mip
/// chain, sampled trilinearly. The preview never processes maps, it only looks at them, so a reduced
/// copy in memory is enough; the source file is never written.
/// </summary>
public sealed class PreviewTexture
{
    private readonly byte[][] _levels;
    private readonly int[] _widths;
    private readonly int[] _heights;

    private PreviewTexture(byte[] bgra, int width, int height, bool hasAlpha)
    {
        var levels = new List<byte[]> { bgra };
        var widths = new List<int> { width };
        var heights = new List<int> { height };
        while (widths[^1] > 1 || heights[^1] > 1)
        {
            var (next, w, h) = Halve(levels[^1], widths[^1], heights[^1]);
            levels.Add(next);
            widths.Add(w);
            heights.Add(h);
        }
        _levels = [.. levels];
        _widths = [.. widths];
        _heights = [.. heights];
        HasAlpha = hasAlpha;
        Log2Size = 0.5f * MathF.Log2((float)width * height);
    }

    public int Width => _widths[0];

    public int Height => _heights[0];

    public int LevelCount => _levels.Length;

    /// <summary>Whether the source had an alpha channel (Detail and Decal maps are composited by it).</summary>
    public bool HasAlpha { get; }

    /// <summary>log2 of the geometric mean side, added to a triangle's UV-to-screen ratio to pick the mip level.</summary>
    public float Log2Size { get; }

    /// <summary>Approximate memory use in bytes, all levels.</summary>
    public long Bytes => _levels.Sum(l => (long)l.Length);

    /// <summary>A texture from 8-bit BGRA rows (width × 4 bytes each, top row first).</summary>
    public static PreviewTexture FromBgra(byte[] bgra, int width, int height, bool hasAlpha)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bgra.Length != width * height * 4)
            throw new ArgumentException("Expected width × height × 4 bytes.", nameof(bgra));
        return new PreviewTexture(bgra, width, height, hasAlpha);
    }

    /// <summary>A texture from a 1-, 3- or 4-channel planar image (values 0..1), for procedural tests.</summary>
    public static PreviewTexture FromImage(PlanarImage image)
    {
        var bgra = new byte[image.PixelCount * 4];
        var c = image.Channels;
        for (var i = 0; i < image.PixelCount; i++)
        {
            var r = image.Planes[0][i];
            var g = c >= 3 ? image.Planes[1][i] : r;
            var b = c >= 3 ? image.Planes[2][i] : r;
            var a = c == 4 ? image.Planes[3][i] : 1f;
            bgra[4 * i] = ImageIO.Quantize8(b);
            bgra[4 * i + 1] = ImageIO.Quantize8(g);
            bgra[4 * i + 2] = ImageIO.Quantize8(r);
            bgra[4 * i + 3] = ImageIO.Quantize8(a);
        }
        return new PreviewTexture(bgra, image.Width, image.Height, c == 4);
    }

    public static PreviewTexture Load(string path, int maxSize)
    {
        using var stream = File.OpenRead(path);
        return Load(stream, maxSize);
    }

    /// <summary>
    /// Decodes an image (any format WPF reads: JPEG, PNG, TIFF, 8 or 16 bit) to BGRA, scaled down by the
    /// decoder so its longer side is at most <paramref name="maxSize"/>. The stream is read to the end.
    /// </summary>
    public static PreviewTexture Load(Stream stream, int maxSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSize, 1);
        Stream source = stream;
        MemoryStream? copy = null;
        if (!stream.CanSeek)
        {
            copy = new MemoryStream();
            stream.CopyTo(copy);
            copy.Position = 0;
            source = copy;
        }
        try
        {
            var start = source.Position;
            var peek = BitmapDecoder.Create(source, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame0 = peek.Frames[0];
            int width = frame0.PixelWidth, height = frame0.PixelHeight;
            var hasAlpha = HasAlphaChannel(frame0.Format) || (frame0.Palette is { } palette && palette.Colors.Any(c => c.A < 255));
            source.Position = start;

            BitmapSource frame;
            if (Math.Max(width, height) > maxSize)
            {
                // The decoder scales while decoding (JPEG decodes at a fraction of the cost).
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = source;
                if (width >= height)
                    image.DecodePixelWidth = maxSize;
                else
                    image.DecodePixelHeight = maxSize;
                image.EndInit();
                frame = image;
            }
            else
            {
                frame = BitmapDecoder.Create(source, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            }
            BitmapSource bgra = frame.Format == PixelFormats.Bgra32 ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);
            return new PreviewTexture(pixels, w, h, hasAlpha);
        }
        finally
        {
            copy?.Dispose();
        }
    }

    private static bool HasAlphaChannel(PixelFormat format) =>
        format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64
        || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float;

    private static (byte[] Level, int Width, int Height) Halve(byte[] src, int width, int height)
    {
        var w = Math.Max(1, width / 2);
        var h = Math.Max(1, height / 2);
        var dst = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var y0 = Math.Min(2 * y, height - 1);
            var y1 = Math.Min(2 * y + 1, height - 1);
            for (var x = 0; x < w; x++)
            {
                var x0 = Math.Min(2 * x, width - 1);
                var x1 = Math.Min(2 * x + 1, width - 1);
                int a = (y0 * width + x0) * 4, b = (y0 * width + x1) * 4, c = (y1 * width + x0) * 4, d = (y1 * width + x1) * 4;
                var o = (y * w + x) * 4;
                for (var k = 0; k < 4; k++)
                    dst[o + k] = (byte)((src[a + k] + src[b + k] + src[c + k] + src[d + k] + 2) >> 2);
            }
        }
        return (dst, w, h);
    }

    /// <summary>
    /// Trilinear sample at UV (<paramref name="u"/> right, <paramref name="v"/> up, as DAZ stores UVs;
    /// row 0 of the image is v = 1) and mip level <paramref name="lod"/>. Clamped at the edges. Values 0..1.
    /// </summary>
    public void Sample(float u, float v, float lod, out float r, out float g, out float b, out float a)
    {
        var max = _levels.Length - 1;
        if (!(lod > 0))
            lod = 0;
        if (lod >= max)
        {
            Bilinear(max, u, v, out r, out g, out b, out a);
            return;
        }
        var l0 = (int)lod;
        var f = lod - l0;
        Bilinear(l0, u, v, out r, out g, out b, out a);
        if (f < 1f / 64)
            return;
        Bilinear(l0 + 1, u, v, out var r1, out var g1, out var b1, out var a1);
        r += (r1 - r) * f;
        g += (g1 - g) * f;
        b += (b1 - b) * f;
        a += (a1 - a) * f;
    }

    private void Bilinear(int level, float u, float v, out float r, out float g, out float b, out float a)
    {
        var data = _levels[level];
        int w = _widths[level], h = _heights[level];
        var x = u * w - 0.5f;
        var y = (1f - v) * h - 0.5f;
        var fx = MathF.Floor(x);
        var fy = MathF.Floor(y);
        var tx = x - fx;
        var ty = y - fy;
        var x0 = Math.Clamp((int)fx, 0, w - 1);
        var y0 = Math.Clamp((int)fy, 0, h - 1);
        var x1 = Math.Clamp((int)fx + 1, 0, w - 1);
        var y1 = Math.Clamp((int)fy + 1, 0, h - 1);
        int p00 = (y0 * w + x0) * 4, p10 = (y0 * w + x1) * 4, p01 = (y1 * w + x0) * 4, p11 = (y1 * w + x1) * 4;
        float w00 = (1 - tx) * (1 - ty), w10 = tx * (1 - ty), w01 = (1 - tx) * ty, w11 = tx * ty;
        const float k = 1f / 255;
        b = (data[p00] * w00 + data[p10] * w10 + data[p01] * w01 + data[p11] * w11) * k;
        g = (data[p00 + 1] * w00 + data[p10 + 1] * w10 + data[p01 + 1] * w01 + data[p11 + 1] * w11) * k;
        r = (data[p00 + 2] * w00 + data[p10 + 2] * w10 + data[p01 + 2] * w01 + data[p11 + 2] * w11) * k;
        a = (data[p00 + 3] * w00 + data[p10 + 3] * w10 + data[p01 + 3] * w01 + data[p11 + 3] * w11) * k;
    }
}
