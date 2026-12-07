using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

public class ImageIOTests
{
    /// <summary>Raw 8-bit pixels of a PNG as WPF decodes it, for byte-for-byte comparison.</summary>
    private static (byte[] Pixels, PixelFormat Format) RawPixels(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        var stride = (frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * frame.PixelHeight];
        frame.CopyPixels(pixels, stride, 0);
        return (pixels, frame.Format);
    }

    /// <summary>Writes an 8-bit PNG the way another program would: straight from bytes, not through ImageIO.</summary>
    private static void WriteForeignPng(string path, int width, int height, PixelFormat format, int seed)
    {
        var bpp = format.BitsPerPixel / 8;
        var pixels = new byte[width * height * bpp];
        new Random(seed).NextBytes(pixels);
        var bitmap = BitmapSource.Create(width, height, 72, 72, format, null, pixels, width * bpp);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    [Theory]
    [InlineData("Bgr24", 3, false)]
    [InlineData("Bgra32", 4, true)]
    [InlineData("Gray8", 1, false)]
    public void Untouched_8_bit_png_saves_back_bit_identical(string formatName, int channels, bool alpha)
    {
        using var dir = new TempDir();
        var format = (PixelFormat)typeof(PixelFormats).GetProperty(formatName)!.GetValue(null)!;
        var input = dir.File("in.png");
        WriteForeignPng(input, 37, 23, format, seed: 7);

        var loaded = ImageIO.Load(input);
        Assert.Equal(8, loaded.BitDepth);
        Assert.Equal(channels, loaded.Channels);
        Assert.Equal(alpha, loaded.HasAlpha);
        var output = dir.File("out.png");
        ImageIO.SavePng(loaded.Image, output);

        var before = RawPixels(input);
        var after = RawPixels(output);
        Assert.Equal(before.Format, after.Format);
        Assert.Equal(before.Pixels, after.Pixels);
    }

    [Fact]
    public void Real_sample_png_saves_back_bit_identical()
    {
        // A real 8-bit texture from the user's samples (git-ignored); skipped when it isn't there.
        var sample = Samples.Find("converted", "*.png");
        if (sample is null)
            return;
        using var dir = new TempDir();
        var loaded = ImageIO.Load(sample);
        if (loaded.BitDepth != 8)
            return;
        var output = dir.File("out.png");
        ImageIO.SavePng(loaded.Image, output);
        var again = ImageIO.Load(output);
        Assert.Equal(loaded.Channels, again.Channels);
        for (var c = 0; c < loaded.Channels; c++)
            Assert.True(loaded.Image[c].AsSpan().SequenceEqual(again.Image[c]), $"channel {c} differs");
    }

    [Fact]
    public void Same_image_encodes_to_the_same_bytes()
    {
        var image = Synthetic(64, 48, 3, seed: 3);
        Assert.Equal(ImageIO.EncodePng(image), ImageIO.EncodePng(image));
        Assert.Equal(ImageIO.EncodePng(image, 16), ImageIO.EncodePng(image, 16));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void Sixteen_bit_round_trip_keeps_every_value(int channels)
    {
        using var dir = new TempDir();
        var random = new Random(11);
        var image = new PlanarImage(31, 17, channels);
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = random.Next(65536) / 65535f;
        }
        var path = dir.File("sixteen.png");
        ImageIO.SavePng(image, path, 16);

        var loaded = ImageIO.Load(path);
        Assert.Equal(16, loaded.BitDepth);
        Assert.Equal(channels, loaded.Channels);
        for (var c = 0; c < channels; c++)
        {
            for (var i = 0; i < image.PixelCount; i++)
                Assert.Equal(ImageIO.Quantize16(image[c][i]), ImageIO.Quantize16(loaded.Image[c][i]));
        }
    }

    [Fact]
    public void Planes_are_red_green_blue_in_order()
    {
        using var dir = new TempDir();
        var image = new PlanarImage(2, 1, 3);
        image.Set(0, 0, 0, 1f); // pixel 0 red
        image.Set(2, 1, 0, 1f); // pixel 1 blue
        var path = dir.File("rgb.png");
        ImageIO.SavePng(image, path);
        var (pixels, format) = RawPixels(path);
        Assert.Equal(PixelFormats.Bgr24, format);
        Assert.Equal(new byte[] { 0, 0, 255, 255, 0, 0 }, pixels);
        var loaded = ImageIO.Load(path).Image;
        Assert.Equal(1f, loaded.Get(0, 0, 0));
        Assert.Equal(0f, loaded.Get(2, 0, 0));
        Assert.Equal(1f, loaded.Get(2, 1, 0));
    }

    [Fact]
    public void Loads_jpg_as_three_channels()
    {
        using var dir = new TempDir();
        var bitmap = ImageIO.ToBitmap(Synthetic(40, 30, 3, seed: 5), 8);
        var path = dir.File("photo.jpg");
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
            encoder.Save(stream);

        var loaded = ImageIO.Load(path);
        Assert.Equal(40, loaded.Image.Width);
        Assert.Equal(30, loaded.Image.Height);
        Assert.Equal(3, loaded.Channels);
        Assert.Equal(8, loaded.BitDepth);
    }

    [Fact]
    public void Loads_from_a_stream_that_cannot_seek()
    {
        var bytes = ImageIO.EncodePng(Synthetic(8, 8, 3, seed: 1));
        using var stream = new ForwardOnlyStream(bytes);
        var loaded = ImageIO.Load(stream);
        Assert.Equal(8, loaded.Image.Width);
    }

    [Theory]
    [InlineData(-0.2f, 0)]
    [InlineData(float.NaN, 0)]
    [InlineData(1.5f, 255)]
    [InlineData(0.5f, 128)]
    [InlineData(127 / 255f, 127)]
    public void Quantize8_rounds_and_clamps(float value, byte expected) => Assert.Equal(expected, ImageIO.Quantize8(value));

    [Fact]
    public void Two_channel_images_are_refused()
    {
        var image = new PlanarImage(2, 2, 2);
        Assert.Throws<ArgumentException>(() => ImageIO.EncodePng(image));
    }

    internal static PlanarImage Synthetic(int width, int height, int channels, int seed)
    {
        var random = new Random(seed);
        var image = new PlanarImage(width, height, channels);
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = random.Next(256) / 255f;
        }
        return image;
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
