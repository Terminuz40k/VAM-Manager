namespace VarManager.Core.Packages;

/// <summary>
/// Reads an image's width and height from its header without decoding it (T8-1). Reads from the
/// start of the stream only, so it works on a zip entry's stream: PNG needs 24 bytes, BMP 26, TGA 18,
/// and JPEG reads marker segments up to its frame header (skipping EXIF and other metadata).
/// TIFF keeps its size in a directory that can sit anywhere in the file, so it isn't read here.
/// </summary>
public static class ImageHeader
{
    /// <summary>A JPEG whose frame header isn't within this many bytes gives up (metadata can't be that big in practice).</summary>
    public const int MaxJpegScan = 1024 * 1024;

    /// <summary>
    /// The image's size, or false when the format isn't recognized or the header is cut short. TGA has
    /// no signature, so it is only tried when <paramref name="fileName"/> ends in ".tga".
    /// </summary>
    public static bool TryRead(Stream stream, out int width, out int height, string? fileName = null)
    {
        width = height = 0;
        try
        {
            Span<byte> head = stackalloc byte[26];
            var n = ReadUpTo(stream, head);
            head = head[..n];
            if (n >= 24 && head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G')
            {
                // Signature (8), IHDR length (4), "IHDR" (4), width (4), height (4); big-endian.
                width = BigEndian32(head[16..]);
                height = BigEndian32(head[20..]);
                return Valid(width, height);
            }
            if (n >= 4 && head[0] == 0xFF && head[1] == 0xD8)
                return TryReadJpeg(stream, head[2..], out width, out height);
            if (n >= 26 && head[0] == 'B' && head[1] == 'M')
            {
                // BITMAPINFOHEADER from offset 14: size (4), width (4), height (4, negative when top-down).
                width = LittleEndian32(head[18..]);
                height = LittleEndian32(head[22..]);
                if (height == int.MinValue)
                    return false;
                height = Math.Abs(height);
                return Valid(width, height);
            }
            if (n >= 18 && fileName?.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) == true && LooksLikeTga(head))
            {
                width = head[12] | (head[13] << 8);
                height = head[14] | (head[15] << 8);
                return Valid(width, height);
            }
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never throws on a broken or hostile file: no size.
            width = height = 0;
            return false;
        }
    }

    /// <summary>Walks the JPEG segments from just after SOI until a start-of-frame marker.</summary>
    private static bool TryReadJpeg(Stream stream, ReadOnlySpan<byte> already, out int width, out int height)
    {
        width = height = 0;
        var reader = new ByteReader(stream, already);
        while (reader.Position < MaxJpegScan)
        {
            // Find the next marker: 0xFF, then any fill 0xFF bytes, then the marker code.
            var b = reader.Next();
            if (b < 0)
                return false;
            if (b != 0xFF)
                continue;
            int marker;
            do
                marker = reader.Next();
            while (marker == 0xFF && reader.Position < MaxJpegScan);
            if (marker < 0 || marker == 0xFF)
                return false;
            // Markers without a length: TEM, RST0-7, SOI, EOI.
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9))
                continue;
            var hi = reader.Next();
            var lo = reader.Next();
            if (hi < 0 || lo < 0)
                return false;
            var length = (hi << 8) | lo;
            if (length < 2)
                return false;
            // SOF0-SOF15 except DHT (C4), JPG (C8) and DAC (CC): precision (1), height (2), width (2).
            if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
            {
                if (reader.Next() < 0)
                    return false;
                var h1 = reader.Next();
                var h2 = reader.Next();
                var w1 = reader.Next();
                var w2 = reader.Next();
                if ((h1 | h2 | w1 | w2) < 0)
                    return false;
                height = (h1 << 8) | h2;
                width = (w1 << 8) | w2;
                return Valid(width, height);
            }
            if (marker == 0xDA)
                return false; // Start of scan before any frame header: not a usable JPEG.
            if (!reader.Skip(length - 2))
                return false;
        }
        return false;
    }

    private static bool LooksLikeTga(ReadOnlySpan<byte> head)
    {
        // Color map type 0 or 1; image type uncompressed or RLE (1, 2, 3, 9, 10, 11); 8-32 bits per pixel.
        var colorMap = head[1];
        var type = head[2];
        var bits = head[16];
        return colorMap <= 1
            && type is 1 or 2 or 3 or 9 or 10 or 11
            && bits is 8 or 15 or 16 or 24 or 32;
    }

    private static bool Valid(int width, int height) => width > 0 && height > 0 && width <= 65535 && height <= 65535;

    private static int BigEndian32(ReadOnlySpan<byte> b) => (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];

    private static int LittleEndian32(ReadOnlySpan<byte> b) => b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);

    private static int ReadUpTo(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = stream.Read(buffer[total..]);
            if (n == 0)
                break;
            total += n;
        }
        return total;
    }

    /// <summary>Byte-at-a-time reading through a small buffer, over bytes already read plus the rest of the stream.</summary>
    private sealed class ByteReader
    {
        private readonly Stream _stream;
        private readonly byte[] _buffer = new byte[4096];
        private int _at;
        private int _count;

        public ByteReader(Stream stream, ReadOnlySpan<byte> already)
        {
            _stream = stream;
            already.CopyTo(_buffer);
            _count = already.Length;
        }

        public long Position { get; private set; }

        public int Next()
        {
            if (_at == _count && !Fill())
                return -1;
            Position++;
            return _buffer[_at++];
        }

        public bool Skip(int count)
        {
            while (count > 0)
            {
                if (_at == _count && !Fill())
                    return false;
                var take = Math.Min(count, _count - _at);
                _at += take;
                count -= take;
                Position += take;
            }
            return true;
        }

        private bool Fill()
        {
            _at = 0;
            _count = _stream.Read(_buffer, 0, _buffer.Length);
            return _count > 0;
        }
    }
}
