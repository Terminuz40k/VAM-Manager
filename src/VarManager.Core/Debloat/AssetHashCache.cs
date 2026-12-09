using System.IO.Compression;
using System.Security.Cryptography;
using VarManager.Core.Data;
using VarManager.Core.Index;

namespace VarManager.Core.Debloat;

/// <summary>One asset file inside a package: its size from the zip directory, and its SHA-256 once known.</summary>
public sealed class AssetEntry
{
    public string Path { get; set; } = "";

    /// <summary>Uncompressed size.</summary>
    public long Size { get; set; }

    public string? Sha256 { get; set; }
}

/// <summary>The asset files of one package, valid while the package's path, size and mtime don't change.</summary>
public sealed class AssetHashRecord
{
    public string PackagePath { get; set; } = "";

    public long PackageSize { get; set; }

    public DateTime PackageModifiedUtc { get; set; }

    public List<AssetEntry> Entries { get; set; } = [];
}

/// <summary>Contents of assethashes.json: a cache, rebuilt from the packages whenever it is lost.</summary>
public sealed class AssetHashFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<AssetHashRecord> Packages { get; set; } = [];
}

/// <summary>
/// Per-asset hashes for de-bloat (D12-2), cached in assethashes.json by package path + size +
/// mtime (CLAUDE.md, "Data storage"). Listing a package's asset files only reads its zip directory;
/// an entry is hashed only when asked for, which matching does for same-size entries alone.
/// </summary>
public sealed class AssetHashCache
{
    public const string FileName = "assethashes.json";

    private static readonly string[] AssetFolders =
        ["Custom/Hair/", "Custom/Clothing/", "Custom/Atom/Person/Morphs/", "Custom/Atom/Person/Textures/"];

    private readonly string? _filePath;
    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private readonly Dictionary<string, AssetHashRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private bool _dirty;

    /// <param name="dataFolder">VarManagerData; null keeps the cache in memory only.</param>
    public AssetHashCache(string? dataFolder = null)
    {
        if (dataFolder is null)
            return;
        _filePath = System.IO.Path.Combine(dataFolder, FileName);
        var loaded = DataFile.Load(_filePath, () => new AssetHashFile(), AssetHashFile.CurrentSchemaVersion);
        foreach (var record in loaded.Value.Packages ?? [])
            _records[record.PackagePath] = record;
    }

    public static bool IsAsset(string entry) =>
        AssetFolders.Any(f => entry.Replace('\\', '/').StartsWith(f, StringComparison.OrdinalIgnoreCase)) && !entry.EndsWith('/');

    /// <summary>The package's asset files with their sizes; read from the zip directory unless cached.</summary>
    public IReadOnlyList<AssetEntry> Entries(IndexRecord package) => Record(package).Entries;

    /// <summary>The SHA-256 of one entry, hashed now unless cached.</summary>
    public string Hash(IndexRecord package, string entryPath)
    {
        var record = Record(package);
        AssetEntry entry;
        lock (_gate)
        {
            entry = record.Entries.FirstOrDefault(e => string.Equals(e.Path, entryPath, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"{entryPath} isn't in {package.FullName}.");
            if (entry.Sha256 is { } known)
                return known;
        }
        using var zip = ZipFile.OpenRead(package.Path);
        var zipEntry = zip.GetEntry(entry.Path) ?? throw new FileNotFoundException($"{entryPath} isn't in {package.FullName}.");
        using var stream = zipEntry.Open();
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        lock (_gate)
        {
            entry.Sha256 = hash;
            _dirty = true;
        }
        return hash;
    }

    /// <summary>
    /// The SHA-256 of several entries of one package (D18-2), opening the zip once for those not
    /// cached. Entries the package doesn't hold are left out of the result.
    /// </summary>
    public IReadOnlyDictionary<string, string> HashMany(IndexRecord package, IEnumerable<string> entryPaths, CancellationToken cancellationToken = default)
    {
        // The zip is opened at most once: for the entry list when it isn't cached, and for the hashes.
        ZipArchive? zip = null;
        try
        {
            var record = Cached(package);
            if (record is null)
            {
                zip = ZipFile.OpenRead(package.Path);
                record = Record(package, zip);
            }
            return HashMany(package, record, entryPaths, ref zip, cancellationToken);
        }
        finally
        {
            zip?.Dispose();
        }
    }

    private Dictionary<string, string> HashMany(IndexRecord package, AssetHashRecord record, IEnumerable<string> entryPaths, ref ZipArchive? zip, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<AssetEntry>();
        lock (_gate)
        {
            var byPath = record.Entries.GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var path in entryPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!byPath.TryGetValue(path, out var entry))
                    continue;
                if (entry.Sha256 is { } known)
                    result[entry.Path] = known;
                else
                    missing.Add(entry);
            }
        }
        if (missing.Count == 0)
            return result;
        zip ??= ZipFile.OpenRead(package.Path);
        foreach (var entry in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var zipEntry = zip.GetEntry(entry.Path);
            if (zipEntry is null)
                continue;
            string hash;
            using (var stream = zipEntry.Open())
                hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            lock (_gate)
            {
                entry.Sha256 = hash;
                _dirty = true;
            }
            result[entry.Path] = hash;
        }
        return result;
    }

    /// <summary>
    /// Writes assethashes.json if anything new was learned. A failed save only costs rehashing later.
    /// Safe to call from several checks at once (D14-8): one save runs at a time.
    /// </summary>
    public void Save()
    {
        if (_filePath is null)
            return;
        lock (_saveGate)
        {
            AssetHashFile file;
            lock (_gate)
            {
                if (!_dirty)
                    return;
                file = new AssetHashFile { Packages = [.. _records.Values.OrderBy(r => r.PackagePath, StringComparer.OrdinalIgnoreCase)] };
                _dirty = false;
            }
            try
            {
                DataFile.Save(_filePath, file, compact: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (_gate)
                    _dirty = true;
            }
        }
    }

    private AssetHashRecord Record(IndexRecord package)
    {
        if (Cached(package) is { } known)
            return known;
        using var zip = ZipFile.OpenRead(package.Path);
        return Record(package, zip);
    }

    private AssetHashRecord? Cached(IndexRecord package)
    {
        lock (_gate)
            return _records.TryGetValue(package.Path, out var known) && known.PackageSize == package.Size && known.PackageModifiedUtc == package.ModifiedUtc
                ? known
                : null;
    }

    /// <summary>Reads the record from a zip the caller has open already.</summary>
    private AssetHashRecord Record(IndexRecord package, ZipArchive zip)
    {
        var record = new AssetHashRecord
        {
            PackagePath = package.Path,
            PackageSize = package.Size,
            PackageModifiedUtc = package.ModifiedUtc,
            Entries = zip.Entries.Where(e => IsAsset(e.FullName)).Select(e => new AssetEntry { Path = e.FullName.Replace('\\', '/'), Size = e.Length }).ToList(),
        };
        lock (_gate)
        {
            _records[package.Path] = record;
            _dirty = true;
        }
        return record;
    }
}
