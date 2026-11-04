using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.Shared;

namespace VarManager.Core.User;

/// <summary>What the user set for one package, across all its versions.</summary>
public sealed class PackageUserData
{
    /// <summary>A manual "look" / "not a look" choice; None (left out of the file) lets the heuristic decide.</summary>
    public LookOverride Look { get; set; }

    public bool Favorite { get; set; }

    /// <summary>1 to 5 stars; 0 for no rating.</summary>
    public int Rating { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Look == LookOverride.None && !Favorite && Rating == 0;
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

    public const int MaxRating = 5;

    /// <summary>
    /// After a change is saved, with the Creator.Package ids it touched, so every view showing
    /// those packages can update in place.
    /// </summary>
    public event EventHandler<IReadOnlyCollection<string>>? Changed;

    public bool IsFavorite(string? packageId) => Read(packageId, d => d.Favorite);

    /// <summary>1 to 5, or 0 when not rated.</summary>
    public int Rating(string? packageId) => Read(packageId, d => d.Rating);

    public void SetFavorite(IEnumerable<string> packageIds, bool favorite) => Update(packageIds, d => d.Favorite = favorite);

    /// <summary>Sets 1 to 5 stars; 0 clears the rating.</summary>
    public void SetRating(IEnumerable<string> packageIds, int rating)
    {
        var value = Math.Clamp(rating, 0, MaxRating);
        Update(packageIds, d => d.Rating = value);
    }

    /// <summary>The manual look choice for a Creator.Package, or None.</summary>
    public LookOverride LookOverride(string? packageId) => Read(packageId, d => d.Look);

    /// <summary>Sets (or with None, clears) the manual look choice and saves user.json.</summary>
    public void SetLookOverride(string packageId, LookOverride value) => Update([packageId], d => d.Look = value);

    private T Read<T>(string? packageId, Func<PackageUserData, T> get)
    {
        if (packageId is null)
            return default!;
        lock (_gate)
            return _file.Packages.TryGetValue(packageId, out var data) ? get(data) : default!;
    }

    /// <summary>
    /// Applies a change to each package, drops entries left empty, saves user.json once and raises
    /// <see cref="Changed"/>. If the save fails the change stays in memory (and is saved with the
    /// next change) and the exception is passed on.
    /// </summary>
    private void Update(IEnumerable<string> packageIds, Action<PackageUserData> change)
    {
        var ids = packageIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0)
            return;
        try
        {
            lock (_gate)
            {
                foreach (var id in ids)
                {
                    if (!_file.Packages.TryGetValue(id, out var data))
                        data = new PackageUserData();
                    change(data);
                    if (data.IsEmpty)
                        _file.Packages.Remove(id);
                    else
                        _file.Packages[id] = data;
                }
                DataFile.Save(FilePath, _file);
            }
        }
        finally
        {
            Changed?.Invoke(this, ids);
        }
    }
}
