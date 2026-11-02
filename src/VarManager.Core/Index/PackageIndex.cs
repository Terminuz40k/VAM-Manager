using VarManager.Core.Data;
using VarManager.Core.Shared;

namespace VarManager.Core.Index;

/// <summary>
/// The package index in memory: every record, with lookups by path, by full name
/// (Creator.Package.Version) and by package id (Creator.Package), all case-insensitive.
/// Not thread-safe: the scanner builds changes off to the side and applies them in one go.
/// </summary>
public sealed class PackageIndex
{
    private readonly Dictionary<string, IndexRecord> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<IndexRecord>> _byFullName = new(PackageName.Comparer);
    private readonly Dictionary<string, List<IndexRecord>> _byPackageId = new(PackageName.Comparer);

    public PackageIndex(IEnumerable<IndexRecord>? records = null, DateTimeOffset? scannedAt = null)
    {
        ScannedAt = scannedAt;
        if (records is not null)
        {
            foreach (var r in records)
                Upsert(r);
        }
    }

    public DateTimeOffset? ScannedAt { get; set; }

    public int Count => _byPath.Count;

    public IEnumerable<IndexRecord> Records => _byPath.Values;

    public IndexRecord? ByPath(string path) => _byPath.GetValueOrDefault(Path.GetFullPath(path));

    /// <summary>Every file with this exact name: one per location, more if duplicated.</summary>
    public IReadOnlyList<IndexRecord> ByFullName(string fullName) =>
        _byFullName.TryGetValue(fullName, out var list) ? list : [];

    /// <summary>Every file of this package, any version, any location.</summary>
    public IReadOnlyList<IndexRecord> ByPackageId(string packageId) =>
        _byPackageId.TryGetValue(packageId, out var list) ? list : [];

    public IEnumerable<IndexRecord> In(PackageLocation location) => _byPath.Values.Where(r => r.Location == location);

    /// <summary>Adds or replaces the record for its path.</summary>
    public void Upsert(IndexRecord record)
    {
        var path = Path.GetFullPath(record.Path);
        if (!string.Equals(path, record.Path, StringComparison.Ordinal))
            record = record with { Path = path };

        Remove(path);
        _byPath[path] = record;
        if (record.FullName is not null)
            Add(_byFullName, record.FullName, record);
        if (record.PackageId is not null)
            Add(_byPackageId, record.PackageId, record);
    }

    public bool Remove(string path)
    {
        var full = Path.GetFullPath(path);
        if (!_byPath.Remove(full, out var old))
            return false;
        if (old.FullName is not null)
            RemoveFrom(_byFullName, old.FullName, full);
        if (old.PackageId is not null)
            RemoveFrom(_byPackageId, old.PackageId, full);
        return true;
    }

    public IndexFile ToFile() => new() { ScannedAt = ScannedAt, Records = _byPath.Values.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList() };

    private static void Add(Dictionary<string, List<IndexRecord>> map, string key, IndexRecord record)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(record);
    }

    private static void RemoveFrom(Dictionary<string, List<IndexRecord>> map, string key, string path)
    {
        if (!map.TryGetValue(key, out var list))
            return;
        list.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (list.Count == 0)
            map.Remove(key);
    }
}

/// <summary>What loading index.json gave, and whether a full rescan is needed.</summary>
public sealed record IndexLoadResult(PackageIndex Index, DataFileLoadStatus Status, string? Error)
{
    /// <summary>
    /// True when there is no usable index: the file is missing, or it and its backup are unreadable.
    /// index.json can always be rebuilt from disk, so this is never an error for the user.
    /// </summary>
    public bool NeedsFullRescan => Status is DataFileLoadStatus.Missing or DataFileLoadStatus.Unreadable;
}

/// <summary>Reads and writes index.json in the data folder.</summary>
public sealed class IndexStore
{
    public const string FileName = "index.json";

    public IndexStore(string dataDirectory)
    {
        FilePath = Path.Combine(dataDirectory, FileName);
    }

    public string FilePath { get; }

    public IndexLoadResult Load()
    {
        var result = DataFile.Load(FilePath, () => new IndexFile(), IndexFile.CurrentSchemaVersion);
        var index = new PackageIndex(result.Value.Records, result.Value.ScannedAt);
        return new IndexLoadResult(index, result.Status, result.Error);
    }

    public void Save(PackageIndex index) => DataFile.Save(FilePath, index.ToFile(), compact: true);
}
