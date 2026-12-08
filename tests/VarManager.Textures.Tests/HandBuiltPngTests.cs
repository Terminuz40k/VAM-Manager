using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// PNGs built byte by byte (not by WPF's encoder), so loading is tested against a foreign encoder in
/// CI too: palette, transparency, gamma and 16-bit cases.
/// </summary>
public class HandBuiltPngTests
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(four, (uint)data.Length);
        png.Write(four);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        png.Write(typeBytes);
        png.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes.Concat(data))
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(four, crc ^ 0xFFFFFFFFu);
        png.Write(four);
    }

    /// <summary>A one-row PNG: <paramref name="row"/> is the raw scanline (filter byte added here).</summary>
    private static string Write(TempDir dir, int width, byte bitDepth, byte colorType, byte[] row, params (string Type, byte[] Data)[] extra)
    {
        var path = dir.File($"hand-{Guid.NewGuid():N}.png");
        using var png = File.Create(path);
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), 1);
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        Chunk(png, "IHDR", ihdr);
        foreach (var (type, data) in extra)
            Chunk(png, type, data);
        using (var compressed = new MemoryStream())
        {
            using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                z.WriteByte(0);
                z.Write(row);
            }
            Chunk(png, "IDAT", compressed.ToArray());
        }
        Chunk(png, "IEND", []);
        return path;
    }

    private const float Tolerance = 1e-6f;

    [Fact]
    public void Palette_with_transparency_loads_as_rgba()
    {
        using var dir = new TempDir();
        var path = Write(dir, 2, 8, 3, [0, 1],
            ("PLTE", [255, 0, 0, 0, 0, 255]),
            ("tRNS", [255, 128]));
        var loaded = ImageIO.Load(path);
        Assert.Equal(4, loaded.Channels);
        Assert.True(loaded.HasAlpha);
        float[] expected0 = [1, 0, 0, 1], expected1 = [0, 0, 1, 128 / 255f];
        for (var c = 0; c < 4; c++)
        {
            Assert.Equal(expected0[c], loaded.Image[c][0], Tolerance);
            Assert.Equal(expected1[c], loaded.Image[c][1], Tolerance);
        }
    }

    [Fact]
    public void Palette_without_transparency_loads_as_rgb()
    {
        using var dir = new TempDir();
        var path = Write(dir, 2, 8, 3, [1, 0], ("PLTE", [10, 20, 30, 40, 50, 60]));
        var loaded = ImageIO.Load(path);
        Assert.Equal(3, loaded.Channels);
        Assert.Equal(40 / 255f, loaded.Image[0][0], Tolerance);
        Assert.Equal(30 / 255f, loaded.Image[2][1], Tolerance);
    }

    [Theory]
    [InlineData(100000u)] // gAMA 1.0
    [InlineData(45455u)]  // gAMA 1/2.2
    public void Gamma_chunk_does_not_change_values(uint gamma)
    {
        using var dir = new TempDir();
        var gama = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(gama, gamma);
        var path = Write(dir, 2, 8, 2, [10, 20, 30, 200, 100, 50], ("gAMA", gama));
        var loaded = ImageIO.Load(path);
        Assert.Equal(3, loaded.Channels);
        byte[] raw = [10, 20, 30, 200, 100, 50];
        for (var i = 0; i < 2; i++)
            for (var c = 0; c < 3; c++)
                Assert.Equal(raw[i * 3 + c] / 255f, loaded.Image[c][i], Tolerance);
    }

    [Fact]
    public void Rgb_with_transparent_colour_loads_as_rgba()
    {
        using var dir = new TempDir();
        var path = Write(dir, 2, 8, 2, [1, 2, 3, 4, 5, 6], ("tRNS", [0, 1, 0, 2, 0, 3]));
        var loaded = ImageIO.Load(path);
        Assert.Equal(4, loaded.Channels);
        Assert.Equal(0f, loaded.Image[3][0], Tolerance);
        Assert.Equal(1f, loaded.Image[3][1], Tolerance);
        Assert.Equal(1 / 255f, loaded.Image[0][0], Tolerance); // colour kept under alpha 0
    }

    [Fact]
    public void Sixteen_bit_grey_keeps_full_precision()
    {
        using var dir = new TempDir();
        var path = Write(dir, 2, 16, 0, [0x12, 0x34, 0xFE, 0xDC]);
        var loaded = ImageIO.Load(path);
        Assert.Equal(16, loaded.BitDepth);
        Assert.Equal(1, loaded.Channels);
        Assert.Equal(0x1234 / 65535f, loaded.Image[0][0], Tolerance);
        Assert.Equal(0xFEDC / 65535f, loaded.Image[0][1], Tolerance);
    }
}
