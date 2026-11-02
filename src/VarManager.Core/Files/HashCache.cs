using System.Collections.Concurrent;

namespace VarManager.Core.Files;

/// <summary>A remembered SHA-256, valid while the file's size and modified time are unchanged.</summary>
public sealed record HashCacheEntry(string Path, long Size, DateTime ModifiedUtc, string Sha256);

/// <summary>
/// SHA-256 of whole files, computed only when asked for and cached by path + size + mtime
/// (CLAUDE.md, "Performance targets"). The index (D2-1) persists the entries with its records
/// and seeds the cache with <see cref="Import"/> on start.
/// </summary>
public sealed class HashCache
{
    private readonly ConcurrentDictionary<string, HashCacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, string> _hash;

    /// <param name="hash">Computes a file's hash; tests count calls through it.</param>
    public HashCache(Func<string, string>? hash = null)
    {
        _hash = hash ?? FileHash.Sha256;
    }

    public int Count => _entries.Count;

    /// <summary>
    /// The file's SHA-256: from the cache when its size and mtime still match, otherwise computed
    /// now and remembered. Throws like a file read does if the file is missing or locked.
    /// </summary>
    public string GetSha256(string path)
    {
        var full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists)
            throw new FileNotFoundException("File not found.", full);

        if (_entries.TryGetValue(full, out var cached) && Matches(cached, info))
            return cached.Sha256;

        var hash = _hash(full);
        // Re-read the stamp: if the file changed while it was being hashed, don't cache the result.
        info.Refresh();
        var entry = new HashCacheEntry(full, info.Length, info.LastWriteTimeUtc, hash);
        if (info.Exists)
            _entries[full] = entry;
        return hash;
    }

    /// <summary>The cached hash if it is still valid for the file on disk, without computing anything.</summary>
    public string? TryGetCached(string path)
    {
        var full = Path.GetFullPath(path);
        if (!_entries.TryGetValue(full, out var cached))
            return null;
        var info = new FileInfo(full);
        return info.Exists && Matches(cached, info) ? cached.Sha256 : null;
    }

    /// <summary>Records a hash that is already known (for example from a verified copy).</summary>
    public void Remember(string path, long size, DateTime modifiedUtc, string sha256)
    {
        var full = Path.GetFullPath(path);
        _entries[full] = new HashCacheEntry(full, size, modifiedUtc, sha256);
    }

    public void Forget(string path) => _entries.TryRemove(Path.GetFullPath(path), out _);

    /// <summary>Loads entries saved earlier. They are checked against the disk only when used.</summary>
    public void Import(IEnumerable<HashCacheEntry> entries)
    {
        foreach (var e in entries)
            _entries[Path.GetFullPath(e.Path)] = e with { Path = Path.GetFullPath(e.Path) };
    }

    public IReadOnlyList<HashCacheEntry> Export() => _entries.Values.ToList();

    private static bool Matches(HashCacheEntry entry, FileInfo info) =>
        entry.Size == info.Length && entry.ModifiedUtc == info.LastWriteTimeUtc;
}
