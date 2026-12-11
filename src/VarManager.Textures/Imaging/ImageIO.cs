using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VarManager.Textures.Imaging;

/// <summary>An image as loaded: its planes plus what the file stored.</summary>
/// <param name="BitDepth">8 or 16 bits per channel in the file.</param>
public sealed record LoadedImage(PlanarImage Image, int BitDepth, bool HasAlpha)
{
    public int Channels => Image.Channels;
}

/// <summary>
/// Loads PNG and JPG files into <see cref="PlanarImage"/> and saves PNGs, 8- or 16-bit, through
/// WPF's built-in codecs (docs/phase2/SPEC.md section 2). Grey files load as one plane, colour as
/// three, colour with transparency as four; palette files load as colour. Colour profiles are
/// ignored: VaM doesn't apply them either.
/// </summary>
/// <remarks>
/// An 8-bit value v loads as v / 255 and saves as round(x × 255), so loading and saving an
/// untouched 8-bit image gives the same pixels back; 16-bit works the same with 65535. The PNG
/// encoder writes the same bytes for the same pixels, which keeps job outputs reproducible.
/// </remarks>
public static class ImageIO
{
    public static LoadedImage Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    /// <summary>Loads from a stream (a file, or an entry inside a .var). The stream is read to the end.</summary>
    public static LoadedImage Load(Stream stream)
    {
        // The decoder needs a seekable stream; zip entries aren't.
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
            var decoder = BitmapDecoder.Create(source,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);
            return FromBitmap(decoder.Frames[0]);
        }
        finally
        {
            copy?.Dispose();
        }
    }

    private static LoadedImage FromBitmap(BitmapSource frame)
    {
        var format = frame.Format;
        var sixteen = format == PixelFormats.Gray16 || format == PixelFormats.Rgb48 || format == PixelFormats.Rgba64
            || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Rgb128Float
            || format == PixelFormats.Gray32Float;
        var grey = format == PixelFormats.Gray8 || format == PixelFormats.Gray16 || format == PixelFormats.Gray4
            || format == PixelFormats.Gray2 || format == PixelFormats.BlackWhite || format == PixelFormats.Gray32Float;
        var alpha = format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64
            || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float;
        if (!grey && !alpha && IsIndexed(format) && frame.Palette is { } palette)
            alpha = palette.Colors.Any(c => c.A < 255);

        int channels = grey ? 1 : alpha ? 4 : 3;
        var target = (grey, alpha, sixteen) switch
        {
            (true, _, false) => PixelFormats.Gray8,
            (true, _, true) => PixelFormats.Gray16,
            (false, false, false) => PixelFormats.Bgr24,
            (false, false, true) => PixelFormats.Rgb48,
            (false, true, false) => PixelFormats.Bgra32,
            (false, true, true) => PixelFormats.Rgba64,
        };
        BitmapSource bitmap = format == target ? frame : new FormatConvertedBitmap(frame, target, null, 0);

        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        var image = new PlanarImage(width, height, channels);
        if (!sixteen)
        {
            var stride = width * channels;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            // Bgr24 and Bgra32 store blue first; planes are R, G, B(, A).
            var order = channels switch { 1 => new[] { 0 }, 3 => new[] { 2, 1, 0 }, _ => new[] { 2, 1, 0, 3 } };
            Parallel.For(0, height, y =>
            {
                var row = y * stride;
                var outRow = y * width;
                for (var x = 0; x < width; x++)
                {
                    var p = row + x * channels;
                    for (var c = 0; c < channels; c++)
                        image.Planes[c][outRow + x] = pixels[p + order[c]] / 255f;
                }
            });
        }
        else
        {
            var stride = width * channels;
            var pixels = new ushort[stride * height];
            bitmap.CopyPixels(pixels, stride * 2, 0);
            // Gray16, Rgb48 and Rgba64 store red first.
            Parallel.For(0, height, y =>
            {
                var row = y * stride;
                var outRow = y * width;
                for (var x = 0; x < width; x++)
                {
                    var p = row + x * channels;
                    for (var c = 0; c < channels; c++)
                        image.Planes[c][outRow + x] = pixels[p + c] / 65535f;
                }
            });
        }
        return new LoadedImage(image, sixteen ? 16 : 8, alpha);
    }

    private static bool IsIndexed(PixelFormat format) =>
        format == PixelFormats.Indexed1 || format == PixelFormats.Indexed2 || format == PixelFormats.Indexed4 || format == PixelFormats.Indexed8;

    /// <summary>Saves a 1-, 3- or 4-channel image as a lossless PNG. Values are clamped to 0..1.</summary>
    public static void SavePng(PlanarImage image, string path, int bitDepth = 8)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        // Encode into a temp file next to the target, then move it into place, so a failed encode
        // never leaves a truncated PNG under the real name.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
                SavePng(image, stream, bitDepth);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public static void SavePng(PlanarImage image, Stream stream, int bitDepth = 8)
    {
        var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        encoder.Frames.Add(BitmapFrame.Create(ToBitmap(image, bitDepth)));
        encoder.Save(stream);
    }

    /// <summary>Encodes as PNG into memory: for hashing outputs before naming them.</summary>
    public static byte[] EncodePng(PlanarImage image, int bitDepth = 8)
    {
        using var stream = new MemoryStream();
        SavePng(image, stream, bitDepth);
        return stream.ToArray();
    }

    /// <summary>
    /// Encodes a 1- or 3-plane image as a baseline JPEG (WPF's encoder) into memory. Only for files VaM wants
    /// as JPEG, such as preset thumbnails (T13-6); maps are always PNG (texture rule 3).
    /// </summary>
    public static byte[] EncodeJpeg(PlanarImage image, int quality = 90)
    {
        if (image.Channels is not (1 or 3))
            throw new ArgumentException($"A JPEG holds 1 or 3 channels, not {image.Channels}.", nameof(image));
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(ToBitmap(image, 8)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A frozen 8-bit WPF bitmap of a 1-, 3- or 4-plane image (the previews, T9-3).</summary>
    public static BitmapSource ToBitmap(PlanarImage image) => ToBitmap(image, 8);

    internal static BitmapSource ToBitmap(PlanarImage image, int bitDepth)
    {
        if (bitDepth is not (8 or 16))
            throw new ArgumentOutOfRangeException(nameof(bitDepth), bitDepth, "PNG output is 8- or 16-bit.");
        var channels = image.Channels;
        if (channels is not (1 or 3 or 4))
            throw new ArgumentException($"Can't save a {channels}-channel image; 1, 3 or 4 channels are supported.", nameof(image));
        int width = image.Width, height = image.Height;
        var stride = width * channels;
        BitmapSource bitmap;
        if (bitDepth == 8)
        {
            var format = channels switch { 1 => PixelFormats.Gray8, 3 => PixelFormats.Bgr24, _ => PixelFormats.Bgra32 };
            var order = channels switch { 1 => new[] { 0 }, 3 => new[] { 2, 1, 0 }, _ => new[] { 2, 1, 0, 3 } };
            var pixels = new byte[stride * height];
            Parallel.For(0, height, y =>
            {
                var row = y * stride;
                var inRow = y * width;
                for (var x = 0; x < width; x++)
                {
                    var p = row + x * channels;
                    for (var c = 0; c < channels; c++)
                        pixels[p + order[c]] = Quantize8(image.Planes[c][inRow + x]);
                }
            });
            bitmap = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);
        }
        else
        {
            var format = channels switch { 1 => PixelFormats.Gray16, 3 => PixelFormats.Rgb48, _ => PixelFormats.Rgba64 };
            var pixels = new ushort[stride * height];
            Parallel.For(0, height, y =>
            {
                var row = y * stride;
                var inRow = y * width;
                for (var x = 0; x < width; x++)
                {
                    var p = row + x * channels;
                    for (var c = 0; c < channels; c++)
                        pixels[p + c] = Quantize16(image.Planes[c][inRow + x]);
                }
            });
            bitmap = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride * 2);
        }
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>0..1 to 0..255, rounded to nearest (halves away from zero), clamped.</summary>
    public static byte Quantize8(float value)
    {
        if (!(value > 0f))
            return 0; // also NaN
        if (value >= 1f)
            return 255;
        return (byte)(value * 255f + 0.5f);
    }

    /// <summary>0..1 to 0..65535, rounded to nearest, clamped.</summary>
    public static ushort Quantize16(float value)
    {
        if (!(value > 0f))
            return 0;
        if (value >= 1f)
            return 65535;
        return (ushort)(value * 65535f + 0.5f);
    }
}
