using System.Security.Cryptography;

namespace VarManager.Core.Files;

/// <summary>SHA-256 of whole files, as lowercase hex. D1-5 adds a cache keyed by path + size + mtime.</summary>
public static class FileHash
{
    private const int BufferSize = 1 << 20;

    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
