using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.TextureSets;

/// <summary>T8-1: image sizes read from headers, without decoding.</summary>
public class ImageHeaderTests
{
    private static (bool Ok, int W, int H) Read(byte[] data, string? name = null)
    {
        using var stream = new MemoryStream(data);
        var ok = ImageHeader.TryRead(stream, out var w, out var h, name);
        return (ok, w, h);
    }

    [Fact]
    public void A_PNG_gives_its_size()
    {
        Assert.Equal((true, 640, 320), Read(Images.Png(640, 320)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40_000)]
    public void A_JPEG_gives_its_size_past_metadata(int exifPadding)
    {
        Assert.Equal((true, 4096, 2048), Read(Images.JpegHeader(4096, 2048, exifPadding)));
    }

    [Fact]
    public void A_JPEG_is_read_without_reading_the_whole_stream()
    {
        var header = Images.JpegHeader(1024, 1024);
        var data = header.Concat(new byte[5_000_000]).ToArray();
        using var stream = new MemoryStream(data);

        Assert.True(ImageHeader.TryRead(stream, out var w, out _));
        Assert.Equal(1024, w);
        Assert.True(stream.Position < 100_000, $"read {stream.Position} bytes");
    }

    [Fact]
    public void The_fixture_thumbnail_JPEG_is_one_by_one()
    {
        Assert.Equal((true, 1, 1), Read(VarBuilder.TinyJpeg));
    }

    [Fact]
    public void A_BMP_gives_its_size_also_when_stored_top_down()
    {
        var bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(300).CopyTo(bmp, 18);
        BitConverter.GetBytes(-200).CopyTo(bmp, 22);

        Assert.Equal((true, 300, 200), Read(bmp));
    }

    [Theory]
    [InlineData(int.MinValue, 100)]
    [InlineData(100, int.MinValue)]
    [InlineData(-5, 100)]
    [InlineData(0, 100)]
    public void A_hostile_BMP_gives_no_size_and_never_throws(int width, int height)
    {
        var bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(width).CopyTo(bmp, 18);
        BitConverter.GetBytes(height).CopyTo(bmp, 22);

        Assert.False(Read(bmp).Ok);
    }

    [Fact]
    public void A_JPEG_of_endless_fill_bytes_stops_at_the_scan_limit()
    {
        var data = new byte[ImageHeader.MaxJpegScan + 100_000];
        Array.Fill(data, (byte)0xFF);
        data[1] = 0xD8;
        using var stream = new MemoryStream(data);

        Assert.False(ImageHeader.TryRead(stream, out _, out _));
        Assert.True(stream.Position <= ImageHeader.MaxJpegScan + 8192, $"read {stream.Position} bytes");
    }

    [Fact]
    public void A_stream_that_fails_gives_no_size()
    {
        Assert.False(ImageHeader.TryRead(new FailingStream(), out _, out _));
    }

    private sealed class FailingStream : MemoryStream
    {
        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("broken");

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("broken");
    }

    [Fact]
    public void A_TGA_is_only_read_when_its_name_says_so()
    {
        var tga = new byte[18];
        tga[2] = 2;
        BitConverter.GetBytes((ushort)512).CopyTo(tga, 12);
        BitConverter.GetBytes((ushort)256).CopyTo(tga, 14);
        tga[16] = 24;

        Assert.Equal((true, 512, 256), Read(tga, "skin.tga"));
        Assert.False(Read(tga).Ok);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF })]
    [InlineData(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0 })]
    [InlineData(new byte[] { (byte)'n', (byte)'o', (byte)'t', (byte)' ', (byte)'a', (byte)'n', (byte)' ', (byte)'i', (byte)'m', (byte)'a', (byte)'g', (byte)'e' })]
    public void Anything_else_gives_no_size(byte[] data)
    {
        Assert.False(Read(data).Ok);
    }
}
