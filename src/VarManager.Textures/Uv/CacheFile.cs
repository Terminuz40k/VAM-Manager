using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Uv;

/// <summary>
/// The file format the derived UV data caches share: a magic, a SHA-256 of the payload, then the
/// payload as a deflate stream that starts with the full cache key. The hash catches a damaged file
/// (deflate has no checksum of its own); the key is checked on load, so a hash collision or a file
/// from another version is a miss, not wrong data. Any failure while loading is a miss and the
/// caller rebuilds. Saves go to a temp file first and then replace the old one, so a crash never
/// leaves half a file. A cache that can't be written only costs a rebuild next time.
/// </summary>
internal static class CacheFile
{
    private const int HashLength = 32;

    /// <summary>A file name part from a cache key: short, stable, safe in any folder.</summary>
    public static string KeyHash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    /// <summary>
    /// Texture rule 1: never write into the DAZ library. Refuses a cache folder that is a source
    /// file's folder, inside it, or a folder that contains it (such as the library root).
    /// </summary>
    public static void CheckFolder(string folder, IEnumerable<string> sources)
    {
        foreach (var source in sources)
        {
            var sourceFolder = Path.GetDirectoryName(Path.GetFullPath(source))!;
            if (OutputGuard.IsInside(folder, sourceFolder) || OutputGuard.IsInside(sourceFolder, folder))
                throw new InvalidOperationException($"The UV cache folder {folder} overlaps the folder of {source}: derived data never goes into the DAZ library.");
        }
    }

    /// <summary>
    /// The cached value, or null when the file is missing, damaged, from another version or for
    /// another key. <paramref name="read"/> must check every index it loads and throw on a bad one;
    /// data left over after it returns makes the file a miss too.
    /// </summary>
    public static T? TryRead<T>(string path, byte[] magic, string key, Func<BinaryReader, T> read) where T : class
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var file = File.OpenRead(path);
            var head = new byte[magic.Length];
            file.ReadExactly(head);
            if (!head.AsSpan().SequenceEqual(magic))
                return null;
            var stored = new byte[HashLength];
            file.ReadExactly(stored);
            var payloadStart = file.Position;
            if (!SHA256.HashData(file).AsSpan().SequenceEqual(stored))
                return null;
            file.Position = payloadStart;
            using var deflate = new DeflateStream(file, CompressionMode.Decompress);
            using var reader = new BinaryReader(new BufferedStream(deflate, 1 << 20));
            if (reader.ReadString() != key)
                return null;
            var value = read(reader);
            return reader.BaseStream.ReadByte() == -1 ? value : null;
        }
        catch (Exception)
        {
            // Anything a damaged or foreign file can throw (format, range, size, I/O) is a miss.
            return null;
        }
    }

    public static void Write(string path, byte[] magic, string key, Action<BinaryWriter> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var payload = new MemoryStream();
        using (var deflate = new DeflateStream(payload, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new BinaryWriter(new BufferedStream(deflate, 1 << 20)))
        {
            writer.Write(key);
            write(writer);
        }
        var bytes = payload.GetBuffer().AsSpan(0, (int)payload.Length);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                file.Write(magic);
                file.Write(SHA256.HashData(bytes));
                file.Write(bytes);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            TryDelete(temp);
        }
        catch (UnauthorizedAccessException)
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static int[] ReadInts(BinaryReader reader, int count)
    {
        var values = new int[count];
        ReadInto(reader, values);
        return values;
    }

    public static float[] ReadFloats(BinaryReader reader, int count)
    {
        var values = new float[count];
        ReadInto(reader, values);
        return values;
    }

    public static void ReadInto<T>(BinaryReader reader, T[] values) where T : unmanaged =>
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));

    public static void WriteInts(BinaryWriter writer, int[] values) => WriteArray(writer, values);

    public static void WriteFloats(BinaryWriter writer, float[] values) => WriteArray(writer, values);

    private static void WriteArray<T>(BinaryWriter writer, T[] values) where T : unmanaged
    {
        writer.Flush();
        writer.BaseStream.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    public static void WriteStrings(BinaryWriter writer, string[] values)
    {
        writer.Write(values.Length);
        foreach (var value in values)
            writer.Write(value);
    }

    public static string[] ReadStrings(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count is < 0 or > 1 << 20)
            throw new InvalidDataException($"String count {count} is out of range.");
        var values = new string[count];
        for (var i = 0; i < values.Length; i++)
            values[i] = reader.ReadString();
        return values;
    }
}
