using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VarManager.Textures.Uv;

/// <summary>
/// The file format the derived UV data caches share: a magic, then a deflate stream that starts
/// with the full cache key. The key is checked on load, so a hash collision or a file from another
/// version is a miss, not wrong data; a damaged file is a miss too. Saves go to a temp file first
/// and then replace the old one, so a crash never leaves half a file. A cache that can't be written
/// only costs a rebuild next time.
/// </summary>
internal static class CacheFile
{
    /// <summary>A file name part from a cache key: short, stable, safe in any folder.</summary>
    public static string KeyHash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    /// <summary>Refuses a cache folder that is the folder of one of the source files.</summary>
    public static void CheckFolder(string folder, IEnumerable<string> sources)
    {
        foreach (var source in sources)
        {
            if (string.Equals(Path.GetDirectoryName(source), folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The UV cache folder must not be the folder of {source}: derived data never goes next to DAZ files.");
        }
    }

    public static T? TryRead<T>(string path, byte[] magic, string key, Func<BinaryReader, T> read) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var file = File.OpenRead(path);
            var head = new byte[magic.Length];
            file.ReadExactly(head);
            if (!head.AsSpan().SequenceEqual(magic))
                return null;
            using var deflate = new DeflateStream(file, CompressionMode.Decompress);
            using var reader = new BinaryReader(new BufferedStream(deflate, 1 << 20));
            if (reader.ReadString() != key)
                return null;
            return read(reader);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException or OverflowException
            or OutOfMemoryException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Write(string path, byte[] magic, string key, Action<BinaryWriter> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                file.Write(magic);
                using var deflate = new DeflateStream(file, CompressionLevel.Fastest);
                using var writer = new BinaryWriter(new BufferedStream(deflate, 1 << 20));
                writer.Write(key);
                write(writer);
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
        var values = new string[reader.ReadInt32()];
        for (var i = 0; i < values.Length; i++)
            values[i] = reader.ReadString();
        return values;
    }
}
