using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VarManager.Core.Index;
using VarManager.Core.Shared;

namespace VarManager.Core.Thumbnails;

/// <summary>
/// Where a package's thumbnail is cached; ImagePath is null when the package has no image. Entry is
/// the image's entry in the package, known only when it was just extracted (null from the cache).
/// </summary>
public sealed record ThumbnailResult(string? ImagePath, string? Entry);

/// <summary>
/// Thumbnails extracted from packages into VarManagerData\thumbs. Each file is keyed by the
/// package's path, size and modified time plus the entry, so a changed package gets a new key and
/// is extracted again. Packages without an image get a small marker, so they aren't reopened.
/// Only reads packages; writes only in the thumbs folder.
/// </summary>
public sealed class ThumbnailCache
{
    private const string NoImage = ".none";

    private readonly string _directory;

    public ThumbnailCache(string thumbsDirectory)
    {
        _directory = thumbsDirectory;
    }

    public string Directory => _directory;

    /// <summary>The cached result without opening the package; null when it hasn't been extracted yet.</summary>
    public ThumbnailResult? TryGetCached(IndexRecord record, string? item = null)
    {
        var key = Key(record, item);
        var image = Path.Combine(_directory, key + ".jpg");
        if (File.Exists(image))
            return new ThumbnailResult(image, null);
        return File.Exists(Path.Combine(_directory, key + NoImage)) ? new ThumbnailResult(null, null) : null;
    }

    /// <summary>
    /// The thumbnail, extracting it if needed. Blocking file I/O: call it off the UI thread.
    /// A package that can't be read gives no image (and isn't cached, so it's retried after it changes).
    /// </summary>
    public ThumbnailResult Get(IndexRecord record, string? item = null)
    {
        if (TryGetCached(record, item) is { } cached)
            return cached;

        var key = Key(record, item);
        try
        {
            using var zip = ZipFile.OpenRead(record.Path);
            var entryName = ThumbnailChooser.Choose(zip.Entries.Select(e => e.FullName), item);
            var entry = entryName is null ? null : zip.Entries.FirstOrDefault(e => Matches(e.FullName, entryName));
            System.IO.Directory.CreateDirectory(_directory);
            if (entry is null)
            {
                File.WriteAllBytes(Path.Combine(_directory, key + NoImage), []);
                return new ThumbnailResult(null, null);
            }

            var target = Path.Combine(_directory, key + ".jpg");
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var source = entry.Open())
            using (var file = File.Create(temp))
                source.CopyTo(file);
            File.Move(temp, target, overwrite: true);
            return new ThumbnailResult(target, entryName);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new ThumbnailResult(null, null);
        }
    }

    /// <summary>
    /// A small image made from <paramref name="entry"/> (a texture, T8-1) by <paramref name="render"/>,
    /// which gets the entry's stream and the cache file's stream, writes a JPEG and returns false when
    /// the image can't be decoded (it must not throw for that). Cached like package thumbnails, and
    /// pruned with them. An entry bigger than <paramref name="maxBytes"/> isn't rendered and gives no
    /// image. Blocking file I/O: call it off the UI thread.
    /// </summary>
    public ThumbnailResult GetRendered(IndexRecord record, string entry, Func<Stream, Stream, bool> render, long maxBytes = long.MaxValue)
    {
        var name = entry.Replace('\\', '/').TrimStart('/');
        var item = RenderPrefix + name;
        if (TryGetCached(record, item) is { } cached)
            return cached;

        var key = Key(record, item);
        var target = Path.Combine(_directory, key + ".jpg");
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var zip = ZipFile.OpenRead(record.Path);
            var source = zip.Entries.FirstOrDefault(e => Matches(e.FullName, name));
            System.IO.Directory.CreateDirectory(_directory);
            var rendered = false;
            if (source is not null && source.Length <= maxBytes)
            {
                using var input = source.Open();
                using var file = File.Create(temp);
                rendered = render(input, file);
            }
            if (!rendered)
            {
                File.Delete(temp);
                File.WriteAllBytes(Path.Combine(_directory, key + NoImage), []);
                return new ThumbnailResult(null, null);
            }
            File.Move(temp, target, overwrite: true);
            return new ThumbnailResult(target, name);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // Left behind; Prune removes it with the package's other files.
            }
            return new ThumbnailResult(null, null);
        }
    }

    private const string RenderPrefix = "render:";

    /// <summary>Deletes cached thumbnails of packages that changed or are gone. Returns how many files were removed.</summary>
    public int Prune(IEnumerable<IndexRecord> live)
    {
        if (!System.IO.Directory.Exists(_directory))
            return 0;
        var prefixes = new HashSet<string>(live.Select(PackageKey), StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var file in System.IO.Directory.EnumerateFiles(_directory))
        {
            var name = Path.GetFileName(file);
            if (name.Length >= 16 && prefixes.Contains(name[..16]))
                continue;
            try
            {
                File.Delete(file);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or locked; the next prune gets it.
            }
        }
        return removed;
    }

    /// <summary>16 hex chars for the package version (path, size, mtime) and 8 for the entry.</summary>
    private static string Key(IndexRecord record, string? item) =>
        PackageKey(record) + "-" + Hash(item ?? "*")[..8];

    private static string PackageKey(IndexRecord record) =>
        Hash($"{record.Path.ToUpperInvariant()}|{record.Size}|{record.ModifiedUtc.Ticks}")[..16];

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool Matches(string entry, string name) =>
        string.Equals(entry.Replace('\\', '/').TrimStart('/'), name, StringComparison.OrdinalIgnoreCase);
}
