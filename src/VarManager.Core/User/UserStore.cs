using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.Shared;

namespace VarManager.Core.User;

/// <summary>What the user set for one package, across all its versions.</summary>
public sealed class PackageUserData
{
    /// <summary>A manual "look" / "not a look" choice; None (left out of the file) lets the heuristic decide.</summary>
    public LookOverride Look { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Look == LookOverride.None;
}

/// <summary>Contents of user.json: the user's own data, keyed by Creator.Package so it survives updates.</summary>
public sealed class UserFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public Dictionary<string, PackageUserData> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Loads and saves user.json in VarManagerData. Changes are saved at once (they never go through
/// the pending queue). The file can't be rebuilt from disk, so a file that won't load is kept aside
/// by <see cref="DataFile"/> and the problem is reported through <see cref="LoadResult"/>.
/// </summary>
public sealed class UserStore
{
    public const string FileName = "user.json";

    private readonly object _gate = new();
    private UserFile _file = new();

    public UserStore(string dataFolder)
    {
        FilePath = Path.Combine(dataFolder, FileName);
    }

    public string FilePath { get; }

    public DataFileLoadResult<UserFile>? LoadResult { get; private set; }

    public DataFileLoadResult<UserFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new UserFile(), UserFile.CurrentSchemaVersion);
        lock (_gate)
        {
            // Deserializing replaces the dictionary, and with it the case-insensitive comparer.
            var packages = new Dictionary<string, PackageUserData>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, data) in result.Value.Packages ?? [])
            {
                if (data is not null)
                    packages[id] = data;
            }
            result.Value.Packages = packages;
            _file = result.Value;
            LoadResult = result;
        }
        return result;
    }

    /// <summary>The manual look choice for a Creator.Package, or None.</summary>
    public LookOverride LookOverride(string? packageId)
    {
        if (packageId is null)
            return Shared.LookOverride.None;
        lock (_gate)
            return _file.Packages.TryGetValue(packageId, out var data) ? data.Look : Shared.LookOverride.None;
    }

    /// <summary>Sets (or with None, clears) the manual look choice and saves user.json.</summary>
    public void SetLookOverride(string packageId, LookOverride value)
    {
        lock (_gate)
        {
            if (!_file.Packages.TryGetValue(packageId, out var data))
            {
                if (value == Shared.LookOverride.None)
                    return;
                data = _file.Packages[packageId] = new PackageUserData();
            }
            data.Look = value;
            if (data.IsEmpty)
                _file.Packages.Remove(packageId);
            DataFile.Save(FilePath, _file);
        }
    }
}
